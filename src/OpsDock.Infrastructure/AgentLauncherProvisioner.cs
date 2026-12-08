using System.Reflection;

namespace OpsDock.Infrastructure;

/// <summary>Installs the bundled launcher into a fresh data profile without replacing a custom launcher.</summary>
public static class AgentLauncherProvisioner
{
    private const string ResourceName = "OpsDock.Infrastructure.AgentLauncher.cmd";

    public static bool Ensure(string launcherPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(launcherPath);
        var target = Path.GetFullPath(launcherPath);
        if (File.Exists(target)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using var source = typeof(AgentLauncherProvisioner).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("Bundled Desktop Commander launcher is missing.");
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                source.CopyTo(file);
            try { File.Move(temp, target); }
            catch (IOException) when (File.Exists(target)) { return false; }
            return true;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
