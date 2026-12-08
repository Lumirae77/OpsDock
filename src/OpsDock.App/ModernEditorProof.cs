using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using OpsDock.VoiceActions;
using OpsDock.WindowActions;
using OpsDock.WindowActions.Wpf;
using OpsDock.WindowsShell.Desktop;
using Forms=System.Windows.Forms;

namespace OpsDock.App;

// One explicitly provisioned disposable document, never an arbitrary or restored user tab.
internal sealed class ModernEditorProof(string nonce)
{
    private string Stem=>"OpsDock-"+nonce;
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);

    public WindowIdentity? Find()
    {
        if(!Guid.TryParseExact(nonce,"N",out _))return null;
        var found=new List<WindowIdentity>();
        foreach(var p in Process.GetProcessesByName("Notepad"))
        {
            using(p)
            {
                try
                {
                    if(p.MainModule?.FileName is not {} exe ||
                        !exe.StartsWith(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps","Microsoft.WindowsNotepad_"),StringComparison.OrdinalIgnoreCase)||
                        !Path.GetFileName(exe).Equals("Notepad.exe",StringComparison.OrdinalIgnoreCase))continue;
                    var title=p.MainWindowTitle.TrimStart('*');
                    if(title.StartsWith(Stem+" - ",StringComparison.OrdinalIgnoreCase)||
                       title.StartsWith(Stem+".txt - ",StringComparison.OrdinalIgnoreCase)||
                       title.Equals(Stem,StringComparison.OrdinalIgnoreCase)||
                       title.Equals(Stem+".txt",StringComparison.OrdinalIgnoreCase))
                        if(WindowLayout.Identify(p.MainWindowHandle) is {} id)found.Add(id);
                }
                catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception){}
            }
        }
        return found is [var match]?match:null;
    }

    private AutomationElement? Editor(WindowIdentity id)
    {
        if(Find()!=id)return null;
        var root=AutomationElement.FromHandle(id.Handle);
        var all=root.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document))
            .Cast<AutomationElement>().Where(d=>d.Current.ProcessId==id.Pid&&!d.Current.IsOffscreen&&
                d.TryGetCurrentPattern(TextPattern.Pattern,out _)).Take(2).ToArray();
        return all is [var document]?document:null;
    }
    private static string? Read(AutomationElement editor,int length)=>
        editor.TryGetCurrentPattern(TextPattern.Pattern,out var value)&&value is TextPattern text
        ?text.DocumentRange.GetText(length).TrimEnd('\r','\n','\0'):null;

    internal bool Focus(WindowIdentity id)
    {
        if(Find()!=id)return false;
        if(GetForegroundWindow()!=id.Handle)SetForegroundWindow(id.Handle);
        return GetForegroundWindow()==id.Handle&&Find()==id;
    }
    internal bool HasEmptyEditor(WindowIdentity id)
    {
        try{return Editor(id) is {} editor&&Read(editor,4)=="";}
        catch(Exception e) when(e is ElementNotAvailableException or InvalidOperationException or COMException){return false;}
    }
    internal Result TypeThenClear(WindowIdentity id,Forms.Screen screen,string sample,Func<bool> approved)
    {
        if(!string.Equals(sample,"Привет, Толян",StringComparison.Ordinal)||!approved()||!Focus(id))return new("editor_scope_or_focus");
        if(Editor(id) is not {} editor||Read(editor,4)!=""||WindowLayout.ReadBounds(id) is not {} bounds)
            return new("empty_owned_editor_unverified");
        editor.SetFocus();
        if(!editor.Current.HasKeyboardFocus||Find()!=id)return new("editor_caret_unverified");
        var b=screen.Bounds;uint dpi=GetDpiForWindow(id.Handle);
        var monitor=new MonitorStamp(screen.DeviceName,b.Left,b.Top,b.Width,b.Height,dpi);
        var target=new OpsDock.WindowActions.VisualTarget(id.Handle,id.Pid,id.ProcessBirth,bounds.X,bounds.Y,bounds.Width,bounds.Height,true);
        var native=new ScopedWindowsInput(target,monitor,()=>approved()&&Find()==id);
        var runner=new VisualGestureRunner(native);
        bool sent=runner.Run(new VisualGesture.Text(sample),monitor,target)==GestureOutcome.DispatchedUnverified;
        if(!sent)return new("editor_input_rejected");
        if(!SpinWait.SpinUntil(()=>Find()==id&&Read(editor,sample.Length+3)==sample,450))
            return new("editor_input_unverified_no_retry",verified_window:true,action_sent:true);
        if(!approved()||Read(editor,sample.Length+3)!=sample||
           runner.Run(new VisualGesture.Chord([0x11,0x41]),monitor,target)!=GestureOutcome.DispatchedUnverified)
            return new("editor_sample_verified_cleanup_not_attempted",verified_window:true,action_sent:true);
        bool selected=SpinWait.SpinUntil(()=>editor.TryGetCurrentPattern(TextPattern.Pattern,out var pat)&&pat is TextPattern tp&&
            tp.GetSelection() is [var all]&&all.GetText(sample.Length+3).TrimEnd('\r','\n','\0')==sample,450);
        if(!selected||!approved()||Read(editor,sample.Length+3)!=sample||
            runner.Run(new VisualGesture.Key(0x2E),monitor,target)!=GestureOutcome.DispatchedUnverified)
            return new("editor_sample_verified_cleanup_unconfirmed",verified_window:true,action_sent:true);
        return SpinWait.SpinUntil(()=>Find()==id&&Read(editor,4)=="",450)
            ?new("modern_notepad_unicode_verified_ctrl_a_delete_verified",verified_window:true,action_sent:true,display_verified:true)
            :new("editor_cleanup_unverified_no_retry",verified_window:true,action_sent:true);
    }
}