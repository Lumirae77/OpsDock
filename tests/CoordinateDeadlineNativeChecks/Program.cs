using System.Diagnostics;
using static OpsDock.App.ScopedCoordinateInput;
var endpoint=new FakeEndpoint();
var stale=new Witness(Guid.NewGuid(),20,20,Stopwatch.GetTimestamp()-16*Stopwatch.Frequency);
int invokes=0;
string result=Run(stale,new(stale.Id,Kind.Click,new(5,5),new(5,5)),endpoint,()=>true,()=>true,default,(p,current)=>{invokes++;return "dispatched_unverified";});
if(result!="not_dispatched:frame_expired"||invokes!=0||endpoint.Resolves!=0||endpoint.Deliveries!=0)throw new Exception("Stale native witness dispatched");
Console.WriteLine("PASS actual native monotonic 15s witness rejects delayed job before either route");
string replay=Run(stale,new(stale.Id,Kind.Click,new(5,5),new(5,5)),endpoint,()=>true,()=>true,default);
if(replay!="not_dispatched:invalid_request"||endpoint.Deliveries!=0)throw new Exception("Rejected stale witness replay");
Console.WriteLine("PASS native rejected witness consumed; replay denied");
class FakeEndpoint:IEndpoint{public int Resolves,Deliveries;public bool IsCurrent()=>true;public Route? Resolve(Point p){Resolves++;return new("fixture",1,p,p,true,"id");}public bool Deliver(Route r,Message m){Deliveries++;return true;}public bool Cancel(Route r)=>true;}
