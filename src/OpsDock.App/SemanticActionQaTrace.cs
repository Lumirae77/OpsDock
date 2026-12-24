using System.IO;
using System.Diagnostics;
using System.Globalization;
using OpsDock.Infrastructure;
namespace OpsDock.App;

// Finite QA-only timing categories. No text, titles, IDs, secrets, or images.
// Queue best-effort writes off the action thread so HDD stalls do not add latency.
internal static class SemanticActionQaTrace
{
 #if OPSDOCK_CONSUMER_VALIDATION
    private static readonly object Gate=new();
    private static int pending;
 #endif
    internal static void Record(string code)
    {
#if OPSDOCK_CONSUMER_VALIDATION
        if(code is not ("native_dispatch_begin" or "native_dispatch_returned" or
            "receipt_verified" or "receipt_unverified" or "post_dispatch_scope_lost" or
            "native_provider_failed_after_dispatch" or "native_provider_failed_before_dispatch" or
            "local_action_start" or "local_action_cancelled" or "local_action_revoking" or
            "local_action_result:verified" or "local_action_result:dispatched_unverified" or
            "local_action_result:dispatched_focus_changed" or "local_action_result:target_changed" or
            "local_action_result:target_changed_after_dispatch" or "local_action_result:outcome_unknown" or
            "local_action_result:busy" or "local_action_result:rejected" or "local_action_result:unsupported" or
            "agent_action_taken" or "agent_action_complete_begin" or "agent_action_complete_sent" or
            "agent_action_loop_ended" or "local_action_timeout" or "local_action_exception" or
            "watchdog_scope_revoked" or "control_panel_hidden" or "control_panel_minimized" or
            "receipt_authority_lost" or "receipt_root_changed" or "receipt_editor_changed")) return;
        QueueLine(code);
#endif
    }

    // QA-only, fixed enum-like allowlist; never serializes UI content or exceptions.
    internal static void Numeric(string reason)
    {
#if OPSDOCK_CONSUMER_VALIDATION
        if(reason is not ("sequence_gate" or "scope_gate" or "before_missing" or "after_missing" or "scope_revoked" or "capture_refused" or "agreement_refused" or "sidecar_sealed" or "frame_sealed" or "frame_expired" or "interrupted" or "exception" or "read_scope" or "read_identity" or "read_package" or "read_geometry" or "read_uia_root" or "read_root_unverified" or "read_revoked" or "read_incomplete" or "read_ambiguous" or "read_provider_failed" or "read_label_parse" or "read_slot_unavailable" or "read_postproof" or "read_ok" or "read_exception" or "transport_error_reply" or "transport_sealed_reply" or "transport_accepted" or "root_preflight_revoked" or "root_preflight_geometry" or "root_preflight_uia" or "root_preflight_begin" or "root_preflight_end" or "root_preflight_failed" or "root_pid_mismatch" or "root_password_true" or "root_password_unknown" or "root_offscreen_true" or "root_offscreen_unknown" or "root_bounds_outside" or "root_bounds_invalid" or "root_identity_empty" or "root_identity_changed" or "root_role_pane" or "root_role_group" or "root_role_text" or "root_role_unknown" or "root_role_other" or "root_strict_pass" or "root_pwd_report_true" or "root_pwd_report_false" or "root_pwd_report_unsupported" or "root_pwd_report_invalid" or "root_value_pattern_yes" or "root_value_pattern_no" or "root_value_pattern_unknown" or "root_text_pattern_yes" or "root_text_pattern_no" or "root_text_pattern_unknown"))return;
        QueueLine("numeric_qa "+reason);
#endif
    }

    // Only fixed stage names and bounded elapsed/count values. Inclusive spans
    // overlap (target proof includes scope authorization); never sum them blindly.
    internal enum Stage { TargetProof, ElementProof, ProviderDispatch, PostDispatch, ScopeAuthority }
    internal sealed class TimingSession : IDisposable
    {
#if OPSDOCK_CONSUMER_VALIDATION
        private readonly long started=Stopwatch.GetTimestamp();
        private readonly int requested;
        private readonly long[] ticks=new long[5];
        private readonly int[] calls=new int[5];
        private bool disposed;
        internal TimingSession(int requested){this.requested=requested;}
        internal void Add(Stage stage,long elapsedTicks)
        {
            if(disposed)return;int i=(int)stage;
            if(i<0||i>=ticks.Length||calls[i]>=512)return;
            calls[i]++;
            ticks[i]+=Math.Clamp(elapsedTicks,0,Stopwatch.Frequency*60L);
        }
#endif
        public void Dispose()
        {
#if OPSDOCK_CONSUMER_VALIDATION
            if(disposed)return;disposed=true;
            if(ReferenceEquals(activeTiming,this))activeTiming=null;
            long total=Stopwatch.GetElapsedTime(started).Ticks/TimeSpan.TicksPerMillisecond;
            string Metric(int i)=>calls[i].ToString(CultureInfo.InvariantCulture)+":"+Math.Round(ticks[i]*1000d/Stopwatch.Frequency,1).ToString("F1",CultureInfo.InvariantCulture);
            QueueLine("sequence_timing requested="+requested.ToString(CultureInfo.InvariantCulture)+
                " total_ms="+total.ToString(CultureInfo.InvariantCulture)+
                " target_calls_ms="+Metric(0)+" element_calls_ms="+Metric(1)+
                " provider_calls_ms="+Metric(2)+" post_calls_ms="+Metric(3)+" authority_calls_ms="+Metric(4));
#endif
        }
    }

    internal readonly struct StageSpan : IDisposable
    {
#if OPSDOCK_CONSUMER_VALIDATION
        private readonly TimingSession? session;
        private readonly Stage stage;
        private readonly long started;
        internal StageSpan(TimingSession session,Stage stage){this.session=session;this.stage=stage;started=Stopwatch.GetTimestamp();}
#endif
        public void Dispose()
        {
#if OPSDOCK_CONSUMER_VALIDATION
            session?.Add(stage,Stopwatch.GetTimestamp()-started);
#endif
        }
    }

#if OPSDOCK_CONSUMER_VALIDATION
    [ThreadStatic] private static TimingSession? activeTiming;
#endif
    internal static TimingSession? BeginSequence(int requested)
    {
#if OPSDOCK_CONSUMER_VALIDATION
        if(requested is >=1 and <=12&&activeTiming is null)
            return activeTiming=new TimingSession(requested);
#endif
        return null;
    }
    internal static StageSpan Measure(Stage stage)
    {
#if OPSDOCK_CONSUMER_VALIDATION
        if(activeTiming is { } session)return new StageSpan(session,stage);
#endif
        return default;
    }

#if OPSDOCK_CONSUMER_VALIDATION
    private static void QueueLine(string code)
    {
        if(Interlocked.Increment(ref pending)>64){Interlocked.Decrement(ref pending);return;}
        var time=DateTimeOffset.UtcNow;
        _=Task.Run(() =>
        {
            try
            {
                lock(Gate)
                {
                    var path=Path.Combine(AppPaths.DataDirectory,"semantic-action-qa-trace.log");
                    if(File.Exists(path)&&new FileInfo(path).Length>=64*1024)return;
                    File.AppendAllText(path,$"{time:O} {code}{Environment.NewLine}");
                }
            }
            catch(Exception){}
            finally { Interlocked.Decrement(ref pending); }
        });
    }
#endif
}