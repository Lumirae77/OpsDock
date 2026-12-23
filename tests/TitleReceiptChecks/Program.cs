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
        if(args.Length==2&&args[0]=="--fixture")
        {
            var app=new Application();
            var edit=new TextBox{Text="",Margin=new Thickness(10)};
            AutomationProperties.SetName(edit,"Synthetic title receipt editor");
            var window=new Window{Title="OpsDock QA — title before",Width=450,Height=170,Content=edit};
            edit.TextChanged+=(_,_)=>{window.Title="OpsDock QA — title after";File.WriteAllText(args[1],edit.Text);};
            app.Run(window);return 0;
        }
        string output=Path.Combine(AppContext.BaseDirectory,"fixture-receipt.txt");
        if(File.Exists(output))File.Delete(output);
        var pinfo=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false};
        pinfo.ArgumentList.Add("--fixture");pinfo.ArgumentList.Add(output);
        using var fixture=Process.Start(pinfo)??throw new InvalidOperationException("fixture");
        try
        {
            SemanticWindowBackend.Target? target=null;
            for(int i=0;i<60&&target is null;i++){Thread.Sleep(200);target=SemanticWindowBackend.ListWindows().FirstOrDefault(t=>t.Identity.Pid==fixture.Id);}
            if(target is null)throw new InvalidOperationException("Fixture not listed");
            var backend=new SemanticWindowBackend(target);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var controls=backend.Observe(timeout.Token,5000);
            var editor=controls.FirstOrDefault(c=>c.Name.Contains("Synthetic title receipt editor")&&c.Actions.Contains("set_text"));
            if(editor is null)throw new InvalidOperationException("Fixture editor unavailable: "+string.Join(",",controls.Select(c=>c.Role)));
            string text="OpsDock synthetic title receipt";
            string result=backend.Act(editor.Ref,"set_text",text,timeout.Token,()=>true);
            bool exact=File.Exists(output)&&File.ReadAllText(output)==text;
            var after=SemanticWindowBackend.ListWindows().FirstOrDefault(t=>t.Identity.Pid==fixture.Id);
            Console.WriteLine($"status={result}; exact_write={exact}; title_changed={after?.Title!=target.Title}; same_identity={after?.Identity==target.Identity}");
            if(!exact||after?.Title==target.Title||after?.Identity!=target.Identity)throw new InvalidOperationException("Reproduction did not exercise expected title change");
            return result == "verified" ? 0 : 2;
        }
        finally{if(!fixture.HasExited){fixture.CloseMainWindow();if(!fixture.WaitForExit(2000))fixture.Kill();}}
    }
}