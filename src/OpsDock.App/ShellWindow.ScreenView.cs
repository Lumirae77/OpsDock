using System.Windows;

namespace OpsDock.App;

public partial class ShellWindow
{
    internal void ShowWindowsActions() => OpenWindowsActions(this);

    private void WindowsActions_Click(object sender, RoutedEventArgs e) => ShowWindowsActions();

    private void ScreenView_Click(object sender, RoutedEventArgs e) => ShowScreenView();

    internal void ShowScreenView()
    {
        // All control surfaces belong to the shell. A modal viewer prevents opening
        // one during a share. Existing consent dialogs must finish before entry.
        if (OwnedWindows.Count != 0)
        {
            System.Windows.MessageBox.Show(this, "Сначала закройте открытые панели OpsDock.",
                "Показ экрана", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (System.Windows.Application.Current is not App app) return;
        if (!app.TryPausePultForScreenView())
        {
            System.Windows.MessageBox.Show(this, "Сначала завершите текущую команду или сеанс «Пульта ПК».",
                "Показ экрана", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try { new ScreenViewWindow { Owner = this }.ShowDialog(); }
        finally { app.ResumePultAfterScreenView(); RefreshConsumerShows(); }
    }
}
