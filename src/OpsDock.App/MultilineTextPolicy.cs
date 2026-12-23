using System.Buffers;
using System.Globalization;
using System.Text;
namespace OpsDock.App;

internal static class MultilineTextPolicy
{
    internal const string Kind = "write_empty_editor";
    internal const int MaxUtf16 = 4096;
    internal const int MaxUtf8 = 8192;
    internal const int MaxWire = 16384;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    internal static bool IsValid(string? text)
    {
        if (text is null || text.Length is < 1 or > MaxUtf16) return false;
        try { if (StrictUtf8.GetByteCount(text) > MaxUtf8) return false; }
        catch (EncoderFallbackException) { return false; }
        for (int i = 0; i < text.Length;)
        {
            if (Rune.DecodeFromUtf16(text.AsSpan(i), out Rune rune, out int consumed) != OperationStatus.Done)
                return false;
            i += consumed;
            if (rune.Value == '\r')
            {
                if (i == text.Length || text[i] != '\n') return false;
                continue;
            }
            if (rune.Value is '\n' or '\t') continue;
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                UnicodeCategory.Surrogate or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned)
                return false;
        }
        return true;
    }

    // Only the exact scoped TextPattern range may be supplied. Read one unit
    // sufficient to establish emptiness; no existing content leaves the device.
    internal static string CheckEmpty(Func<bool> current, Func<int,string?> read)
    {
        if (!current()) return "target_changed";
        string? actual = read(1);
        if (!current()) return "target_changed";
        return actual is null ? "editor_unverified" : actual.Length == 0 ? "empty" : "editor_not_empty";
    }

    internal static bool VerifyReceipt(string text, Func<bool> current, Func<int,string?> read)
    {
        if (!IsValid(text) || !current()) return false;
        // A provider can expand each LF to CRLF. Read enough UTF-16 units
        // including a sentinel to detect extra trailing content; never trim.
        int max = checked(text.Length + text.Count(c=>c=='\n') + 1);
        string? actual = read(max);
        return actual is not null && actual.Length < max && current() &&
            string.Equals(text.Replace("\r\n","\n"),actual.Replace("\r\n","\n"),StringComparison.Ordinal);
    }
}
