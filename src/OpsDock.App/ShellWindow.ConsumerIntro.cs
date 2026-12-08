using System.Windows;
using System.Windows.Media.Animation;
using OpsDock.Core.Agent;
using OpsDock.AgentBridge.Processes;
using OpsDock.Infrastructure;

namespace OpsDock.App;

public partial class ShellWindow
{
    private readonly CancellationTokenSource _consumerIntroLifetime = new();
    private bool _consumerIntroBusy;
    private bool _consumerHomeReady;
    private CommanderStartupLog? _pendingCommanderLog;

    private IAgentController? ConsumerStartupAgent =>
        (System.Windows.Application.Current as App)?.ConsumerAgent;

    private async Task InitializeConsumerIntroAsync()
    {
        Closed += (_, _) => _consumerIntroLifetime.Cancel();
        await EvaluateConsumerIntroAsync(requestStart: false);
    }

    private async void ConsumerStartCommander_Click(object sender, RoutedEventArgs args) =>
        await EvaluateConsumerIntroAsync(requestStart: true);

    private async Task EvaluateConsumerIntroAsync(bool requestStart)
    {
        if (_consumerIntroBusy || _consumerHomeReady) return;
        _consumerIntroBusy = true;
        var token = _consumerIntroLifetime.Token;
        if (requestStart)
        {
            ConsumerStartCommander.IsEnabled = false;
            ShowConsumerIntroStatus("CCommanderStarting");
        }
        try
        {
            if (ConsumerStartupAgent is not { } agent)
            {
                ShowConsumerIntroStatus("CCommanderUnavailable");
                return;
            }

            var status = await agent.GetStatusAsync(token);
            token.ThrowIfCancellationRequested();
            if (requestStart && (status == AgentStatus.Stopped || _pendingCommanderLog is not null))
            {
                var readiness = await StartAndObserveCommanderAsync(agent, status == AgentStatus.Stopped, token);
                if (readiness == AgentStatus.Running)
                    RevealConsumerHome(animate: true);
                else
                {
                    ConsumerVerifyCode.Text = string.Empty;
                    ConsumerIntroVerifyPanel.Visibility = Visibility.Collapsed;
                    ConsumerIntroStartPanel.Visibility = Visibility.Visible;
                    ShowConsumerIntroStatus(readiness == AgentStatus.Stopped ? "CCommanderFailed" : "CVerifyTimeout");
                }
                return;
            }

            if (status == AgentStatus.Starting)
            {
                ShowConsumerIntroStatus("CCommanderStarting");
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(12));
                try
                {
                    while (status == AgentStatus.Starting)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(850), deadline.Token);
                        status = await agent.GetStatusAsync(deadline.Token);
                    }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    ShowConsumerIntroStatus("CCommanderUnavailable");
                    return;
                }
            }

            token.ThrowIfCancellationRequested();
            switch (status)
            {
                case AgentStatus.Running: RevealConsumerHome(animate: requestStart); break;
                case AgentStatus.Faulted: ShowConsumerIntroStatus("CCommanderStalled"); break;
                case AgentStatus.Unknown:
                case AgentStatus.Stopping: ShowConsumerIntroStatus("CCommanderUnavailable"); break;
                default: ShowConsumerIntroStatus(requestStart ? "CCommanderFailed" : null); break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) when (!token.IsCancellationRequested) { ShowConsumerIntroStatus("CCommanderUnavailable"); }
        finally
        {
            _consumerIntroBusy = false;
            if (!_consumerHomeReady && !token.IsCancellationRequested)
            {
                ConsumerStartCommander.Visibility = Visibility.Visible;
                ConsumerStartCommander.IsEnabled = true;
            }
        }
    }

    private async Task<AgentStatus> StartAndObserveCommanderAsync(IAgentController agent, bool start, CancellationToken token)
    {
        var log = start ? new CommanderStartupLog(AppPaths.AgentLogPath) :
            _pendingCommanderLog ?? throw new InvalidOperationException("No unconfirmed launch");
        _pendingCommanderLog = log;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(6));
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var launch = start ? agent.StartAsync(limit.Token) : null;
        bool browserShown = false;
        try
        {
            while (true)
            {
                limit.Token.ThrowIfCancellationRequested();
                var step = log.Read();
                switch (step.Phase)
                {
                    case CommanderStartupPhase.Ready:
                        if (await agent.GetStatusAsync(limit.Token) == AgentStatus.Running)
                        {
                            _pendingCommanderLog = null;
                            return AgentStatus.Running;
                        }
                        break;
                    case CommanderStartupPhase.Exited:
                        _pendingCommanderLog = null;
                        return AgentStatus.Stopped;
                    case CommanderStartupPhase.NeedsBrowser:
                        if (!browserShown && step.PairingCode is not null)
                        {
                            browserShown = true;
                            ConsumerIntroStartPanel.Visibility = Visibility.Hidden;
                            ConsumerIntroVerifyPanel.Visibility = Visibility.Visible;
                            FadeConsumerLayer(ConsumerIntroVerifyPanel, 0, 1, 260);
                        }
                        if (browserShown) ConsumerVerifyCode.Text = step.PairingCode ?? string.Empty;
                        break;
                }
                if (launch is { IsCompleted: true })
                {
                    var launched = await launch;
                    if (!launched.IsSuccess && launched.Status is AgentStatus.Faulted or AgentStatus.Stopped or AgentStatus.Unknown)
                    {
                        if (launched.Status == AgentStatus.Stopped) _pendingCommanderLog = null;
                        return launched.Status;
                    }
                }
                if (!browserShown && step.Phase == CommanderStartupPhase.Waiting &&
                    elapsed.Elapsed > TimeSpan.FromSeconds(35)) return AgentStatus.Unknown;

                await Task.Delay(TimeSpan.FromMilliseconds(500), limit.Token);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return AgentStatus.Unknown;
        }
        finally
        {
            limit.Cancel();
            // The verification code is UI-only, never sent to the assistant or copied into our notes.
            ConsumerVerifyCode.Text = string.Empty;
            if (launch is not null)
                _ = launch.ContinueWith(task => _ = task.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private static bool ConsumerMayFade() => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    private static void FadeConsumerLayer(FrameworkElement layer, double from, double to, int milliseconds)
    {
        if (!ConsumerMayFade()) return;
        layer.BeginAnimation(OpacityProperty, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            FillBehavior = FillBehavior.Stop
        });
    }

    private void ShowConsumerIntroStatus(string? message)
    {
        ConsumerCommanderStatus.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        if (message is not null) ConsumerCommanderStatus.SetResourceReference(
            System.Windows.Controls.TextBlock.TextProperty, message);
    }

    private void RevealConsumerHome(bool animate)
    {
        if (_consumerHomeReady) return;
        _consumerHomeReady = true;
        ConsumerIntro.IsHitTestVisible = false;
        ConsumerStartCommander.IsEnabled = false;
        ConsumerHome.Visibility = Visibility.Visible;
        RefreshConsumerAtmosphere(Services.ConsumerAppearance.Read().LiveBackground);
        if (!animate || !IsVisible || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
        {
            ConsumerIntro.Visibility = Visibility.Collapsed;
            return;
        }
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(320))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            FillBehavior = FillBehavior.Stop
        };
        fade.Completed += (_, _) =>
        {
            ConsumerIntro.Visibility = Visibility.Collapsed;
            ConsumerShowButton.Focus();
        };
        ConsumerIntro.BeginAnimation(OpacityProperty, fade);
    }
}