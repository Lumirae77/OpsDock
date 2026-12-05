using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using OpsDock.WindowsShell;
using OpsDock.WindowsShell.Desktop;
using Cmd=OpsDock.WindowsShell.Action;
using WpfButton=System.Windows.Controls.Button;

namespace OpsDock.App;
public partial class ShellWindow
{
    private Window? _windowsActions;
    private void OpenWindowsActions(Window owner)
    {
        if(_windowsActions is {} existing){existing.Activate();return;}
        Window? fixture=null;
        var service=new Actions(new DesktopShell(()=>fixture is null?0:new WindowInteropHelper(fixture).Handle));
        var body=new StackPanel{Margin=new Thickness(18)};
        var popup=new Window{Owner=owner,Title="OpsDock | Штатные действия Windows",Width=520,Height=510,
            Content=body,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
        popup.SetResourceReference(BackgroundProperty,"AppBackgroundBrush");
        popup.SetResourceReference(ForegroundProperty,"PrimaryTextBrush");
        _windowsActions=popup;popup.Closed+=(_,_)=>_windowsActions=null;
        var status=new TextBlock{Text="Выберите действие. Настройки Windows не меняются.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,0)};
        void Add(string name,System.Action fn)
        {
            var button=new WpfButton{Content=name,Padding=new Thickness(5),Margin=new Thickness(0,3,0,3)};
            button.SetResourceReference(StyleProperty,"QuietButtonStyle");
            button.Click+=(_,_)=>{if(popup.IsActive)fn();};body.Children.Add(button);
        }
        void Action(string name,Cmd cmd)=>Add(name,()=>status.Text=service.Run(cmd,true) switch
        {
            Outcome.Verified=>"Действие подтверждено.",
            Outcome.NeedsUserFocus=>"Windows не передала фокус. Выберите окно вручную.",
            Outcome.RequestedUnverified=>"Windows получила запрос; точный результат ещё не подтверждён.",
            _=>"Действие не выполнялось: нужный экран, окно или системный элемент не подтверждён."
        });
        Action("Пуск: основной монитор",Cmd.StartPrimary);
        Action("Пуск: второй монитор",Cmd.StartSecondary);
        Action("Открыть настройки Windows (главная)",Cmd.SettingsOpen);
        Action("Вывести настройки вперёд",Cmd.SettingsFocus);
        Action("Открыть Проводник",Cmd.ExplorerOpen);
        Action("Вывести единственный Проводник вперёд",Cmd.ExplorerFocus);
        Add("Открыть своё окно для проверки фокуса",()=>{
            if(fixture is not null){fixture.Activate();return;}
            fixture=new Window{Owner=popup,Title="OpsDock | Проверка фокуса",Width=320,Height=160,
                Content=new TextBlock{Text="Перенесите это окно на другой монитор или сверните его.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(16)}};
            fixture.Closed+=(_,_)=>fixture=null;fixture.Show();
        });
        Action("Вывести своё тестовое окно вперёд",Cmd.OwnFocus);
        body.Children.Add(status);popup.Show();
    }
}