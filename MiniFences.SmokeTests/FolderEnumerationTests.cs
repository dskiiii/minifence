using System.IO;
using MiniFences.Models;
using MiniFences.Services;

internal static class FolderEnumerationTests
{
    internal static void Run(string root)
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
        var folder = Directory.CreateDirectory(Path.Combine(root, "enumeration")).FullName;
        foreach (var name in new[] { "图纸1.txt", "图纸10.txt", "图纸2.txt", "README", "a.b.zip", "empty.txt" })
            File.WriteAllText(Path.Combine(folder, name), name == "empty.txt" ? "" : "metadata");
        Directory.CreateDirectory(Path.Combine(folder, "folder.with.dots"));
        Directory.CreateDirectory(Path.Combine(folder, "MiniFences Organized"));
        Directory.CreateDirectory(Path.Combine(folder, "hidden-folder")).Attributes |= FileAttributes.Hidden;
        foreach (var name in new[] { "desktop.ini", "~$draft.docx", "hidden.txt", "system.txt" })
            File.WriteAllText(Path.Combine(folder, name), "filtered");
        File.SetAttributes(Path.Combine(folder, "hidden.txt"), FileAttributes.Hidden);
        File.SetAttributes(Path.Combine(folder, "system.txt"), FileAttributes.System);
        var service = new FolderItemService();
        var items = service.LoadItems(folder);
        Check(items.Count == 7 && items[0].Name == "folder.with.dots" && items[0].Kind == "Folder",
            "Enumeration must preserve folder-first ordering and all visibility rules.");
        Check(items.Where(item => item.Name.StartsWith("图纸")).Select(item => item.Name)
            .SequenceEqual(new[] { "图纸1", "图纸10", "图纸2" }), "Enumeration must preserve existing name sorting.");
        foreach (var item in items)
        {
            var info = item.Kind == "Folder" ? (FileSystemInfo)new DirectoryInfo(item.FullPath) : new FileInfo(item.FullPath);
            Check(item.ModifiedAt == info.LastWriteTime && item.CreatedAt == info.CreationTime &&
                item.Size == (info is FileInfo file ? file.Length : 0), "Enumerated metadata must match the filesystem.");
        }
        Check(items.Single(item => item.Name == "README").Kind == "File" &&
            items.Single(item => item.Name == "a.b").Kind == "ZIP", "File names and type labels must be preserved.");
        var changedPath = Path.Combine(folder, "图纸1.txt");
        var original = items.Single(item => item.FullPath == changedPath);
        System.Windows.Media.ImageSource? icon = null;
        service.LoadIconsAsync([original], (_, loaded) => icon = loaded, CancellationToken.None).GetAwaiter().GetResult();
        Check(icon != null && ReferenceEquals(service.LoadItems(folder).Single(item => item.FullPath == changedPath).Icon, icon),
            "Directory metadata must produce the same icon cache key as direct Shell loading.");
        File.WriteAllText(changedPath, "new-data");
        File.SetLastWriteTimeUtc(changedPath, DateTime.UtcNow.AddMinutes(-10));
        var sameSize = service.LoadItems(folder).Single(item => item.FullPath == changedPath);
        Check(sameSize.Size == original.Size && sameSize.ModifiedAt != original.ModifiedAt && !ReferenceEquals(sameSize.Icon, icon),
            "A same-size edit must still update its timestamp and invalidate the icon cache.");
        File.AppendAllText(changedPath, " changed size");
        File.SetLastWriteTimeUtc(changedPath, DateTime.UtcNow.AddMinutes(-5));
        var updated = service.LoadItems(folder).Single(item => item.FullPath == changedPath);
        Check(updated.Size == new FileInfo(changedPath).Length && updated.ModifiedAt == File.GetLastWriteTime(changedPath) &&
            updated.Size != original.Size && updated.ModifiedAt != original.ModifiedAt && !ReferenceEquals(updated.Icon, icon),
            "Each refresh must read new metadata and invalidate changed-file icon cache entries.");
        var assigned = service.LoadAssignedItems(items.Select(item => item.FullPath).Reverse()).ToArray();
        Check(assigned.Select(item => item.FullPath).SequenceEqual(items.Select(item => item.FullPath).Reverse()),
            "Desktop membership loading must retain manual order.");
        var relative = Path.GetRelativePath(Environment.CurrentDirectory, folder);
        Check(service.LoadItems(relative).Select(item => item.FullPath)
            .SequenceEqual(items.Select(item => Path.Combine(relative, Path.GetFileName(item.FullPath)))),
            "Relative folder inputs must retain their existing path representation.");
        File.Move(Path.Combine(folder, "a.b.zip"), Path.Combine(folder, "renamed.zip"));
        File.Delete(Path.Combine(folder, "empty.txt"));
        File.WriteAllText(Path.Combine(folder, "added.txt"), "added");
        var refreshed = service.LoadItems(folder);
        Check(refreshed.Count == 7 && refreshed.Any(item => item.Name == "renamed") && refreshed.Any(item => item.Name == "added") &&
            refreshed.All(item => item.Name != "a.b" && item.Name != "empty"),
            "Refresh must reflect renamed, deleted and newly added files.");
        Check(service.LoadItems(Directory.CreateDirectory(Path.Combine(root, "empty-enumeration")).FullName).Count == 0,
            "Empty folders must remain empty.");
        Console.WriteLine("Folder enumeration passed: visibility, metadata, cache freshness, file changes and unchanged ordering.");
    }
}
