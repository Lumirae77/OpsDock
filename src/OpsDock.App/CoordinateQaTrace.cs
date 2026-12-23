#if OPSDOCK_CONSUMER_VALIDATION
using System.IO;
using OpsDock.Infrastructure;

namespace OpsDock.App;

// QA-only finite diagnostic categories, no frames, IDs, paths, coordinates, labels,
// secrets or exception strings. Best effort; never changes authority or outcomes.
internal static class CoordinateQaTrace
{
    private static readonly object Gate=new();
    internal static void Record(string code)
    {
        if(code is not ("coordinate_start" or "coordinate_catch" or "coordinate_revoking" or
            "semantic_route_denied" or "semantic_route_terminal" or "semantic_route_exception" or "legacy_route" or
            "witness_expired" or "recapture_proof_expired" or "recapture_proof_begin" or "recapture_proof_same" or "recapture_proof_changed" or
            "semantic_preflight_revoked" or "semantic_root_refused" or "semantic_point_refused" or
            "semantic_scan_budget" or "semantic_scan_incomplete" or "semantic_node_refused" or "semantic_duplicate_node" or
            "semantic_candidate_refused" or "semantic_competing_surface" or "semantic_no_candidate" or "semantic_exact_refused" or
            "semantic_provider_refused" or
            "not_dispatched:frame_expired" or "not_dispatched:frame_changed" or "not_dispatched:scope_changed" or
            "not_dispatched:target_unavailable" or "not_dispatched:input_blocked" or "not_dispatched:access_revoked" or
            "not_dispatched:busy" or "not_dispatched:invalid_request" or "not_dispatched:unsupported_gesture" or
            "outcome_unknown" or "partial_cancelled" or "dispatched_unverified_scope_changed" or "target_changed" or "dispatched_unverified" or
            "agent_coordinate_taken" or "agent_coordinate_complete_begin" or "agent_coordinate_complete_sent" or "agent_coordinate_loop_ended"))return;
        try
        {
            lock(Gate)
            {
                var path=Path.Combine(AppPaths.DataDirectory,"coordinate-qa-trace.log");
                // Stop writing at a small fixed bound; retain earlier evidence, no cleanup/deletion.
                if(File.Exists(path)&&new FileInfo(path).Length>=64*1024)return;
                File.AppendAllText(path,$"{DateTimeOffset.UtcNow:O} {code}{Environment.NewLine}");
            }
        }
        catch(System.Exception) { /* diagnostic I/O never alters the action */ }
    }
}
#endif
