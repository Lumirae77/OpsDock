using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpsDock.ScreenView;
using OpsDock.ScreenView.Capture;
using OpsDock.WindowsShell.Desktop;

namespace OpsDock.App;

public partial class ScreenViewWindow : Window
{
    private const int StopHotkey = 0x4F53;
    private readonly DesktopShell desktop = new(() => 0);
    // Sample at up to 2 Hz; ViewSession keeps only the latest changed frame in memory.
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private HwndSource? source;
    private CaptureSelection? selection;
    private ViewSession? session;
    private CancellationTokenSource? reads;
    private WriteableBitmap? bitmap;
    private bool watchingSession, hotkey, sampling, closed;
    private long revision;
    private long consumerShareStarted;
    private readonly DispatcherTimer bridgeStatusTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private System.Windows.Media.Animation.DoubleAnimation? verificationFade;
    private readonly CancellationTokenSource checkLifetime = new();

    public ScreenViewWindow()
    {
        InitializeComponent();
#if OPSDOCK_VIDEO_TRIAL
        timer.Interval = TimeSpan.FromMilliseconds(270);
#endif
        if (ConsumerBuild.Enabled)
        {
            ShowInTaskbar = false;
            ShowActivated = true;
            Title = $"OpsDock | {T("Показ экрана", "Screen sharing")}";
            ScreenHeading.Text = T("Показ экрана", "Screen sharing");
            ViewStatus.Text = T("Источник не выбран.", "No source selected.");
            ScreenEmptyText.Text = T("Здесь появится предпросмотр", "The preview will appear here");
            PickInstructions.Text = T("Выбери источник в панели Windows. Ассистент увидит только то, что ты разрешишь показать.",
                "Select a source in the Windows picker. Your assistant sees only what you agree to share.");
            Pick.Content = T("Выбрать источник", "Select source");
            StopButton.Content = T("Остановить показ", "Stop sharing");
            AllowWindowControl.Content = T("Разрешить управление ПК", "Allow PC control");
            AllowWindowControl.ToolTip = T("Показ передаёт только изображение. Отдельный канал управления ещё не подключён.",
                "Screen sharing sends images only. The separate control channel is not connected yet.");
            AllowWindowControl.Visibility = Visibility.Visible;
            if (BoundWindowControlAvailable)
            {
                AllowWindowControl.IsEnabled = false;
                AllowWindowControl.ToolTip = T("Проверка одного клика только в выбранном окне браузера.",
                    "Control only the browser window you explicitly select. Stop revokes access.");
            }
#if OPSDOCK_VIDEO_TRIAL
            Pick.Content = T("Тест видео", "Video test");
            AllowWindowControl.Visibility = Visibility.Collapsed;
#endif
            Start.Visibility = ShareWithAssistant.Visibility = FrameNow.Visibility = Receiver.Visibility =
                CheckRelay.Visibility = Visibility.Collapsed;
            RelayStatus.Text = "";
            Services.ConsumerDialogs.ApplySurface(this, ScreenBackdrop, ScreenGlassCard, ScreenReflection);
            ScreenHeaderSlot.Children.Remove(ScreenLegacyHeader);
            var heading = Services.ConsumerDialogs.Header(ScreenHeading.Text, PickInstructions.Text, "\uE7F4");
            System.Windows.Automation.AutomationProperties.SetAutomationId(heading, "ConsumerScreenHeading");
            ScreenHeaderSlot.Children.Add(heading);
            ScreenActions.Margin = new Thickness(0,0,0,12);
            ScreenPreviewCard.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "PanelRaisedBackgroundBrush");
            ScreenPreviewCard.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "ConsumerEdgeBrush");
            LegacyScreenFooter.Visibility = Visibility.Collapsed;
            ScreenBridgeConsoleControls.Visibility = Visibility.Visible;
            UpdateScreenBridgeStatus();
            bridgeStatusTimer.Tick += (_, _) => UpdateScreenBridgeStatus();
            Loaded += (_, _) => { Pick.Focus(); bridgeStatusTimer.Start(); };
            Closed += (_, _) => bridgeStatusTimer.Stop();
        }
        else if (ScreenBridgePreview.Offered)
        {
            ShareWithAssistant.Visibility = Visibility.Visible;
            RelayStatus.Text = "Ассистент не подключён. Показ выбранного источника требует отдельного разрешения.";
        }

        SourceInitialized += (_, _) =>
        {
            source = (HwndSource)PresentationSource.FromVisual(this);
            source.AddHook(WindowMessage);
            watchingSession = WTSRegisterSessionNotification(source.Handle, 0);
        };
        timer.Tick += async (_, _) => await SampleAsync();
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) StopView("hidden");
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible && session != null) StopView("hidden");
        };
        Closing += (_, _) =>
        {
            // The first closing attempt can be intercepted for the UI fade.
            // Revoke capture and clear the buffer then, not when the effect ends.
            if (closed) return;
            closed = true;
            checkLifetime.Cancel();
            checkLifetime.Dispose();
            StopView("window_closed");
            if (source != null)
            {
                if (watchingSession) WTSUnRegisterSessionNotification(source.Handle);
                source.RemoveHook(WindowMessage);
            }
        };
    }

    private static string T(string ru, string en) => ConsumerBuild.Enabled ? Services.ConsumerAppearance.Tr(ru, en) : ru;

    private static string F(string ru, string en, params object[] args) =>
        ConsumerBuild.Enabled ? Services.ConsumerAppearance.Format(ru, en, args) :
            string.Format(System.Globalization.CultureInfo.CurrentCulture, ru, args);

    private nint WindowMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == 0x0312 && (int)wParam == StopHotkey)
        {
            StopView("hotkey");
            handled = true;
        }
        if (msg == 0x0312 && (int)wParam == ConfirmClickHotkey)
        {
            ApproveBoundClick();
            handled = true;
        }
        // Console/remote disconnect, logoff and workstation lock revoke selection.
        if (msg == 0x02B1 && (int)wParam is 2 or 4 or 6 or 7) StopView("desktop_locked");
        if (msg == 0x0218 && (int)wParam == 4) StopView("suspend");
        return 0;
    }

    private async void Pick_Click(object sender, RoutedEventArgs e)
    {
#if OPSDOCK_VIDEO_TRIAL
        await PickVideoFixtureAsync();
        return;
#else
        if (session != null || source == null) return;
        StopView("replace");
        Pick.IsEnabled = false;
        try
        {
            CaptureSelection? picked;
            bool optimized = ConsumerBuild.Enabled && Services.ConsumerAppearance.Read().OptimizedCapture;
            if (BoundWindowControlAvailable)
            {
                bool other = false;
                var browser = BoundScreenControl.Choose(this, openWindowsPicker: () => other = true);
                if (closed || !desktop.DefaultDesktop) return;
                if (browser is { Window: var target })
                {
                    controlSource = target;
                    picked = BoundWindowCapture.OpenAfterConsent(target.Identity,
                        () => !closed && ReferenceEquals(controlSource, target) && target.IsCurrent(), optimized);
                }
                else if (other) picked = await WindowCapture.PickAsync(source.Handle, optimized);
                else return;
            }
            else picked = await WindowCapture.PickAsync(source.Handle, optimized);
            if (closed || !desktop.DefaultDesktop) { picked?.Dispose(); return; }
            selection = picked;
            if (picked == null) { ViewStatus.Text = T("Выбор отменён.", "Selection cancelled."); return; }
            picked.Closed += TargetClosed;
            if (picked.IsClosed) { StopView("target_closed"); return; }
            Start.IsEnabled = true;
            ViewStatus.Text = F("Выбрано: {0}", "Selected: {0}", picked.DisplayName);
            if (ConsumerBuild.Enabled)
            {
                if (!ConfirmShare(picked))
                {
                    StopView("user");
                    return;
                }
                await BeginCaptureAsync();
                await ShareSelectedAsync(alreadyConfirmed: true);
            }
        }
        catch (Exception ex) { ViewStatus.Text = F("Windows не открыла выбор источника ({0:X8}).", "Windows could not open the source picker ({0:X8}).", ex.HResult); }
        finally { Pick.IsEnabled = !closed && session is null; }
#endif
    }

    private void TargetClosed(object? sender, EventArgs e)
    {
        if (sender != Volatile.Read(ref selection)) return;
#if OPSDOCK_VIDEO_TRIAL
        Volatile.Read(ref video)?.Stop();
#endif
        Volatile.Read(ref session)?.Stop("target_closed");
        Dispatcher.InvokeAsync(() => { if (sender == selection) StopView("target_closed"); });
    }

    private async void Start_Click(object sender, RoutedEventArgs e) => await BeginCaptureAsync();

    private async Task BeginCaptureAsync()
    {
        if (selection is not { IsClosed: false } || session != null || source == null) return;
        if (!watchingSession || !desktop.DefaultDesktop) { StopView("desktop_locked"); return; }
        // MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT; VK_F10.
        hotkey = RegisterHotKey(source.Handle, StopHotkey, 0x4006, 0x79);
        if (!hotkey) { StopView("hotkey_unavailable"); return; }
        try
        {
            var current = new ViewSession(TimeSpan.FromMinutes(10));
            session = current;
            (System.Windows.Application.Current as App)?.ConsumerShareState(Services.ConsumerIconState.Starting);
            current.Stopped += reason => Dispatcher.InvokeAsync(() =>
            {
                if (session == current) StopView(reason);
            });
            reads = new CancellationTokenSource();
            Start.IsEnabled = Pick.IsEnabled = false;
            AllowWindowControl.IsEnabled = BoundWindowControlAvailable && controlSource is not null;
            StopButton.IsEnabled = Receiver.IsEnabled = true;
            ShareWithAssistant.IsEnabled = ScreenBridgePreview.Offered;
            Title = T("Идёт показ · Ctrl+Shift+F10 — Стоп", "Sharing · Ctrl+Shift+F10 to stop");
            ViewStatus.Text = T("Идёт показ · ожидание первого кадра · Ctrl+Shift+F10 — Стоп",
                "Sharing · waiting for the first frame · Ctrl+Shift+F10 to stop");
            revision = 0;
            timer.Start();
            await SampleAsync();
        }
        catch (Exception) { StopView("capture_failed"); }
    }

    private Task PrepareControlOverviewAsync(ViewSession owner, CancellationToken token)
    {
        if (Volatile.Read(ref proofTarget) is null || Dispatcher.HasShutdownStarted)
            return Task.CompletedTask;
        return Dispatcher.InvokeAsync(async () =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMilliseconds(2000));
            try
            {
                while (sampling && session == owner && owner.Active)
                    await Task.Delay(20, deadline.Token);
                if (deadline.IsCancellationRequested || session != owner || !owner.Active ||
                    proofTarget is null || proofPending is not null)
                    return;
                // A failed refresh can still show the last image, but cannot reuse its input proof.
                RevokeClickOffer();
                RevokeTypingOffer();
                await SampleAsync(refreshForControl: true, request: deadline.Token);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
        }, DispatcherPriority.Normal, token).Task.Unwrap();
    }

    internal static async Task<CapturePoll> RefreshControlPixelsAsync(
        Func<CancellationToken, Task<CapturePoll>> primary,
        Func<CancellationToken, Task<CapturePoll>> sameWindowSnapshot, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var sample = await primary(token);
        if (token.IsCancellationRequested)
        {
            if (sample.Pixels is { } pixels) CryptographicOperations.ZeroMemory(pixels.Bgra);
            token.ThrowIfCancellationRequested();
        }
        if (!sample.Unchanged || sample.Pixels is not null) return sample;
        var fallback = await sameWindowSnapshot(token);
        // Failing to get a new image must not clear the existing read-only picture.
        return fallback.Pixels is null ? sample : fallback;
    }

    private async Task SampleAsync(bool refreshForControl = false, CancellationToken request = default)
    {
        if (sampling || session is not { Active: true } current || selection is not { } target || reads == null) return;
        using var requestLifetime = refreshForControl
            ? CancellationTokenSource.CreateLinkedTokenSource(reads.Token, request) : null;
        var token = requestLifetime?.Token ?? reads.Token;
        sampling = true;
        FrameNow.IsEnabled = false;
        try
        {
            if (!desktop.DefaultDesktop) { StopView("desktop_locked"); return; }
            var boundTarget = proofTarget;
            var before = boundTarget is null ? null : BoundScreenClick.TrySnapshot(boundTarget);
            if (refreshForControl && before is null) return;
            var sample = refreshForControl
                ? await RefreshControlPixelsAsync(target.PollFreshAsync,
                    fallbackToken => ReferenceEquals(proofTarget, boundTarget) && session == current &&
                        current.Active && desktop.DefaultDesktop && boundTarget?.IsCurrent() == true
                        ? target.PollFirstFrameOfSameWindowAsync(fallbackToken)
                        : Task.FromResult(new CapturePoll(null, Unchanged: true)), token)
                : await target.PollAsync(token);
            var frame = sample.Pixels;
            if (refreshForControl && request.IsCancellationRequested)
            {
                if (frame is not null) CryptographicOperations.ZeroMemory(frame.Bgra);
                return;
            }
            if (current != session || !current.Active || target.IsClosed || token.IsCancellationRequested || !desktop.DefaultDesktop)
            {
                if (frame != null) CryptographicOperations.ZeroMemory(frame.Bgra);
                if (current == session) StopView(current.StopReason ?? (target.IsClosed ? "target_closed" : "desktop_locked"));
                return;
            }
            if (typingOffer is { } offer)
            {
                var oldGeometry = offer.Witness.Snapshot.Geometry;
                if (before?.Geometry != oldGeometry || !offer.Witness.ActiveInTime ||
                    !offer.Field.Holds(oldGeometry, offer.Field.X, offer.Field.Y))
                    RevokeTypingOffer();
            }
#if OPSDOCK_VIDEO_TRIAL
            if (video is not { } videoCurrent || videoTarget?.HasCaptionPrefix(VideoFixtureTitle) != true)
            {
                if (frame != null) CryptographicOperations.ZeroMemory(frame.Bgra);
                StopView("target_closed");
                return;
            }
            if (sample.Unchanged) videoCurrent.ObserveUnchanged();
            else if (frame != null) videoCurrent.Sample(frame.Width, frame.Height, frame.Bgra);
            else videoCurrent.Clear();
#endif
            if (sample.Unchanged) return;
            if (frame == null)
            {
                RevokeClickOffer();
                RevokeTypingOffer();
                current.ClearFrame();
                ClearPreview();
                ViewStatus.Text = T("Показ включён · Windows не отдала кадр · Ctrl+Shift+F10 — Стоп", "Sharing · Windows did not return a frame · Ctrl+Shift+F10 to stop");
                return;
            }
            if (current.Publish(frame.Width, frame.Height, frame.Bgra, refreshFullFrame: before is not null && (refreshControlFrame || refreshForControl)))
            {
                RevokeClickOffer();
                current.WithLatest(Display);
                if (before is not null && boundTarget is not null && ReferenceEquals(proofTarget, boundTarget))
                {
                    current.WithLatest((version, _, _, _) =>
                    {
                        proofWitness = BoundScreenClick.TryFreeze(boundTarget, before, frame, version);
                        TraceControlQa(proofWitness is null ? "capture-not-certified" : "capture-certified", version);
                        if (proofWitness is not null) refreshControlFrame = false;
                    });
                }
            }
            ViewStatus.Text = F("Идёт показ · кадр {0} · {1} · Ctrl+Shift+F10: стоп",
                "Sharing · frame {0} · {1} · Ctrl+Shift+F10 to stop", revision, target.DisplayName);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || target.IsClosed) { }
        catch (Exception) { if (session == current) StopView("capture_failed"); }
        finally
        {
            sampling = false;
            FrameNow.IsEnabled = session?.Active == true;
        }
    }

    private void Display(long version, int width, int height, ReadOnlyMemory<byte> data)
    {
        if (!MemoryMarshal.TryGetArray(data, out var array) || array.Array == null) throw new InvalidDataException();
        if (bitmap == null || bitmap.PixelWidth != width || bitmap.PixelHeight != height)
        {
            ClearPreview();
            bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            Preview.Source = bitmap;
        }
        bitmap.WritePixels(new Int32Rect(0, 0, width, height), array.Array, checked(width * 4), array.Offset);
        revision = version;
    }

    private unsafe void ClearPreview()
    {
        if (bitmap == null) return;
        bitmap.Lock();
        try
        {
            new Span<byte>((void*)bitmap.BackBuffer, checked(bitmap.BackBufferStride * bitmap.PixelHeight)).Clear();
            bitmap.AddDirtyRect(new Int32Rect(0, 0, bitmap.PixelWidth, bitmap.PixelHeight));
        }
        finally { bitmap.Unlock(); }
        Preview.Source = null;
        bitmap = null;
    }

    private async void FrameNow_Click(object sender, RoutedEventArgs e) => await SampleAsync();
    private void Stop_Click(object sender, RoutedEventArgs e) => StopView("user");

    private void Receiver_Click(object sender, RoutedEventArgs e)
    {
        if (session is not { Active: true } current || !desktop.DefaultDesktop) return;
        Receiver.IsEnabled = ShareWithAssistant.IsEnabled = false;
        try
        {
            using var child = current.LaunchReceiver(Path.Combine(AppContext.BaseDirectory, "Receiver", "OpsDock.ScreenReceiver.exe"));
        }
        catch (Exception) { StopView("receiver_launch_failed"); }
    }

    private async void ShareWithAssistant_Click(object sender, RoutedEventArgs e) => await ShareSelectedAsync(alreadyConfirmed: false);

    private bool ConfirmShare(CaptureSelection target)
    {
        string heading = T("Разрешение на просмотр", "Confirm sharing");
        string text = F("Показать ассистенту «{0}»? Выбранный монитор виден целиком. Управление ПК не включится.",
            "Share “{0}” with your assistant? A selected monitor is shared in full. This does not enable PC control.", target.DisplayName);
        return ConsumerBuild.Enabled ? Services.ConsumerDialogs.Confirm(this, heading, text, T("Показать","Share"))
            : System.Windows.MessageBox.Show(this, text, heading, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
                == MessageBoxResult.Yes;
    }

    private async Task ShareSelectedAsync(bool alreadyConfirmed)
    {
        if (session is not { Active: true } current || selection is not { IsClosed: false } target ||
            reads is null || !desktop.DefaultDesktop) return;
        if ((!alreadyConfirmed && !ConfirmShare(target)) || session != current || selection != target ||
            target.IsClosed || reads is null || !desktop.DefaultDesktop) return;
        var token = reads.Token;
        Receiver.IsEnabled = ShareWithAssistant.IsEnabled = false;
        ScreenBridgePreview bridge;
        try { bridge = await Task.Run(ScreenBridgePreview.Load, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch
        {
            if (session == current)
            {
                if (ConsumerBuild.Enabled)
                {
                    StopView("assistant_bridge_failed");
                    RelayStatus.Text = T("Не удалось подключить показ. Проверь, что установлены все компоненты OpsDock и Node.js.", "Could not connect screen sharing. Check your OpsDock and Node.js installation.");
                }
                else
                {
                    RelayStatus.Text = "Проверка отдельного моста не прошла. Экран не передавался.";
                    Receiver.IsEnabled = ShareWithAssistant.IsEnabled = true;
                }
            }
            return;
        }
        if (session != current || selection != target || target.IsClosed || token.IsCancellationRequested ||
            !desktop.DefaultDesktop) return;
        Receiver.IsEnabled = ShareWithAssistant.IsEnabled = false;
        try
        {
            await bridge.RunShareAsync(current, token, reused =>
            {
                if (ConsumerBuild.Enabled) consumerShareStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                (System.Windows.Application.Current as App)?.ConsumerShareState(Services.ConsumerIconState.Sharing);
                if (ConsumerBuild.Enabled) UpdateScreenBridgeStatus();
                else RelayStatus.Text = T("Разрешение действует только на выбранный источник.", "Permission is limited to the selected source.");
#if OPSDOCK_VIDEO_TRIAL
            }, null, BuildVideoResponse);
#else
            }, ControlDeliveryForSource(controlSource is not null, () => Volatile.Read(ref proofTarget) is not null, version => OnFullFrameDelivered(current, version)),
                refreshOverview: controlSource is null ? null : request => PrepareControlOverviewAsync(current, request));
#endif
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch
        {
            if (session == current) StopView("assistant_bridge_failed");
        }
        finally { if (session == current) StopView("assistant_bridge_closed"); }
    }

    private void ScreenBridgeConsoleToggle_Click(object sender, RoutedEventArgs e)
    {
        ScreenBridgeConsolePanel.Visibility = ScreenBridgeConsolePanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed : Visibility.Visible;
        UpdateScreenBridgeStatus();
    }

    private void UpdateScreenBridgeStatus()
    {
        if (!ConsumerBuild.Enabled || closed) return;
        RenderScreenBridgeStatus(ScreenBridgePreview.GetConsoleStatus(),
            session is { Active: true } && reads is { IsCancellationRequested: false });
    }

    internal void RenderScreenBridgeStatus(ScreenBridgeConsoleStatus status, bool sharing)
    {
        bool console = ScreenBridgeConsolePanel.Visibility == Visibility.Visible;
        ScreenBridgeConsoleToggle.Content = console
            ? T("Скрыть консоль", "Hide console") : T("Показать консоль", "Show console");
        if (console)
        {
            var text = status.Lines.Count == 0 ? T("Консоль показа ожидает запуска.", "Screen sharing console is idle.")
                : string.Join(Environment.NewLine, status.Lines);
            if (ScreenBridgeConsoleText.Text != text) ScreenBridgeConsoleText.Text = text;
        }

        bool verify = sharing && status.Phase == ScreenBridgeConsolePhase.AwaitingBrowser;
        if (verify)
        {
            var code = status.VerificationCode;
            ScreenBridgeVerifyCode.Text = code ?? "";
            ScreenBridgeVerifyCode.Visibility = code is null ? Visibility.Collapsed : Visibility.Visible;
            if (code is not null)
                ScreenBridgeVerifyInstruction.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "CVerifyInstruction");
            else
                ScreenBridgeVerifyInstruction.Text = T(
                    "Перейди в открывшийся браузер, войди в Desktop Commander и подтверди устройство.",
                    "Go to the browser, sign in to Desktop Commander, and verify this device.");
        }
        else
        {
            ScreenBridgeVerifyCode.Text = "";
            ScreenBridgeVerifyCode.Visibility = Visibility.Collapsed;
        }
        Preview.Visibility = verify ? Visibility.Hidden : Visibility.Visible;
        var visible = verify ? Visibility.Visible : Visibility.Collapsed;
        if (ScreenBridgeVerifyPanel.Visibility != visible)
        {
            ScreenBridgeVerifyPanel.BeginAnimation(OpacityProperty, null);
            ScreenBridgeVerifyPanel.Visibility = visible;
            if (verify && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
            {
                verificationFade ??= new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(190));
                ScreenBridgeVerifyPanel.BeginAnimation(OpacityProperty, verificationFade);
            }
        }
        if (!sharing) return;
        RelayStatus.Text = status.Phase switch
        {
            ScreenBridgeConsolePhase.Starting => T("Подключаем Desktop Commander…", "Connecting Desktop Commander…"),
            ScreenBridgeConsolePhase.AwaitingBrowser => T("Ожидаем подтверждения в браузере.", "Waiting for browser verification."),
            ScreenBridgeConsolePhase.Ready => T("Ассистент видит только выбранный источник.", "The assistant can see only the selected source."),
            _ => RelayStatus.Text
        };
    }

    private async void CheckRelay_Click(object sender, RoutedEventArgs e)
    {
        CheckRelay.IsEnabled = false;
        RelayStatus.Text = "Проверяю локальный канал на тестовых данных · до 20 секунд…";
        try
        {
            int result = await LoopbackFrameCheck.RunAsync(checkLifetime.Token);
            if (!closed) RelayStatus.Text = result == 0
                ? "Локальный канал прошёл проверку. Ассистент не подключён."
                : $"Локальный канал: проверка не прошла ({result}). Экран не передавался.";
        }
        catch (OperationCanceledException) when (closed) { }
        catch
        {
            if (!closed) RelayStatus.Text = "Локальный канал недоступен. Экран не передавался.";
        }
        finally { if (!closed) CheckRelay.IsEnabled = true; }
    }

    private void StopView(string reason)
    {
        timer.Stop();
#if OPSDOCK_VIDEO_TRIAL
        Interlocked.Exchange(ref video, null)?.Stop();
        videoTarget = null;
#endif
        RevokeBoundClick();
        controlSource = null;
        var ending = session;
        session = null;
        if (ending is not null)
            (System.Windows.Application.Current as App)?.ConsumerShareState(
                reason is "assistant_bridge_failed" or "capture_failed" or "channel_failed"
                ? Services.ConsumerIconState.Fault : Services.ConsumerIconState.Waiting);
        if (ending is not null && revision > 0 && consumerShareStarted != 0)
            ConsumerShowStats.Record(System.Diagnostics.Stopwatch.GetElapsedTime(consumerShareStarted));
        consumerShareStarted = 0;
        ScreenBridgeVerifyPanel.Visibility = Visibility.Collapsed;
        Preview.Visibility = Visibility.Visible;
        ScreenBridgeVerifyCode.Text = "";
        ScreenBridgeVerifyCode.Visibility = Visibility.Collapsed;
        ending?.Stop(reason);
        reads?.Cancel();
        reads?.Dispose();
        reads = null;
        if (selection is { } target)
        {
            selection = null;
            target.Closed -= TargetClosed;
            target.Dispose();
        }
        if (hotkey && source != null) UnregisterHotKey(source.Handle, StopHotkey);
        hotkey = false;
        ClearPreview();
        Title = $"OpsDock | {T("Показ экрана", "Screen sharing")}";
        Pick.IsEnabled = !closed;
        AllowWindowControl.IsEnabled = false;
        Start.IsEnabled = StopButton.IsEnabled = Receiver.IsEnabled = ShareWithAssistant.IsEnabled = FrameNow.IsEnabled = false;
        if (ScreenBridgePreview.Offered) RelayStatus.Text = T("Ассистент не видит экран. Новый показ требует разрешения.", "Your assistant cannot see the screen. A new share needs permission.");
        ViewStatus.Text = reason switch
        {
            "replace" => T("Ожидание выбора…", "Waiting for selection…"),
            "target_closed" => T("Показ остановлен · источник закрыт.", "Sharing stopped · source closed."),
            "desktop_locked" or "suspend" => T("Показ остановлен · сеанс Windows недоступен.", "Sharing stopped · the Windows session is unavailable."),
            "timeout" => T("Показ остановлен · истекли 10 минут.", "Sharing stopped · ten minutes elapsed."),
            "receiver_disconnected" or "channel_failed" => T("Показ остановлен · связь с получателем потеряна.", "Sharing stopped · connection with the receiver was lost."),
            "assistant_bridge_failed" => T("Показ остановлен · не удалось запустить отдельный мост.", "Sharing stopped · could not start the bridge."),
            "assistant_bridge_closed" => T("Показ остановлен · отдельный мост закрыт.", "Sharing stopped · the bridge closed."),
            "receiver_launch_failed" or "receiver_connect_failed" => T("Показ остановлен · не удалось подключить локальный получатель.", "Sharing stopped · could not connect a local receiver."),
            "hotkey_unavailable" => T("Запуск отменён · сочетание Ctrl+Shift+F10 занято.", "Could not start · Ctrl+Shift+F10 is in use."),
            "capture_failed" => T("Показ остановлен · Windows не предоставила доступ к источнику.", "Sharing stopped · Windows did not allow access to the source."),
            _ => T("Показ остановлен. Для нового сеанса выберите источник.", "Sharing stopped. Select a source to share again.")
        };
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("wtsapi32.dll")] private static extern bool WTSRegisterSessionNotification(nint hwnd, uint flags);
    [DllImport("wtsapi32.dll")] private static extern bool WTSUnRegisterSessionNotification(nint hwnd);
}
