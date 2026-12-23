namespace OpsDock.App.Services;

// Presentation policy only. The session, device and Start authorization are unchanged.
internal sealed class ConnectionDetailsState
{
    private bool initialized, previousLinked, desired=true;
    internal bool Update(bool activeTransport,bool linked,bool pairing)
    {
        if(!activeTransport){initialized=false;desired=true;return true;}
        if(!initialized||linked!=previousLinked){initialized=true;previousLinked=linked;desired=!linked;}
        return !linked||pairing||desired;
    }
    internal void SetUserExpanded(bool expanded,bool linked,bool pairing)
    {
        if(linked&&!pairing)desired=expanded;
    }
    internal void MarkLinkSucceeded()=>desired=false;
}

internal static class FirstRunSetupPolicy
{
    internal static bool ShowLocalMcpControls(bool consumerBuild)=>!consumerBuild;
    internal static bool ShouldShow(string[] args,bool seen,bool linked)=>args.Length==0&&!seen&&!linked;
}
