using System.IO;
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
#endif
    }
}