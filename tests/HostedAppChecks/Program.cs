using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using OpsDock.App;
internal static class Program
{
    [DllImport("user32.dll")] static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] static extern nint GetThreadDpiAwarenessContext();
    [DllImport("user32.dll")] static extern int GetAwarenessFromDpiAwarenessContext(nint context);
    [STAThread] static int Main()
    {
        // This is a read-only probe of the user's just-tested Calculator.
        // No names/values are printed and no action is issued.
        int before=GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext());
        var previous=SetThreadDpiAwarenessContext((nint)(-4));
        int after=GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext());
        Console.WriteLine($"dpi_awareness_before={before}; after={after}; changed={previous!=0}");
        if(after!=2)return 6;
        var candidates=SemanticWindowBackend.ListWindows().Where(t=>t.Title is "Калькулятор" or "Calculator").ToArray();
        if(candidates.Length!=1){Console.WriteLine("SKIP: one Calculator window not present");return 3;}
        var selected=candidates[0];
        if(selected.HostedChild is not { } child||child.Pid==selected.Identity.Pid)
        {Console.WriteLine("FAIL: no exact hosted child");return 2;}
        var backend=new SemanticWindowBackend(selected);
        if(!backend.IsCurrent()||
           new SemanticWindowBackend(selected with {HostedChild=child with {StartTimeUtcTicks=child.StartTimeUtcTicks+1}}).IsCurrent()||
           HostedWindowRoot.IsCurrent(selected.Identity,selected.Identity))
        {Console.WriteLine("FAIL: binding identity checks");return 4;}
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var watch=Stopwatch.StartNew();
        var controls=backend.Observe(limit.Token,5000);
        if(SemanticWindowBackend.TryWindowBounds(selected.Identity.Handle,out var wb)){var rb=AutomationElement.FromHandle(child.Handle).Current.BoundingRectangle;Console.WriteLine($"outer_size={wb.Width}x{wb.Height}; inner_uia_size={rb.Width}x{rb.Height}");}
        int buttons=controls.Count(c=>c.Role=="Button"&&c.Actions.Contains("invoke"));
        Console.WriteLine($"hosted=true; distinct_pid=true; tampered_identity_rejected=true; controls={controls.Count}; invoke_buttons={buttons}; diagnostic={backend.ObservationDiagnostic??"none"}; elapsed_ms={watch.ElapsedMilliseconds}");
        if(buttons<10)return 5;
        Console.WriteLine("PASS: real Calculator controls observed, zero actions");
        return 0;
    }
}