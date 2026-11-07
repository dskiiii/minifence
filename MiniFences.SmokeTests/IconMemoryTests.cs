using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MiniFences;
using MiniFences.Models;
using MiniFences.Services;

internal static class IconMemoryTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static void Run(string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "icon-memory")).FullName;
        var redPath = Path.Combine(folder, "red.ico");
        var copyPath = Path.Combine(folder, "red-copy.ico");
        var bluePath = Path.Combine(folder, "blue.ico");
        WriteIcon(redPath, 240, 20, 30);
        File.Copy(redPath, copyPath);
        WriteIcon(bluePath, 20, 30, 240);
        var service = new FolderItemService();
        var icons = service.LoadAssignedItems([redPath, copyPath, bluePath]);
        service.LoadIconsAsync(icons, (item, icon) => item.Icon = icon, CancellationToken.None).GetAwaiter().GetResult();
        Check(icons.All(item => item.Icon is BitmapSource { IsFrozen: true }), "Shared Shell images must remain frozen bitmaps.");
        Check(ReferenceEquals(icons[0].Icon, icons[1].Icon), "Identical custom icon images should share one bitmap.");
        Check(!ReferenceEquals(icons[0].Icon, icons[2].Icon), "Different custom icons with the same extension must remain distinct.");
        WriteIcon(redPath, 20, 30, 240);
        File.SetLastWriteTimeUtc(redPath, DateTime.UtcNow.AddMinutes(-2));
        var changed = service.LoadAssignedItems([redPath]).Single();
        Check(!ReferenceEquals(changed.Icon, icons[0].Icon), "Editing an icon must invalidate its file path cache entry.");
        // Feed the edited HICON directly through the production decoder: Explorer's own
        // asynchronous icon cache may still return the old HICON immediately after a write.
        using var editedIcon = new System.Drawing.Icon(redPath);
        var provider = typeof(FolderItemService).GetNestedType("ShellIconProvider", System.Reflection.BindingFlags.NonPublic)!;
        var decode = provider.GetMethod("CreateShellBitmapSource", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var decoded = decode.Invoke(null, [editedIcon.Handle]);
        using var expectedBlueIcon = new System.Drawing.Icon(bluePath);
        var expectedBlue = decode.Invoke(null, [expectedBlueIcon.Handle]);
        Check(decoded is BitmapSource && ReferenceEquals(decoded, expectedBlue) && !ReferenceEquals(decoded, icons[0].Icon),
            "Editing an icon must display its new image while preserving other files' images.");

        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            FenceControl? fence = null;
            Window? window = null;
            try
            {
                for (var index = 0; index < 6; index++)
                {
                    var child = Directory.CreateDirectory(Path.Combine(folder, $"folder-{index}")).FullName;
                    for (var file = 0; file < 24; file++) File.WriteAllText(Path.Combine(child, $"file-{file:00}.txt"), "memory test");
                }
                var empty = Directory.CreateDirectory(Path.Combine(folder, "empty")).FullName;
                fence = new FenceControl(new FenceConfig { FolderPath = folder, PortalViewMode = "List", Width = 400, Height = 320 });
                window = new Window { Content = fence, Width = 420, Height = 360, ShowInTaskbar = false };
                window.Show();
                Wait(() => fence.PendingLoad.IsCompleted);
                var oldPaths = new List<WeakReference<string>>();
                for (var index = 0; index < 6; index++)
                    Visit(fence, Path.Combine(folder, $"folder-{index}"), oldPaths);
                fence.NavigatePortalForTesting(empty);
                Wait(() => fence.PendingLoad.IsCompleted && fence.LoadedItemsForTesting.Count == 0);
                // WPF bindings and cancelled icon work can finish after PendingLoad.
                // Allow those queued callbacks to release the previous view before
                // asserting collection, rather than relying on one dispatcher pass.
                Wait(() => CollectAndCount(oldPaths) < 24);
                var retained = CollectAndCount(oldPaths);
                Check(retained < 24, $"Old folders' icon load bookkeeping must not retain all visited file paths; retained={retained}/144.");
                Visit(fence, Path.Combine(folder, "folder-0"), new List<WeakReference<string>>());
                fence.SelectViewModeForTesting("List");
                fence.NavigatePortalForTesting(Path.Combine(folder, "folder-1"));
                Wait(() => fence.PendingLoad.IsCompleted);
                for (var toggle = 0; toggle < 20; toggle++)
                {
                    fence.SelectViewModeForTesting("Icons");
                    fence.SelectViewModeForTesting("List");
                }
                fence.SelectViewModeForTesting("Icons");
                Wait(() => fence.LoadedItemsForTesting.All(item => item.HasLoadedShellIcon && item.Icon is BitmapSource));
                Console.WriteLine($"Icon memory tests passed: identical images shared, custom icons distinct, icon edits refreshed; old paths retained={retained}/144; revisiting works.");
            }
            catch (Exception ex) { failure = ex; }
            finally { fence?.StopForTesting(); window?.Close(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        if (failure != null) throw new InvalidOperationException("Icon memory regression failed.", failure);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CollectAndCount(List<WeakReference<string>> paths)
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        return paths.Count(reference => reference.TryGetTarget(out _));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Visit(FenceControl fence, string path, List<WeakReference<string>> oldPaths)
    {
        fence.NavigatePortalForTesting(path);
        Wait(() => fence.PendingLoad.IsCompleted && fence.LoadedItemsForTesting.Count == 24);
        fence.SelectViewModeForTesting("Icons");
        Wait(() => fence.LoadedItemsForTesting.All(item => item.HasLoadedShellIcon && item.Icon is BitmapSource));
        oldPaths.AddRange(fence.LoadedItemsForTesting.Select(item => new WeakReference<string>(item.FullPath)));
    }

    private static void Wait(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition() && clock.Elapsed < TimeSpan.FromSeconds(15))
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Thread.Sleep(10);
        }
        Check(condition(), "Icon memory test timed out.");
    }

    private static void WriteIcon(string path, byte red, byte green, byte blue)
    {
        using var output = new BinaryWriter(File.Create(path));
        output.Write((short)0); output.Write((short)1); output.Write((short)1);
        output.Write((byte)32); output.Write((byte)32); output.Write((byte)0); output.Write((byte)0);
        output.Write((short)1); output.Write((short)32); output.Write(40 + 32 * 32 * 4 + 32 * 4); output.Write(22);
        output.Write(40); output.Write(32); output.Write(64); output.Write((short)1); output.Write((short)32);
        output.Write(0); output.Write(32 * 32 * 4); output.Write(0); output.Write(0); output.Write(0); output.Write(0);
        for (var pixel = 0; pixel < 32 * 32; pixel++) { output.Write(blue); output.Write(green); output.Write(red); output.Write((byte)255); }
        output.Write(new byte[32 * 4]);
    }
}
