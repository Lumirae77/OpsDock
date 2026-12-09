namespace OpsDock.WindowsShell;
public enum StartMode { Reject, Invoke, ToggleOn }
public enum StartToggleState { Unsupported, Off, On, Indeterminate }
public static class StartPolicy
{
    // Do not turn a Start menu off while running an "open" instruction.
    public static StartMode Select(Role role,string automationId,StartToggleState state,bool invoke)
    {
        if(role is not (Role.PrimaryTaskbar or Role.SecondaryTaskbar))return StartMode.Reject;
        if(automationId is not ("StartButton" or "Start"))return StartMode.Reject;
        if(state==StartToggleState.Unsupported)return invoke?StartMode.Invoke:StartMode.Reject;
        return role==Role.PrimaryTaskbar&&automationId=="StartButton"&&state==StartToggleState.Off
            ?StartMode.ToggleOn:StartMode.Reject;
    }
}