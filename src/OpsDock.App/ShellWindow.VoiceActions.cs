using System.Windows;
using System.Windows.Controls;
using OpsDock.VoiceActions.Windows;
using WpfButton=System.Windows.Controls.Button;

namespace OpsDock.App;

public partial class ShellWindow
{
    private Window? _voicePanel;
    private void OpenVoiceActions(Window owner)
    {
        if(_voicePanel is not null){_voicePanel.Activate();return;}
        var calc=new Calculator();
        var body=new StackPanel{Margin=new Thickness(18)};
        var popup=new Window{Owner=owner,Title="OpsDock | Действия из чата",Width=520,Height=335,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,Content=body};
        popup.SetResourceReference(BackgroundProperty,"AppBackgroundBrush");
        popup.SetResourceReference(ForegroundProperty,"PrimaryTextBrush");
        _voicePanel=popup;popup.Closed+=(_,_)=>_voicePanel=null;
        var lead=new TextBlock{Text="Из чата доступны только проверка и запуск Microsoft Calculator. Проба клавиши 7 требует отдельного нажатия здесь, действует один раз и только для свежего окна из этой панели. До пробы оставьте стандартный режим, дисплей 0 и закройте историю.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)};
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,0)};
        body.Children.Add(lead);
        bool busy=false;
        void Add(string name,Func<Task<string>> run)
        {
            var b=new WpfButton{Content=name,Padding=new Thickness(6),Margin=new Thickness(0,4,0,0)};
            b.SetResourceReference(StyleProperty,"QuietButtonStyle");
            b.Click+=async(_,_)=>
            {
                if(busy||!popup.IsActive)return;
                busy=true;status.Text="Проверяю…";
                try{status.Text=await run();}
                catch(Exception){status.Text="Действие недоступно. Ничего автоматически не повторяю.";}
                finally{busy=false;}
            };
            body.Children.Add(b);
        }
        Add("Проверить состояние Калькулятора",async()=> (await Task.Run(calc.Inspect)).Data.state);
        Add("Открыть новый Microsoft Calculator",async()=> (await Task.Run(calc.Open)).Status);
        Add("Локально разрешить один ввод цифры 7",()=>Task.FromResult(calc.AuthorizeAndInvokeSeven(true).Status));
        body.Children.Add(status);popup.Show();
    }
}