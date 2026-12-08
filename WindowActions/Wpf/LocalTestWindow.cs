using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpsDock.WindowActions;

namespace OpsDock.WindowActions.Wpf;

// Construct and use on the WPF dispatcher; caller cannot supply HWND, filename or executable.
public sealed class LocalTestWindow : ITestWindow
{
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    private readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    private Window? win;
    private Grid? root;
    private TextBox? editor;
    private TextBlock? rows;
    private Border? viewport;
    private Guid instance;
    private Target target;
    private long revision;
    private int topRow;
    private const int RowCount = 40, VisibleRows = 6;
    private readonly long birth = Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks;
    private readonly Session session;
    public LocalTestWindow() { session = new(this,TimeProvider.System); }
    public Window? Owner { get; init; }
    public int InitialRow { get; init; } = 1;
    public event Action? Closed;
    public event Action<Ticket>? FrameReady;
    public int? FirstVisibleRow() { ui.VerifyAccess(); return rows is null ? null : topRow+1; }
    public bool Run(Command cmd) { ui.VerifyAccess(); return session.Dispatch(cmd); }
    public State? GetStatus(Target selection) { ui.VerifyAccess(); return session.Status(selection); }
    public bool RunInput(Guid token, Input action) { ui.VerifyAccess(); return session.Apply(token,action); }

    bool ITestWindow.Open(Target selection)
    {
        ui.VerifyAccess();
        if (!Session.IsAllowed(selection)) return false;
        if (win is not null) return selection == target;
        target = selection; instance = Guid.NewGuid(); revision = 0; topRow = Math.Clamp(InitialRow-1,0,RowCount-VisibleRows);
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        var consent = new Button { Content = "Разрешить один снимок и действие (5 секунд)", Focusable = false, Margin = new Thickness(6) };
        grid.Children.Add(consent);
        FrameworkElement content;
        if (selection == Target.Editor)
        {
            var box = new TextBox { Margin = new Thickness(12), MaxLength = 512, AllowDrop = false };
            DataObject.AddPastingHandler(box, (_,e) => e.CancelCommand());
            box.TextChanged += (_,_) => revision++;
            box.SelectionChanged += (_,_) => revision++; box.Loaded += (_,_) => box.Focus();
            content = editor = box;
        }
        else
        {
            rows = new TextBlock { FontSize = 17, Padding = new Thickness(12), Background = Brushes.White };
            viewport = new Border { Margin = new Thickness(12), Background = Brushes.White, BorderBrush = Brushes.Silver,
                BorderThickness = new Thickness(1), Child = rows };
            viewport.MouseWheel += (_,e) => { if(e.Delta != 0) { ScrollViewport(e.Delta < 0 ? Direction.Down : Direction.Up,1); e.Handled = true; } };
            SetRows(); content = viewport;
        }
        Grid.SetRow(content,1); grid.Children.Add(content);
        win = new Window { Title=selection==Target.Editor ? "OpsDock | Тест текста" : "OpsDock | Тест прокрутки",
            Width=500, Height=260, ResizeMode=ResizeMode.NoResize, Content=grid };
        if (Owner is not null) { win.Owner = Owner; win.ShowInTaskbar = false; }
        root = grid;
        win.LocationChanged += (_,_) => revision++;
        win.SizeChanged += (_,_) => revision++;
        win.Deactivated += (_,_) => { revision++; session.Cancel(); };
        win.Closed += (_,_) => { session.Cancel(); win=null; root=null; editor=null; rows=null; viewport=null; Closed?.Invoke(); };
        consent.Click += (_,_) => { if (session.SnapshotFromUserGesture() is {} frame) FrameReady?.Invoke(frame); };
        win.Show(); return win.IsVisible;
    }
    bool ITestWindow.Focus(Target selection)
    {
        ui.VerifyAccess(); if (win == null || !win.IsVisible || target!=selection) return false;
        if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
        return win.Activate() && ((ITestWindow)this).Read() is {Foreground:true};
    }
    State? ITestWindow.Read()
    {
        ui.VerifyAccess();
        if (win?.IsVisible != true || root == null || !root.IsLoaded || win.WindowState==WindowState.Minimized) return null;
        var hwnd = new WindowInteropHelper(win).Handle;
        var origin = root.PointToScreen(new Point(0,0)); var dpi=VisualTreeHelper.GetDpi(root);
        return new(instance,birth,Environment.ProcessId,hwnd,(int)Math.Round(origin.X),(int)Math.Round(origin.Y),
            (int)Math.Ceiling(root.ActualWidth*dpi.DpiScaleX),(int)Math.Ceiling(root.ActualHeight*dpi.DpiScaleY),
            dpi.DpiScaleX,dpi.DpiScaleY,revision,hwnd!=0 && hwnd==GetForegroundWindow() && win.IsActive,target);
    }
    byte[] ITestWindow.Render()
    {
        if(((ITestWindow)this).Read() is not {Foreground:true} s || root==null || s.Width>4096 || s.Height>4096) return [];
        var bmp=new RenderTargetBitmap(s.Width,s.Height,s.ScaleX*96,s.ScaleY*96,PixelFormats.Pbgra32);
        bmp.Render(root);bmp.Freeze();var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
        using var stream=new MemoryStream();png.Save(stream);return stream.ToArray();
    }
    private bool Hit(FrameworkElement intended,int x,int y,out Point p)
    {
        p=default;
        if (((ITestWindow)this).Read() is not {Foreground:true} s || root==null) return false;
        p=new Point(x/s.ScaleX,y/s.ScaleY);
        return root.InputHitTest(p) is DependencyObject hit && (ReferenceEquals(hit,intended)||intended.IsAncestorOf(hit));
    }
    bool ITestWindow.FocusEditorAt(int x,int y)
    {
        if(root == null || editor == null || !Hit(editor,x,y,out var p)) return false;
        var local=root.TranslatePoint(p,editor);var idx=editor.GetCharacterIndexFromPoint(local,true);
        if(!editor.Focus()) return false;
        editor.CaretIndex=Math.Clamp(idx,0,editor.Text.Length);return editor.IsKeyboardFocused;
    }
    bool ITestWindow.InsertAndVerify(string text)
    {
        if(((ITestWindow)this).Read() is not {Foreground:true,Target:Target.Editor} || editor?.IsKeyboardFocused!=true) return false;
        int pos=editor.SelectionStart; var expected=editor.Text.Remove(pos,editor.SelectionLength).Insert(pos,text);
        if(expected.Length>editor.MaxLength) return false;
        editor.SelectedText=text;editor.Select(pos+text.Length,0);
        return editor.Text==expected && editor.IsKeyboardFocused;
    }
    bool ITestWindow.ScrollAndVerify(int x,int y,Direction direction,int amount)
    {
        return viewport != null && Hit(viewport,x,y,out _) && ScrollViewport(direction,amount);
    }
    private bool ScrollViewport(Direction direction,int amount)
    {
        if(rows == null || direction is not (Direction.Up or Direction.Down) || amount is <1 or >3) return false;
        int next = Math.Clamp(topRow + (direction == Direction.Down ? amount : -amount),0,RowCount-VisibleRows);
        if (topRow == next) return false;
        topRow = next; SetRows(); revision++;
        return rows.Text.StartsWith($"Строка {next+1:00}\n",StringComparison.Ordinal);
    }
    private void SetRows() => rows!.Text = string.Join("\n",Enumerable.Range(topRow+1,VisibleRows).Select(n=>$"Строка {n:00}"));
}