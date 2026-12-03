#if HAS_INTEROP
using T2TOnline.Core.Campaign;

namespace T2TOnline.Plugin.Online;

internal sealed partial class OnlineSession
{
    private bool ParticipantRestored(ulong peer)
    {
        if (_host?.Find(peer) is not { IsJoined: true })
        {
            return false;
        }

        if (_relay.HasActiveHostedMatch && _relay.StreamTo(peer) is { } stream && !stream.Streaming)
        {
            return false;
        }

        HostView? target = _campaign.View;
        bool menus = Campaign.Menus.MenuViews.Instance?.Restored(peer) == true;
        return menus && (target == null || (_campaign.TryGetReport(peer, out FollowReport report) &&
            report.Epoch == target.Epoch && report.State == FollowState.Following));
    }
}
#endif
