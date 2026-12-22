using System.Text;
using System.Windows;
using System.Windows.Controls;
using OpsDock.LaunchOnly;
namespace OpsDock.LaunchOnly.Windows;

// Visible local-only QA UI. No external listener, no real browser launcher. Explicit grant selection is a local button click.
internal static class Program
{
    [STAThread] private static void Main()
    {
        var app = new Application();
        var fake = new FakeLauncher();
        using var grant = new LaunchGrant(fake);
        var broker = new LaunchToolBroker(grant);
        Caller? caller = null;
        var root = new StackPanel { Margin = new Thickness(24) };
        var heading = new TextBlock { Text = "OpsDock — открыть сайт (QA)", FontSize = 23, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,0,0,10) };
        var info = new TextBlock { Text = "Только симуляция. Браузер и другие окна не будут открываться, экран недоступен. Разрешение одноразовое, на 2 минуты.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,12) };
        var target = new ComboBox { ItemsSource = new[] { LaunchContract.Youtube, LaunchContract.Yandex }, SelectedIndex = 0, Margin = new Thickness(0,0,0,10) };
        var status = new TextBlock { Text="Не подготовлено", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,10,0,0) };
        var arm = new Button { Content = "Разрешить один запуск", Margin = new Thickness(0,0,0,8), Padding = new Thickness(10) };
        var simulate = new Button { Content = "Симулировать запрос ИИ", IsEnabled = false, Margin = new Thickness(0,0,0,8), Padding = new Thickness(10) };
        var stop = new Button { Content = "Стоп", Padding = new Thickness(10) };
        var win = new Window { Title="OpsDock launch-only QA", Width=490, Height=370, Content=root, WindowStartupLocation=WindowStartupLocation.CenterScreen, ResizeMode=ResizeMode.CanMinimize };
        byte[] empty = Encoding.UTF8.GetBytes("{}");
        arm.Click += (_,_) => { grant.LocalStop(); caller = grant.LocalArm("local-synthetic-fixture", (string)target.SelectedItem); simulate.IsEnabled = true; target.IsEnabled = false; arm.IsEnabled = false; status.Text="Подготовлено: " + target.SelectedItem; };
        simulate.Click += async (_,_) =>
        {
            if (caller is not { } c) return;
            simulate.IsEnabled=false;
            var start=(LaunchReply)await broker.CallAsync(c,"semantic_start",empty);
            if(!start.Ok){status.Text="Запуск отклонён";return;}
            string chosen = (string)target.SelectedItem;
            var command=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {url=chosen});
            var answer=(LaunchReply)await broker.CallAsync(c,LaunchContract.ToolName,command);
            if (caller == c) status.Text = $"Симуляция: {answer.Status}. Вызовов макета: {fake.Count}. Страница не открыта.";
        };
        stop.Click += (_,_) => { grant.LocalStop(); caller=null; simulate.IsEnabled=false; target.IsEnabled=true; arm.IsEnabled=true; status.Text="Остановлено. Новая подготовка только локально."; };
        win.Closed += (_,_) => grant.LocalStop();
        foreach(var element in new UIElement[]{heading,info,target,arm,simulate,stop,status})root.Children.Add(element);
        app.Run(win);
    }
    private sealed class FakeLauncher : IUriLauncher
    {
        public int Count { get; private set; }
        public Task<bool> OpenAsync(Uri uri, CancellationToken stop) { stop.ThrowIfCancellationRequested(); Count++; return Task.FromResult(true); }
    }
}
