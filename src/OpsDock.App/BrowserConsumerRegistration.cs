using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
namespace OpsDock.Browser;
public static class BrowserConsumerRegistration
{
    private const string Name="com.lumirae.opsdock.browser";
    private static readonly string[] Roots=[@"Software\Chromium\NativeMessagingHosts",@"Software\Google\Chrome\NativeMessagingHosts",@"Software\Microsoft\Edge\NativeMessagingHosts"];
    public static string ExtensionDirectory=>Path.Combine(AppContext.BaseDirectory,"BrowserConsumerAdapter","extension");
    public static bool Ensure(bool replaceOwn=false)
    {
        try{
            var module=Path.Combine(AppContext.BaseDirectory,"BrowserConsumerAdapter");var helper=Path.Combine(module,"NativeHost","OpsDock.BrowserConsumerBridge.exe");
            if(!File.Exists(helper)||!File.Exists(Path.Combine(ExtensionDirectory,"manifest.json")))return false;
            var manifest=Path.Combine(module,"native-host.json");
            foreach(string root in Roots){
                using var existing=Registry.CurrentUser.OpenSubKey(root+"\\"+Name);var path=existing?.GetValue(null) as string;
                if(path is not null&&!string.Equals(path,manifest,StringComparison.OrdinalIgnoreCase)&&!replaceOwn)return false;
            }
            File.WriteAllText(manifest,JsonSerializer.Serialize(new{name=Name,description="OpsDock browser connection",path=helper,type="stdio",allowed_origins=new[]{Wire.Origin}}));
            foreach(string root in Roots){using var entry=Registry.CurrentUser.CreateSubKey(root+"\\"+Name);entry.SetValue(null,manifest,RegistryValueKind.String);}
            return true;
        }catch{return false;}
    }
    public static bool OpenExtensionFolder()
    {
        if(!Ensure(replaceOwn:true))return false;
        try{Process.Start(new ProcessStartInfo(ExtensionDirectory){UseShellExecute=true});return true;}catch{return false;}
    }
}
