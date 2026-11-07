using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MiniFences;
using MiniFences.Models;
using MiniFences.Services;
internal static class EverydayOperationTests
{
    internal static void Run(string root)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            FenceControl? fence = null;
            try
            {
                void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
                void Wait(Task task)
                {
                    var timeout = Stopwatch.StartNew();
                    while (!task.IsCompleted && timeout.Elapsed < TimeSpan.FromSeconds(20))
                    {
                        var frame = new DispatcherFrame();
                        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                        Dispatcher.PushFrame(frame); Thread.Sleep(1);
                    }
                    Check(task.IsCompleted, "Async operation timed out."); task.GetAwaiter().GetResult();
                }
                var folder = Path.Combine(root, "everyday"); Directory.CreateDirectory(folder);
                for (int i = 0; i < 1000; i++) File.WriteAllText(Path.Combine(folder, $"file-{i:0000}.txt"), "content");
                fence = new FenceControl(new FenceConfig { FolderPath = folder, PortalViewMode = "List", Width = 500, Height = 300 });
                var timer = Stopwatch.StartNew();
                var load = fence.LoadFolderItemsAsync();
                var returnedMs = timer.ElapsedMilliseconds;
                bool dispatchedBeforeLoad = false;
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() => dispatchedBeforeLoad = !load.IsCompleted));
                Wait(load);
                Check(dispatchedBeforeLoad, "Directory reading must yield to the UI dispatcher.");
                Console.WriteLine($"Everyday load: call returned in {returnedMs} ms; dispatcher remained responsive; items={fence.LoadedItemsForTesting.Count}.");
                Check(fence.LoadedItemsForTesting.Count == 1000, "Async load must include all files.");
                var list = (ListView)fence.FindName("ItemsList");
                var first = list.Items[0]; var second = list.Items[1];
                list.SelectedItems.Add(first); list.SelectedItems.Add(second);
                File.WriteAllText(Path.Combine(folder, "new.txt"), "new");
                Wait(fence.LoadFolderItemsAsync());
                Check(list.SelectedItems.Count == 2 && list.SelectedItems.Contains(first) && list.SelectedItems.Contains(second), "Refresh must retain selection and reuse unchanged items.");
                var newLoad = fence.LoadFolderItemsAsync();
                list.SelectedItems.Clear(); list.SelectedItems.Add(list.Items[3]);
                var latestSelection = list.SelectedItem;
                Wait(newLoad);
                Check(list.SelectedItems.Count == 1 && ReferenceEquals(list.SelectedItem, latestSelection), "Refresh must preserve selection made while loading.");
                var child = Path.Combine(folder, "child"); Directory.CreateDirectory(child); File.WriteAllText(Path.Combine(child, "inside.txt"), "inside");
                var oldLoad = fence.LoadFolderItemsAsync(); fence.NavigatePortalForTesting(child);
                Wait(oldLoad); Wait(fence.PendingLoad);
                Check(fence.LoadedItemsForTesting.Count == 1 && fence.LoadedItemsForTesting[0].Name == "inside", "Stale loads must not replace the newly navigated folder.");
                ProcessStartInfo? opened = null;
                var opener = new FolderItemService(info => opened = info);
                Check(opener.TryOpenCurrentFolder(fence.Config, out _) && opened?.FileName == "explorer.exe" && opened.Arguments == $"\"{child}\"",
                    "Open folder must use the currently browsed subfolder.");
                fence.NavigatePortalUpForTesting(); Wait(fence.PendingLoad);
                Check(opener.TryOpenCurrentFolder(fence.Config, out _) && opened?.FileName == "explorer.exe" && opened.Arguments == $"\"{folder}\"",
                    "Open folder at root must use the bound folder.");
                var external = Path.Combine(root, "clipboard-input"); Directory.CreateDirectory(external);
                var original = Path.Combine(external, "copied.txt"); File.WriteAllText(original, "copy payload");
                var history = new ActionHistoryService(Path.Combine(root, "clipboard-journal.json")); fence.ActionHistory = history;
                var copy = FileClipboardService.Read(FileClipboardService.CreateData([original], false));
                Check(!copy.Cut && copy.Paths.SequenceEqual(new[]{original}), "Explorer copy clipboard format must round-trip.");
                Wait(fence.PasteFilesAsync(copy.Paths, copy.Cut));
                Check(File.Exists(original) && File.ReadAllText(Path.Combine(folder, "copied.txt")) == "copy payload", "Paste copy must retain the source and copy content.");
                Check(list.SelectedItems.Count == 1 && ((FolderItem)list.SelectedItem).Name == "copied",
                    "Copy paste must select the newly created file.");
                var moved = Path.Combine(external, "moved.txt"); File.WriteAllText(moved, "move payload");
                var cut = FileClipboardService.Read(FileClipboardService.CreateData([moved], true));
                Check(cut.Cut, "Preferred DropEffect MOVE must be recognized.");
                Wait(fence.PasteFilesAsync(cut.Paths, cut.Cut));
                Check(!File.Exists(moved) && File.ReadAllText(Path.Combine(folder, "moved.txt")) == "move payload", "Paste cut must move the source.");
                Check(history.GetNextUndo()?.ActionType == "FileMove", "Clipboard moves must use the regular operation pipeline.");
                Check(list.SelectedItems.Count == 1 && ((FolderItem)list.SelectedItem).Name == "moved",
                    "Cut paste must replace the old selection with the pasted file.");
                var secondCopy = Path.Combine(external, "second.txt"); File.WriteAllText(secondCopy, "second payload");
                Wait(fence.PasteFilesAsync([original, secondCopy], false));
                Check(list.SelectedItems.Count == 2 && list.SelectedItems.OfType<FolderItem>().Any(i => i.Name == "copied (1)") &&
                    list.SelectedItems.OfType<FolderItem>().Any(i => i.Name == "second"),
                    "Batch paste must select all actual destination paths, including duplicate-name copies.");
                Wait(fence.LoadFolderItemsAsync());
                Check(list.SelectedItems.Count == 2, "Subsequent refresh must retain pasted selection.");
                var manualOrder = new[] { Path.Combine(folder, "file-0001.txt"), Path.Combine(folder, "file-0010.txt"), Path.Combine(folder, "file-0002.txt") };
                var manualConfig = new FenceConfig { Kind = FenceConfig.DesktopGroupKind, AssignedPaths = manualOrder.ToList(), SortMode = "None", Left = 123, Top = 234, PortalViewMode = "List" };
                var manualFence = new FenceControl(manualConfig);
                try
                {
                    Wait(manualFence.LoadFolderItemsAsync());
                    manualFence.SelectPastedItems([manualOrder[1]]);
                    Wait(manualFence.LoadFolderItemsAsync());
                    Check(manualConfig.AssignedPaths.SequenceEqual(manualOrder) && manualConfig.SortMode == "None" && manualConfig.Left == 123 && manualConfig.Top == 234,
                        "Selecting pasted items and refreshing must preserve manual 1,10,2 order and fence position.");
                }
                finally { manualFence.StopForTesting(); }
                TestAutomaticRefresh(root, Wait);
                Console.WriteLine("Everyday operation tests passed: selection, stale loads, current-folder opening, clipboard copy/move and pasted selection.");
            }
            catch (Exception ex) { failure = ex; }
            finally { fence?.StopForTesting(); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure != null) throw new InvalidOperationException("Everyday operation regression failed.", failure);
    }

    private static void TestAutomaticRefresh(string root, Action<Task> wait)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "watched-refresh")).FullName;
        var stablePath = Path.Combine(folder, "keep-selected.txt");
        var changingPath = Path.Combine(folder, "changing.txt");
        File.WriteAllText(stablePath, "selection");
        File.WriteAllText(changingPath, "original");
        var fence = new FenceControl(new FenceConfig { FolderPath = folder, PortalViewMode = "List", Width = 400, Height = 300 });
        var window = new Window { Content = fence, Width = 420, Height = 340, ShowInTaskbar = false };
        async Task Until(Func<bool> condition, string message)
        {
            var elapsed = Stopwatch.StartNew();
            while (!condition() && elapsed.Elapsed < TimeSpan.FromSeconds(8)) await Task.Delay(20);
            if (!condition()) throw new InvalidOperationException(message);
        }
        try
        {
            window.Show();
            wait(fence.LoadFolderItemsAsync());
            var list = (ListView)fence.FindName("ItemsList");
            var selected = fence.LoadedItemsForTesting.Single(item => item.FullPath == stablePath);
            list.SelectedItem = selected;
            var before = fence.LoadedItemsForTesting.Single(item => item.FullPath == changingPath);
            File.WriteAllText(changingPath, "new-data");
            File.SetLastWriteTimeUtc(changingPath, DateTime.UtcNow.AddMinutes(-10));
            wait(Until(() => fence.LoadedItemsForTesting.Any(item => item.FullPath == changingPath &&
                item.Size == before.Size && item.ModifiedAt == File.GetLastWriteTime(changingPath)),
                "File watcher must refresh same-size edits without an explicit reload."));
            var addedPath = Path.Combine(folder, "added.txt");
            File.WriteAllText(addedPath, "added");
            wait(Until(() => fence.LoadedItemsForTesting.Any(item => item.FullPath == addedPath),
                "File watcher must display newly created files."));
            var renamedPath = Path.Combine(folder, "renamed.txt");
            File.Move(addedPath, renamedPath);
            wait(Until(() => fence.LoadedItemsForTesting.Any(item => item.FullPath == renamedPath) &&
                fence.LoadedItemsForTesting.All(item => item.FullPath != addedPath),
                "File watcher must replace the old name after a rename."));
            File.Delete(renamedPath);
            wait(Until(() => fence.LoadedItemsForTesting.All(item => item.FullPath != renamedPath),
                "File watcher must remove deleted files."));
            var child = Directory.CreateDirectory(Path.Combine(folder, "new-folder")).FullName;
            wait(Until(() => fence.LoadedItemsForTesting.Any(item => item.FullPath == child && item.Kind == "Folder"),
                "File watcher must display newly created folders with the correct type."));
            Directory.Delete(child);
            wait(Until(() => fence.LoadedItemsForTesting.All(item => item.FullPath != child),
                "File watcher must remove deleted folders."));
            if (list.SelectedItems.Count != 1 || !ReferenceEquals(list.SelectedItem, selected))
                throw new InvalidOperationException("Automatic refresh must preserve the unchanged selected file.");
            Console.WriteLine("Automatic refresh passed: same-size edits, create/rename/delete, folders and selection.");
        }
        finally { fence.StopForTesting(); window.Close(); }
    }
}
