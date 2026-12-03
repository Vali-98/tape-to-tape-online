#if HAS_INTEROP
using System;
using System.Collections.Generic;
using System.Linq;
using T2TOnline.Core.Campaign;
using T2TOnline.Core.Protocol;
using T2TOnline.Plugin.Campaign.Scenes;
using T2TOnline.Plugin.Diagnostics;
using T2TOnline.Plugin.Match;
using UnityEngine;

namespace T2TOnline.Plugin.Campaign.Menus;

internal sealed partial class MenuViews
{
    private readonly HashSet<ulong> _waitingPeers = new();
    private readonly HashSet<ulong> _preparedPeers = new();
    private bool _nativeLoadWait;
    private uint _preparedSent;
    private string _expectedScene = string.Empty;
    private string _nativeDestination = string.Empty;
    private (int Scene, IntPtr Menu, bool Intro)? _hostPresentation;
    private double _waitStarted;
    private bool _hostWaiting;
    private readonly T2TOnline.Core.Timing.SynchronizationPause _pause = new();
    private uint _coverBaseline;
    private double _coverStarted;
    private int _introScene;
    private bool _presentationSeen;
    public bool HostWaiting => _hostWaiting;

    public void BeginNativeLoadWait(string destination)
    {
        if (_relay == null || _nativeLoadWait) return;
        _nativeDestination = destination;
        _nativeLoadWait = true;
        _hostWaiting = true;
        _waitStarted = Time.realtimeSinceStartupAsDouble;
        _waitingPeers.Clear();
        foreach (ulong peer in _relay.Friends) _waitingPeers.Add(peer);
        foreach (ulong peer in _waitingPeers) FriendJoined(peer);
    }

    private void UpdateHostParity()
    {
        var open = Host.OpenMenus();
        var key = (WorldMap.SceneHandle, open.Count > 0 ? open[0].Pointer : IntPtr.Zero, Il2CppUI.TeamPresentation.IsPlaying);
        if (_introScene != key.Item1)
        {
            _introScene = key.Item1;
            _presentationSeen = false;
        }
        _presentationSeen |= key.Item3;
        bool changed = _hostPresentation != key;
        _hostPresentation = key;
        if (_relay == null || _relay.Friends.Count == 0)
        {
            ResetParity();
            _hostPresentation = key;
            return;
        }

        if (changed && !_nativeLoadWait && _relay.View?.Screen != "title")
        {
            RestoreClock();
            _waitingPeers.Clear();
            foreach (ulong peer in _relay.Friends) _waitingPeers.Add(peer);
            _waitStarted = Time.realtimeSinceStartupAsDouble;
            _hostWaiting = true;
            foreach (ulong peer in _waitingPeers) FriendJoined(peer);
        }

        if (_hostWaiting)
        {
            _waitingPeers.RemoveWhere(peer => !_relay.Friends.Contains(peer));
            uint epoch = _relay.View?.Epoch ?? 0;
            bool ready = _nativeLoadWait ? _waitingPeers.All(_preparedPeers.Contains) :
                _waitingPeers.All(peer => Restored(peer) && (epoch == 0 ||
                (_relay.TryGetReport(peer, out FollowReport report) && report.Epoch == epoch && report.State == FollowState.Following)));
            bool expired = Time.realtimeSinceStartupAsDouble - _waitStarted >= 30;
            if (ready || expired || _waitingPeers.Count == 0)
            {
                if (expired) ModLog.Warn("Presentation wait reached 30 seconds; clients still restoring may catch up afterwards.");
                _hostWaiting = false;
                _nativeLoadWait = false;
                foreach (ulong peer in _waitingPeers) ReleaseCover(peer);
                _waitingPeers.Clear();
                RestoreClock();
            }
            else if (!_nativeLoadWait && _matches.HasActiveHostedMatch && _presentationSeen && !key.Item3 && !MatchIntro.HostBarrierHolding)
            {
                // Hold the faceoff/gameplay reveal, while snapshots, menus and
                // unscaled network timers continue. The intro itself must run.
                Time.timeScale = _pause.Hold(Time.timeScale, _matches.HostPauseMenuOpen);
            }
        }

        SynchronizationCover.Show(_hostWaiting || MatchIntro.HostBarrierHolding, hosting: true);
    }

    private void ReleaseCover(ulong peer)
    {
        if (_baselines.TryGetValue(peer, out uint id))
            _relay?.SendTo(peer, MessageType.MenuBaselineRelease, Channel.Events, w => w.WriteUInt32(id));
    }

    private void UpdateFriendCover()
    {
        // Preparation must not depend on LoadingScreen.Hidden, or peers would
        // wait for each other to hide before either could acknowledge readiness.
        if (_coverBaseline != 0 && _preparedSent != _coverBaseline)
        {
            string? screen = _relay?.View?.Screen;
            bool prepared = screen switch
            {
                "map" or "preview" => WorldMap.MapLoaded,
                "match" => !MatchSetup.CurrentMatch(out _).IsNone,
                "title" => WorldMap.SceneName == WorldMap.TitleScene,
                _ => false,
            };
            if (_expectedScene.Length > 0 && WorldMap.SceneName != _expectedScene) prepared = false;
            if (prepared && _relay?.SendToHost(MessageType.MenuScenePrepared, Channel.Events, w => w.WriteUInt32(_coverBaseline)) == true)
                _preparedSent = _coverBaseline;
        }
        bool waiting = _coverBaseline != 0 && Time.realtimeSinceStartupAsDouble - _coverStarted < 35 && !_matches.FriendMatchFailed;
        SynchronizationCover.Show(waiting, hosting: false);
    }

    private void RestoreClock()
    {
        Time.timeScale = _pause.Release(Time.timeScale, _matches.HostPauseMenuOpen);
    }

    private void ResetParity()
    {
        _hostWaiting = false;
        _nativeLoadWait = false;
        _preparedPeers.Clear();
        _preparedSent = 0;
        _expectedScene = string.Empty;
        _nativeDestination = string.Empty;
        _hostPresentation = null;
        _waitingPeers.Clear();
        _coverBaseline = 0;
        RestoreClock();
        SynchronizationCover.Show(false, hosting: false);
    }
}
#endif
