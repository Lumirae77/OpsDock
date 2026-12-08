
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using OpsDock.ScreenView;
using OpsDock.ScreenView.Capture;
using OpsDock.WindowActions;
using ClickResult = OpsDock.App.BoundScreenCommandPipe.ClickResult;
using ClickRequest = OpsDock.App.BoundScreenCommandPipe.ClickRequest;

namespace OpsDock.App;

public partial class ScreenViewWindow
{
    // Private QA build switch: the normal viewer and its bridge remain read-only.
    private static bool BoundWindowControlAvailable =>
#if OPSDOCK_VIDEO_TRIAL
        false;
#else
        ConsumerBuild.Enabled;
#endif

    private const int ConfirmClickHotkey = 0x4F54;
    private BoundScreenControl.Target? controlSource;
    private BoundScreenControl.Target? proofTarget;
    private bool refreshControlFrame;
    private BoundScreenClick.Witness? proofWitness;
    private BoundScreenCommandPipe? proofPipe;
    private QaScrollBroker? qaScrollBroker;

    private void TryOpenQaScrollBroker(ViewSession owner, BoundScreenClick.Witness witness, CancellationToken token)
    {
        if (!QaScrollBroker.Enabled || qaScrollBroker is not null ||
            pointerSessionGrants?.ForWheel(1)?.Allows(witness.Target.Identity) != true) return;
        try
        {
            qaScrollBroker = new QaScrollBroker(QaScrollBroker.SessionName, witness.Version, witness.Width, witness.Height,
                (x, y, wheel, requestToken) => RequestProofApprovalAsync(owner, witness,
                    new ClickRequest(witness.Id, witness.Version, x, y, wheel), requestToken, scrollGrantRequired: true), token);
        }
        catch (System.IO.IOException) { TraceControlQa("scroll-broker-busy", witness.Version); }
        catch (UnauthorizedAccessException) { TraceControlQa("scroll-broker-unavailable", witness.Version); }
    }

    private void RevokeQaScrollBroker()
    {
        if (qaScrollBroker is { } broker)
        {
            qaScrollBroker = null;
            _ = broker.DisposeAsync();
        }
    }
    private StableTextOffer? typingOffer;
    private sealed record StableTextOffer(BoundScreenCommandPipe Pipe, BoundScreenClick.Witness Witness,
        BoundTextField.Anchor Field);
    private PendingProofClick? proofPending;
    private bool proofHotkey;
    private bool proofConfirming;
    private BoundPointerSessionGrants? pointerSessionGrants;

    private sealed record PendingProofClick(BoundScreenClick.Witness Witness, ClickRequest Request,
        ViewSession Session, CancellationToken Token, TaskCompletionSource<ClickResult> Result, StableTextOffer? Typing = null, nint NavigationFocus = 0);

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hwnd);

    private bool TryFocusBoundWindow(ViewSession owner)
    {
        if (closed || session != owner || !owner.Active ||
            reads is not { IsCancellationRequested: false } ||
            proofTarget is not { } target || !desktop.DefaultDesktop)
            return false;
        return TryHandoffControlFocus(source?.Handle ?? 0, target.Identity.Handle,
            () => target.IsCurrent(), GetForegroundWindow, handle => { _ = SetForegroundWindow(handle); });
    }

    internal static bool TryHandoffControlFocus(nint panel, nint target, Func<bool> targetCurrent,
        Func<nint> readForeground, Action<nint> requestFocus)
    {
        if (target == 0 || !targetCurrent()) return false;
        nint foreground = readForeground();
        if (foreground == target) return true;
        // Transfer focus from our panel after local approval, never from another app.
        if (panel == 0 || foreground != panel) return false;
        requestFocus(target);
        return readForeground() == target && targetCurrent();
    }

    private void AllowWindowControl_Click(object sender, RoutedEventArgs e)
    {
        if (!BoundWindowControlAvailable || closed || source is null || !desktop.DefaultDesktop ||
            session is not { Active: true } owner || selection is not { IsClosed: false } capture ||
            reads is not { IsCancellationRequested: false } currentReads ||
            controlSource is not { } target || !target.IsCurrent())
            return;

        if (proofTarget is not null)
        {
            RevokeBoundClick();
            SetProofNotice(T("Управление отключено, показ продолжается.", "Control is off; sharing continues."));
            return;
        }

        AllowWindowControl.IsEnabled = false;
        try
        {
            var choice = BoundScreenControl.ConfirmExisting(this, target);
            if (choice is null || closed || session != owner || !owner.Active ||
                selection != capture || capture.IsClosed || reads != currentReads ||
                currentReads.IsCancellationRequested || !ReferenceEquals(controlSource, target) ||
                !desktop.DefaultDesktop || !target.IsCurrent())
                return;

            proofHotkey = RegisterHotKey(source.Handle, ConfirmClickHotkey, 0x4006, 0x7A);
            if ((!choice.AllowClicksForThisShare || !choice.AllowScrollForThisShare) && !proofHotkey)
            {
                SetProofNotice(T("Не удалось зарегистрировать Ctrl+Shift+F11. Показ продолжается без управления.",
                    "Could not register Ctrl+Shift+F11. Sharing continues without control."));
                return;
            }

            proofTarget = target;
            pointerSessionGrants = new(target.Identity, choice.AllowClicksForThisShare,
                choice.AllowScrollForThisShare, currentReads.Token, TimeProvider.System);
            refreshControlFrame = true;
            AllowWindowControl.Content = T("Отключить управление ПК", "Turn off PC control");
            if (TryFocusBoundWindow(owner))
                ShowPointerPermissions(target);
            else
                SetProofNotice(T("Кликни по выбранному окну или выбери его на панели задач.",
                    "Click the shared window or select it from the Windows taskbar."));
        }
        finally
        {
            AllowWindowControl.IsEnabled = !closed && session == owner && owner.Active && controlSource is not null;
        }
    }

    // Register by source capability, not by whether permission was granted before streaming.
    internal static Action<long>? ControlDeliveryForSource(bool boundSource, Func<bool> hasConsent, Action<long> delivered) =>
        boundSource ? version => { if (hasConsent()) delivered(version); } : null;

    private void OnFullFrameDelivered(ViewSession owner, long version)
    {
        TraceControlQa("full-frame-delivered", version);
        if (Dispatcher.HasShutdownStarted) return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (closed || session != owner || !owner.Active ||
                reads is not { IsCancellationRequested: false } active)
                return;
            TraceControlQa(proofWitness is null ? "witness-missing" : !proofWitness.ActiveInTime ? "witness-expired" : proofWitness.Version != version || revision != version ? "witness-version-mismatch" : "witness-valid", version);
            if (proofWitness is not { ActiveInTime: true } witness || witness.Version != version || revision != version)
            {
                SetProofNotice(T("Показ работает, но этот кадр не подтверждён для клика. Оставь выбранный браузер активным и обнови кадр.",
                    "Screen is shared, but this frame is not certified for clicking. Keep the selected browser foreground and refresh the frame."));
                return;
            }
            TryOpenQaScrollBroker(owner, witness, active.Token);
            TraceControlQa("typing-check-start", version);
            TryOfferStableTyping(owner, witness, active.Token);
            TraceControlQa("typing-check-end", version);
            if (proofPipe is not null) return;
            var pipe = new BoundScreenCommandPipe(witness.Id, witness.Version,
                (request, token) => RequestProofApprovalAsync(owner, witness, request, token), active.Token);
            proofPipe = pipe;
            TraceControlQa("pointer-channel-ready", version);
            // Publish only in the local viewer, not inside the selected captured browser or ordinary logs.
            BoundClickCourier.Text = FormattableString.Invariant($"{pipe.Name} {witness.Id:D} {version} {witness.Width}x{witness.Height}");
            BoundClickCourier.Visibility = Visibility.Visible;
            if (proofPending is null) ShowPointerPermissions(witness.Target);
            _ = ForgetCompletedOfferAsync(pipe);
        });
    }

    private void TryOfferStableTyping(ViewSession owner, BoundScreenClick.Witness witness, CancellationToken stop)
    {
        if (!proofHotkey || typingOffer is not null ||
            BoundTextField.TryAnchor(witness.Snapshot.Geometry) is not { } field) return;
        StableTextOffer? offer = null;
        var pipe = new BoundScreenCommandPipe(witness.Id, witness.Version,
            (request, token) => BoundTextField.AllowsStableRequest(request) && offer is { } current
                ? RequestProofApprovalAsync(owner, witness, request, token, current)
                : Task.FromResult(ClickResult.Rejected), stop);
        typingOffer = offer = new(pipe, witness, field);
        var capture = witness.Snapshot.Geometry.Capture;
        BoundTypingCourier.Text = FormattableString.Invariant(
            $"{pipe.Name} {witness.Id:D} {witness.Version} {witness.Width}x{witness.Height} {field.X - capture.Left},{field.Y - capture.Top}");
        _ = ForgetTypingOfferAsync(offer);
    }

    private bool IsStableTypingCurrent(ViewSession owner, StableTextOffer offer, int x, int y)
    {
        var witness = offer.Witness;
        var geometry = witness.Snapshot.Geometry;
        return !closed && ReferenceEquals(session, owner) && owner.Active && proofHotkey &&
            reads is { IsCancellationRequested: false } && selection is { IsClosed: false } &&
            ReferenceEquals(typingOffer, offer) && ReferenceEquals(proofTarget, witness.Target) &&
            witness.ActiveInTime && BoundScreenClick.TrySnapshot(witness.Target)?.Geometry == geometry &&
            BoundScreenClick.TryMap(geometry, witness.Width, witness.Height, x, y, out var point) &&
            offer.Field.Holds(geometry, point.X, point.Y);
    }

    private async Task ForgetTypingOfferAsync(StableTextOffer offer)
    {
        try { await offer.Pipe.Completion; }
        finally
        {
            if (ReferenceEquals(typingOffer, offer)) RevokeTypingOffer();
        }
    }

    private void RevokeTypingOffer()
    {
        if (typingOffer is not { } offer) return;
        typingOffer = null;
        BoundTypingCourier.Text = "";
        if (proofPending is { } pending && ReferenceEquals(pending.Typing, offer))
        {
            proofPending = null;
            pending.Result.TrySetResult(ClickResult.Rejected);
        }
        _ = offer.Pipe.DisposeAsync();
    }

    private bool IsCommandCurrent(PendingProofClick pending) =>
        pending.Typing is { } offer
            ? IsStableTypingCurrent(pending.Session, offer, pending.Request.X, pending.Request.Y)
            : IsProofCurrent(pending.Session, pending.Witness);

    private async Task<ClickResult> RequestProofApprovalAsync(
        ViewSession owner, BoundScreenClick.Witness witness, ClickRequest request, CancellationToken token, StableTextOffer? typing = null, bool scrollGrantRequired = false)
    {
        var result = new TaskCompletionSource<ClickResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatcher.InvokeAsync(() =>
        {
            if (token.IsCancellationRequested ||
                !(typing is { } offer ? IsStableTypingCurrent(owner, offer, request.X, request.Y) : IsProofCurrent(owner, witness)) ||
                request.FrameId != witness.Id || request.Version != witness.Version || proofConfirming || proofPending is not null)
            {
                if (!closed && ReferenceEquals(session, owner))
                    SetProofNotice(witness.ActiveInTime
                        ? T("Клик отклонён: окно, сеанс или кадр изменились.", "Click rejected: window, session, or frame changed.")
                        : T("Клик отклонён: время подтверждения кадра истекло.", "Click rejected: frame approval expired."));
                result.TrySetResult(ClickResult.Rejected);
                return;
            }
            var grant = GetActivePointerGrant(witness.Target, request);
            if (grant is null && (scrollGrantRequired || !proofHotkey))
            {
                result.TrySetResult(ClickResult.Rejected);
                return;
            }
            if (grant is not null)
            {
                var outcome = DispatchBoundClick(new PendingProofClick(witness, request, owner, token, result), grant);
                result.TrySetResult(outcome);
                ReportProofResult(owner, outcome, request.Wheel != 0);
                return;
            }
            nint navigationFocus = 0;
            if (request.NavigationKey is not null &&
                (navigationFocus = OpsDock.WindowActions.Wpf.ScopedWindowsInput.NavigationFocus(witness.Target.Identity.Handle)) == 0)
            {
                result.TrySetResult(ClickResult.Rejected);
                return;
            }
            proofPending = new PendingProofClick(witness, request, owner, token, result, typing, navigationFocus);
            if (request.NavigationKey is { } key)
            {
                SetProofNotice(F("\u041d\u0430\u0436\u0430\u0442\u044c {0} \u0432 \u0432\u044b\u0431\u0440\u0430\u043d\u043d\u043e\u043c \u043e\u043a\u043d\u0435? Ctrl+Shift+F11.",
                    "Press {0} in the selected window? Ctrl+Shift+F11.", key));
                return;
            }
            if (request.ToX is { } dragX && request.ToY is { } dragY)
            {
                SetProofNotice(F("\u041f\u0435\u0440\u0435\u0442\u0430\u0449\u0438\u0442\u044c ({0}, {1}) \u0432 ({2}, {3})? Ctrl+Shift+F11.",
                    "Drag from ({0}, {1}) to ({2}, {3})? Press Ctrl+Shift+F11.",
                    request.X, request.Y, dragX, dragY));
                return;
            }
            if (request.ToClipboard && request.InputText is { } copy)
            {
                SetProofNotice(F("\u0417\u0430\u043c\u0435\u043d\u0438\u0442\u044c \u0431\u0443\u0444\u0435\u0440 \u043e\u0431\u043c\u0435\u043d\u0430 \u0442\u0435\u043a\u0441\u0442\u043e\u043c \u043d\u0438\u0436\u0435? Ctrl+Shift+F11.\n\u00ab{0}\u00bb",
                    "Replace the clipboard with the text below? Ctrl+Shift+F11.\n\u201c{0}\u201d", copy));
                return;
            }
            if (request.InputText is { } input)
            {
                SetProofNotice(F("\u0412\u0432\u043e\u0434 \u0442\u0435\u043a\u0441\u0442\u0430 ({0}, {1}): \u00ab{2}\u00bb. Ctrl+Shift+F11 \u0432 \u0432\u044b\u0431\u0440\u0430\u043d\u043d\u043e\u043c \u043f\u043e\u043b\u0435.",
                    "Type at ({0}, {1}): \u201c{2}\u201d. Press Ctrl+Shift+F11 in the selected field.",
                    request.X, request.Y, input));
                return;
            }
            if (request.Right)
            {
                SetProofNotice(F("\u0417\u0430\u043f\u0440\u043e\u0441 \u043f\u0440\u0430\u0432\u043e\u0433\u043e \u043a\u043b\u0438\u043a\u0430 ({0}, {1}). \u041f\u043e\u0434\u0442\u0432\u0435\u0440\u0434\u0438 Ctrl+Shift+F11 \u0432 \u0432\u044b\u0431\u0440\u0430\u043d\u043d\u043e\u043c \u043e\u043a\u043d\u0435.",
                    "Right-click at ({0}, {1}). Press Ctrl+Shift+F11 in the selected window.",
                    request.X, request.Y));
                return;
            }
            if (request.Wheel != 0)
            {
                SetProofNotice(F("\u0417\u0430\u043f\u0440\u043e\u0441 \u043f\u0440\u043e\u043a\u0440\u0443\u0442\u043a\u0438 ({0}, {1}), \u0448\u0430\u0433\u0438: {2}. \u041f\u043e\u0434\u0442\u0432\u0435\u0440\u0434\u0438 Ctrl+Shift+F11 \u0432 \u0432\u044b\u0431\u0440\u0430\u043d\u043d\u043e\u043c \u043e\u043a\u043d\u0435.",
                    "Scroll at ({0}, {1}), steps: {2}. Press Ctrl+Shift+F11 in the selected window.",
                    request.X, request.Y, request.Wheel));
                return;
            }
            SetProofNotice(F("Запрос: один клик ({0}, {1}). Подтверди Ctrl+Shift+F11, не уходя из выбранного окна.",
                "Request: one click at ({0}, {1}). Press Ctrl+Shift+F11 while the selected window is foreground.",
                request.X, request.Y));
        }, DispatcherPriority.Normal, token);
        return await result.Task.WaitAsync(token).ConfigureAwait(false);
    }

    private async void ApproveBoundClick()
    {
        if (proofConfirming || proofPending is not { } request) return;
        proofConfirming = true;
        proofPending = null;
        ClickResult result = ClickResult.Rejected;
        try
        {
            // Let the approval chord go before dispatching a plain left click.
            for (int i = 0; i < 16 && !ModifiersReleased(); ++i)
                await Task.Delay(35, request.Token);
            if (!ModifiersReleased() || request.Token.IsCancellationRequested ||
                !IsCommandCurrent(request))
                return;
            result = DispatchBoundClick(request, grant: null);
        }
        catch (OperationCanceledException) { }
        finally
        {
            proofConfirming = false;
            request.Result.TrySetResult(result);
            ReportProofResult(request.Session, result, request.Request.Wheel != 0, request.Request.InputText is not null, request.Request.ToClipboard, request.Request.IsDrag, request.Request.NavigationKey);
        }
    }

    private BoundClickSessionGrant? GetActivePointerGrant(BoundScreenControl.Target target, ClickRequest request)
    {
        if (request.Right || request.IsDrag || request.InputText is not null || request.NavigationKey is not null) return null;
        var grant = pointerSessionGrants?.ForWheel(request.Wheel);
        return grant?.Allows(target.Identity) == true ? grant : null;
    }

    private ClickResult DispatchBoundClick(PendingProofClick request, BoundClickSessionGrant? grant)
    {
        bool StillAllowed(BoundScreenClick.Witness witness) =>
            !request.Token.IsCancellationRequested && IsCommandCurrent(request) && (request.Request.InputText is null && !request.Request.IsDrag && request.Request.NavigationKey is null || ModifiersReleased()) &&
            (grant is null ? proofHotkey && GetActivePointerGrant(witness.Target, request.Request) is null :
                ReferenceEquals(GetActivePointerGrant(witness.Target, request.Request), grant));
        if (!ModifiersReleased() || !StillAllowed(request.Witness)) return ClickResult.Rejected;
        var command = request.Request;
        try
        {
            var outcome = BoundScreenClick.Run(request.Witness, command.Version, command.X, command.Y,
                // The exact accepted point is covered by the locally selected session grant
                // or by the hotkey that consumed this one pending request.
                (w, pt) => ReferenceEquals(w, request.Witness) && pt.X == command.X && pt.Y == command.Y && StillAllowed(w),
                StillAllowed, command.Wheel, command.Right, command.InputText, command.ToClipboard,
                command.ToX is { } tx && command.ToY is { } ty ? new FramePoint(tx, ty) : null, command.NavigationKey, request.NavigationFocus);
            return outcome == GestureOutcome.DispatchedUnverified
                ? ClickResult.DispatchedUnverified : outcome == GestureOutcome.Rejected
                    ? ClickResult.Rejected : ClickResult.DispatchFailed;
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { return ClickResult.DispatchFailed; }
    }

    private void ShowPointerPermissions(BoundScreenControl.Target target)
    {
        bool click = pointerSessionGrants?.ForWheel(0)?.Allows(target.Identity) == true;
        bool scroll = pointerSessionGrants?.ForWheel(1)?.Allows(target.Identity) == true;
        SetProofNotice((click, scroll) switch
        {
            (true, true) => T("\u041a\u043b\u0438\u043a\u0438 \u0438 \u043f\u0440\u043e\u043a\u0440\u0443\u0442\u043a\u0430 \u0440\u0430\u0437\u0440\u0435\u0448\u0435\u043d\u044b \u043d\u0430 \u0441\u0435\u0430\u043d\u0441.", "Clicks and scrolling are allowed for this session."),
            (true, false) => T("\u041a\u043b\u0438\u043a\u0438 \u0440\u0430\u0437\u0440\u0435\u0448\u0435\u043d\u044b; \u0434\u043b\u044f \u043f\u0440\u043e\u043a\u0440\u0443\u0442\u043a\u0438 Ctrl+Shift+F11.", "Clicks allowed; scrolling needs Ctrl+Shift+F11."),
            (false, true) => T("\u041f\u0440\u043e\u043a\u0440\u0443\u0442\u043a\u0430 \u0440\u0430\u0437\u0440\u0435\u0448\u0435\u043d\u0430; \u0434\u043b\u044f \u043a\u043b\u0438\u043a\u0430 Ctrl+Shift+F11.", "Scrolling allowed; clicks need Ctrl+Shift+F11."),
            _ => T("\u0414\u043b\u044f \u043a\u0430\u0436\u0434\u043e\u0433\u043e \u0434\u0435\u0439\u0441\u0442\u0432\u0438\u044f Ctrl+Shift+F11.", "Each action needs Ctrl+Shift+F11.")
        });
    }

    private void ReportProofResult(ViewSession owner, ClickResult result, bool scroll = false, bool text = false, bool copy = false, bool drag = false, string? navigationKey = null)
    {
        if (closed || !ReferenceEquals(session, owner)) return;
        if (navigationKey is not null)
        {
            SetProofNotice(result == ClickResult.DispatchedUnverified
                ? F("\u041a\u043b\u0430\u0432\u0438\u0448\u0430 {0} \u043e\u0442\u043f\u0440\u0430\u0432\u043b\u0435\u043d\u0430.", "Key {0} dispatched.", navigationKey)
                : F("\u041a\u043b\u0430\u0432\u0438\u0448\u0430 {0} \u043d\u0435 \u043e\u0442\u043f\u0440\u0430\u0432\u043b\u0435\u043d\u0430.", "Key {0} was not dispatched.", navigationKey));
            return;
        }
        if (drag)
        {
            SetProofNotice(result == ClickResult.DispatchedUnverified
                ? T("\u041f\u0435\u0440\u0435\u0442\u0430\u0441\u043a\u0438\u0432\u0430\u043d\u0438\u0435 \u043e\u0442\u043f\u0440\u0430\u0432\u043b\u0435\u043d\u043e.", "Drag dispatched.")
                : T("\u041f\u0435\u0440\u0435\u0442\u0430\u0441\u043a\u0438\u0432\u0430\u043d\u0438\u0435 \u043d\u0435 \u043f\u043e\u0434\u0442\u0432\u0435\u0440\u0436\u0434\u0435\u043d\u043e.", "Drag was not confirmed."));
            return;
        }
        if (copy)
        {
            SetProofNotice(result == ClickResult.DispatchedUnverified
                ? T("\u0422\u0435\u043a\u0441\u0442 \u0432 \u0431\u0443\u0444\u0435\u0440\u0435. \u041c\u043e\u0436\u043d\u043e \u0432\u0441\u0442\u0430\u0432\u0438\u0442\u044c Ctrl+V.", "Text copied. Paste with Ctrl+V.")
                : T("\u0411\u0443\u0444\u0435\u0440 \u043d\u0435 \u043e\u0431\u043d\u043e\u0432\u043b\u0451\u043d.", "Clipboard update was not confirmed."));
            return;
        }
        if (text)
        {
            SetProofNotice(result == ClickResult.DispatchedUnverified
                ? T("\u0422\u0435\u043a\u0441\u0442 \u043e\u0442\u043f\u0440\u0430\u0432\u043b\u0435\u043d. \u041f\u0440\u043e\u0432\u0435\u0440\u044c \u043f\u043e\u043b\u0435.", "Text dispatched. Verify the field.")
                : T("\u0412\u0432\u043e\u0434 \u043d\u0435 \u043f\u043e\u0434\u0442\u0432\u0435\u0440\u0436\u0434\u0451\u043d. \u041f\u0440\u043e\u0432\u0435\u0440\u044c \u043f\u043e\u043b\u0435 \u043f\u0435\u0440\u0435\u0434 \u043f\u043e\u0432\u0442\u043e\u0440\u043e\u043c.", "Typing was not confirmed. Inspect the field before trying again."));
            return;
        }
        if (scroll)
        {
            SetProofNotice(result == ClickResult.DispatchedUnverified
                ? T("\u041f\u0440\u043e\u043a\u0440\u0443\u0442\u043a\u0430 \u043e\u0442\u043f\u0440\u0430\u0432\u043b\u0435\u043d\u0430.", "Scroll dispatched.")
                : T("\u041f\u0440\u043e\u043a\u0440\u0443\u0442\u043a\u0430 \u043d\u0435 \u043f\u043e\u0434\u0442\u0432\u0435\u0440\u0436\u0434\u0435\u043d\u0430.", "Scroll was not confirmed."));
            return;
        }
        SetProofNotice(result == ClickResult.DispatchedUnverified
            ? T("Клик отправлен. Результат проверь по следующему кадру.", "Click dispatched. Check the result in the next frame.")
            : T("Клик не подтверждён: разрешение, кадр или окно изменились. Не повторяй старый запрос.",
                "Click was not confirmed: the grant, frame, or window changed. Do not retry the old request."));
    }

    private static bool ModifiersReleased() =>
        (GetAsyncKeyState(0x10) & 0x8000) == 0 &&
        (GetAsyncKeyState(0x11) & 0x8000) == 0 &&
        (GetAsyncKeyState(0x12) & 0x8000) == 0 &&
        (GetAsyncKeyState(0x5B) & 0x8000) == 0 &&
        (GetAsyncKeyState(0x5C) & 0x8000) == 0 &&
        (GetAsyncKeyState(0x7A) & 0x8000) == 0;

    private bool IsProofCurrent(ViewSession owner, BoundScreenClick.Witness witness) =>
        !closed && desktop.DefaultDesktop && ReferenceEquals(session, owner) && owner.Active &&
        reads is { IsCancellationRequested: false } && selection is { IsClosed: false } &&
        ReferenceEquals(proofWitness, witness) && ReferenceEquals(proofTarget, witness.Target) &&
        witness.Version == revision && witness.ActiveInTime && witness.Target.IsCurrent();

    private async Task ForgetCompletedOfferAsync(BoundScreenCommandPipe pipe)
    {
        try { await pipe.Completion; }
        finally
        {
            if (ReferenceEquals(proofPipe, pipe))
            {
                proofPipe = null;
                BoundClickCourier.Text = "";
                BoundClickCourier.Visibility = Visibility.Collapsed;
                if (proofPending is { Typing: null } pending)
                {
                    proofPending = null;
                    pending.Result.TrySetResult(ClickResult.Rejected);
                }
            }
            await pipe.DisposeAsync();
        }
    }

    private void RevokeClickOffer()
    {
        RevokeQaScrollBroker();
        proofWitness = null;
        if (proofPending is { Typing: null } pending)
        {
            proofPending = null;
            pending.Result.TrySetResult(ClickResult.Rejected);
        }
        if (proofPipe is { } pipe)
        {
            proofPipe = null;
            _ = pipe.DisposeAsync();
        }
        BoundClickCourier.Text = "";
        BoundClickCourier.Visibility = Visibility.Collapsed;
    }

    private void RevokeBoundClick()
    {
        RevokeTypingOffer();
        pointerSessionGrants?.Revoke();
        pointerSessionGrants = null;
        RevokeClickOffer();
        proofTarget = null;
        refreshControlFrame = false;
        AllowWindowControl.Content = T("Разрешить управление ПК", "Allow PC control");
        if (proofHotkey && source is not null) UnregisterHotKey(source.Handle, ConfirmClickHotkey);
        proofHotkey = false;
        BoundClickNotice.Text = "";
        BoundClickNotice.Visibility = Visibility.Collapsed;
    }

    private void SetProofNotice(string notice)
    {
        BoundClickNotice.Text = notice;
        BoundClickNotice.Visibility = Visibility.Visible;
    }
}
