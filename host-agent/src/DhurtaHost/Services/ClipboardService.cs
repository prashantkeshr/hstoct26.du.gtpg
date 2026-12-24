using System.Collections.Specialized;

namespace DhurtaHost.Services;

public sealed class ClipboardService
{
    public Task SetTextAsync(string text) => Sta.Run(() =>
    {
        Clipboard.SetText(text, TextDataFormat.UnicodeText);
        return true;
    });

    public Task<string?> GetTextAsync() => Sta.Run(() =>
        Clipboard.ContainsText() ? Clipboard.GetText(TextDataFormat.UnicodeText) : null);

    public Task<IReadOnlyList<string>> GetFilesAsync() => Sta.Run<IReadOnlyList<string>>(() =>
        Clipboard.ContainsFileDropList() ? Clipboard.GetFileDropList().Cast<string>().ToList() : []);

    // Offered both as files and, for a single picture, as an image so chat and paint apps accept it
    public Task SetFilesAsync(IReadOnlyList<string> paths) => Sta.Run(() =>
    {
        var data = new DataObject();
        var list = new StringCollection();
        list.AddRange(paths.ToArray());
        data.SetFileDropList(list);
        Image? image = null;
        if (paths.Count == 1 && Path.GetExtension(paths[0]).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp")
        {
            try
            {
                image = Image.FromStream(new MemoryStream(File.ReadAllBytes(paths[0])));
                data.SetImage(image);
            }
            catch (ArgumentException) { /* not really a picture; the file is enough */ }
        }
        Clipboard.SetDataObject(data, copy: true);
        image?.Dispose();
        return true;
    });
}
