namespace OpsDock.VoiceActions;

// The portable UI can only approve these window actions. A request on stdin is never approval.
public static class LocalControl
{
    public static bool CanApprove(Operation op) => op is Operation.LabWindowSequence or
        Operation.SettingsOpen or Operation.ExplorerOpen or Operation.StartPrimary or Operation.StartSecondary;

    private static bool CanRead(Operation op) => op is Operation.Capabilities or Operation.BridgeResult or
        Operation.Status or Operation.SettingsStatus or Operation.ExplorerStatus or Operation.AudioStatus or
        Operation.WallpaperStatus or Operation.SteamLibraryStatus or Operation.SteamGameStatus or Operation.MediaStatus;

    public static Reply Submit(string json, Router router, IHandoff store)
    {
        if (!Router.TryParse(json, out var request)) return Router.Error("bad_request");
        string operation = Router.Names[(int)request.Operation];
        Reply Reply(string status, Result data) => new(VoiceActions.Reply.Schema, request.Id, operation, status, data);
        if (!CanApprove(request.Operation) && !CanRead(request.Operation))
            return Reply("local_action_unavailable", new("operation_has_no_local_consent_route"));

        // A retransmit of an accepted command is a read, even after the initial deadline.
        // Matching the operation prevents reusing another command's receipt as a success.
        if (CanApprove(request.Operation) && store.Read(request.Id) is {} previous)
            return previous.Operation == request.Operation
                ? Reply(previous.Status, previous.Data)
                : Reply("duplicate", new("id_already_used_for_another_operation"));

        var reply = router.Run(json);
        if (request.Operation == Operation.Capabilities && reply.status == "ok")
        {
            var supported = Enum.GetValues<Operation>().Where(op => CanApprove(op) || CanRead(op));
            return Reply("ok", new("local_confirmation_required", operations:supported.Select(op=>Router.Names[(int)op]).ToArray()));
        }
        return reply;
    }
}
