#if HAS_INTEROP
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Il2CppBishopGames.Input;
using Il2CppControllerConnection;
using Il2CppInterop.Runtime;
using Il2CppRewired;
using T2TOnline.Core.Diagnostics;
using T2TOnline.Core.Input;
using T2TOnline.Core.Lobby;
using T2TOnline.Core.Protocol;
using T2TOnline.Core.Session;
using T2TOnline.Core.Stream;
using T2TOnline.Plugin.Diagnostics;
using T2TOnline.Plugin.Input;
using T2TOnline.Plugin.Match;
using T2TOnline.Plugin.Startup;
using T2TOnline.Plugin.Streaming;
using UnityEngine;

namespace T2TOnline.Plugin.Online;

internal sealed partial class OnlineSession
{
    private const int MaxFriends = 3;
    private const int MaxLobbyMembers = MaxFriends + 1;
    private const int HoldsLoggedIndividually = 40;
    // The host's Steam ID: friends say hello to it, not to the lobby's owner, which Steam hands to a friend when the host
    // falls out of the lobby with friends in it.
    // How many play in the session (the host and the friends with a seat), for friends choosing a game in the panel.
    private static readonly TimeSpan ReportInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MemberPollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StartRetryInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ParkFor = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan PadSearchInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan SimulatedDrop = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ReadyNoticeFor = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StatusInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan RefusalSummaryInterval = TimeSpan.FromMinutes(1);
    // A first join the host never answers is tried again for this long after its first 20 s (the host may be loading),
    // then given up: nothing was joined, so there's no player to come back to.
    private static readonly TimeSpan FirstJoinRetryFor = TimeSpan.FromTicks(SessionTiming.FirstJoinRetryMicros * (TimeSpan.TicksPerMillisecond / 1000));
    // Host: a friend whose Steam session broke has this long to say hello again before they're asked to rejoin.
    private static readonly TimeSpan RelinkGrace = TimeSpan.FromSeconds(3);
    // Friend: a host who closed their side of the link and left the lobby, silent this long, closed their game.
    private static readonly TimeSpan HostGoneAfter = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RelayCheckInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RelayWarnAfter = TimeSpan.FromSeconds(30);
    // The game shuts Steam down right after the mod's quit: the host's goodbyes get this long to leave.
    private static readonly TimeSpan GoodbyeWait = TimeSpan.FromMilliseconds(250);
    private const long PadSilenceMicros = 250_000;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly SessionIdentity _identity;
    private readonly string _buildHex;
    private readonly Dictionary<ulong, RemotePad> _pads = new();
    private readonly Dictionary<ulong, (RemotePad Pad, TimeSpan Until)> _parked = new();
    private readonly List<ulong> _expired = new();
    private readonly Dictionary<ulong, Refusals> _refusals = new();
    private DirectNetwork? _direct;
    private System.Threading.Tasks.Task? _directConnect;
    private bool _directCreated;
    private bool _directEntered;
    private readonly Dictionary<ulong, TimeSpan> _linkBrokeAt = new();
    private readonly SampleWindow _soloHoldErrorMs = new();
    private ulong _self;
    private bool _started;
    private bool _broken;
    private int _brokenFailures;
    private bool _gameClosing;
    private bool _modStopped;
    private readonly string _steamOff = string.Empty;
    private readonly string _undelivered = string.Empty;
    private TimeSpan _nextMemberPoll;
    private TimeSpan _nextReport;
    private HostSession? _host;
    private FriendSession? _friend;
    private string _hostName = string.Empty;
    private ulong _hostSteamId;
    private long _friendLastPackets;
    private long _friendLastBytes;
    private TimeSpan _friendLastReport;

    // Reliable sends Steam refuses for now (its per-peer send buffer is full) are kept and resent in order: one
    // around the host's transport, one around each friend session's.
    private RetryingTransport? _hostTransport;
    private RetryingTransport? _friendRetrying;
    private LocalPad? _localPad;
    private bool _localPadWasConnected = true;
    private bool _lobbyInputSaid;
    private bool _padBack = true;
    private TimeSpan _nextPadSearch;
    private TimeSpan _rejoinUntil = TimeSpan.MinValue;
    private bool _everJoined;
    private bool _relinking;
    private TimeSpan _hostClosedLinkAt = TimeSpan.MinValue;
    private TimeSpan _dropUntil = TimeSpan.MinValue;
    private TimeSpan _lastMemberRefresh;
    private long _drainNow;
    private string? _notice;
    private TimeSpan _noticeUntil;
    private bool _wasFocused = true;
    private readonly List<string> _statusLines = new();
    private IReadOnlyList<string> _status = Array.Empty<string>();
    private TimeSpan _nextStatus;
    private bool _solo;
    private HoldMatcher? _soloHolds;
    private int _soloHoldsLogged;
    private Il2CppSystem.Action? _inputHook;
    private bool _faulted;
    private readonly string _simulated = string.Empty;
    private readonly TimeSpan _startedAt = TimeSpan.MinValue;
    private int _graceReported;
    private readonly MatchRelay _relay;
    private readonly CampaignRelay _campaign;
    private readonly NetOverlay _net = new();
    private bool _netOverlayHinted;
    private readonly AchievementLedger _achievements = new();
    private readonly MomentInbox _momentInbox = new();
    private readonly SharedPlayFile _sharedPlay = new();
    private readonly AiStandIn _standIn = new();
    private MatchStreamClient? _streamClient;
    private StreamMessageHandler? _campaignFromHost;

    public OnlineSession(string modVersion, ulong gameBuild, string gameRoot, MatchRelay relay, IEnumerable<Campaign.ICampaignModule> campaignModules)
    {
        _relay = relay;
        _campaign = new CampaignRelay(campaignModules, Tag);
        // A friend's shared progress waits for a run's copy only while this holds: a lost link is a rejoin's hello.
        _campaign.LinkUpSource = () => _friend is { State: FriendSessionState.Joined } joined && !joined.Link.IsLagging;
        // A friend takes the host's progress only for the hosting session of its current welcome (D135).
        _campaign.FollowedSessionSource = () => _friend is { State: FriendSessionState.Joined } joined ? joined.Welcome.HostingSession : 0;
        _identity = new SessionIdentity(ProtocolInfo.Version, modVersion, gameBuild);
        _buildHex = gameBuild.ToString("x16", CultureInfo.InvariantCulture);
        // Made once: the channels are drained every frame (the host's pads every input update too), and a handler that
        // captured the time would be a new delegate each time. The time is _drainNow.
        // Recorded whenever hosting, so a friend who's dropped at that moment still gets it when they're back.
        Campaign.Menus.FriendMenus.PeerIdSource = () => _self;
        AchievementMirror.Sharing = () => ModSettings.ShareAchievements && !_broken && _host != null;
        // A friend's own achievements (its progress, its unlocks) are logged as its game unlocks them.
        AchievementMirror.Following = () => !_broken && _friend != null;
        // Every friend in the session has a pad in _pads (a dropped friend's is parked); asked at every punch's apex. A
        // punch waits only with the FightGraceWindow setting on too; its apexes go to the brawl's line either way
        // (OnlineSession.Brawl.cs).
        FightGrace.Hosting = () => !_broken && _host != null && _pads.Count > 0;
        FightGrace.WindowFor = GraceWindow;
        FightGrace.Met = BrawlMet;
        FightGrace.WaitEnded = BrawlWaitEnded;
        // The host's run history page at the title: the custom logo it wears goes to friends (Campaign/Menus/RunHistoryPages.cs).
        Campaign.Menus.RunHistoryPages.ShareLogo = _relay.ShareHistoryLogo;
        // The controller screen's panel names each friend's player (Campaign/Menus/MenuPayloads.cs).
        Campaign.Menus.MenuPayloads.PadOwnerOf = PadOwnerOf;
        Campaign.Menus.ExhibitionScreen.ShareContent = _relay.ShareScreenContent;
        // Friends' virtual controller maps are checked again a second after every scene load (OnlineSession.Maps.cs).
        InstallMapsGuard();
        _relay.HoldFriendLoads = () => !DeviceWithHost; // a friend in the lobby loads nothing of the host's (OnlineSession.Lobby.cs)
        _relay.HostBackAtLobby = () => _flow.Friend == LobbyFriendState.Returning;
        InstallNoticeSources(); // what the campaign and match parts tell the player (OnlineSession.Notices.cs)
        InstallLobbyFlow();
        InstallOwnUnlocks(); // a friend's own new-unlocks screen lends their device (OnlineSession.OwnUnlocks.cs)
        InstallTeamSeats(); // every lobby player on a campaign's team at its start (OnlineSession.TeamSeats.cs, D145)
    }

    public bool HostStreaming => _relay.HostStreaming;

    public bool FriendBusy => _relay.FriendBusy;

    public bool UsesLocalPad => _localPad != null;

    public IReadOnlyList<string> Status => _status;

    public IReadOnlyList<string> NetLines => _net.Lines;

    public void ToggleNetOverlay()
    {
        if (_broken)
        {
            ModLog.Warn("Net overlay (F9): online is off after an error, so there's nothing to show; restart the game to play online.");
            return;
        }

        if (!ModSettings.ShowStatusBox)
        {
            if (!_netOverlayHinted)
            {
                _netOverlayHinted = true;
                ModLog.Info("Net overlay (F9): it's a developer's tool and it's off (ShowStatusBox = true in the [T2TOnline] settings turns it on). Nothing was done.");
            }

            return;
        }

        Guarded("F9", _net.Toggle);
    }

    private long Now => _clock.Elapsed.Ticks / (TimeSpan.TicksPerMillisecond / 1000);

    private bool InLobby => _direct?.Active == true;

    private ulong LobbyId => _direct?.Active == true ? 1UL : 0UL;

    private ulong[] LobbyMembers => _direct?.Members ?? Array.Empty<ulong>();

    public void Toggle() => Guarded("F7", ToggleCore);

    public void HostGame() => Guarded("Host", HostGameCore);

    public void JoinGame(ulong lobbyId) => Guarded("Join", () => JoinGameCore(lobbyId));

    public void FindGames() => Guarded("Finding friends' games", FindGamesCore);

    public void ToggleSolo() => Guarded(SoloKey, ToggleSoloCore);

    public void SimulateDrop() => Guarded(DropKey, SimulateDropCore);

    private void ToggleCore()
    {
        if (InLobby) { LeaveAll("session ended"); return; }
        if (Ready()) { BeginJoin(1, "Host", LobbyRoute.Key); }
    }

    private void HostGameCore() => HostGameCore(LobbyRoute.Key);

    private void HostGameCore(LobbyRoute route)
    {
        if (InLobby)
        {
            ModLog.Warn($"Online (host): already in a session; {LeaveWay} leaves it first.");
            Notify(NoticeId.AlreadyInSession, $"You're already in a session; {LeaveWay} leaves it.");
            return;
        }

        if (!Ready())
        {
            return;
        }

        ModLog.Info("Online: hosting, as asked (whatever friends have open); creating a friends-only lobby.");
        BeginHost(route);
    }

    private void JoinGameCore(ulong lobbyId) => JoinGameCore(lobbyId, LobbyRoute.Panel);

    private void JoinGameCore(ulong lobbyId, LobbyRoute route)
    {
        if (InLobby)
        {
            ModLog.Warn($"Online (join): already in a session; {LeaveWay} leaves it first.");
            Notify(NoticeId.AlreadyInSession, $"You're already in a session; {LeaveWay} leaves it.");
            return;
        }

        if (!Ready())
        {
            return;
        }

        // Only a game from the friends list: the panel never joins a lobby id from anywhere else.
        JoinableGame? game = _games.FirstOrDefault(g => g.LobbyId == lobbyId);
        if (game == null)
        {
            ModLog.Warn($"Online (join): lobby {Tags.Lobby(lobbyId)} isn't one of the friends' games found; nothing done.");
            Notify(NoticeId.ListChanged, "That game isn't in the list any more; look again.");
            return;
        }

        if (!game.Joinable)
        {
            ModLog.Warn($"Online (join): not joining {GameHostTag(game)}'s game (lobby {Tags.Lobby(lobbyId)}): {game.Note}.");
            NotifyText(NoticeId.ListChanged, $"Can't join {game.HostName}: {game.Note}.", $"Can't join {GameHostTag(game)}: {game.Note}.");
            return;
        }

        if (Campaign.RunSync.BlocksJoining(out string ownRun))
        {
            ModLog.Warn($"Online (join): not joining {GameHostTag(game)}'s game (lobby {Tags.Lobby(lobbyId)}): {ownRun}");
            Notify(NoticeId.OwnRunInPlay, ownRun);
            return;
        }

        ModLog.Info($"Online: joining {GameHostTag(game)}'s game (lobby {Tags.Lobby(lobbyId)}, T2T Online {(game.ModVersion.Length > 0 ? game.ModVersion : "(none)")}), picked in {(route == LobbyRoute.Browser ? "the Join list" : "the panel")}.");
        BeginJoin(lobbyId, game.HostName, route);
    }

    private void ToggleSoloCore()
    {
        if (!Ready())
        {
            return;
        }

        if (_friend != null)
        {
            if (_solo)
            {
                _friend.Leave();
                ModLog.Info($"Online one-PC test: stopping ({SoloKey} pressed).");
            }
            else
            {
                ModLog.Warn($"Online: {SoloKey} is for the one-PC test while hosting; you're in a friend's session (F7 leaves it).");
            }

            return;
        }

        if (_host == null || LobbyId == 0)
        {
            ModLog.Warn($"Online: {SoloKey} is the one-PC test. Press Shift+F7 first to host (it creates a lobby), then {SoloKey}.");
            return;
        }

        StartFriend(_self, "you", solo: true);
    }

    private void SimulateDropCore()
    {
        if (!Ready())
        {
            return;
        }

        if (_friend == null || _direct == null)
        {
            ModLog.Warn($"Online ({DropKey}): simulating a network drop needs a friend session: join one (F7), or run the one-PC test ({SoloKey}).");
            return;
        }

        _direct.Cut = true;
        _dropUntil = _clock.Elapsed + SimulatedDrop;
        ModLog.Info($"Online ({DropKey}): simulating a {SimulatedDrop.TotalSeconds:0} s network drop: nothing goes out or comes in on our side. " +
            $"Expect lagging at {SessionTiming.LaggingAfterMicros / 1_000_000} s, both sides dropping each other at {SessionTiming.GoneAfterMicros / 1_000_000} s, " +
            "then us rejoining by ourselves as the same player once the link is back.");
    }

    private void Guarded(string key, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Break($"Online ({key}) failed; online is off until the game restarts", ex);
        }
    }

    private void Break(string message, Exception? ex)
    {
        _broken = true;
        ModLog.Error(message, ex);
        _failure ??= LobbyFailure.OnlineBroken;
        TryLeaveAll("an error");
        _net.Hide();
        _nextStatus = TimeSpan.Zero;
    }

    public void Update()
    {
        TimeSpan elapsed = _clock.Elapsed;
        TickNotices(elapsed);
        if (!_started)
        {
            TryStart(elapsed);
            return;
        }

        if (_self == 0)
        {
            RefreshStatus(elapsed); // the box is what says Steam is off when the screens can't, and it says nothing it isn't asked to build
            return;
        }

        if (_broken)
        {
            UpdateAfterError();
            return;
        }

        try
        {


            if (_faulted)
            {
                _faulted = false;
                LeaveAll("an error in the input path");
                Notify(NoticeId.PadsFailed);
                return;
            }

            if (!T2TOnlinePlugin.OnlineAvailable && InLobby)
            {
                // A later start-up check switched online off (crash reporting found running): the session ends here.
                ModLog.Warn("Online: online was switched off during the session (see the log above); leaving.");
                LeaveAll("online switched off");
                Notify(NoticeId.OnlineSwitchedOff);
                return;
            }

            long now = Now;

                PollDirect();

            EndSimulatedDrop(elapsed);
            WatchLocalPad(elapsed);
            ExpireParked(elapsed);
            if (LobbyId != 0 && elapsed >= _nextMemberPoll)
            {
                _nextMemberPoll = elapsed + MemberPollInterval;
                PollMembers();
            }

            if (_host != null)
            {
                _host.WelcomePhase = _flow.WelcomePhase;
            }

            SyncTourAdmission(); // a check tour lets in only its one-PC stand-in (OnlineSession.TourHolds.cs)

            Drain(now);
            FlushRetries();
            _host?.Update(now);
            _friend?.Update(now);
            HandleHostEvents(now);
            long costStart = InputCostStart();
            GuardFriendMaps(elapsed);
            InputCostAdd(_mapsGuardCost, costStart);
            UpdateStandIns(now);
            UpdateBrawl(elapsed, now); // a brawl's start and end, for its log lines (OnlineSession.Brawl.cs)
            costStart = InputCostStart();
            NoteFriendActions();
            InputCostAdd(_actionsCost, costStart);
            _standIn.RestorePending(); // hosting or not: skaters left while the game's own sequence held them
            HandleFriendEvents();
            UpdateLobbyFlow(now, elapsed); // a session's whole life, on both ends (OnlineSession.Lobby.cs)
            UpdateOwnMenu(now); // a friend's own remapper or settings (OnlineSession.Remap.cs)
            UpdateMySettings(); // a friend's My Settings on the host's pause menu (OnlineSession.MySettings.cs)
            UpdateFollowQuestion(now); // a friend whose game couldn't load the host's match is asked what to do (OnlineSession.FollowQuestion.cs)
            UpdateLanguage(now); // the game's language, followed (OnlineSession.Language.cs)

            RelayJoins();
            _relay.Update();
            _campaign.Update(now);
            UpdateAchievements();

            SyncPadDevice();
            UpdatePromptNames(elapsed);
            ReportInput();
            HideCursorAfterPadPress(elapsed);
            UpdateFocus();
            RefreshStatus(elapsed);
            if (_net.Due(elapsed))
            {
                try
                {
                    BuildNet(elapsed);
                }
                catch (Exception ex)
                {
                    // The overlay is a diagnostic: it goes off, the session carries on.
                    _net.Toggle();
                    ModLog.Warn($"Net overlay: failed ({ModLog.SafeErrorText(ex)}); it's off (F9 to try again).");
                }
            }

            if (elapsed >= _nextReport)
            {
                _nextReport = elapsed + ReportInterval;
                Report();
            }
        }
        catch (Exception ex)
        {
            // Never into the game: online is off for the rest of this session; the game carries on.
            Break("Online: the session failed and online is off until the game restarts", ex);
        }
    }

    public void Shutdown(bool removeGamePlayers = false)
    {
        _gameClosing = !removeGamePlayers;
        if (removeGamePlayers)
        {
            // The mod stopped after an error: only UpdateAfterError runs from now on, and the status box says so.
            _broken = true;
            _modStopped = true;
            _net.Hide();
            _nextStatus = TimeSpan.Zero;
        }

        TryLeaveAll(removeGamePlayers ? "an error" : "game closing", removeGamePlayers);
        // Nothing updates the campaign after this: a session's end waiting for a scene load is put away now.
        Step("putting the host's campaign away", () => _campaign.StopFollowing("the mod stopped", _gameClosing, waitForLoad: false));
    }

    public void UpdateAfterError()
    {
        BrokenStep("putting skaters back", _standIn.RestorePending);
        BrokenStep("the match relay's leftovers", _relay.UpdateAfterError);
        BrokenStep("the campaign's leftovers", _campaign.UpdateAfterError);
        BrokenStep("giving the keyboard and mouse back", () => FocusGuard.Update(Application.isFocused));
        RefreshStatus(_clock.Elapsed);
    }

    private bool Ready()
    {
        if (Campaign.SaveBackups.BlocksSessions(out string restoreWaits))
        {
            // A restored backup waits for the game to restart; nothing would be saved in a session.
            ModLog.Warn($"Online: {restoreWaits}");
            Notify(NoticeId.RestoreBlocksSession);
            return false;
        }

        if (!T2TOnlinePlugin.OnlineAvailable)
        {
            ModLog.Warn("Online: off this session (see the start-up lines: an untested game build, a failed check, or crash reporting that may be live).");
            Notify(T2TOnlinePlugin.GameNotTested ? NoticeId.OnlineOff : NoticeId.OnlineBroken);
            return false;
        }

        if (_broken)
        {
            ModLog.Warn("Online: off after an error this session; restart the game to try again.");
            Notify(NoticeId.OnlineBroken);
            return false;
        }

        if (_self == 0)
        {
            ModLog.Warn(_started ? $"Online: {_steamOff}; nothing to do." : "Online: still waiting for Steam to start; try again in a few seconds.");
            Notify(NoticeId.OnlineOff);
            return false;
        }

        return true;
    }

    private void TryStart(TimeSpan elapsed)
    {
        if (_started) return;
        _started = true;
        _self = 1;
        ModLog.Info("Direct online: ready.");
    }

    private void UpdateStandIns(long now)
    {
        if (_host == null)
        {
            return;
        }

        // Session timeout / transport loss owns unassignment. A short heartbeat
        // gap during loading only neutralizes input, without removing the seat.
        foreach (RemotePad pad in _pads.Values)
        {
            _standIn.Track(pad.Pad.RewiredPlayerId, pad.Tag, away: false, null, now);
        }

        foreach ((RemotePad pad, _) in _parked.Values)
        {
            _standIn.Track(pad.Pad.RewiredPlayerId, pad.Tag, away: false, null, now);
        }

        _standIn.Sweep();
    }

    private Il2CppTape2Tape.Player? StandInPlayer(RemotePad pad, bool away) =>
        away || _standIn.IsStandingIn(pad.Pad.RewiredPlayerId) ? Il2Cpp.PlayersManager.Instance?.GetPlayerFromRewired(pad.Pad.Player) : null;

    private long GraceWindow(int rewiredId)
    {
        if (_host == null || rewiredId < 0)
        {
            return -1;
        }

        foreach ((ulong steamId, RemotePad pad) in _pads)
        {
            if (pad.Pad.RewiredPlayerId != rewiredId || _host.Find(steamId) is not { IsJoined: true } friend)
            {
                continue;
            }

            // A friend who can't press anything right now (silent, unplugged, or the AI plays for them) gets no wait.
            if (friend.Link.IsLagging || !friend.PadConnected || Now - friend.Link.LastHeardMicros > PadSilenceMicros || _standIn.IsStandingIn(rewiredId))
            {
                return -1;
            }

            long roundTrip = friend.Link.LastRoundTripMicros >= 0 ? friend.Link.LastRoundTripMicros : 60_000;
            long render = _relay.StreamTo(steamId) is { ReportMicros: not long.MinValue } stream && Now - stream.ReportMicros < 3_000_000
                ? stream.Report.RenderBehindMicros
                : 30_000;
            long playout = (friend.Received?.BufferedFrames ?? 2) * 1_000_000L / PadInputSender.FrameRate;
            return roundTrip + render + playout;
        }

        return -1;
    }

    private Campaign.Menus.PadOwner? PadOwnerOf(int gamePlayer)
    {
        if (_host == null || gamePlayer < 0)
        {
            return null;
        }

        foreach ((ulong steamId, RemotePad pad) in _pads)
        {
            if (pad.GamePlayer == gamePlayer)
            {
                return new Campaign.Menus.PadOwner(steamId, pad.DisplayName);
            }
        }

        foreach ((ulong steamId, (RemotePad pad, _)) in _parked)
        {
            if (pad.GamePlayer == gamePlayer)
            {
                return new Campaign.Menus.PadOwner(steamId, $"{pad.DisplayName} (dropped)");
            }
        }

        return null;
    }

    private void UpdateAchievements()
    {
        NoteMatchWatchers();
        SendEarnedAchievements();
        UnlockWaitingAchievements();
    }

    private void NoteMatchWatchers()
    {
        if (_host == null)
        {
            return;
        }

        int match = MatchSetup.LoadedSerial;
        foreach (ulong steamId in _pads.Keys)
        {
            if (_relay.StreamTo(steamId) is { Streaming: true })
            {
                _achievements.Watching(steamId, match);
            }
        }
    }

    private void SendEarnedAchievements()
    {
        while (AchievementMirror.TryTakeEarned(out EarnedMoment moment))
        {
            try
            {
                HostEarned(moment);
            }
            catch (Exception ex)
            {
                ModLog.Warn($"Achievements: couldn't send {moment.Name}: {ModLog.SafeErrorText(ex)}");
            }
        }
    }

    private void HostEarned(in EarnedMoment moment)
    {
        string achievement = moment.Name;
        if (_host == null)
        {
            ModLog.Info($"Achievements: {achievement} was earned as the session ended; not sent.");
            return;
        }

        MomentSource source = AchievementMirror.SourceOf(achievement);
        MomentShares shares = _achievements.Record(achievement, source, moment.Match, moment.RunShared, _pads.Keys.Concat(_parked.Keys));
        if (!shares.FirstTime && shares.NewlyOwed.Count == 0)
        {
            return; // earned again in a match the same friends were sent it for: nothing new to send
        }

        var sentTo = new List<string>();
        var later = new List<string>();
        var sent = new AchievementMoment(achievement, Math.Max(0, moment.Match), source == MomentSource.Run);
        foreach (ulong steamId in shares.NewlyOwed)
        {
            if (_host.Find(steamId) is { IsJoined: true } && _host.SendAchievement(steamId, sent))
            {
                sentTo.Add(FriendLabel(steamId));
            }
            else
            {
                later.Add(FriendLabel(steamId));
            }
        }

        string notShared = shares.NotShared.Count == 0 ? string.Empty
            : $"; not for {string.Join(", ", shares.NotShared.Select(FriendLabel))} " +
              (source == MomentSource.Run ? "(the host's run isn't the shared co-op run)" : "(they didn't watch that match)");
        ModLog.Info($"Achievements: {achievement} earned in this session; sent to {(sentTo.Count == 0 ? "nobody now" : string.Join(", ", sentTo))}" +
            $"{(later.Count == 0 ? string.Empty : $"; {string.Join(", ", later)} get it when they're back")}{notShared}.");
    }

    private string FriendLabel(ulong steamId) =>
        _pads.TryGetValue(steamId, out RemotePad? pad) ? pad.Tag
        : _parked.TryGetValue(steamId, out (RemotePad Pad, TimeSpan Until) parked) ? parked.Pad.Tag
        : Tag(steamId);

    private void SendMissedAchievements(ulong steamId, string tag)
    {
        if (_host == null || !ModSettings.ShareAchievements)
        {
            return;
        }

        // Each as it was owed: with its match and whether it's the run's, so their game checks it against its own play (D135).
        IReadOnlyList<AchievementMoment> owed = _achievements.OwedTo(steamId);
        int sent = owed.Count(moment => _host.SendAchievement(steamId, moment));
        if (owed.Count > 0)
        {
            ModLog.Info($"Achievements: sent {tag} the {sent} of play they shared this session ({string.Join(", ", owed.Select(MomentWords))}).");
        }
    }

    private void StartHosting()
    {
        ulong lobby = LobbyId;
        NewLogTagKey(); // this hosting session's log tags (OnlineSession.LogTags.cs)


        ISessionTransport inner = _direct!;
        var transport = new RetryingTransport(inner);
        _hostTransport = transport;
        ulong hosting = HostSession.NewHostingSession(); // in every welcome, and the progress batches' session (D34)
        _campaign.HostingSession = hosting;
        _host = new HostSession(_identity, transport, MaxFriends, hosting)
        {
            AdmitOnly = UiCheckHolds.AdmitOnly(TourRuns, _self),
            StreamMessages = _relay.StartHosting(transport),
            CampaignMessages = _campaign.StartHosting(transport),
        };
        _campaign.QueuedBytesSource = transport.QueuedBytes;
        PollMembers();
        InstallInputHook();
        ModLog.Info("Direct online: hosting on TCP port 27620.");
    }

    private bool StartFriend(ulong host, string hostName, bool solo)
    {
        LocalPad? pad = null;
        LocalKeyboard? keyboard = null;
        if (_tourPadFriend)
        {
            _inputWhy = "the check tour asked for a pad";
        }
        else if (!ChooseInput(out pad, out keyboard))
        {
            return false;
        }

        if (solo && pad is { OwnerJoined: true })
        {
            // The test's virtual pad would join as a second player, and the first (this pad's) would be left without a
            // controller: the menus follow the first player, so nothing would answer the pad.
            int gamePlayer = RewiredPlayerInputAssigner.GetPlayerId(pad.OwnerPlayerId);
            ModLog.Warn($"Online one-PC test ({SoloKey}): your pad is already a player in this game (game player {gamePlayer}), so the test can't take it over. " +
                $"Restart the game, then press Shift+F7 and {SoloKey} at the title screen before pressing anything on the pad.");
            Notify(NoticeId.OnePcTest, $"{SoloKey} needs a fresh start: restart the game, then Shift+F7 and {SoloKey} at the title screen, before pressing anything on the pad.");
            return false;
        }

        _localPad = pad;
        _localKeyboard = keyboard;
        _controls = keyboard?.Controls ?? (pad == null ? null : PadRemapReader.Read(pad, NextControlsGeneration()));
        NotePadName();
        if (solo)
        {
            NativeLobby.AvatarCache.SetStandIn(SoloSeatId, _self);
        }

        _solo = solo;
        _hostName = hostName;
        _hostSteamId = host;
        _friendLastPackets = 0;
        _friendLastBytes = 0;
        _friendLastReport = _clock.Elapsed;
        _soloHolds = solo ? new HoldMatcher() : null;
        _soloHoldErrorMs.Clear();
        _soloHoldsLogged = 0;
        _localPadWasConnected = true;
        _padBack = true;
        _rejoinUntil = TimeSpan.MinValue;
        _momentInbox.Clear(); // what waited for an earlier session's play isn't this one's
        _sharedPlay.Clear();
        _streamClient = _relay.StartFriend(new CurrentFriendTransport(this), host, hostName, measureOnly: solo);
        // The one-PC test's friend is this same game: it never follows the campaign (that would load the host's own
        // scenes over them); the host's campaign messages to it are taken and dropped. A friend follows from BeginPlay on
        // (OnlineSession.Lobby.cs): until the host's game starts, the lobby is all that's joined.
        _campaignFromHost = solo ? static (_, _, _, _) => true : null;
        StartFriendSession(host);
        InstallInputHook();
        string device = pad != null ? $"your pad (\"{pad.Joystick.name}\", {pad.DeviceType})" : keyboard != null ? "your keyboard and mouse" : "the check tour's stream of a pad";
        if (!solo)
        {
            SayDeviceStays(device);
        }

        ModLog.Info(solo
            ? $"Online one-PC test: {device} goes out over Steam to yourself as a friend ({_inputWhy})" +
              (keyboard != null ? "; the keyboard stays on this game's own player too, so both move together." : ".") + " Saying hello..."
            : $"Online: saying hello to {Tag(host)} with {device} ({_inputWhy})...");
        return true;
    }

    private void PollMembers()
    {
        _host?.SetMembers(LobbyMembers);
        _leaving.Prune(LobbyMembers, Now);
    }

    private void Drain(long now)
    {

            _drainNow = now;
            if (_host != null)
            {
                _direct?.Drain(Channel.Realtime, (sender, _, payload) =>
                {
                    HostReceive(sender, Channel.Realtime, payload, now);
                    return true;
                }, SessionTiming.RealtimeMessagesPerDrain);
                _direct?.Drain(Channel.Events, (sender, _, payload) =>
                {
                    HostReceive(sender, Channel.Events, payload, now);
                    return true;
                }, SessionTiming.EventMessagesPerDrain);
            }

            if (_friend != null)
            {
                _direct?.Drain(Channel.Realtime, (sender, _, payload) =>
                {
                    _friend.Receive(sender, Channel.Realtime, payload, now);
                    return true;
                }, SessionTiming.RealtimeMessagesPerDrain);
                _direct?.Drain(Channel.Events, (sender, _, payload) =>
                {
                    _friend.Receive(sender, Channel.Events, payload, now);
                    return true;
                }, SessionTiming.EventMessagesPerDrain);
                _direct?.Drain(Channel.Bulk, (sender, _, payload) =>
                {
                    _friend.Receive(sender, Channel.Bulk, payload, now);
                    return true;
                }, SessionTiming.BulkMessagesPerDrain);
            }

            return;


    }

    private void FlushRetries()
    {
        if (_hostTransport != null)
        {
            _hostTransport.Flush();
            while (_hostTransport != null && _hostTransport.TryTakeOverflow(out ulong friend))
            {
                ModLog.Warn($"Online: {Tag(friend)} can't keep up: more than {RetryingTransport.DefaultMaxQueuedBytesPerPeer / 1024 / 1024} MB waits to go to them; " +
                    "dropping them (they rejoin by themselves and get everything again).");
                _host?.Remove(friend, LeaveReason.TimedOut);
            }
        }

        if (_friendRetrying != null)
        {
            _friendRetrying.Flush();
            if (_friendRetrying.TryTakeOverflow(out _))
            {
                ModLog.Warn("Online: too much waits to go to the host; leaving the session (it rejoins by itself).");
                _friend?.Leave(LeaveReason.TimedOut);
            }
        }
    }

    private static void LogRetries(string direction, RetryingTransport? transport)
    {
        if (transport is { Held: > 0 })
        {
            ModLog.Info($"Online: reliable sends {direction}: {transport.Held} refused by Steam for a moment and kept, {transport.Resent} resent, " +
                string.Create(CultureInfo.InvariantCulture, $"{transport.Discarded} dropped with their peer; at most {transport.PeakQueuedBytes / 1024.0:0.0} KB waited; {transport.Overflows} peer(s) couldn't keep up."));
        }
    }

    private static long ArrivalMicros() =>
        FrameClock.NowMicros;

    private bool FriendStreamMessage(ulong sender, Channel channel, ReadOnlySpan<byte> message, long nowMicros) =>
        _streamClient?.Receive(sender, channel, message, ArrivalMicros()) ?? false;

    private void DrainHostRealtime(long now)
    {
        _direct?.Drain(Channel.Realtime, (sender, _, payload) => { HostReceive(sender, Channel.Realtime, payload, now); return true; }, SessionTiming.RealtimeMessagesPerDrain);
    }

    private void HostReceive(ulong sender, Channel channel, ReadOnlySpan<byte> payload, long now)
    {
        if (_host == null)
        {
            return;
        }

        _inbound.Read(sender, payload.Length); // the 10 s inbound line's "read here" (OnlineSession.Admission.cs)
        if (LobbyId != 0 && Array.IndexOf(LobbyMembers, sender) < 0 && _clock.Elapsed - _lastMemberRefresh >= TimeSpan.FromMilliseconds(100))
        {
            _lastMemberRefresh = _clock.Elapsed;
            PollMembers();
        }

        _host?.Receive(sender, channel, payload, now);
    }

    private void HandleHostEvents(long now, bool closing = false, bool removeGamePlayers = true)
    {
        if (_host == null)
        {
            return;
        }

        while (_host.TryTakeEvent(out HostEvent e))
        {
            string tag = Tag(e.SteamId);
            switch (e.Kind)
            {
                case HostEventKind.JoinRequested:
                    _linkBrokeAt.Remove(e.SteamId);
                    _leaving.Back(e.SteamId); // a hello: arriving for real again
                    AcceptFriend(e, tag, now);
                    break;
                case HostEventKind.Refused:
                    LogRefusal(e, tag);
                    break;
                case HostEventKind.Joined:


                    _relay.FriendJoined(e.SteamId);
                    HostFriendArrived(e.SteamId); // the campaign reaches them once they follow (OnlineSession.Lobby.cs); the one-PC test's friend has a seat and a flow too (OnlineSession.OnePc.cs)
                    SendMissedAchievements(e.SteamId, tag);
                    break; // logged when accepted
                case HostEventKind.Rejoined:
                    // Their session restarted before ours noticed (or their Steam session broke): same seat and pad, and
                    // everything a rejoining friend gets, again. Their pad stream starts over, and so does its report.
                    ModLog.Info($"Online: {tag} said hello again (their session restarted); they get the current match's setup, the campaign and what they may have missed again.");
                    _linkBrokeAt.Remove(e.SteamId);
                    if (_pads.TryGetValue(e.SteamId, out RemotePad? again))
                    {
                        UnassignDisconnectedController(again);
                        again.Participation.Connected();
                        MatchInput(again, e.Hello, tag); // they may have come back with another pad, or the other kind of input
                        again.ResetReport(_clock.Elapsed, _host.Find(e.SteamId)?.Link.BytesIn ?? 0);
                        TellPadDevice(e.SteamId, again.Pad);
                    }

                    _relay.FriendJoined(e.SteamId);
                    HostFriendArrived(e.SteamId);
                    SendMissedAchievements(e.SteamId, tag);
                    break;
                case HostEventKind.LobbyMember:
                    HostMemberSays(e.SteamId, tag, e.Member, now);
                    break;
                case HostEventKind.Lagging:
                    ModLog.Warn($"Online: nothing from {tag} for {SessionTiming.LaggingAfterMicros / 1_000_000} s; their pad went neutral after a quarter second of silence.");
                    break;
                case HostEventKind.Recovered:
                    ModLog.Info($"Online: {tag} is back.");
                    break;
                case HostEventKind.PadDisconnected:
                    PadAway(e.SteamId, tag, e.Away);
                    break;
                case HostEventKind.PadReconnected:
                    if (PadAwayLine(e.SteamId, tag))
                    {
                        ModLog.Info(e.Away switch
                        {
                            PadAwayReason.ChangingControls => $"Online: {tag} is back from changing their controls (their new ones follow if they changed).",
                            PadAwayReason.InSettings => $"Online: {tag} is back from their own settings.",
                            _ => $"Online: {tag}'s pad is back.",
                        });
                    }

                    break;
                case HostEventKind.PadDeviceChanged:
                    PadDeviceChanged(e.SteamId, tag, e.DeviceType);
                    break;
                case HostEventKind.BindingsChanged:
                    ApplyControls(e.SteamId, tag);
                    break;
                case HostEventKind.PromptNamesChanged:
                    PromptNamesArrived(e.SteamId, tag);
                    break;
                case HostEventKind.Left:
                    if (e.Reason == LeaveReason.Quit && e.SteamId != _self)
                    {
                        // They leave the Steam lobby too, but its member list names them for a while yet: not arriving meanwhile
                        // (the board published next would show them Joining, their seat held).
                        _leaving.Left(e.SteamId, Now);
                    }

                    HostFriendGone(e.SteamId);
                    _relay.FriendLeft(e.SteamId);
                    _campaign.FriendLeft(e.SteamId);
                    _hostTransport?.Forget(e.SteamId);
                    _linkBrokeAt.Remove(e.SteamId);
                    // No CloseSession here: it would throw away the goodbye just queued to them. Steam closes idle
                    // sessions by itself.
                    if (!_pads.Remove(e.SteamId, out RemotePad? pad))
                    {
                        ModLog.Info($"Online: {tag} left the session ({e.Reason}).");
                    }
                    else if (closing)
                    {
                        // Decided here, never by the reason a friend sent: only the host closing removes a pad at once.
                        ModLog.Info($"Online: {tag} left the session ({e.Reason}).");
                        RemoveForGood(pad, removeGamePlayers);
                    }
                    else if (e.SteamId == _self && e.Reason == LeaveReason.Quit)
                    {
                        // The one-PC test stopped (Ctrl+F6): nobody comes back for this pad, and the menus follow the first
                        // player, which it is (the test starts at the title), so it goes now, with its game player. Not mid-match:
                        // removing a player there pauses the match for the controller screen, so it goes once it's over.
                        StopSoloPad(pad);
                    }
                    else
                    {
                        // Left's rule (OnlineSession.Lobby.cs): in the lobby a deliberate leave frees the seat at once and a drop keeps it 30 s; in a game it's kept
                        // the 2 minutes, whatever they said. Removed goes at once, or once the match in play is over.
                        TimeSpan keep = KeepSeatFor(e.Reason);
                        pad.Pad.ApplyNeutral(); // what they hold when they're back counts once let go
                        UnassignDisconnectedController(pad);
                        LogLinkTotals(pad, "so far");
                        LogMapsSummary(pad, "so far (their player is kept, and its maps checked, while they're away)");
                        if (keep == TimeSpan.Zero && MatchSetup.CurrentMatch(out _).IsNone)
                        {
                            ModLog.Info($"Online: {tag} left the session ({e.Reason}); their seat is free now.");
                            if (e.Reason == LeaveReason.Removed)
                            {
                                NotifyText(NoticeId.FriendRemoved, $"{pad.DisplayName} was removed.", $"{tag} was removed.");
                            }
                            else
                            {
                                NotifyAbout(e.SteamId, NoticeId.FriendLeft, pad.DisplayName);
                            }

                            _standIn.Forget(pad.Pad.RewiredPlayerId);
                            RemoveForGood(pad, removeGamePlayer: true);
                            break;
                        }

                        string kept = keep >= TimeSpan.FromMinutes(1) ? $"{keep.TotalMinutes:0} minutes" : $"{keep.TotalSeconds:0} s";
                        _parked[e.SteamId] = (pad, _clock.Elapsed + keep);
                        NotifyAbout(e.SteamId, NoticeId.FriendDropped, pad.DisplayName);
                        ModLog.Info($"Online: {tag} left the session ({e.Reason}). Their {pad.Pad.Kind.ToLowerInvariant()} stays on Rewired player {pad.Pad.RewiredPlayerId} " +
                            $"(game player {pad.GamePlayer}), standing still, for {kept}: if they come back by then, they're the same player again.");
                    }

                    break;
            }
        }
    }

    private void AcceptFriend(in HostEvent e, string tag, long now)
    {
        // Removed from this lobby by the host: refused until the session ends (their parked seat went with it).
        if (_removed.Contains(e.SteamId))
        {
            ModLog.Info($"Online: {tag} was removed from this session, so they don't get a seat.");
            _host!.Refuse(e.SteamId, RejectReason.Removed);
            return;
        }

        // Only gamepad families: anything else from the network would make the game treat the pad as a keyboard.
        EInputDeviceType deviceType = VirtualPad.GamepadTypeFrom(e.Hello.DeviceType);
        if (_pads.Remove(e.SteamId, out RemotePad? stale))
        {
            // Not expected (their leaving comes first and parks the pad), but their pad and game player are still theirs:
            // taken back as a parked pad, below.
            ModLog.Warn($"Online: {tag} said hello again while their {stale.Pad.Kind.ToLowerInvariant()} was still in use; they get the same one back.");
            _parked[e.SteamId] = (stale, _clock.Elapsed + ParkFor);
        }

        if (_parked.Remove(e.SteamId, out (RemotePad Pad, TimeSpan Until) parked))
        {
            if (!_host!.Accept(e.SteamId, (byte)parked.Pad.Pad.RewiredPlayerId, now))
            {
                _parked[e.SteamId] = parked;
                return;
            }

            parked.Pad.ResetReport(_clock.Elapsed, 0);
            parked.Pad.Participation.Connected();
            parked.Pad.RemovalDeferred = false;
            MatchInput(parked.Pad, e.Hello, tag); // they may have come back with another pad, or the other kind of input
            TellPadDevice(e.SteamId, parked.Pad.Pad);
            _pads[e.SteamId] = parked.Pad;
            _refusals.Remove(e.SteamId);
            NotifyAbout(e.SteamId, NoticeId.FriendBack, parked.Pad.DisplayName);
            ModLog.Info($"Online: {tag} is back: same {parked.Pad.Pad.Kind.ToLowerInvariant()}, Rewired player {parked.Pad.Pad.RewiredPlayerId}, game player {parked.Pad.GamePlayer}.");
            return;
        }

        // Only the host's Steam friends get a seat (a friends-only lobby can still be entered by its id, or through a
        // friend of a friend). When Steam can't tell, they're refused too (D134). Only the one-PC test's own friend
        // (this same account) is exempt, also while the test runs.


        // Seats kept for friends who dropped count too (HostSession counts only friends in the session): a newcomer
        // mustn't take a dropped friend's player.
        if (_pads.Count + _parked.Count >= MaxFriends)
        {
            ModLog.Info($"Online: no seat for {tag}: {_pads.Count} friend(s) in and {_parked.Count} kept for friends who dropped out.");
            _host!.Refuse(e.SteamId, RejectReason.SessionFull);
            return;
        }

        VirtualController? pad;
        string problem;
        try
        {
            pad = CreateController(e.Hello, $"T2TOnline net:{tag}", -1, null, null, out problem);
        }
        catch (Exception ex)
        {
            pad = null;
            problem = ModLog.SafeErrorText(ex);
            ModLog.Error("Online: creating a friend's virtual controller threw", ex);
        }

        if (pad == null)
        {
            ModLog.Warn($"Online: no {(e.Hello.Input == InputKind.KeyboardMouse ? "virtual keyboard" : "virtual pad")} for {tag}: {problem}. Refusing them.");
            _host!.Refuse(e.SteamId, RejectReason.NoControllerSlot);
            return;
        }

        if (!_host!.Accept(e.SteamId, (byte)pad.RewiredPlayerId, now))
        {
            pad.Dispose(); // they stopped waiting meanwhile
            return;
        }

        var remote = new RemotePad(pad, e.SteamId, DisplayNameOf(e.SteamId));
        NoteMapsBuilt(remote, pad.IsKeyboard ? "made, empty until their controls arrive" : "made with the game's gamepad maps (their controls come next)");
        remote.ResetReport(_clock.Elapsed, 0);
        TellPadDevice(e.SteamId, pad);
        _pads[e.SteamId] = remote;
        _refusals.Remove(e.SteamId);
        NotifyAbout(e.SteamId, NoticeId.FriendJoined, remote.DisplayName);
        ModLog.Info(pad.IsKeyboard
            ? $"Online: {tag} joined (T2T Online {SentText.Release(e.Hello.ModVersion)}, keyboard and mouse): their keyboard drives a virtual keyboard on Rewired player {pad.RewiredPlayerId}, " +
              "bound from their own maps once those arrive. They press Space or Return (any key their Activation map binds) to join the game."
            : $"Online: {tag} joined (T2T Online {SentText.Release(e.Hello.ModVersion)}, {deviceType}): their pad drives a virtual pad on Rewired player {pad.RewiredPlayerId}. " +
              "They press their join button to join the game.");

        // Same protocol, another release: said on screen too, after the join line (a notice shows one at a time).
        if (ModVersion.MismatchNotice(tag, SentText.Release(e.Hello.ModVersion), hosting: true) is { } versions)
        {
            ModLog.Warn($"Online: {versions}");
            NotifyAbout(e.SteamId, NoticeId.ReleaseDiffers, remote.DisplayName);
        }
    }

    private void HandleFriendEvents()
    {
        if (_friend == null)
        {
            return;
        }

        while (_friend != null && _friend.TryTakeEvent(out FriendEvent e))
        {
            string where = _solo ? "Online one-PC test" : "Online";
            switch (e.Kind)
            {
                case FriendEventKind.Joined:
                    // Whether this is a first join or a return, the pad must be ours (a first join can time out while
                    // the host loads, and then comes in through the rejoin path).
                    bool returning = _everJoined;
                    bool relinked = _relinking;
                    _everJoined = true;
                    _relinking = false;
                    _hostClosedLinkAt = TimeSpan.MinValue;
                    _rejoinUntil = TimeSpan.MinValue;
                    if (!_solo)
                    {
                    }

                    // Not while it's lent to the friend's own menu: it's taken back when that closes (OnlineSession.Remap.cs). Not in the
                    // lobby phase at all: a friend's device stays theirs until BeginPlay (OnlineSession.Lobby.cs).
                    if (DeviceWithHost && _localPad is { IsDetached: false } && !DeviceLent)
                    {
                        _localPad.Detach();
                    }

                    if (DeviceWithHost && _localKeyboard is { IsDetached: false } && !_solo && !DeviceLent)
                    {
                        _localKeyboard.Detach();
                    }

                    _relay.FriendSessionJoined(_friend.Welcome.Slot,
                        _friend.Welcome.Phase == T2TOnline.Core.Protocol.SessionPhase.Playing);
                    if (!_solo)
                    {
                        MomentsWelcomed(_friend.Host, _friend.Welcome.HostingSession);
                    }

                    if (!_solo)
                    {
                        _campaign.LinkJoined(); // a rejoining friend is new to the host's campaign link: where we are goes out again
                        FriendWelcomed(returning, relinked); // the flow says what comes next: the lobby, or following at once
                        break;
                    }

                    SoloWelcomed();
                    if (relinked)
                    {
                        ModLog.Info($"{where}: back in after the Steam session restarted, as Rewired player {_friend.Welcome.Slot} again; the host resends what we may have missed.");
                        break;
                    }

                    if (returning)
                    {
                        ModLog.Info($"{where}: back in, as Rewired player {_friend.Welcome.Slot} again.");
                        NotifyText(NoticeId.OnePcTest, $"Back in {_hostName}'s game.", $"Back in {HostTag()}'s game.");
                        break;
                    }

                    // Only the one-PC test comes here: a real friend's welcome went to the flow above.
                    if (_localKeyboard != null)
                    {
                        ModLog.Info($"{where}: joined your own session: your keyboard now drives Rewired player {_friend.Welcome.Slot} on this game, through Steam. Press Space or Return to join; {SoloKey} gives the keyboard back.");
                        Notify(NoticeId.OnePcTest, $"One-PC test: press Space to join as the friend. {SoloKey} stops.");
                        break;
                    }

                    ModLog.Info($"{where}: joined your own session: your pad now drives Rewired player {_friend.Welcome.Slot} on this game, through Steam, and this game no longer reacts to it. Press the join button to join; {SoloKey} gives the pad back.");
                    Notify(NoticeId.OnePcTest, $"One-PC test: press A / Cross to join as the friend. {SoloKey} stops.");
                    break;
                case FriendEventKind.PadDeviceSeen:
                    PadDeviceSeen(e.DeviceType);
                    break;
                case FriendEventKind.BoardChanged:
                    if (_solo)
                    {
                        SoloBoardChanged();
                    }
                    else
                    {
                        FriendBoardChanged();
                    }

                    break;
                case FriendEventKind.Rejected:
                    ModLog.Warn($"{where}: the host refused us: {_friend.RejectReason}.");
                    NotifyText(NoticeId.JoinRefused, $"{_hostName}'s game refused you: {RejectSentence(_friend.RejectReason, toFriend: true)}.",
                        $"{HostTag()}'s game refused you: {RejectSentence(_friend.RejectReason, toFriend: true)}.");
                    if (!_solo)
                    {
                        _failure = JoinFailures.FromReject(_friend.RejectReason);
                        ModLog.Info(LobbyMeter.JoinFailed(_failure.Value, RowAgeSeconds()));
                    }

                    EndFriend();
                    break;
                case FriendEventKind.Lagging:
                    ModLog.Warn($"{where}: nothing from the host for {SessionTiming.LaggingAfterMicros / 1_000_000} s.");
                    break;
                case FriendEventKind.Recovered:
                    ModLog.Info($"{where}: the host is back.");
                    break;
                case FriendEventKind.AchievementEarned:
                    ReceiveAchievement(e.Moment);
                    break;
                // Not only a timeout: the host also drops a friend it saw leave the lobby (ours may have been a Steam blip
                // while we're getting back in), and a goodbye that didn't decode says nothing final. D22: we come back.
                case FriendEventKind.Ended when (_friend.EndReason is LeaveReason.TimedOut or LeaveReason.LeftLobby or LeaveReason.None) && CanRejoin():
                    LeaveReason lost = _friend.EndReason;
                    if (_everJoined && !_solo)
                    {
                        Run(_flow.Handle(LobbyEvent.LinkLost, Now));
                    }
                    else if (_everJoined)
                    {
                        SoloLinkLost();
                    }

                    // From the lobby the flow gives up sooner than this window (LobbyTiming) and ends the session then: the line says the sooner.
                    double rejoinFor = (_rejoinUntil - _clock.Elapsed).TotalSeconds;
                    if (_everJoined && !_solo && _flow.Friend == LobbyFriendState.Lost)
                    {
                        rejoinFor = Math.Min(rejoinFor, _flow.RejoinSecondsLeft(Now));
                    }

                    ModLog.Warn(_everJoined
                        ? $"{where}: lost the host ({lost}); trying to rejoin by ourselves for up to {rejoinFor:0} s ({(_solo ? SoloKey : LeaveWay)} stops)."
                        : $"{where}: the host hasn't answered yet; saying hello again for up to {rejoinFor:0} s more (they may be loading; {LeaveWay} stops).");
                    StartFriendSession(_friend!.Host);
                    break;
                case FriendEventKind.Ended:
                    LeaveReason ended = _friend.EndReason;
                    bool joined = _everJoined;
                    bool soloStopped = _solo && ended == LeaveReason.Quit;
                    ModLog.Info($"{where}: session over ({ended}; your controls went to the host {_friend.BindingsSent} time(s), your prompt names {_friend.PromptNamesSent}).");
                    if (!_solo)
                    {
                        _failure = JoinFailures.FromLeave(ended, joined);
                    }

                    EndFriend();
                    if (!soloStopped)
                    {
                        // The one-PC test's own stop is told on the host's side (its pad and player go).
                        NotifyText(NoticeId.SessionOver, $"{EndSentence(ended, joined, _hostName)} {PadBackNotice()}", $"{EndSentence(ended, joined, HostTag())} {PadBackNotice()}");
                        NotifyPadBack();
                    }

                    break;
            }
        }
    }

    private void StartFriendSession(ulong host)
    {

            _friendRetrying = new RetryingTransport(_direct!);

        (InputKind input, byte device) = FriendInput();
        _friend = new FriendSession(_identity, host, input, device, _friendRetrying)
        {
            StreamMessages = FriendStreamMessage,
            CampaignMessages = FriendCampaignMessage,
        };
        if (_controls != null)
        {
            _friend.SetBindings(_controls); // sent after every welcome
        }

        _friend.Start(Now);
        _friendLastPackets = 0;
        _friendLastBytes = 0;
        _friendLastReport = _clock.Elapsed;
    }

    private bool CanRejoin()
    {
        if (_friend == null || LobbyId == 0 || Campaign.SaveBackups.BlocksSessions(out _))
        {
            return false;
        }

        if (_rejoinUntil == TimeSpan.MinValue)
        {
            _rejoinUntil = _clock.Elapsed + (_everJoined ? ParkFor : FirstJoinRetryFor);
        }

        return _clock.Elapsed < _rejoinUntil;
    }

    private void EndFriend()
    {
        if (_friend == null)
        {
            return;
        }

        bool solo = _solo;
        if (!solo)
        {
            FlowLeaving("the session ended");
        }

        EndFriendSide("the session ended", sayGoodbye: false);
        if (!solo)
        {
            LeaveAll("the session ended");
        }

        RemoveInputHookIfIdle();
    }

    private void EndFriendSide(string reason, bool sayGoodbye)
    {
        // The steps below give back everything a play period took, in their proven order, on every way out: the flow's EndPlay is this on a session's end.
        _playOn = false;
        FriendSession? friend = _friend;
        if (friend != null)
        {
            if (sayGoodbye)
            {
                Step("saying goodbye to the host", () => friend.Leave());
            }

            Step("the friend report", () => ReportFriend(final: true));
            Step("the shared moments left", SayMomentsLeft);
        }

        Step("ending the question about the host's match", () => EndFollowQuestion(reason));
        Step("ending your own menu", () => EndOwnMenu(reason));
        if (_localPad is { IsDetached: true })
        {
            LocalPad pad = _localPad;
            Step("giving the pad back", () => _padBack = pad.GiveBackToOwner());
        }

        if (_localKeyboard is { IsDetached: true })
        {
            LocalKeyboard keyboard = _localKeyboard;
            Step("giving the keyboard and mouse back", keyboard.GiveBack);
        }

        Step("unpinning the button prompts", () => UnpinPrompts(reason));
        ForgetPromptNames();
        _localPad = null;
        _localKeyboard = null;
        _controls = null;
        _friend = null;
        // Hosting also passes through EndFriendSide while shutting down. Keep its
        // transport until the host has sent its goodbye and the outer cleanup disposes it.
        if (_host == null)
        {
            Step("closing the friend's direct network", () => _direct?.Dispose());
            _direct = null;
        }
        LogRetries("to the host", _friendRetrying);
        _friendRetrying = null;
        Step("stopping the match stream from the host", () => _relay.StopFriend(reason, backToMenu: !_gameClosing));
        Step("stopping following the host's campaign", () => _campaign.StopFollowing(reason, _gameClosing));
        _streamClient = null;
        _campaignFromHost = null;
        _rejoinUntil = TimeSpan.MinValue;
        _dropUntil = TimeSpan.MinValue;
        _everJoined = false;
        _relinking = false;
        _hostClosedLinkAt = TimeSpan.MinValue;
        _solo = false;
        _soloHolds = null;
        _soloFlow = null;
        _soloReady = false;
        _soloHomeAt = TimeSpan.MinValue;
        _tourPadFriend = false;
        _tourHoldHello = false;
        _tourFriendHeld = PadButtons.None;
    }

    private void RelayJoins()
    {
        foreach (RemotePad pad in _pads.Values)
        {
            var assignment = UnityEngine.Object.FindObjectOfType<Il2CppTape2Tape.Hockey.UI.ControllerAssignmentMenu>();
            bool assignmentOpen = assignment != null && assignment.gameObject.activeInHierarchy;
            bool restored = ParticipantRestored(pad.SteamId);
            ParticipationState before = pad.Participation.State;
            pad.Participation.Observe(restored, assignmentOpen, pad.GamePlayer >= 0);
            if (before != pad.Participation.State)
            {
                ModLog.Info($"Participant: {pad.Tag} generation {pad.Participation.Generation}: {before} -> {pad.Participation.State}; game player {pad.GamePlayer}.");
            }
            if (!pad.Participation.InputAllowed)
            {
                pad.Pad.ApplyNeutral();
                continue;
            }
            int gamePlayer = GameJoin.TryRelay(pad.Pad, pad.JoinLabel);
            if (gamePlayer != pad.GamePlayer)
            {
                ModLog.Info(gamePlayer >= 0
                    ? $"Online: {pad.Tag}'s {pad.Pad.Kind.ToLowerInvariant()} is game player {gamePlayer}."
                    : $"Online: {pad.Tag}'s {pad.Pad.Kind.ToLowerInvariant()} is no longer a joined player; they press their join button to join again.");
                pad.GamePlayer = gamePlayer;
                if (gamePlayer >= 0)
                {
                    NoteLateJoiner(pad, gamePlayer); // during a seated run: on the team from the next match (OnlineSession.TeamSeats.cs)
                }
            }
        }
    }

    private void OnInputSourceUpdate()
    {
        if (_faulted || _broken)
        {
            return;
        }

        try
        {
            long now = Now;
            // Nothing of ours goes to the host while our own game has our device (our own menu, our new-unlocks screen, the question
            // about a match that couldn't load here: DeviceLent), nor in the lobby phase, where the keyboard, as the pad (never detached
            // before BeginPlay), is this game's own.
            if (_friend is { State: FriendSessionState.Joined } && DeviceWithHost && _localKeyboard != null && !DeviceLent)
            {
                SendKeyboard(_localKeyboard, _friend, now);
            }

            if (_friend is { State: FriendSessionState.Joined } && _localPad is { IsDetached: true } && !DeviceLent)
            {
                int takenFrom = _localPad.KeepDetached();
                if (takenFrom >= 0)
                {
                    NoteTakenBack(takenFrom, "pad");
                }

                bool connected = _localPad.IsConnected;
                _friend.SetPadConnected(connected);
                if (connected && _direct is not { Cut: true })
                {
                    (PadButtons held, float lx, float ly, float rx, float ry, float lt, float rt) = _localPad.Read();
                    MySettingsPad(ref held, ref lx, ref ly, ref rx, ref ry, ref lt, ref rt); // My Settings' press, kept from the host (OnlineSession.MySettings.cs)
                    _friend.SendPad(now, held, lx, ly, rx, ry, lt, rt);
                    ClientSkatingPreview.SamplePad(lx, ly,
                        held == PadButtons.None && lt < 0.1f && rt < 0.1f &&
                        (_controls == null || _controls.Source == BindingSource.GameDefaults),
                        _friend.Link.LastRoundTripMicros);
                    NoteOwnBrawlPad(held, lx, ly, rx, ry, lt, rt, now); // in the host's brawl: its line's presses (OnlineSession.Brawl.cs)
                    _soloHolds?.ObserveSent(now, held);
                    NotePadPress(held, lt, rt); // the cursor hides at a press, as for a pad on a player (OnlineSession.Cursor.cs)
                }
            }

            if (_tourPadFriend && _friend is { State: FriendSessionState.Joined } && _direct is not { Cut: true })
            {
                _friend.SendPad(now, _tourFriendHeld, 0, 0, 0, 0, 0, 0);
            }

            long feedStart = InputCostStart();
            if (_host != null)
            {
                DrainHostRealtime(now);
                // By pad, then friend: the friends collection is an interface, whose enumerator would be a new object each update.
                foreach ((ulong steamId, RemotePad pad) in _pads)
                {
                    if (_host.Find(steamId) is not { } friend)
                    {
                        continue;
                    }

                    // A stream of the other kind than their controller (a hello with the other device too soon after the last
                    // rejoin: the swap waits for their controls, ApplyControls): the controller stands still until then, not
                    // on whatever it last had (a custom controller keeps its values until they're changed).
                    if (pad.Pad is VirtualKeyboard keyboard)
                    {
                        if (friend.Keyboard != null)
                        {
                            FeedKeyboard(friend, pad, keyboard, now);
                        }
                        else
                        {
                            keyboard.ApplyNeutral();
                            pad.Combo.Hold();
                        }

                        continue;
                    }

                    if (pad.Pad is not VirtualPad virtualPad)
                    {
                        continue;
                    }

                    if (friend.Input == null)
                    {
                        virtualPad.ApplyNeutral();
                        pad.Combo.Hold();
                        continue;
                    }

                    (PadState state, PadButtons taps) = friend.Input.Update(now);
                    bool lobbyHolds = LobbyHolds(friend, pad, state.Buttons != PadButtons.None);
                    if (!friend.PadConnected || lobbyHolds || _standIn.IsStandingIn(pad.Pad.RewiredPlayerId))
                    {
                        // Their pad is unplugged: stand still at once, not after the stream goes stale. Or the AI plays
                        // their skater: the game's pass, shot and check handlers don't ask who drives, so their buttons
                        // would still act on it; nothing does until it's handed back (decided by their link, not this).
                        // A button they hold through the hand-back counts once let go, not as a fresh press. Or no game is
                        // starting: the lobby's own screens don't take their pad, and nor does the game's press-to-join.
                        (state, taps) = (PadState.Neutral, PadButtons.None);
                        virtualPad.ApplyNeutral();
                        pad.Combo.Hold(); // and LB+RB held through the hand-back is no fresh press either
                    }
                    else
                    {
                        virtualPad.Apply(state, taps);
                        NotePlayed(pad, state, taps);
                        NoteBrawlPad(pad.Pad.RewiredPlayerId, state, taps, now); // in a brawl: its line's presses
                        RelayBrawlCombo(pad, (ulong)state.Buttons, (ulong)taps, (ulong)BrawlCombo.PadCombo, "LB+RB");
                    }

                    if (friend.SteamId == _self)
                    {
                        _soloHolds?.ObservePlayed(now, state.Buttons | taps);
                    }
                }
            }

            InputCostAdd(_feedCost, feedStart);
        }
        catch (Exception ex)
        {
            // Never throw into Rewired. Update() ends the session on the next frame.
            _faulted = true;
            ModLog.Error("Online: the input path failed", ex);
        }
    }

    private bool LobbyHolds(RemoteFriend friend, RemotePad pad, bool pressing)
    {
        if (Campaign.Menus.MenuViews.Instance?.HostWaiting == true) return true;
        if (!pad.Participation.InputAllowed)
        {
            return true;
        }

        if (!LobbySignals.HoldsFriendInput(_flow.Host, friend.SteamId == _self))
        {
            return false;
        }

        if (pressing && !_lobbyInputSaid)
        {
            _lobbyInputSaid = true;
            ModLog.Info($"Online: {pad.Tag} sends input with this lobby open and no game starting (on their way home, or a modified client); their controller stays neutral until the next Start.");
        }

        return true;
    }

    private void InstallInputHook()
    {
        if (_inputHook != null)
        {
            return;
        }

        _inputHook = DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(OnInputSourceUpdate));
        ReInput.add_InputSourceUpdateEvent(_inputHook);
    }

    private void RemoveInputHook()
    {
        if (_inputHook != null)
        {
            ReInput.remove_InputSourceUpdateEvent(_inputHook);
            _inputHook = null;
        }
    }

    private void RemoveInputHookIfIdle()
    {
        if (_inputHook == null || _host != null || _friend != null)
        {
            return;
        }

        ReInput.remove_InputSourceUpdateEvent(_inputHook);
        _inputHook = null;
    }

    private void TryLeaveAll(string reason, bool removeGamePlayers = true)
    {
        try
        {
            LeaveAll(reason, removeGamePlayers);
        }
        catch (Exception ex)
        {
            ModLog.Error("Online: leaving failed", ex);
        }
        finally
        {
            Step("leaving the focus guard", FocusGuard.Exit);
            Step("removing the input hook", RemoveInputHook);
        }
    }

    private static void Step(string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            ModLog.Error($"Online: {what} failed", ex);
        }
    }

    private void BrokenStep(string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            if (_brokenFailures++ < 3)
            {
                ModLog.Error($"Online: {what} failed (after the error)", ex);
            }
        }
    }

    private void LeaveAll(string reason, bool removeGamePlayers = true)
    {
        // The flow first, whatever ended this: the screens are told, and it's over before the session is.
        FlowLeaving(reason);

        // Also when the friend session never started (a step before it failed): whatever did start is undone. As the game closes, the
        // goodbye to the host gets its moment to leave as the host's do below; lost, the host's lobby would show this player dropped.
        ulong toldHost = _gameClosing && !_solo && _friend is { State: FriendSessionState.Joined } joined ? joined.Host : 0;
        EndFriendSide(reason, sayGoodbye: true);
        if (toldHost != 0)
        {
        }

        if (_host != null)
        {
            HostSession host = _host;
            ulong[] told = _gameClosing ? host.Friends.Select(f => f.SteamId).Where(id => id != _self).ToArray() : Array.Empty<ulong>();

            // First, while friends' players are still in the match and it isn't paused: their skaters back from the AI (so
            // the game's own reassignment as their players go sees them selectable), and waiting punches resolved (so the
            // report below counts them).
            Step("handing friends' skaters back from the AI", _standIn.ForgetAll);
            Step("letting waiting punches go", () => FightGrace.ReleaseAll("hosting stopped"));
            Step("ending the match stream to friends", () => _relay.StopHosting(reason));
            Step("ending the campaign link to friends", () => _campaign.StopHosting(reason));
            Step("the host report", Report);
            Step("the hosting's input totals", ReportHostingInputTotals);
            Step("closing the host session", () => host.Close());
            Step("sending what still waited", () => _hostTransport?.Flush());
            Step("the host's last events", () => HandleHostEvents(Now, closing: true, removeGamePlayers));
            if (told.Length > 0)
            {
            }

            _host = null;
            LogRetries("to friends", _hostTransport);
            _hostTransport = null;
            _campaign.QueuedBytesSource = null;
            _achievements.Clear();
            _refusals.Clear();
        }

        // A brawl the session ended during still gets its lines (its waiting punches were let go above).
        Step("the brawl's lines", () => EndBrawl(Now, "the session ended during it"));
        _linkBrokeAt.Clear();

        foreach (RemotePad pad in _pads.Values.Concat(_parked.Values.Select(p => p.Pad)).ToList())
        {
            Step($"removing {pad.Tag}", () => RemoveForGood(pad, removeGamePlayers));
        }

        _pads.Clear();
        _parked.Clear();
        Step("the team's remembered sides", () => EndTeamSeats("hosting stopped")); // as before the run's start (OnlineSession.TeamSeats.cs)
        _boundActions.Clear(); // it holds their controllers; only the panel's Controller tab would have let them go

            Step("closing the direct network", () =>
            {
                _direct?.Dispose();
                _direct = null;
            });
            _directConnect = null;
            _directCreated = false;
            _directEntered = false;

        Step("forgetting the lobby", ForgetLobby);
        Step("the log tags", EndLogTags);
        _everJoined = false;
        Step("removing the input hook", RemoveInputHookIfIdle);
    }

    private void EndSimulatedDrop(TimeSpan elapsed)
    {
        if (_dropUntil == TimeSpan.MinValue || elapsed < _dropUntil)
        {
            return;
        }

        _dropUntil = TimeSpan.MinValue;
        if (_direct != null)
        {
            _direct.Cut = false;
        }

        ModLog.Info($"Online ({DropKey}): the simulated drop is over; the link is back.");
    }

    private void WatchLocalPad(TimeSpan elapsed)
    {
        if (_friend == null || _localPad is not { IsDetached: true })
        {
            if (_friend != null)
            {
                WatchLobbyPad(elapsed); // not yet taken: the lobby's (OnlineSession.Lobby.cs)
            }

            return;
        }

        bool connected = _localPad.IsConnected;
        if (!connected && elapsed >= _nextPadSearch)
        {
            _nextPadSearch = elapsed + PadSearchInterval;
            connected = _localPad.TryReacquire();
        }

        if (connected != _localPadWasConnected)
        {
            _localPadWasConnected = connected;
            if (connected)
            {
                NotePadName(); // it may be another pad now (SyncPadDevice tells the host if it's another family)
                _padSwapPending = true; // another pad has its own maps (OnlineSession.Remap.cs)
                ModLog.Info($"Online: your pad is back (\"{_padName}\"); you're driving your player again.");
            }
            else
            {
                ModLog.Warn("Online: your pad disconnected. Your player stands still until it's back; reconnect it (or plug in another) to carry on.");
                Notify(NoticeId.PadLost);
            }
        }
    }

    private static void RemoveForGood(RemotePad pad, bool removeGamePlayer)
    {
        try
        {
            int rewiredId = pad.Pad.RewiredPlayerId;
            int gamePlayer = RewiredPlayerInputAssigner.Instance != null ? RewiredPlayerInputAssigner.GetPlayerId(rewiredId) : -1;
            Il2CppTape2Tape.Player? player = removeGamePlayer && gamePlayer >= 0 ? Il2Cpp.PlayersManager.Instance?.GetPlayerFromRewired(pad.Pad.Player) : null;
            if (player != null)
            {
                RewiredPlayerInputAssigner.SetControlsToActivationMode(rewiredId);
                Il2Cpp.PlayersManager.Instance!.RemovePlayer(player);
                ModLog.Info($"Online: removed {pad.Tag}'s game player {gamePlayer}, as the game does for an unplugged pad.");
                TeamSeats.Gone?.Invoke(gamePlayer, pad.Tag); // its id's remembered side put back: ids are reused (OnlineSession.TeamSeats.cs)
            }
        }
        catch (Exception ex)
        {
            ModLog.Error($"Online: could not remove {pad.Tag}'s game player", ex);
        }

        try
        {
            (IReadOnlyList<string> seen, int of) = pad.Pad.ActionsSeen();
            ActionCoverage coverage = ActionCoverage.Of(seen, BoundNames(pad.Pad));
            ModLog.Info($"Online: {pad.Tag}'s {pad.Pad.Kind.ToLowerInvariant()} gave the game {seen.Count} of its {of} actions while it was here" +
                (seen.Count > 0 ? $": {string.Join(", ", seen)}" : string.Empty) +
                $"; bound by its maps but never given: {(coverage.NotYet.Count == 0 ? "none" : string.Join(", ", coverage.NotYet))}.");
        }
        catch (Exception ex)
        {
            ModLog.Warn($"Online: the actions {pad.Tag}'s controller gave the game couldn't be listed ({ModLog.SafeErrorText(ex)}).");
        }

        LogPlayed(pad);
        LogLinkTotals(pad, "this session");
        LogMapsSummary(pad, "this session");
        PromptNames.Forget(pad.Pad.RewiredPlayerId);
        pad.Pad.Dispose();
        ModLog.Info($"Online: {pad.Tag}'s {pad.Pad.Kind.ToLowerInvariant()} is gone.");
    }

    private void UnassignDisconnectedController(RemotePad pad)
    {
        pad.Participation.Disconnected();
        _standIn.Forget(pad.Pad.RewiredPlayerId);
        RewiredPlayerInputAssigner.SetControlsToActivationMode(pad.Pad.RewiredPlayerId);
        var player = Il2Cpp.PlayersManager.Instance?.GetPlayerFromRewired(pad.Pad.Player);
        if (player != null)
        {
            int gamePlayer = pad.GamePlayer;
            Il2Cpp.PlayersManager.Instance!.RemovePlayer(player);
            if (gamePlayer >= 0) TeamSeats.Gone?.Invoke(gamePlayer, pad.Tag);
        }

        pad.GamePlayer = -1;
    }

    private void NoteFriendActions()
    {
        foreach (RemotePad pad in _pads.Values)
        {
            pad.Pad.NoteActions();
        }
    }

    private void ExpireParked(TimeSpan elapsed)
    {
        if (_parked.Count == 0)
        {
            return;
        }

        _expired.Clear();
        foreach (KeyValuePair<ulong, (RemotePad Pad, TimeSpan Until)> parked in _parked)
        {
            if (elapsed >= parked.Value.Until)
            {
                _expired.Add(parked.Key);
            }
        }

        if (_expired.Count == 0)
        {
            return;
        }

        bool inMatch = !MatchSetup.CurrentMatch(out _).IsNone;
        foreach (ulong id in _expired)
        {
            RemotePad pad = _parked[id].Pad;
            if (inMatch)
            {
                if (!pad.RemovalDeferred)
                {
                    pad.RemovalDeferred = true;
                    ModLog.Info($"Online: {pad.Tag} didn't come back while their seat was kept; their player stays until this match is over " +
                        "(removing it now would pause the match for the controller screen).");
                }

                continue;
            }

            _parked.Remove(id);
            ModLog.Info(pad.RemovalDeferred
                ? $"Online: the match is over, and {pad.Tag} isn't back; their player goes."
                : $"Online: {pad.Tag} didn't come back while their seat was kept.");
            if (id != _self)
            {
                NotifyAbout(id, NoticeId.FriendLeft, pad.DisplayName); // "dropped" was said when their seat was kept; this is the end of it (in the lobby the card says it)
            }

            _standIn.Forget(pad.Pad.RewiredPlayerId);
            RemoveForGood(pad, removeGamePlayer: true);
        }
    }

    private void StopSoloPad(RemotePad pad)
    {
        pad.Pad.ApplyNeutral();
        // The keyboard test never took the keyboard from this game's own player, so only the pad needs joining again.
        bool keyboard = pad.Pad.IsKeyboard;
        string what = keyboard ? "virtual keyboard" : "virtual pad";
        if (MatchSetup.CurrentMatch(out _).IsNone)
        {
            ModLog.Info(keyboard
                ? "Online one-PC test: stopped; its virtual keyboard goes now, with its game player. Your keyboard stayed on your own player throughout."
                : "Online one-PC test: stopped; its virtual pad goes now, with its game player. Your pad joins again with its join button.");
            _standIn.Forget(pad.Pad.RewiredPlayerId);
            RemoveForGood(pad, removeGamePlayer: true);
            Notify(NoticeId.OnePcTest, keyboard ? "One-PC test stopped. Your keyboard plays on as before." : "One-PC test stopped. Press your pad's join button to play on.");
            return;
        }

        pad.RemovalDeferred = true;
        _parked[_self] = (pad, _clock.Elapsed);
        ModLog.Info($"Online one-PC test: stopped mid-match; its {what} and game player go once this match is over (removing a player now would pause it).");
        Notify(NoticeId.OnePcTest, "One-PC test stopped. Its player goes once this match is over.");
    }

    private string PadBackNotice() => _padBack ? "Your device is back on your game." : "To use your pad here again, unplug it and plug it back in.";

    private void UpdateFocus()
    {
        bool online = _host != null || _friend != null;
        if (online != FocusGuard.Active)
        {
            if (online)
            {
                FocusGuard.Enter();
            }
            else
            {
                FocusGuard.Exit();
            }
        }

        if (!online && FocusGuard.Idle)
        {
            _wasFocused = true;
            return; // no session, nothing to give back: the window's focus isn't read
        }

        bool focused = Application.isFocused;
        FocusGuard.Update(focused);
        if (!online)
        {
            _wasFocused = true;
            return;
        }

        if (focused != _wasFocused)
        {
            _wasFocused = focused;
            LogFocusChange(focused);
        }
    }

    private sealed class CurrentFriendTransport : ISessionTransport
    {
        private readonly OnlineSession _session;

        public CurrentFriendTransport(OnlineSession session) => _session = session;

        public bool Send(ulong peer, Channel channel, ReadOnlySpan<byte> message) =>
            _session._friendRetrying?.Send(peer, channel, message) ?? false;
    }

    private sealed class RemotePad
    {
        public RemotePad(VirtualController pad, ulong steamId, string displayName)
        {
            Pad = pad;
            SteamId = steamId;
            DisplayName = displayName;
            JoinLabel = $"Online ({Tag})";
            Participation.Connected();
        }

        public VirtualController Pad { get; set; }

        public BrawlComboWatch Combo { get; } = new();

        public byte ControlsGeneration { get; set; }

        public ulong SteamId { get; }

        public string Tag
        {
            get
            {
                LogTags tags = ModLog.Scrub.Tags;
                int digits = tags.Digits;
                if (!ReferenceEquals(tags, _tagsUsed) || digits != _tagDigits)
                {
                    _tagsUsed = tags;
                    _tagDigits = digits;
                    _tag = tags.Player(SteamId);
                }

                return _tag;
            }
        }

        public string DisplayName { get; }

        public string JoinLabel { get; }

        private LogTags? _tagsUsed;
        private int _tagDigits;
        private string _tag = string.Empty;

        public int GamePlayer { get; set; } = -1;
        public ParticipantLifecycle Participation { get; } = new();

        public bool RemovalDeferred { get; set; }

        public RemoteFriend? Link { get; set; }

        public double LinkSince { get; set; }

        public Core.Snapshots.DelayHistogram MapsChecks { get; } = new();

        public (long Count, long Micros, long Max) MapsLooks { get; set; }

        public int UnfixedWarned { get; set; }

        public PadUsage Played { get; } = new();

        public int TriggersArrived { get; set; }

        public int TriggersToLog { get; set; }

        public MapsGuard Maps { get; } = new();

        public double SlowestMapsCheckMs { get; set; }

        public int ForeignSeen { get; set; }

        public HashSet<string> ForeignLogged { get; } = new(StringComparer.Ordinal);

        public TimeSpan LastReport { get; set; }

        public long LastPackets { get; set; }

        public long LastBytes { get; set; }

        public int HoldsLogged { get; set; }

        public void ResetReport(TimeSpan now, long bytesIn)
        {
            LastReport = now;
            LastPackets = 0;
            LastBytes = bytesIn;
        }
    }

    private sealed class Refusals
    {
        public Refusals(string tag, RejectReason reason, TimeSpan loggedAt)
        {
            Tag = tag;
            Reason = reason;
            LoggedAt = loggedAt;
        }

        public string Tag { get; }

        public RejectReason Reason { get; }

        public int Since { get; set; }

        public TimeSpan LoggedAt { get; set; }
    }
}
#endif
