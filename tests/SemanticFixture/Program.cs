using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Automation.Peers;

internal static class Program
{
    private sealed class DocumentTextBox : TextBox
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new DocumentPeer(this);
    }

    private sealed class DocumentPeer(DocumentTextBox owner) : TextBoxAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Document;
    }

    [STAThread]
    private static void Main()
    {
        var app = new Application();
        var body = new StackPanel { Margin = new(20) };
        var count = new TextBlock { Text = "Count: 0", FontSize = 22 };
        int n = 0;
        var increment = new Button { Content = "Increment counter", Margin = new(0,8,0,8) };
        var result=Environment.GetEnvironmentVariable("OPSDOCK_QA_RESULT_FILE");
        increment.Click += (_,_) =>
        {
            count.Text=$"Count: {++n}";
            if(!string.IsNullOrWhiteSpace(result) && System.IO.Path.IsPathFullyQualified(result))
                System.IO.File.WriteAllText(result,n.ToString(System.Globalization.CultureInfo.InvariantCulture));
        };
        body.Children.Add(count); body.Children.Add(increment);
        body.Children.Add(new CheckBox { Content = "Toggle test", Margin = new(0,8,0,8) });
        var field = new TextBox { Text = "", Margin = new(0,8,0,8) };
        AutomationProperties.SetName(field,"Test text");
        body.Children.Add(field);
        // Same ValuePattern implementation as WPF TextBox, with the
        // Document control type used by modern multiline editors.
        var doc = new DocumentTextBox { Text = "", Height=34, AcceptsReturn=true };
        AutomationProperties.SetName(doc,"Synthetic writable document");
        int writes=0;
        doc.TextChanged+=(_,_)=>{
            if(!string.IsNullOrWhiteSpace(result)&&System.IO.Path.IsPathFullyQualified(result))
                System.IO.File.WriteAllText(result+".receipt",(++writes).ToString(System.Globalization.CultureInfo.InvariantCulture)+":"+doc.Text);
        };
        body.Children.Add(doc);
        var textOnly = new RichTextBox { Height=34, IsReadOnly=true };
        AutomationProperties.SetName(textOnly,"Synthetic read-only document");
        body.Children.Add(textOnly);
        var secret = new PasswordBox { Password = Guid.NewGuid().ToString("N") };
        AutomationProperties.SetName(secret,"Test password (must not be exposed)");
        body.Children.Add(secret);
        var list = new ListBox { Height = 110 };
        AutomationProperties.SetName(list,"Scrollable items");
        for (int i=1;i<=40;i++) list.Items.Add($"Item {i}");
        body.Children.Add(list);
        var target = new Window { Title="OpsDock QA — Target", Width=380, Height=530, Content=body, Left=40, Top=40 };
        var peerEdit = new TextBox { Text="Type here while OpsDock acts on Target.\n", AcceptsReturn=true, VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
        var peer = new Window { Title="OpsDock QA — Peer", Width=440, Height=260, Content=peerEdit, Left=460, Top=40 };
        app.Startup += (_,_) => { target.Show(); peer.Show(); peer.Activate(); peerEdit.Focus(); };
        app.Run();
    }
}
