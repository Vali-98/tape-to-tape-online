#if HAS_INTEROP
using T2TOnline.Core.Lobby;
using T2TOnline.Core.Protocol;
using T2TOnline.Plugin.Diagnostics;
using T2TOnline.Plugin.NativeLobby;

namespace T2TOnline.Plugin.Online;

// What the session holds back while the developer's check tour runs (UiCheckHolds): a tour on a player's own PC, with
// their real Steam account, never reaches another person. Its lobby is private, the session shows no rich presence, the
// host lets in only the tour's one-PC stand-in (this same account, which never joins the Steam lobby: it says hello as the
// lobby's owner), nothing joins another lobby, whether a screen asks or Steam does (an invite accepted, Join Game), and no
// invite is sent nor Steam's invite window opened. A refused join or a held invite is counted, and fails the tour's summary.
internal sealed partial class OnlineSession
{

    private static bool TourRuns => TourHolds.On;

    private void SyncTourAdmission()
    {
        if (_host != null)
        {
            _host.AdmitOnly = UiCheckHolds.AdmitOnly(TourRuns, _self);
        }
    }

    private static bool TourLobbyPrivate() => UiCheckHolds.PrivateLobby(TourRuns);



    private const string TourLobbyNote = "A check tour runs: no join key, no invites, only its one-PC stand-in is let in.";



    private static bool TourRefusesJoin(ulong lobby)
    {
        if (!UiCheckHolds.RefusesJoin(TourRuns, lobby, NowhereLobby))
        {
            return false;
        }

        TourHolds.JoinRefused();
        ModLog.Warn($"Lobby check: a join of lobby {Tags.Lobby(lobby)} was refused: a tour never joins anyone's game.");
        return true;
    }

    private static bool TourRefusesInvite(string what)
    {
        if (!TourRuns)
        {
            return false;
        }

        TourHolds.InviteHeld(what);
        return true;
    }



    private static bool TourRefusal(RejectReason reject, string tag)
    {
        if (reject != RejectReason.HostUnavailable || !TourRuns)
        {
            return false;
        }

        ModLog.Warn($"Online: refused {tag}'s hello: a check tour runs, and only its one-PC stand-in is let in.");
        return true;
    }
}
#endif
