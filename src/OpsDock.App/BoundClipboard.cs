using System.IO;
using System.Runtime.InteropServices;
using DataObject = System.Windows.DataObject;
using DataFormats = System.Windows.DataFormats;
using Clipboard = System.Windows.Clipboard;

namespace OpsDock.App;

internal static class BoundClipboard
{
    internal const string NoHistoryOrCloud = "ExcludeClipboardContentFromMonitorProcessing";

    internal static DataObject MakePayload(string text)
    {
        if (!BoundScreenCommandPipe.IsCopyText(text)) throw new ArgumentException("Expected plain clipboard text.");
        var payload = new DataObject();
        payload.SetData(DataFormats.UnicodeText, text, autoConvert: false);
        payload.SetData(NoHistoryOrCloud, new MemoryStream(new byte[] { 1, 0, 0, 0 }), autoConvert: false);
        return payload;
    }

    internal static bool TryCopy(string text)
    {
        // This replaces the clipboard only after explicit, one-use local approval.
        // No read, paste, restore or automatic replay.
        try
        {
            Clipboard.SetDataObject(MakePayload(text), copy: true);
            return true;
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException or ArgumentException)
        { return false; }
    }
}