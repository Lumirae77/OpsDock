namespace OpsDock.App;

public partial class ScreenViewWindow
{
    private static readonly object ControlQaTraceGate = new();
    private static readonly bool ControlQaTraceEnabled =
        string.Equals(Environment.GetEnvironmentVariable("OPSDOCK_CONTROL_QA_TRACE"), "1", StringComparison.Ordinal);

    private static void TraceControlQa(string stage, long version)
    {
        if (!ControlQaTraceEnabled) return;
        try
        {
            lock (ControlQaTraceGate)
            {
                string dir = OpsDock.Infrastructure.AppPaths.LogDirectory;
                System.IO.Directory.CreateDirectory(dir);
                string path = System.IO.Path.Combine(dir, "control-qa-stages.log");
                if (System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length >= 128 * 1024) return;
                System.IO.File.AppendAllText(path, FormattableString.Invariant(
                    $"{DateTimeOffset.UtcNow:O} {stage} {version}{Environment.NewLine}"));
            }
        }
        catch (System.IO.IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}