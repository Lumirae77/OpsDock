using System.Windows;
using System.Windows.Interop;
using OpsDock.WindowsShell;
using OpsDock.WindowsShell.Desktop;
using WpfApp=System.Windows.Application;

internal static class LayoutProof
{
    internal static int Run()
    {
        var app=new WpfApp();
        var window=new Window{Title="OpsDock | Временная проверка окон",Width=500,Height=300,
            WindowStartupLocation=WindowStartupLocation.CenterScreen,ShowInTaskbar=false,Content=new System.Windows.Controls.TextBlock{Text="Временная проверка переноса",Margin=new Thickness(25)}};
        int exit=1;
        window.ContentRendered+=async(_,_)=>{
            try
            {
                var hwnd=new WindowInteropHelper(window).Handle;
                if(WindowLayout.Identify(hwnd) is not {} id||id.Pid!=Environment.ProcessId)
                    throw new InvalidOperationException("test window identification failed");
                var monitors=WindowLayout.Displays();
                if(monitors.Length<2||WindowLayout.ReadBounds(id) is not {} b)
                    throw new InvalidOperationException("expected two Windows monitors and an owned window");
                var from=monitors.FirstOrDefault(m=>b.X>=m.Work.X&&b.X<m.Work.Right&&b.Y>=m.Work.Y&&b.Y<m.Work.Bottom);
                if(string.IsNullOrEmpty(from.Name))throw new InvalidOperationException("initial display not found");
                var to=monitors.First(m=>m.Name!=from.Name);
                bool Ok()=>true;
                async Task Step(WindowPlacementAction kind,string? monitor=null,int? x=null,int? y=null)
                {
                    if(await Task.Run(()=>WindowLayout.Run(id,kind,Ok,monitor,x,y))!=LayoutResult.Confirmed)
                        throw new InvalidOperationException(kind+" not verified");
                    Console.WriteLine("VERIFIED "+kind+(monitor is null?"":" "+monitor));
                }
                await Step(WindowPlacementAction.MoveWithin,null,125,155);
                await Step(WindowPlacementAction.MoveAcross,to.Name);
                await Step(WindowPlacementAction.Maximize);
                await Step(WindowPlacementAction.Restore);
                await Step(WindowPlacementAction.Minimize);
                await Step(WindowPlacementAction.Restore);
                await Step(WindowPlacementAction.MoveAcross,from.Name);
                Console.WriteLine("PASS live window layout");
                exit=0;
            }
            catch(Exception e){Console.WriteLine("STOP "+e.Message);}
            finally{window.Close();}
        };
        app.Run(window);
        return exit;
    }
}