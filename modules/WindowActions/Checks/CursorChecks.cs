using OpsDock.WindowActions;

internal static class CursorChecks
{
    public static int Run()
    {
        int count=0;
        void Check(bool pass,string name){if(!pass)throw new Exception(name);Console.WriteLine("OK "+name);count++;}
        var f=new CursorFrame(1,20,12,17,144,new(-2560,100,0,1540),new(-1200,205,-680,640),new(-1180,290,-700,490),new(-1180,220,-700,265));
        var anchor=new Pixel(-1080,230);
        bool map=CursorGuard.TryPoint(f,260,180,out var p);
        Check(map && p==new Pixel(-940,385),"negative X positive Y at 150 percent");
        Check(CursorGuard.TryPoint(f with {Dpi=96},260,180,out var q)&&p==q,"physical pixel coordinates not scaled twice");
        Check(!CursorGuard.TryPoint(f,-1,180,out _),"negative local coordinate denied");
        Check(!CursorGuard.TryPoint(f,260,10,out _)&&!CursorGuard.TryPoint(f,int.MaxValue,180,out _),"outside canvas and large offset denied");
        Check(!CursorGuard.TryPoint(f with {MonitorBounds=new(-1000,100,0,1540)},260,180,out _),"straddling monitor denied");
        bool Inject(CursorFrame live,Pixel cursor,bool fresh=true,bool direct=false,bool hit=true,bool input=true,bool up=true)=>
            CursorGuard.CanInject(f,live,anchor,cursor,p,fresh,direct,hit,input,up);
        Check(Inject(f,anchor),"fresh scoped physical fallback");
        Check(!Inject(f,anchor,direct:true),"direct action takes priority");
        Check(!Inject(f,anchor,fresh:false),"expired or used consent denied");
        Check(!Inject(f,f.Surface.Has(p)?p:default)&&!Inject(f,anchor,input:false),"user-motion cancellation");
        Check(!Inject(f,anchor,hit:false)&&!Inject(f,anchor,up:false),"wrong hit and held buttons denied");
        foreach(var changed in new[]{f with{Window=98},f with{Pid=21},f with{ProcessStart=28},f with{Monitor=18},
            f with{Dpi=96},f with{Client=new(-1190,205,-680,640)},f with{Surface=new(-1180,290,-700,480)},f with{Consent=new(-1180,220,-700,266)}})
            Check(!Inject(changed,anchor),"changed target or monitor state invalidates consent");
        bool Restore(CursorFrame live,Pixel cursor,bool verified=true,bool hit=true,bool input=true,bool up=true)=>
            CursorGuard.CanRestore(f,live,anchor,cursor,p,verified,hit,input,up);
        Check(Restore(f,p),"verified cursor restore");
        Check(!Restore(f,p,verified:false)&&!Restore(f,p,hit:false),"no restore after unverified click/anchor");
        Check(!Restore(f,p,input:false)&&!Restore(f,anchor)&&!Restore(f,p,up:false),"no restore on user motion/input");
        Check(!Restore(f with {Dpi=192},p)&&!Restore(f with {Monitor=67},p),"no restore after DPI or monitor change");
        var shortGlide = CursorGlide.TimedPlan(new(2, 1), new(17, 1));
        var longGlide = CursorGlide.TimedPlan(new(-1920, 100), new(800, 700));
        Check(shortGlide[^1].Point == new FramePoint(17, 1) &&
            longGlide[^1].Point == new FramePoint(800, 700), "adaptive glide reaches exact target");
        Check(shortGlide.Length < longGlide.Length &&
            shortGlide[^1].OffsetMilliseconds < longGlide[^1].OffsetMilliseconds &&
            longGlide[^1].OffsetMilliseconds <= 293 &&
            shortGlide[^1].OffsetMilliseconds <= 70, "long travel gets more easing time without slowing short movement");
        Check(longGlide.Zip(longGlide.Skip(1)).All(pair =>
            pair.First.OffsetMilliseconds < pair.Second.OffsetMilliseconds &&
            pair.First.Point.X <= pair.Second.Point.X && pair.First.Point.Y <= pair.Second.Point.Y &&
            pair.First.Point != pair.Second.Point), "scheduled motion is monotone and skips duplicate pixels");
        var centralSteps = longGlide.Where(step => step.OffsetMilliseconds is >= 65 and <= 225).ToArray();
        Check(centralSteps.Length >= 22 && centralSteps.Zip(centralSteps.Skip(1)).All(pair =>
            pair.Second.OffsetMilliseconds - pair.First.OffsetMilliseconds <= 7),
            "long travel schedules evenly spaced dense motion instead of coarse stutters");
        var firstStep = CursorGlide.At(new(0, 0), new(1000, 0), 1, 24).X;
        var midStep = CursorGlide.At(new(0, 0), new(1000, 0), 13, 24).X -
            CursorGlide.At(new(0, 0), new(1000, 0), 12, 24).X;
        Check(firstStep < 2 && midStep > firstStep, "minimum-jerk path gently accelerates from rest");
        Console.WriteLine($"CURSOR_PASS {count}");return count;
    }
}