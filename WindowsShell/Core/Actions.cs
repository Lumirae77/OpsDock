namespace OpsDock.WindowsShell;
public enum Role{PrimaryTaskbar,SecondaryTaskbar,Settings,Explorer,Own}
public enum Action{StartPrimary,StartSecondary,SettingsOpen,ExplorerOpen,SettingsFocus,ExplorerFocus,OwnFocus}
public enum Outcome{Rejected,NeedsUserFocus,RequestedUnverified,Verified}
public readonly record struct Surface(nint Window,uint Pid,long Born,nint Monitor,int Left,int Top,int Right,int Bottom,uint Dpi)
{
    public bool Valid=>Window!=0&&Pid>0&&Born>0&&Monitor!=0&&Dpi>=96&&Right>Left&&Bottom>Top;
}
public interface IWindowsShell
{
    bool DefaultDesktop{get;} bool HostForeground{get;}
    Surface? Find(Role role);
    bool RequestStart(Role taskbar,Surface exact);
    bool StartVisibleOn(nint monitor);
    bool RequestOpen(Role role);
    bool WaitForOpened(Role role) => Find(role) is { Valid:true } s && Foreground==s.Window;
    bool Matches(Role role,Surface target,bool geometry=true) => Find(role) is {} s &&
        (geometry ? s==target : s.Window==target.Window && s.Pid==target.Pid && s.Born==target.Born);
    bool Focus(Role role,Surface exact);
    void Flash(Role role,Surface exact);
    nint Foreground{get;}
}
public sealed class Actions(IWindowsShell shell)
{
    public Outcome Run(Action action,bool localGesture, Surface? selected=null)
    {
        if(!localGesture||!shell.DefaultDesktop||!shell.HostForeground)return Outcome.Rejected;
        Role role=action switch{
            Action.StartPrimary=>Role.PrimaryTaskbar,Action.StartSecondary=>Role.SecondaryTaskbar,
            Action.SettingsOpen or Action.SettingsFocus=>Role.Settings,
            Action.ExplorerOpen or Action.ExplorerFocus=>Role.Explorer,Action.OwnFocus=>Role.Own,_=>(Role)(-1)};
        if((int)role<0)return Outcome.Rejected;
        if(action is Action.SettingsOpen or Action.ExplorerOpen)
        {
            if(shell.Find(role) is {Valid:true} already&&shell.Foreground==already.Window)return Outcome.Verified;
            if(!shell.DefaultDesktop||!shell.HostForeground||!shell.RequestOpen(role))return Outcome.Rejected;
            return shell.WaitForOpened(role)?Outcome.Verified:Outcome.RequestedUnverified;
        }
        if((selected ?? shell.Find(role)) is not {Valid:true} target)return Outcome.Rejected;
        if(role is Role.PrimaryTaskbar or Role.SecondaryTaskbar)
        {
            if(!shell.DefaultDesktop||!shell.HostForeground||shell.Find(role)!=target)return Outcome.Rejected;
            if(!shell.RequestStart(role,target))return Outcome.Rejected;
            return shell.StartVisibleOn(target.Monitor)?Outcome.Verified:Outcome.RequestedUnverified;
        }
        if(shell.Foreground==target.Window&&shell.Matches(role,target))return Outcome.Verified;
        if(!shell.DefaultDesktop||!shell.HostForeground||!shell.Matches(role,target))return Outcome.Rejected;
        _=shell.Focus(role,target);
        if(!shell.Matches(role,target,geometry:false))return Outcome.Rejected;
        if(shell.Foreground==target.Window)return Outcome.Verified;
        shell.Flash(role,target);return Outcome.NeedsUserFocus;
    }
    private static bool SameWindow(Surface a,Surface b)=>a.Window==b.Window&&a.Pid==b.Pid&&a.Born==b.Born;
}