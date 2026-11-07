using System.IO;
using System.Reflection;
using MiniFences.Services;
using MiniFences.Models;
internal static class ReviewRegressionTests
{
    internal static void Run(string root)
    {
        string Area(string name) { var path = Path.Combine(root, "review", name); Directory.CreateDirectory(path); return path; }
        void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
        var stage = Area("stage"); var target = Area("target");
        foreach (var name in new[] { "a-locked.txt", "b-untouched.txt" })
        { File.WriteAllText(Path.Combine(stage, name), "new"); File.WriteAllText(Path.Combine(target, name), "old"); }
        using (var held = new FileStream(Path.Combine(target, "a-locked.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            try { typeof(UpdateInstaller).GetMethod("ReplaceFiles", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [stage, target]); throw new Exception("Expected backup failure"); }
            catch (TargetInvocationException ex) when (ex.InnerException is IOException) { }
            Check(File.ReadAllText(Path.Combine(target, "b-untouched.txt")) == "old", "Backup failure must preserve unbacked originals.");
        }
        // Successful replacement followed by rollback restores old files and removes new files.
        File.WriteAllText(Path.Combine(stage, "new.txt"), "new");
        var transaction = typeof(UpdateInstaller).GetMethod("ReplaceFiles", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [stage, target])!;
        transaction.GetType().GetMethod("Rollback")!.Invoke(transaction, null);
        Check(File.ReadAllText(Path.Combine(target, "a-locked.txt")) == "old" && !File.Exists(Path.Combine(target, "new.txt")), "Rollback must reverse actual replacements.");
        var src = Area("src"); var dst = Area("dst");
        var good = Path.Combine(src, "good.txt"); var locked = Path.Combine(src, "locked.txt");
        File.WriteAllText(good, "good"); File.WriteAllText(locked, "locked");
        var history = new ActionHistoryService(Path.Combine(Area("journal"), "history.json"));
        var service = new FolderItemService();
        using (var held = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            history.ExecuteFileTransfer("partial", service, [good, locked], dst, FolderTransferOperation.Move);
        var tx = history.GetNextUndo()!;
        var config = new AppConfig(); var configService = new ConfigService(Path.Combine(Area("config"), "config.json"));
        Check(history.Undo(tx.Id, config, configService).Succeeded && File.Exists(good) && history.GetNextUndo() is null,
            "Failed entries must not block undo after successful entries are restored.");
        var copied = service.CopyIntoFolder([good], src);
        Check(copied.Moves?.Count == 1 && File.ReadAllText(Path.Combine(src, "good (1).txt")) == "good", "Same-folder copy must create a sibling.");
        Check(history.ExecuteRename(service, new FolderItem { FullPath = good }, "GOOD", out var renamed, out _) &&
            Directory.GetFiles(src).Any(p => Path.GetFileName(p) == "GOOD.txt"), "Case-only rename must change on-disk casing.");
        Check(history.GetNextUndo() is { } rename && history.Undo(rename.Id, config, configService).Succeeded &&
            Directory.GetFiles(src).Any(p => Path.GetFileName(p) == "good.txt"), "Case-only rename must remain undoable.");
        EventHandler<FolderTransferProgress> clear = (_, progress) => { if (progress.Stage == "Starting") history.Clear(); };
        FolderItemService.TransferProgressChanged += clear;
        try { history.ExecuteFileTransfer("clear while moving", service, [good], dst, FolderTransferOperation.Move); }
        finally { FolderItemService.TransferProgressChanged -= clear; }
        Check(history.GetNextUndo() is not null, "Clearing history must preserve active transfer journal.");
        config.EnableAutomaticUpdates = false; config.Fences.Add(new FenceConfig { Title = "Backup fence", PageIndex = 2 });
        var backup = Path.Combine(Area("backup"), "backup.json"); configService.ExportConfiguration(config, backup);
        var imported = configService.ReadConfigurationBackup(backup);
        Check(!imported.EnableAutomaticUpdates && imported.Fences[0].Title == "Backup fence" && imported.PageCount >= 3, "Backup must preserve settings and layout.");
        File.WriteAllText(backup, "{}");
        try { configService.ReadConfigurationBackup(backup); throw new Exception("Invalid backup accepted"); } catch (InvalidDataException) { }
    }
}
