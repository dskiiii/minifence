using System.IO;
namespace MiniFences.Services;
public static class FileClipboardService
{
    public static System.Windows.DataObject CreateData(string[] paths, bool cut)
    {
        var data = new System.Windows.DataObject();
        data.SetData(System.Windows.DataFormats.FileDrop, paths);
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 1)));
        return data;
    }
    public static (string[] Paths, bool Cut) Read(System.Windows.IDataObject? data)
    {
        if (data?.GetData(System.Windows.DataFormats.FileDrop) is not string[] paths) return ([], false);
        var effect = data.GetData("Preferred DropEffect");
        var bytes = effect is MemoryStream stream ? stream.ToArray() : effect as byte[];
        var cut = bytes is { Length: >= 4 } && (BitConverter.ToInt32(bytes, 0) & 2) != 0;
        return (paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), cut);
    }
    public static void Write(string[] paths, bool cut)
    {
        if (paths.Length > 0) System.Windows.Clipboard.SetDataObject(CreateData(paths, cut), true);
    }
    public static void CompleteCut(string[] original, IEnumerable<string> completed)
    {
        try
        {
            var current = Read(System.Windows.Clipboard.GetDataObject());
            if (!current.Cut || !current.Paths.SequenceEqual(original, StringComparer.OrdinalIgnoreCase)) return;
            var remaining = original.Except(completed, StringComparer.OrdinalIgnoreCase).ToArray();
            if (remaining.Length == 0) System.Windows.Clipboard.Clear(); else Write(remaining, true);
        }
        catch (System.Runtime.InteropServices.COMException) { }
    }
}
