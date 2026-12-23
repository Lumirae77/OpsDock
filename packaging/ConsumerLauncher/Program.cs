using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
static void Error(string message)=>MessageBoxW(IntPtr.Zero,message,"OpsDock",0x10);
try
{
    var app=Path.Combine(AppContext.BaseDirectory,"App");
    var executable=Path.Combine(app,"OpsDock.App.exe");
    if(!File.Exists(executable)){Error("OpsDock: папка App повреждена. Распакуйте приложение заново.");return 1;}
    var start=new ProcessStartInfo(executable){WorkingDirectory=app,UseShellExecute=false};
    start.Environment["OPSDOCK_DATA_HOME"]=Path.Combine(app,"CandidateProfile");
    start.Environment["OPSDOCK_LOCAL_VOICE_MODEL"]="";
    start.Environment["OPSDOCK_BROWSER_QA_ENABLED"]="true";
    using var process=Process.Start(start);
    if(process is null){Error("Не удалось запустить OpsDock.");return 1;}
    return 0;
}
catch(Exception){Error("Не удалось запустить OpsDock. Проверьте папку App.");return 1;}
[DllImport("user32.dll",CharSet=CharSet.Unicode)]
static extern int MessageBoxW(IntPtr hWnd,string text,string caption,uint type);
