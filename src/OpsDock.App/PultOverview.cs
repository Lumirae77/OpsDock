
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Data;
using System.Windows.Media;

namespace OpsDock.App;

internal static class PultOverview
{
    internal static StackPanel Build(object? dashboardModel,string viewingStatus,bool showDiagnostics,System.Action? openDiagnostics,out TextBlock viewingText)
    {
        var body=new StackPanel{Margin=new Thickness(24,22,24,20)};
        body.Children.Add(Label("\u041f\u0443\u043b\u044c\u0442 \u041f\u041a",24,"PrimaryTextBrush",FontWeights.SemiBold));
        var intro=Label("\u0423\u043f\u0440\u0430\u0432\u043b\u0435\u043d\u0438\u0435 \u043a\u043e\u043c\u043f\u044c\u044e\u0442\u0435\u0440\u043e\u043c \u0438\u0437 \u0447\u0430\u0442\u0430",13,"SecondaryTextBrush");
        intro.Margin=new Thickness(0,4,0,18);
        body.Children.Add(intro);

        var bridge=new TextBlock{FontSize=14,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
        bridge.SetResourceReference(TextBlock.ForegroundProperty,"PrimaryTextBrush");
        bridge.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding("Dashboard.AgentStatusText"){
            Source=dashboardModel,FallbackValue="\u0421\u0442\u0430\u0442\u0443\u0441 \u043d\u0435\u0434\u043e\u0441\u0442\u0443\u043f\u0435\u043d",TargetNullValue="\u0421\u0442\u0430\u0442\u0443\u0441 \u043d\u0435\u0434\u043e\u0441\u0442\u0443\u043f\u0435\u043d"});
        AutomationProperties.SetAutomationId(bridge,"PultConnectionState");
        body.Children.Add(Card("Desktop Commander",bridge));

        viewingText=Label(viewingStatus,14,"PrimaryTextBrush");
        AutomationProperties.SetAutomationId(viewingText,"PultViewingProtection");
        body.Children.Add(Card("\u041d\u0435 \u043c\u0435\u0448\u0430\u0442\u044c \u043f\u0440\u043e\u0441\u043c\u043e\u0442\u0440\u0443",viewingText));

        var last=Label("\u041f\u043e\u043a\u0430 \u043d\u0435\u0442 \u0434\u0435\u0439\u0441\u0442\u0432\u0438\u0439",14,"PrimaryTextBrush");
        AutomationProperties.SetAutomationId(last,"PultLastAction");
        body.Children.Add(Card("\u041f\u043e\u0441\u043b\u0435\u0434\u043d\u0435\u0435 \u0434\u0435\u0439\u0441\u0442\u0432\u0438\u0435",last));
        body.Tag=last;
        var privacy=Label("\u0421\u043d\u0438\u043c\u043a\u0438 \u0434\u0435\u043b\u0430\u044e\u0442\u0441\u044f \u043f\u043e \u0437\u0430\u043f\u0440\u043e\u0441\u0443 \u0438 \u043d\u0435 \u0441\u043e\u0445\u0440\u0430\u043d\u044f\u044e\u0442\u0441\u044f \u043d\u0430 \u0434\u0438\u0441\u043a.",12,"SecondaryTextBrush");
        privacy.Margin=new Thickness(0,7,0,0);
        body.Children.Add(privacy);

        if(showDiagnostics&&openDiagnostics is not null)
        {
            var diagnostic=new System.Windows.Controls.Button
            {
                Content="\u041e\u0442\u043a\u0440\u044b\u0442\u044c \u0441\u0442\u0435\u043d\u0434 \u0432\u0432\u043e\u0434\u0430",HorizontalAlignment=System.Windows.HorizontalAlignment.Left,
                Margin=new Thickness(0,16,0,0)
            };
            AutomationProperties.SetAutomationId(diagnostic,"PultDeveloperInputLab");
            diagnostic.SetResourceReference(FrameworkElement.StyleProperty,"QuietButtonStyle");
            diagnostic.Click+=(_,_)=>openDiagnostics();
            body.Children.Add(diagnostic);
        }
        return body;
    }


    internal static string DescribeAction(OpsDock.VoiceActions.PultActionSummary? result)
    {
        if(result is null)return "\u041f\u043e\u043a\u0430 \u043d\u0435\u0442 \u0434\u0435\u0439\u0441\u0442\u0432\u0438\u0439";
        string text=result.State switch
        {
            "confirmed"=>"\u0420\u0435\u0437\u0443\u043b\u044c\u0442\u0430\u0442 \u043f\u043e\u0434\u0442\u0432\u0435\u0440\u0436\u0434\u0451\u043d",
            "awaiting-check"=>"\u041a\u043e\u043c\u0430\u043d\u0434\u0430 \u043e\u0442\u043f\u0440\u0430\u0432\u043b\u0435\u043d\u0430. \u0416\u0434\u0443 \u043f\u0440\u043e\u0432\u0435\u0440\u043a\u0438 \u0440\u0435\u0437\u0443\u043b\u044c\u0442\u0430\u0442\u0430.",
            "refused"=>"\u0414\u0435\u0439\u0441\u0442\u0432\u0438\u0435 \u043d\u0435 \u0432\u044b\u043f\u043e\u043b\u043d\u0435\u043d\u043e",
            _=>"\u0420\u0435\u0437\u0443\u043b\u044c\u0442\u0430\u0442 \u043d\u0435 \u043f\u043e\u0434\u0442\u0432\u0435\u0440\u0436\u0434\u0451\u043d"
        };
        return result.Cursor switch
        {
            "restored"=>text+" "+ "\u041a\u0443\u0440\u0441\u043e\u0440 \u0432\u043e\u0437\u0432\u0440\u0430\u0449\u0451\u043d.",
            "left_under_user_control"=>text+" "+ "\u041a\u0443\u0440\u0441\u043e\u0440 \u043e\u0441\u0442\u0430\u0432\u043b\u0435\u043d \u043d\u0430 \u043c\u0435\u0441\u0442\u0435.",
            _=>text
        };
    }

    private static TextBlock Label(string text,double size,string brush,FontWeight? weight=null)
    {
        var t=new TextBlock{Text=text,FontSize=size,TextWrapping=TextWrapping.Wrap};
        if(weight is {} font)t.FontWeight=font;
        t.SetResourceReference(TextBlock.ForegroundProperty,brush);
        return t;
    }

    private static Border Card(string caption,TextBlock value)
    {
        var box=new Border{BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),
            Padding=new Thickness(14,11,14,12),Margin=new Thickness(0,0,0,8)};
        box.SetResourceReference(Border.BackgroundProperty,"PanelBackgroundBrush");
        box.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        var inner=new StackPanel();
        var label=Label(caption,12,"SecondaryTextBrush");
        label.Margin=new Thickness(0,0,0,4);
        inner.Children.Add(label);inner.Children.Add(value);box.Child=inner;
        return box;
    }
}
