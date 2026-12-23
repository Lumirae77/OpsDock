using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using OpsDock.App;
internal static class Program
{
    [DllImport("user32.dll")] static extern nint SetThreadDpiAwarenessContext(nint context);
    [STAThread] static int Main(string[] args)
    {
        _=SetThreadDpiAwarenessContext((nint)(-4));
        if(args.Length==2&&args[0]=="--fixture")
        {
            var app=new Application();
            var grid=new StackPanel();
            for(int i=1;i<=7;i++)
            {
                string number=i.ToString();
                var button=new Button{Content="Button "+number,Height=35,Margin=new Thickness(4)};
                AutomationProperties.SetName(button,"Button "+number);
                button.Click+=(_,_)=>File.AppendAllText(args[1],number+Environment.NewLine);
                grid.Children.Add(button);
            }
            var window=new Window{Title="OpsDock sequence QA",Width=350,Height=390,Content=grid};
            app.Run(window);return 0;
        }
        try
        {
            string ref1="c-"+new string('a',32);
            string Request(params string[] refs)=>JsonSerializer.Serialize(new{op="action",kind="invoke_sequence",refs});
            if(SemanticRequest.Parse(Request(ref1,ref1))?.SequenceRefs?.Count!=2||
                SemanticRequest.Parse(Request()) is not null||
                SemanticRequest.Parse(Request(Enumerable.Repeat(ref1,13).ToArray())) is not null||
                SemanticRequest.Parse(Request("browser-ref")) is not null||
                SemanticRequest.Parse(Request("c-"+new string('A',32))) is not null||
                SemanticRequest.Parse("{\"op\":\"action\",\"kind\":\"invoke_sequence\",\"refs\":[\""+ref1+"\"],\"text\":\"x\"}") is not null||
                SemanticRequest.Parse(Request(ref1))?.Op!="invoke_sequence"||
                SemanticRequest.ParseWeb(Request(ref1),new string('a',64),new string('b',64))?.Op!="invoke_sequence")
                return Fail("wire format");
            return Run(false)==0 && Run(true)==0 ? 0 : 1;
        }
        catch(Exception ex){Console.WriteLine("FAIL "+ex.GetType().Name+" "+ex.Message);return 9;}
    }

    static int Run(bool stop)
    {
        string output=Path.Combine(AppContext.BaseDirectory,stop?"fixture-stop.txt":"fixture-sequence.txt");
        if(File.Exists(output))File.Delete(output);
        var pinfo=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false};
        pinfo.ArgumentList.Add("--fixture");pinfo.ArgumentList.Add(output);
        using var fixture=Process.Start(pinfo)??throw new InvalidOperationException("fixture");
        try
        {
            SemanticWindowBackend.Target? target=null;
            for(int i=0;i<60&&target is null;i++){Thread.Sleep(200);target=SemanticWindowBackend.ListWindows().FirstOrDefault(t=>t.Identity.Pid==fixture.Id);}
            if(target is null)return Fail("fixture unavailable");
            var scope=new SemanticScopeBackend("window",[target],[]);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var controls=scope.Observe(timeout.Token);
            var expected=new[]{"1","2","3","4","5","6","7","1"};
            var refs=expected.Select(n=>controls.Single(c=>c.Name.EndsWith("Button "+n,StringComparison.Ordinal)&&c.Role=="Button"&&c.Actions.Contains("invoke")).Ref).ToArray();
            if(!stop)
            {
                var invalid=scope.InvokeSequence([refs[0],"c-"+new string('0',32)],timeout.Token,()=>true);
                if(invalid.Dispatched!=0 || invalid.Status!="rejected" || File.Exists(output))return Fail("invalid batch dispatched");
                controls=scope.Observe(timeout.Token);
                refs=expected.Select(n=>controls.Single(c=>c.Name.EndsWith("Button "+n,StringComparison.Ordinal)&&c.Role=="Button"&&c.Actions.Contains("invoke")).Ref).ToArray();
            }
            using var cancel=CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            bool Authorized()
            {
                if(stop && File.Exists(output) && new FileInfo(output).Length>0)cancel.Cancel();
                return !cancel.IsCancellationRequested;
            }
            var watch=Stopwatch.StartNew();
            var result=scope.InvokeSequence(refs,cancel.Token,Authorized);
            long ms=watch.ElapsedMilliseconds;
            Thread.Sleep(250);
            var lines=File.Exists(output)?File.ReadAllLines(output):Array.Empty<string>();
            Console.WriteLine($"stop_case={stop}; status={result.Status}; dispatched={result.Dispatched}/{result.Requested}; exact_fixture_actions={lines.Length}; elapsed_ms={ms}; last={result.LastStatus}");
            if(stop)
            {
                if(lines.Length!=1||lines[0]!="1"||result.Status=="dispatched_unverified")return Fail("Stop did not halt between steps");
                Console.WriteLine("PASS: cancellation after first exact dispatch, no more input");
                return 0;
            }
            if(result.Status!="dispatched_unverified"||result.Dispatched!=8||!lines.SequenceEqual(expected))return Fail("sequence exact order");
            var replay=scope.InvokeSequence(refs,timeout.Token,()=>true);
            Thread.Sleep(100);
            if(replay.Dispatched!=0||replay.Status!="rejected"||!File.ReadAllLines(output).SequenceEqual(expected))return Fail("replay");
            Console.WriteLine("PASS: 8 exact ordered clicks, intentional repeat preserved, stale replay refused");
            return 0;
        }
        finally{if(!fixture.HasExited){fixture.CloseMainWindow();if(!fixture.WaitForExit(2000))fixture.Kill();}}
    }
    static int Fail(string reason){Console.WriteLine("FAIL: "+reason);return 1;}
}