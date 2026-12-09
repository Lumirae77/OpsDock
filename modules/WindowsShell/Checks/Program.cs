using OpsDock.WindowsShell;
using Cmd=OpsDock.WindowsShell.Action;
int count=0;void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("OK "+label);count++;}
var fake=new Fake();var action=new Actions(fake);
Check(action.Run(Cmd.StartPrimary,false)==Outcome.Rejected&&fake.FindCalls==0,"explicit local input");
fake.Secure=true;Check(action.Run(Cmd.SettingsOpen,true)==Outcome.Rejected&&fake.Opens==0,"reject secure desktop");
fake=new();action=new(fake);fake.HostForeground=false;Check(action.Run(Cmd.ExplorerFocus,true)==Outcome.Rejected&&fake.Focuses==0,"no stealing focus from background");
fake=new();action=new(fake);Check(action.Run((Cmd)200,true)==Outcome.Rejected&&fake.FindCalls==0,"arbitrary targets rejected");
fake=new();action=new(fake);Check(action.Run(Cmd.StartPrimary,true)==Outcome.Verified&&fake.Start==1&&fake.LastRole==Role.PrimaryTaskbar,"primary tray");
fake=new(){Point=new(10,55,1,77,-1920,31,0,66,144)};action=new(fake);Check(action.Run(Cmd.StartSecondary,true)==Outcome.Verified&&fake.LastRole==Role.SecondaryTaskbar,"secondary mixed DPI negative X");
fake=new(){Patch=(s)=>s with{Monitor=14}};action=new(fake);Check(action.Run(Cmd.StartSecondary,true)==Outcome.Rejected&&fake.Start==0,"target monitor change");
fake=new(){Patch=(s)=>s with{Dpi=192}};action=new(fake);Check(action.Run(Cmd.StartPrimary,true)==Outcome.Rejected&&fake.Start==0,"DPI change");
fake=new(){Patch=(s)=>s with{Pid=7}};action=new(fake);Check(action.Run(Cmd.StartPrimary,true)==Outcome.Rejected&&fake.Start==0,"taskbar replacement");
fake=new(){StartOk=false};action=new(fake);Check(action.Run(Cmd.StartSecondary,true)==Outcome.Rejected&&fake.Start==1,"provider not actionable, no fallback");
fake=new(){ActuallyStart=false};action=new(fake);Check(action.Run(Cmd.StartPrimary,true)==Outcome.RequestedUnverified&&fake.Start==1,"no blind repeated Start");
fake=new();action=new(fake);Check(action.Run(Cmd.SettingsOpen,true)==Outcome.RequestedUnverified&&fake.Opens==1,"ordinary Settings open status honest");
fake=new(){AcceptFocus=true};action=new(fake);Check(action.Run(Cmd.ExplorerFocus,true)==Outcome.Verified&&fake.Focuses==1&&fake.Flashes==0,"Explorer focus verified");
fake=new();action=new(fake);Check(action.Run(Cmd.OwnFocus,true)==Outcome.NeedsUserFocus&&fake.Focuses==1&&fake.Flashes==1,"Windows denied focus, only flash");
fake=new(){ReplaceOnFocus=true};action=new(fake);Check(action.Run(Cmd.SettingsFocus,true)==Outcome.Rejected&&fake.Flashes==0,"no flash of reused target");
Check(StartPolicy.Select(Role.PrimaryTaskbar,"StartButton",StartToggleState.Off,false)==StartMode.ToggleOn,"observed primary TogglePattern Off");
Check(StartPolicy.Select(Role.PrimaryTaskbar,"StartButton",StartToggleState.On,true)==StartMode.Reject,"never toggle a running Start off");
Check(StartPolicy.Select(Role.PrimaryTaskbar,"StartButton",StartToggleState.Indeterminate,true)==StartMode.Reject,"unknown toggle state rejected");
Check(StartPolicy.Select(Role.SecondaryTaskbar,"StartButton",StartToggleState.Off,false)==StartMode.Reject,"secondary TogglePattern not assumed");
Check(StartPolicy.Select(Role.PrimaryTaskbar,"UnrelatedControl",StartToggleState.Off,true)==StartMode.Reject,"unrelated control rejected");
Check(StartPolicy.Select(Role.PrimaryTaskbar,"Start",StartToggleState.Unsupported,true)==StartMode.Invoke,"existing exact Invoke provider preserved");
Check(StartPolicy.Select(Role.PrimaryTaskbar,"StartButton",StartToggleState.Unsupported,false)==StartMode.Reject,"no pattern fails closed");

var p1=new DisplaySpace("main",new PixelBox(0,0,2560,1380),120);
var p2=new DisplaySpace("left",new PixelBox(-1920,-180,1920,1040),96);
var normal=new PixelBox(780,330,1000,720);
Check(Placement.Destination(normal,p1,p2,WindowPlacementAction.MoveAcross) is {X:<0,Width:800,Height:576},"placement primary to negative-X monitor");
Check(Placement.Destination(normal,p1,p1,WindowPlacementAction.MoveWithin,100,250)==new PixelBox(100,250,1000,720),"placement move within work area");
Check(Placement.Destination(normal,p1,p1,WindowPlacementAction.MoveWithin,2400,1300)==new PixelBox(1560,660,1000,720),"placement clamps away from taskbar");
Check(Placement.Destination(normal,p1,p2,WindowPlacementAction.MoveWithin,100,250) is null,"placement within rejects changed monitor");
Check(Placement.Destination(normal,p1,p2 with {Dpi=0},WindowPlacementAction.MoveAcross) is null,"placement rejects unknown DPI");
Check(Placement.Destination(normal,p1,p2,WindowPlacementAction.Maximize) is null,"placement state is not a pointer move");
Console.WriteLine($"PASS {count}");
sealed class Fake:IWindowsShell
{
    internal Surface Point=new(10,55,1,78,0,0,1920,40,96);internal Func<Surface,Surface>? Patch;
    internal bool Secure,StartOk=true,ActuallyStart=true,AcceptFocus,ReplaceOnFocus;
    internal int FindCalls,Start,Opens,Focuses,Flashes;internal Role LastRole;
    public bool DefaultDesktop=>!Secure;public bool HostForeground{get;set;}=true;public nint Foreground{get;set;}=1;
    public Surface? Find(Role role){FindCalls++;return FindCalls>1&&Patch is {} change?change(Point):Point;}
    public bool RequestStart(Role role,Surface exact){Start++;LastRole=role;return StartOk;}
    public bool StartVisibleOn(nint monitor)=>ActuallyStart&&Point.Monitor==monitor;
    public bool RequestOpen(Role role){Opens++;LastRole=role;return true;}
    public bool Focus(Role role,Surface exact){Focuses++;if(ReplaceOnFocus)Point=Point with{Born=999};if(AcceptFocus)Foreground=exact.Window;return AcceptFocus;}
    public void Flash(Role role,Surface exact)=>Flashes++;
}