using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using OpsDock.App;
internal static class Program
{
    [STAThread] static int Main(string[] args)
    {
        if(args.Length==2&&(args[0]=="--fixture"||args[0]=="--slow-fixture"))
        {
            var app=new Application();
            var edit=new TextBox{Text="",Margin=new Thickness(10)};
            AutomationProperties.SetName(edit,"Synthetic title receipt editor");
            var window=new Window{Title="OpsDock QA - title before",Width=450,Height=170,Content=edit};
            edit.TextChanged+=(_,_)=>{
                window.Title="OpsDock QA - title after";
                File.WriteAllText(args[1],edit.Text);
                if(args[0]=="--slow-fixture")Thread.Sleep(6000);
            };
            app.Run(window);return 0;
        }
        if(SemanticControlWindow.ActionBudget("set_text")!=TimeSpan.FromSeconds(12)||
            SemanticControlWindow.ActionBudget("invoke")!=TimeSpan.FromSeconds(5))return 3;
        bool slow=args.Contains("--slow");
        string output=Path.Combine(AppContext.BaseDirectory,slow?"fixture-slow-receipt.txt":"fixture-receipt.txt");
        if(File.Exists(output))File.Delete(output);
        var pinfo=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false};
        pinfo.ArgumentList.Add(slow?"--slow-fixture":"--fixture");pinfo.ArgumentList.Add(output);
        using var fixture=Process.Start(pinfo)??throw new InvalidOperationException("fixture");
        try
        {
            SemanticWindowBackend.Target? target=null;
            for(int i=0;i<60&&target is null;i++){Thread.Sleep(200);target=SemanticWindowBackend.ListWindows().FirstOrDefault(t=>t.Identity.Pid==fixture.Id);}
            if(target is null){Console.WriteLine("Fixture not listed");return 5;}
            var backend=new SemanticWindowBackend(target);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var controls=backend.Observe(timeout.Token,5000);
            var editor=controls.FirstOrDefault(c=>c.Name.Contains("Synthetic title receipt editor")&&c.Actions.Contains("set_text"));
            if(editor is null){Console.WriteLine("Fixture editor unavailable");return 6;}
            string text="OpsDock synthetic title receipt";
            using var actionTimeout=new CancellationTokenSource(SemanticControlWindow.ActionBudget("set_text"));
            var watch=Stopwatch.StartNew();
            string result=backend.Act(editor.Ref,"set_text",text,actionTimeout.Token,()=>true);
            Console.WriteLine($"action_ms={watch.ElapsedMilliseconds}; slow={slow}");
            if(slow&&watch.ElapsedMilliseconds<5500)return 4;
            bool exact=File.Exists(output)&&File.ReadAllText(output)==text;
            var after=SemanticWindowBackend.ListWindows().FirstOrDefault(t=>t.Identity.Pid==fixture.Id);
            Console.WriteLine($"status={result}; exact_write={exact}; title_changed={after?.Title!=target.Title}; same_identity={after?.Identity==target.Identity}");
            if(!exact||after?.Title==target.Title||after?.Identity!=target.Identity)return 7;
            return result == "verified" ? 0 : 2;
        }
        catch(Exception ex){Console.WriteLine(ex.GetType().Name);return 8;}
        finally{if(!fixture.HasExited){fixture.CloseMainWindow();if(!fixture.WaitForExit(2000))fixture.Kill();}}
    }
}