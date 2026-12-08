#if OPSDOCK_CONSUMER_VALIDATION
using System.IO;
using System.Windows;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using OpsDock.Core.Agent;
using OpsDock.Infrastructure;

namespace OpsDock.App;

public partial class App
{
    private StartupQaAgent? _startupQaAgent;

    private async Task VerifyConsumerIntroAsync(ShellWindow window)
    {
        var start = (Button)window.FindName("ConsumerStartCommander");
        var intro = (FrameworkElement)window.FindName("ConsumerIntro");
        var verify = (FrameworkElement)window.FindName("ConsumerIntroVerifyPanel");
        var code = (TextBlock)window.FindName("ConsumerVerifyCode");
        var home = (FrameworkElement)window.FindName("ConsumerHome");
        await Until(() => start.IsVisible && start.IsEnabled);
        if (!intro.IsVisible || home.IsVisible || verify.IsVisible || _startupQaAgent?.Starts != 0)
            throw new InvalidOperationException("The startup panel did not wait for explicit action.");
        start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, start));
        await Until(() => verify.IsVisible && code.Text == "TEST-0001");
        if (home.IsVisible || _startupQaAgent?.Starts != 1)
            throw new InvalidOperationException("The menu opened before browser confirmation.");
        await Until(() => home.IsVisible && !intro.IsVisible);
        if (code.Text.Length != 0 || _startupQaAgent?.Starts != 1)
            throw new InvalidOperationException("The setup code was not cleared.");
        File.WriteAllText(Path.Combine(AppPaths.DataDirectory, "intro-qa.txt"), "PASS start -> browser verification -> ready -> menu");

        static async Task Until(Func<bool> condition)
        {
            for (int i = 0; i < 100; i++)
            {
                if (condition()) return;
                await Task.Delay(100);
            }
            throw new TimeoutException("Expected visual state not reached.");
        }
    }

    private sealed class StartupQaAgent : IAgentController
    {
        private AgentStatus status = AgentStatus.Stopped;
        public int Starts { get; private set; }
        public Task<AgentStatus> GetStatusAsync(CancellationToken cancellationToken = default) => Task.FromResult(status);
        public async Task<AgentCommandResult> StartAsync(CancellationToken cancellationToken = default)
        {
            Starts++;
            status = AgentStatus.Running; // A process exists before authorization.
            File.AppendAllText(AppPaths.AgentLogPath, """
                ==== [test clock] Remote agent launcher started ====
                1. Verify this device in your browser:
                   https://example.invalid/
                2. Make sure the code matches:
                   TEST-0001
                Device verified

                """);
            await Task.Delay(3600, cancellationToken);
            File.AppendAllText(AppPaths.AgentLogPath, "✅: Device ready:\n");
            return AgentCommandResult.Success(status);
        }
        public Task<AgentCommandResult> StopAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AgentCommandResult> RestartAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
#endif