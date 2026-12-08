using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace OpsDock.WindowsShell.Desktop;

[SupportedOSPlatform("windows")]
public static class SystemWallpaper
{
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true,EntryPoint="SystemParametersInfoW")]
    private static extern bool GetWallpaper(uint command,uint len,StringBuilder result,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true,EntryPoint="SystemParametersInfoW")]
    private static extern bool SetWallpaper(uint command,uint flags,string path,uint notify);

    public static bool IsConfigured()
    {
        var path=new StringBuilder(32768);
        return GetWallpaper(0x0073,(uint)path.Capacity,path,0)&&path.Length>0;
    }
    // Requires an already selected local image and an explicit desktop-setting request.
    public static LayoutResult SetSelected(string selectedPath,Func<bool> approved)
    {
        if(!approved()||string.IsNullOrWhiteSpace(selectedPath)||!Path.IsPathFullyQualified(selectedPath))
            return LayoutResult.Rejected;
        try
        {
            string target=Path.GetFullPath(selectedPath);
            if(target.StartsWith(@"\\",StringComparison.Ordinal)||
                Path.GetExtension(target).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png" or ".bmp")||
                !File.Exists(target)||(File.GetAttributes(target)&FileAttributes.ReparsePoint)!=0)
                return LayoutResult.Rejected;
            if(new FileInfo(target).Length is <8 or >64_000_000||!approved()||
                !SetWallpaper(0x0014,0,target,0x0003))return LayoutResult.Rejected;
            var actual=new StringBuilder(32768);
            // Do not infer success if a Windows policy substitutes another wallpaper.
            return GetWallpaper(0x0073,(uint)actual.Capacity,actual,0)&&
                target.Equals(actual.ToString(),StringComparison.OrdinalIgnoreCase)?LayoutResult.Confirmed:LayoutResult.RequestedUnverified;
        }
        catch(Exception ex) when(ex is IOException or ArgumentException or UnauthorizedAccessException){return LayoutResult.Rejected;}
    }
}