using System.Diagnostics;
using System.IO;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace OpsDock.WindowsShell.Desktop;

[SupportedOSPlatform("windows")]
public static class SteamLaunch
{
    internal sealed record Game(uint Id,string Name,string InstalledRoot);
    private static bool Plain(string path)=>(File.GetAttributes(path)&FileAttributes.ReparsePoint)==0;
    private static string? Value(string text,string key)
    {
        var match=Regex.Match(text,$"\"{Regex.Escape(key)}\"\\s+\"([^\"\\r\\n]*)\"",RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(100));
        return match.Success?match.Groups[1].Value:null;
    }

    private static string? SteamExe()
    {
        using var key=Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        if(key?.GetValue("SteamExe") is not string path||!Path.IsPathFullyQualified(path))return null;
        string full=Path.GetFullPath(path);
        return !full.StartsWith(@"\\",StringComparison.Ordinal)&&Path.GetFileName(full).Equals("steam.exe",StringComparison.OrdinalIgnoreCase)&&
            File.Exists(full)&&Plain(full)?full:null;
    }

    private static IEnumerable<Game> Games(string steam)
    {
        var root=Path.GetDirectoryName(steam);if(root is null)yield break;
        var libraries=new HashSet<string>(StringComparer.OrdinalIgnoreCase){root};
        string db=Path.Combine(root,"steamapps","libraryfolders.vdf");
        if(File.Exists(db)&&Plain(db)&&new FileInfo(db).Length<=1_000_000)
        {
            string vdf=File.ReadAllText(db);
            foreach(Match m in Regex.Matches(vdf,"\"path\"\\s+\"([^\"\\r\\n]+)\"",RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(100)))
            {
                string location=m.Groups[1].Value.Replace(@"\\",@"\");
                if(Path.IsPathFullyQualified(location)&&!location.StartsWith(@"\\",StringComparison.Ordinal))
                    libraries.Add(Path.GetFullPath(location));
                if(libraries.Count>=24)break;
            }
        }
        foreach(string library in libraries)
        {
            string apps=Path.Combine(library,"steamapps");if(!Directory.Exists(apps)||!Plain(apps))continue;
            foreach(string file in Directory.EnumerateFiles(apps,"appmanifest_*.acf",SearchOption.TopDirectoryOnly).Take(1200))
            {
                if(!Plain(file)||new FileInfo(file).Length>262_144)continue;
                string manifest=File.ReadAllText(file);
                if(!uint.TryParse(Value(manifest,"appid"),out uint id)||id==0||
                   !string.Equals(Path.GetFileName(file),$"appmanifest_{id}.acf",StringComparison.OrdinalIgnoreCase)||
                   !uint.TryParse(Value(manifest,"StateFlags"),out uint flags)||(flags&4)==0||
                   Value(manifest,"name") is not {Length:>0 and <=240} name||
                   Value(manifest,"installdir") is not {Length:>0 and <=120} sub||
                   sub is "." or ".."||sub.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                    continue;
                string install=Path.Combine(apps,"common",sub);
                if(Directory.Exists(install)&&Plain(install))yield return new(id,name,install);
            }
        }
    }

    public static int? CountInstalled()
    {
        try{return SteamExe() is {} steam?Games(steam).Select(g=>g.Id).Distinct().Count():null;}
        catch(Exception e) when(e is IOException or ArgumentException or UnauthorizedAccessException or RegexMatchTimeoutException){return null;}
    }

    private static bool Running(Game game)
    {
        string prefix=game.InstalledRoot.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        var dirs=new[]{game.InstalledRoot,Path.Combine(game.InstalledRoot,"bin"),
            Path.Combine(game.InstalledRoot,"Binaries","Win64")};
        var processNames=dirs.Where(d=>Directory.Exists(d)&&Plain(d))
            .SelectMany(d=>Directory.EnumerateFiles(d,"*.exe",SearchOption.TopDirectoryOnly).Take(100))
            .Select(n=>Path.GetFileNameWithoutExtension(n)).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach(var p in processNames.SelectMany(Process.GetProcessesByName))
        {
            using(p)
            {
                if(p.MainWindowHandle==0)continue;
                try{if(p.MainModule?.FileName is {} file&&Path.GetFullPath(file).StartsWith(prefix,StringComparison.OrdinalIgnoreCase))return true;}
                catch(Exception e) when(e is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException){}
            }
        }
        return false;
    }

    public static string Status(string title)
    {
        try
        {
            if(SteamExe() is not {} steam)return "steam_unavailable";
            var entries=Games(steam).Where(g=>g.Name.Equals(title.Trim(),StringComparison.OrdinalIgnoreCase)).Distinct().Take(2).ToArray();
            if(entries is not [var one])return "no_unique_installed_game";
            return Running(one)?"game_window_verified":"game_installed_not_running";
        }
        catch(Exception e) when(e is IOException or ArgumentException or UnauthorizedAccessException or RegexMatchTimeoutException)
        {return "steam_library_unavailable";}
    }

    public static LayoutResult StartSelected(string title,Func<bool> approved)
    {
        if(string.IsNullOrWhiteSpace(title)||title.Length>96||title.Any(char.IsControl)||!approved())return LayoutResult.Rejected;
        try
        {
            if(SteamExe() is not {} steam)return LayoutResult.Rejected;
            var entries=Games(steam).Where(g=>g.Name.Equals(title.Trim(),StringComparison.OrdinalIgnoreCase)).Distinct().Take(2).ToArray();
            if(entries is not [var one]||!approved())return LayoutResult.Rejected;
            if(Running(one))return LayoutResult.Confirmed;
            var start=new ProcessStartInfo(steam){UseShellExecute=false};start.ArgumentList.Add("-applaunch");start.ArgumentList.Add(one.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            using var proc=Process.Start(start);
            return proc is null?LayoutResult.Rejected:LayoutResult.RequestedUnverified;
        }
        catch(Exception e) when(e is IOException or ArgumentException or UnauthorizedAccessException or RegexMatchTimeoutException or System.ComponentModel.Win32Exception)
        {return LayoutResult.Rejected;}
    }
}