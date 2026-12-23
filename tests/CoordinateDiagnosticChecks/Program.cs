using System.Diagnostics;
using OpsDock.App;
using static OpsDock.App.ScopedCoordinateInput;
var endpoint = new Fake();
var witness = New();
string RunTest(Witness w, Func<bool> proof, Func<bool>? grant=null) => Run(w,new(w.Id,Kind.Click,new(5,5),new(5,5)),endpoint,proof,grant??(()=>true),default);
void Check(bool v,string name) { if(!v) throw new Exception(name); Console.WriteLine("PASS "+name); }
Witness New()=>new(Guid.NewGuid(),20,20,Stopwatch.GetTimestamp());
Check(RunTest(witness,()=>endpoint.Resolves<4)=="not_dispatched:frame_expired"&&endpoint.Deliveries==0,"proof expires during final resolve before first message");
endpoint=new Fake(); Check(RunTest(New(),()=>true)=="dispatched_unverified"&&endpoint.Deliveries==2,"ordinary click sends exactly two messages");
endpoint=new Fake(){Fail=true}; Check(RunTest(New(),()=>true)=="outcome_unknown"&&endpoint.Deliveries==1&&endpoint.Cancels==1,"failed first delivery unknown, cancel once");
endpoint=new Fake(){Blocked=true}; Check(RunTest(New(),()=>true)=="not_dispatched:input_blocked"&&endpoint.Deliveries==0,"blocked point reports no dispatch");
endpoint=new Fake(); Check(RunTest(New(),()=>true,()=>false)=="not_dispatched:access_revoked"&&endpoint.Deliveries==0,"revoked grant reports no dispatch");
// A semantic click is preferred only when a scoped callback proves an exact button.
endpoint=new Fake(){Blocked=true}; int invokes=0;
var w=New();
Check(Run(w,new(w.Id,Kind.Click,new(5,5),new(5,5)),endpoint,()=>true,()=>true,default,(p,current)=>{
    if(!current())return "not_dispatched:access_revoked"; invokes++;return "dispatched_unverified";
})=="dispatched_unverified"&&invokes==1&&endpoint.Resolves==0&&endpoint.Deliveries==0,"pointer independent exact semantic invoke");
Check(Run(w,new(w.Id,Kind.Click,new(5,5),new(5,5)),endpoint,()=>true,()=>true,default,(p,current)=>{invokes++;return "dispatched_unverified";})=="not_dispatched:invalid_request"&&invokes==1,"semantic click replay denied");
endpoint=new Fake();w=New();
Check(Run(w,new(w.Id,Kind.Click,new(5,5),new(5,5)),endpoint,()=>true,()=>true,default,(p,current)=>null)=="dispatched_unverified"&&endpoint.Deliveries==2,"no unambiguous semantic button uses original guarded route");
endpoint=new Fake();w=New();
Check(Run(w,new(w.Id,Kind.Click,new(5,5),new(5,5)),endpoint,()=>true,()=>true,default,(p,current)=>"outcome_unknown")=="outcome_unknown"&&endpoint.Deliveries==0,"uncertain UIA cannot fall back");
endpoint=new Fake();w=New();bool grant=true;
Check(Run(w,new(w.Id,Kind.Click,new(5,5),new(5,5)),endpoint,()=>true,()=>grant,default,(p,current)=>{grant=false;return null;})=="not_dispatched:access_revoked"&&endpoint.Deliveries==0,"revocation while resolving prevents fallback");
endpoint=new Fake();w=New();
Check(Run(w,new(w.Id,Kind.DoubleClick,new(5,5),new(5,5)),endpoint,()=>true,()=>true,default,(p,current)=>{throw new Exception("semantic callback must not run");})=="dispatched_unverified"&&endpoint.Deliveries==4,"double click unchanged");
endpoint=new Fake();w=New();bool proofLive=true;
Check(Run(w,new(w.Id,Kind.Click,new(5,5),new(5,5)),endpoint,()=>proofLive,()=>true,default,(p,current)=>{proofLive=false;return null;})=="not_dispatched:frame_expired"&&endpoint.Deliveries==0,"semantic lookup expiry prevents fallback");
endpoint=new Fake();w=New();
Check(Run(w,new(w.Id,Kind.Click,new(5,5),new(5,5)),endpoint,()=>true,()=>true,default,(p,current)=>throw new InvalidOperationException("fixture"))=="outcome_unknown"&&endpoint.Deliveries==0,"semantic exception never retries");
class Fake : IEndpoint { public int Resolves,Deliveries,Cancels;public bool Fail,Blocked; public bool IsCurrent()=>true; public Route? Resolve(Point p){Resolves++;return Blocked?null:new("id",(nint)1,p,p,true,"uia");} public bool Deliver(Route r,Message m){Deliveries++;return !Fail;} public bool Cancel(Route r){Cancels++;return true;} }
