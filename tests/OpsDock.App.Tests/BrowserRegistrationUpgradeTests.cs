using OpsDock.Browser;
namespace OpsDock.App.Tests;
public sealed class BrowserRegistrationUpgradeTests
{
    [Fact]
    public void ReusesOnlyExistingOpsDockRegistrationWithSameExtension()
    {
        string directory=Path.Combine(Path.GetTempPath(),"OpsDockRegistrationTest-"+Guid.NewGuid().ToString("N"),"BrowserConsumerAdapter");
        Directory.CreateDirectory(Path.Combine(directory,"NativeHost"));
        string helper=Path.Combine(directory,"NativeHost","OpsDock.BrowserConsumerBridge.exe");
        string manifest=Path.Combine(directory,"native-host.json");
        try
        {
            File.WriteAllBytes(helper,[0]);
            void Write(string name,string path,string origin)=>File.WriteAllText(manifest,System.Text.Json.JsonSerializer.Serialize(new{name,path,type="stdio",allowed_origins=new[]{origin}}));
            Write("com.lumirae.opsdock.browser",helper,Wire.Origin);
            Assert.True(BrowserConsumerRegistration.IsCompatibleOwnManifest(manifest));
            Write("com.lumirae.opsdock.browser",helper,"chrome-extension://other/");
            Assert.False(BrowserConsumerRegistration.IsCompatibleOwnManifest(manifest));
            Write("foreign.native.host",helper,Wire.Origin);
            Assert.False(BrowserConsumerRegistration.IsCompatibleOwnManifest(manifest));
            Write("com.lumirae.opsdock.browser",Path.Combine(directory,"other.exe"),Wire.Origin);
            Assert.False(BrowserConsumerRegistration.IsCompatibleOwnManifest(manifest));
        }
        finally{File.Delete(manifest);File.Delete(helper);Directory.Delete(Path.Combine(directory,"NativeHost"));Directory.Delete(directory);Directory.Delete(Path.GetDirectoryName(directory)!);}
    }
}
