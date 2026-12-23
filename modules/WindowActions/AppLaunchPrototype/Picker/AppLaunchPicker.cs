using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using OpsDock.AppLaunchPrototype.Windows;
namespace OpsDock.AppLaunchPrototype.Picker;

// Independent local-only UI widget, host wires the callback to its authenticated
// session/epoch and persistent device arm. No network or app launch in picker.
public sealed class AppLaunchPicker:UserControl
{
    private readonly ILocalAppInventory catalog;
    private readonly Func<string,CancellationToken,Task<AppStatus>> prepare;
    private readonly Action stop;
    private readonly TextBox search=new(){MinHeight=36};
    private readonly ListBox list=new(){MinHeight=90,MaxHeight=260};
    private readonly Button load=new(){Content="Обновить список"};
    private readonly Button arm=new(){Content="Подготовить запуск",IsEnabled=false};
    private readonly Button cancel=new(){Content="Стоп",IsEnabled=false};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Text="Выбери одно установленное приложение."};
    private IReadOnlyList<AppChoice> choices=[];
    private CancellationTokenSource? active;
    public AppLaunchPicker(ILocalAppInventory catalog,Func<string,CancellationToken,Task<AppStatus>> prepare,Action stop)
    {
        this.catalog=catalog;this.prepare=prepare;this.stop=stop;
        var panel=new StackPanel{Margin=new Thickness(0,8,0,4)};
        AutomationProperties.SetName(search,"Поиск по названию приложения");
        AutomationProperties.SetName(list,"Доступные приложения");
        search.Margin=new Thickness(0,4,0,6);list.Margin=new Thickness(0,6,0,8);
        status.Margin=new Thickness(0,8,0,0);
        status.SetResourceReference(TextBlock.ForegroundProperty,"SecondaryTextBrush");
        panel.Children.Add(new TextBlock{Text="Открыть приложение один раз",FontWeight=FontWeights.SemiBold});
        panel.Children.Add(new TextBlock{Text="Поиск по названию"});
        panel.Children.Add(search);panel.Children.Add(load);panel.Children.Add(list);
        panel.Children.Add(arm);panel.Children.Add(cancel);panel.Children.Add(status);Content=panel;
        list.SelectionChanged+=(_,_)=>arm.IsEnabled=active is null&&list.SelectedItem is ChoiceRow;
        search.TextChanged+=(_,_)=>Filter();
        load.Click+=(_,_)=>Refresh();
        arm.Click+=async(_,_)=>await ArmAsync();
        cancel.Click+=(_,_)=>Revoke();
        Unloaded+=(_,_)=>Revoke();
    }
    private sealed record ChoiceRow(AppChoice Choice){public override string ToString()=>Choice.Name+"\n"+Choice.LocalDetail;}
    private void Filter(){
        var q=search.Text.Trim();
        list.ItemsSource=choices.Where(c=>c.Name.Contains(q,StringComparison.CurrentCultureIgnoreCase)).Select(c=>new ChoiceRow(c)).ToArray();
        arm.IsEnabled=active is null&&list.SelectedItem is ChoiceRow;
    }
    private void Refresh(){
        if(active is not null)return;
        try{choices=catalog.RefreshLocal();Filter();status.Text=choices.Count==0?"Поддерживаемые приложения не найдены.":"Выбери приложение и нажми «Подготовить запуск».";}
        catch{choices=[];Filter();status.Text="Не удалось прочитать список приложений.";}
    }
    private async Task ArmAsync(){
        if(active is not null||list.SelectedItem is not ChoiceRow row)return;
        var current=new CancellationTokenSource();active=current;
        load.IsEnabled=search.IsEnabled=list.IsEnabled=arm.IsEnabled=false;cancel.IsEnabled=true;
        status.Text="Проверяю выбранное приложение…";
        try{
            var result=await prepare(row.Choice.CatalogId,current.Token);
            if(!ReferenceEquals(active,current)||current.IsCancellationRequested)return;
            if(result.State!="armed"){Revoke();status.Text="Не удалось подготовить запуск.";return;}
            status.Text="Готово: "+result.AppName+". Попроси ChatGPT открыть это приложение. Доступ к новому окну не предоставляется.";
        }catch{if(ReferenceEquals(active,current)){Revoke();status.Text="Подготовка не удалась.";}}
    }
    public void ShowEnded(){ResetUi();status.Text="Сеанс завершён.";}
    private void ResetUi(){
        var old=active;active=null;old?.Cancel();old?.Dispose();
        load.IsEnabled=search.IsEnabled=list.IsEnabled=true;cancel.IsEnabled=false;arm.IsEnabled=list.SelectedItem is ChoiceRow;
    }
    private void Revoke(){if(active is not null){ResetUi();stop();status.Text="Сеанс остановлен.";}}
}
