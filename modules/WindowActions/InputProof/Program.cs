using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using OpsDock.WindowActions;
using OpsDock.WindowActions.Wpf;
using WpfApp=System.Windows.Application;
using WpfBox=System.Windows.Controls.TextBox;

internal static class Program
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int L,T,R,B; }
    [StructLayout(LayoutKind.Sequential)] private struct Pt { public int X,Y; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd,out Rect box);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Pt point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [STAThread] private static int Main(string[] args)
    {
        if(args is ["--volume-read"])
        {
            var value=OpsDock.WindowsShell.Desktop.SystemVolume.Read();
            Console.WriteLine(value is {} volume ? $"VERIFIED_DEFAULT_VOLUME {volume.Percent}" : "STOP default playback level unavailable");
            return value is null?1:0;
        }
        if(args is ["--steam-read"])
        {
            var count=OpsDock.WindowsShell.Desktop.SteamLaunch.CountInstalled();
            Console.WriteLine(count is {} n?$"VERIFIED_STEAM_INSTALLED_COUNT {n}":"STOP Steam library unavailable");
            return count is null?1:0;
        }
        if(args is ["--placement-proof"])return LayoutProof.Run();
        if(args.Length!=1||args[0]!="--isolated-proof")return 2;
        var app=new WpfApp();
        var box=new WpfBox {Margin=new Thickness(10),Height=36};
        var pad=new Border{Margin=new Thickness(10),Background=System.Windows.Media.Brushes.SteelBlue,Focusable=true};
        var grid=new Grid();
        grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        grid.RowDefinitions.Add(new RowDefinition());
        grid.Children.Add(box);grid.Children.Add(pad);Grid.SetRow(pad,1);
        var win=new Window{Title="OpsDock | Временная проверка ввода",Width=470,Height=310,
            WindowStartupLocation=WindowStartupLocation.CenterScreen,Content=grid};
        int left=0,right=0,wheel=0,moved=0,dragMoves=0,keys=0;
        pad.PreviewMouseDown+=(_,e)=>{if(e.ChangedButton==MouseButton.Left)left++;else if(e.ChangedButton==MouseButton.Right)right++;};
        pad.PreviewMouseWheel+=(_,e)=>wheel+=e.Delta;
        pad.PreviewMouseMove+=(_,e)=>{moved++;if(e.LeftButton==MouseButtonState.Pressed)dragMoves++;};
        box.PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.A&&Keyboard.Modifiers.HasFlag(ModifierKeys.Control))keys++;};
        int result=1;
        win.ContentRendered+=async(_,_)=>{
            Pt start=default;Pt expected=default;bool restore=false;
            try
            {
                await Task.Delay(350);
                nint hwnd=new WindowInteropHelper(win).Handle;
                if(hwnd==0||GetForegroundWindow()!=hwnd||!GetWindowRect(hwnd,out var rect)||!GetCursorPos(out start))
                    throw new InvalidOperationException("proof window did not get focus");
                if(new[]{1,2,4,0x10,0x11,0x12}.Any(k=>(GetAsyncKeyState(k)&0x8000)!=0))
                    throw new InvalidOperationException("keyboard or mouse already in use");
                var screen=System.Windows.Forms.Screen.FromHandle(hwnd);
                var b=screen.Bounds;var dpi=GetDpiForWindow(hwnd);
                MonitorStamp m=new(screen.DeviceName,b.Left,b.Top,b.Width,b.Height,dpi);
                OpsDock.WindowActions.VisualTarget t=new(hwnd,Environment.ProcessId,Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks,
                    rect.L,rect.T,rect.R-rect.L,rect.B-rect.T,true);
                FramePoint PtInPad(int x,int y){var q=pad.PointToScreen(new System.Windows.Point(x,y));return new((int)q.X-b.Left,(int)q.Y-b.Top);}
                FramePoint point=PtInPad(60,55),end=PtInPad(165,105);
                var backend=new ScopedWindowsInput(t,m,()=>GetForegroundWindow()==hwnd);
                var runner=new VisualGestureRunner(backend);
                async Task Step(VisualGesture command,Func<bool> verify,string label)
                {
                    if(await Task.Run(()=>runner.Run(command,m,t))!=GestureOutcome.DispatchedUnverified)
                        throw new InvalidOperationException(label+": dispatch rejected");
                    await Task.Delay(130);
                    if(!verify())throw new InvalidOperationException(label+": unexpected outcome");
                    Console.WriteLine("VERIFIED "+label);
                }
                expected=new(){X=b.Left+point.X,Y=b.Top+point.Y};restore=true;
                await Step(new VisualGesture.Move(point),()=>moved>0,"pointer");
                await Step(new VisualGesture.Click(point,MouseSide.Left),()=>left==1,"left-click");
                await Step(new VisualGesture.Click(point,MouseSide.Right),()=>right==1,"right-click");
                await Step(new VisualGesture.Scroll(point,-1),()=>wheel==-120,"wheel");
                expected=new(){X=b.Left+end.X,Y=b.Top+end.Y};
                await Step(new VisualGesture.Drag(point,end,MouseSide.Left),()=>left>=2&&dragMoves>0&&
                    GetCursorPos(out var where)&&where.X==expected.X&&where.Y==expected.Y&&
                    (GetAsyncKeyState(1)&0x8000)==0,"drag and release");
                if(!box.Focus())throw new InvalidOperationException("editor focus rejected");
                await Step(new VisualGesture.Text("Привет"),()=>box.Text=="Привет","Unicode in empty editor");
                await Step(new VisualGesture.Chord([0x11,0x41]),()=>keys==1&&box.SelectionLength==box.Text.Length,"Ctrl+A");
                Console.WriteLine($"PASS isolated input; drag-movement events={dragMoves}");
                result=0;
            }
            catch(Exception e){Console.WriteLine("STOP "+e.Message);}
            finally
            {
                if(restore&&GetCursorPos(out var current)&&current.X==expected.X&&current.Y==expected.Y)
                    SetCursorPos(start.X,start.Y);
                win.Close();
            }
        };
        app.Run(win);
        return result;
    }
}