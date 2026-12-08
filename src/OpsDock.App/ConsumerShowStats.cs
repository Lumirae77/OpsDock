using System.Globalization;
using System.IO;
using System.Text.Json;
using OpsDock.Infrastructure;

namespace OpsDock.App;

// Aggregate use only. No window names, screenshots, tool calls or endpoint data.
internal sealed record ConsumerShowStats(long Shows, long Seconds, DateTimeOffset? Last)
{
    internal static ConsumerShowStats Empty => new(0, 0, null);
    private static readonly object Gate = new();
    private static string PathName => Path.Combine(AppPaths.DataDirectory, "screen-show-stats.json");

    internal static ConsumerShowStats Read()
    {
        try
        {
            using var stream = File.OpenRead(PathName);
            if (stream.Length is < 2 or > 2048) return Empty;
            var data = JsonSerializer.Deserialize<ConsumerShowStats>(stream);
            return data is { Shows: >= 0 and < 10_000_000, Seconds: >= 0 and < 10_000_000_000 } ? data : Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return Empty; }
    }

    internal static bool Clear()
    {
        lock (Gate)
        {
            try { File.Delete(PathName); return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    internal static void Record(TimeSpan duration)
    {
        lock (Gate)
        {
            string? scratch = null;
            try
            {
                var old = Read();
                var newStats = new ConsumerShowStats(old.Shows + 1,
                    old.Seconds + (long)Math.Clamp(duration.TotalSeconds, 0, 600), DateTimeOffset.Now);
                Directory.CreateDirectory(AppPaths.DataDirectory);
                scratch = PathName + "." + Guid.NewGuid().ToString("N") + ".tmp";
                using (var stream = new FileStream(scratch, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    JsonSerializer.Serialize(stream, newStats);
                File.Move(scratch, PathName, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            finally
            {
                if (scratch is not null) try { File.Delete(scratch); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal string ShowsText => Shows.ToString("N0", Services.ConsumerAppearance.Culture);
    internal string DurationText => Seconds >= 60
        ? Services.ConsumerAppearance.Format("{0:N0} мин {1:00} сек", "{0:N0} min {1:00} sec", Seconds / 60, Seconds % 60)
        : Services.ConsumerAppearance.Format("{0:N0} сек", "{0:N0} sec", Seconds);
    internal string LastText => Last?.ToLocalTime().ToString("dd MMM, HH:mm", Services.ConsumerAppearance.Culture) ?? Services.ConsumerAppearance.Tr("Ещё не было", "No shares yet");
}
