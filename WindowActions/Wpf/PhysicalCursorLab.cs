using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpsDock.WindowActions;
using N = OpsDock.WindowActions.Wpf.CursorNative;

namespace OpsDock.WindowActions.Wpf;

// Independent own-window-only proof. No caller-supplied HWND, coordinate or executable.
public sealed class PhysicalCursorLab : Window
{
    private readonly Grid root = new();
    private readonly Button allow = new(){Content="Разрешить ровно один физический клик",Margin=new Thickness(12)};
    private readonly Border canvas = new(){Margin=new Thickness(12),Background=Brushes.MidnightBlue};
    private readonly TextBlock counter = new(){Text="Подтверждённых кликов: 0",Foreground=Brushes.White,
        HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
    private readonly TextBlock text = new(){Text="Перенесите всё окно на нужный монитор. При разрешении не двигайте мышь.",TextWrapping=TextWrapping.Wrap,Height=48,Margin=new Thickness(12)};
    private readonly Image snapshot = new(){Height=100,Margin=new Thickness(12)};
    private readonly DispatcherTimer timer = new(){Interval=TimeSpan.FromMilliseconds(30)};
    private readonly long processStart = Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks;
    private HwndSource? source;
    private CursorFrame frame;
    private Pixel original,target;
    private long epoch,capturedEpoch;
    private uint tag, originalStamp, upStamp;
    private bool armed, awaiting, downSeen, upSeen;
    private long started, pressed;
    private int verified;
    public Func<bool>? MayArm { get; init; }
    public event Action<bool,bool>? Completed;
    public PhysicalCursorLab()
    {
        System.Windows.Automation.AutomationProperties.SetAutomationId(allow,"AllowPhysicalClick");
        System.Windows.Automation.AutomationProperties.SetAutomationId(text,"PhysicalClickStatus");
        Title="OpsDock | Физический клик в своём окне";Width=560;Height=435;ResizeMode=ResizeMode.NoResize;
        for(int i=0;i<4;i++)root.RowDefinitions.Add(new RowDefinition{Height=i==1?new GridLength(1,GridUnitType.Star):GridLength.Auto});
        canvas.Child=counter;Grid.SetRow(canvas,1);Grid.SetRow(text,2);Grid.SetRow(snapshot,3);
        root.Children.Add(allow);root.Children.Add(canvas);root.Children.Add(text);root.Children.Add(snapshot);Content=root;
        allow.Click+=(_,_)=>Arm();
        timer.Tick+=(_,_)=>Tick();
        SourceInitialized+=(_,_)=>{source=(HwndSource?)PresentationSource.FromVisual(this);source?.AddHook(Hook);};
        LocationChanged+=(_,_)=>epoch++;
        SizeChanged+=(_,_)=>epoch++;
        Deactivated+=(_,_)=>{if(armed||awaiting)Finish("Отмена: окно потеряло фокус. Курсор оставлен.");};
        Closed+=(_,_)=>{timer.Stop();source?.RemoveHook(Hook);};
    }

    private static PixelRect Bounds(FrameworkElement f)
    {
        var p=f.PointToScreen(new Point(0,0));
        var q=f.PointToScreen(new Point(f.ActualWidth,f.ActualHeight));
        return new((int)Math.Ceiling(p.X),(int)Math.Ceiling(p.Y),(int)Math.Floor(q.X),(int)Math.Floor(q.Y));
    }
    private bool Frame(out CursorFrame f)
    {
        f=default;
        if(!IsActive || !IsVisible || !root.IsLoaded || source is null ||
            WindowState==WindowState.Minimized || source.Handle==0 || N.GetForegroundWindow()!=source.Handle) return false;
        nint hwnd=source.Handle;
        if(!N.AreDpiAwarenessContextsEqual(N.GetWindowDpiAwarenessContext(hwnd),new nint(-4)) ||
           !N.AreDpiAwarenessContextsEqual(N.GetThreadDpiAwarenessContext(),new nint(-4))) return false;
        if(N.GetWindowThreadProcessId(hwnd,out uint pid)==0 || pid!=(uint)Environment.ProcessId) return false;
        var mon=N.MonitorFromWindow(hwnd,0);
        var mi=new N.MonitorInfo{Size=(uint)Marshal.SizeOf<N.MonitorInfo>()};
        if(mon==0 || !N.GetMonitorInfo(mon,ref mi))return false;
        uint dpi=N.GetDpiForWindow(hwnd);var visualDpi=VisualTreeHelper.GetDpi(root);
        if(dpi==0 || Math.Abs(visualDpi.DpiScaleX*96-dpi)>0.1 || Math.Abs(visualDpi.DpiScaleY*96-dpi)>0.1)return false;
        f=new(hwnd,(int)pid,processStart,mon,dpi,mi.Monitor.Region,Bounds(root),Bounds(canvas),Bounds(allow));
        return f.Ready;
    }
    private bool Hit(FrameworkElement wanted,Pixel p,CursorFrame f)
    {
        var pos=N.At(p);
        if(N.MonitorFromPoint(pos,0)!=f.Monitor || N.WindowFromPoint(pos)!=f.Window)return false;
        var q=root.PointFromScreen(new Point(p.X,p.Y));
        return root.InputHitTest(q) is DependencyObject elem && (ReferenceEquals(wanted,elem)||wanted.IsAncestorOf(elem));
    }
    private void Arm()
    {
        if(armed||awaiting)return;
        downSeen=upSeen=false;
        if(MayArm?.Invoke()==false){Finish("Нет свежего подтверждённого запроса.");return;}
        if(!Frame(out var fresh) || !N.GetCursorPos(out var cursor) || !Hit(allow,cursor.Pixel,fresh) || !N.ButtonsUp()
            || !N.Stamp(out originalStamp))
        {Finish("Не разрешено: нажмите мышью в активном тестовом окне, целиком на одном мониторе.");return;}
        frame=fresh;capturedEpoch=epoch;original=cursor.Pixel;
        int x=frame.Surface.Left+(frame.Surface.Right-frame.Surface.Left)/2-frame.Client.Left;
        int y=frame.Surface.Top+(frame.Surface.Bottom-frame.Surface.Top)/2-frame.Client.Top;
        if(!CursorGuard.TryPoint(frame,x,y,out target) || !Hit(canvas,target,frame))
        {Finish("Цель перекрыта или вне окна.");return;}
        int w=frame.Client.Right-frame.Client.Left,h=frame.Client.Bottom-frame.Client.Top;
        if(w>4096 || h>4096){Finish("Окно слишком велико для тестового снимка.");return;}
        snapshot.Source=null;
        var bmp=new RenderTargetBitmap(w,h,frame.Dpi,frame.Dpi,PixelFormats.Pbgra32);
        bmp.Render(root);bmp.Freeze();snapshot.Source=bmp;
        tag=(uint)RandomNumberGenerator.GetInt32(1,int.MaxValue);
        downSeen=upSeen=false;started=Stopwatch.GetTimestamp();armed=true;
        text.Text=$"Подготовка: DPI {frame.Dpi}, точка ({target.X}, {target.Y}). Не двигайте мышь.";
        timer.Start();
    }

    private bool Same(out CursorFrame live)=>Frame(out live) && live==frame && epoch==capturedEpoch;
    private nint Hook(nint handle,int msg,nint w,nint l,ref bool handled)
    {
        if(msg is 0x02E0 or 0x007E){epoch++;return 0;} // WM_DPICHANGED or WM_DISPLAYCHANGE
        if(!awaiting || handle!=frame.Window || (uint)N.GetMessageExtraInfo().ToInt64()!=tag ||
            (msg is not (0x0201 or 0x0202)) || !Same(out var live) ||
            !N.GetCursorPos(out var at) || at.Pixel!=target || !Hit(canvas,target,live))return 0;
        if(msg==0x0201 && !downSeen){downSeen=true;handled=true;}
        else if(msg==0x0202 && downSeen && !upSeen && N.Stamp(out upStamp))
        {
            upSeen=true;verified++;handled=true;counter.Text=$"Подтверждённых кликов: {verified}";
        }
        return 0;
    }
    private void Tick()
    {
        if(MayArm?.Invoke()==false){Finish("Разрешение истекло или отменено.");return;}
        if(!Same(out var live) || !N.GetCursorPos(out var cursor))
        {Finish("Отмена: положение, DPI, монитор или фокус изменились. Курсор оставлен.");return;}
        if(armed)
        {
            var age=Stopwatch.GetElapsedTime(started);
            bool guard=CursorGuard.CanInject(frame,live,original,cursor.Pixel,target,age<TimeSpan.FromSeconds(5),false,
                Hit(canvas,target,live)&&Hit(allow,original,live),N.Stamp(out var t)&&t==originalStamp,N.ButtonsUp());
            if(!guard){Finish("Отмена: положение курсора или ввод изменились. Клика нет.");return;}
            if(age<TimeSpan.FromMilliseconds(900))return;
            armed=false;
            if(!N.SetCursorPos(target.X,target.Y) || !N.GetCursorPos(out cursor) || cursor.Pixel!=target ||
               !Same(out live) || !Hit(canvas,target,live) || !N.ButtonsUp())
            {Finish("Проверка после перемещения остановила клик. Курсор оставлен.");return;}
            awaiting=true;pressed=Stopwatch.GetTimestamp();
            int size=Marshal.SizeOf<N.Input>();
            uint n=N.SendInput(2,[N.Tagged(2,tag),N.Tagged(4,tag)],size);
            if(n!=2)
            {
                awaiting=false;
                if(n==1 && Same(out live) && Hit(canvas,target,live) && N.GetCursorPos(out cursor) && cursor.Pixel==target)
                    N.SendInput(1,[N.Tagged(4,tag)],size);
                Finish("Windows не приняла полный клик. Курсор оставлен.");
            }
            return;
        }
        if(!awaiting)return;
        if(cursor.Pixel!=target || !Hit(canvas,target,live))
        {Finish(upSeen?"Клик подтверждён. Курсор оставлен: обнаружено движение.":"Клик не подтверждён. Курсор оставлен.");return;}
        if(upSeen)
        {
            bool restore=CursorGuard.CanRestore(frame,live,original,cursor.Pixel,target,true,Hit(allow,original,live),
                N.Stamp(out var t)&&t==upStamp,N.ButtonsUp()) && N.GetCursorPos(out cursor) && cursor.Pixel==target &&
                Same(out live) && Hit(allow,original,live)&&Hit(canvas,target,live) &&
                N.Stamp(out t)&&t==upStamp && N.SetCursorPos(original.X,original.Y) &&
                N.GetCursorPos(out var end)&&end.Pixel==original;
            Finish(restore?"Клик подтверждён. Курсор возвращён.":"Клик подтверждён. Курсор оставлен без возврата.",restore);
        }
        else if(Stopwatch.GetElapsedTime(pressed)>TimeSpan.FromMilliseconds(650))
            Finish("Событие клика не подтверждено. Курсор оставлен.");
    }
    private void Finish(string status,bool restored=false){timer.Stop();armed=awaiting=false;text.Text=status;Completed?.Invoke(upSeen,restored);}
}
