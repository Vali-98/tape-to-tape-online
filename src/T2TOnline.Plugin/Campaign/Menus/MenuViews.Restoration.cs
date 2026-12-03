#if HAS_INTEROP
using System.Collections.Generic;
using T2TOnline.Core.Campaign;
using T2TOnline.Core.Protocol;
using T2TOnline.Core.Serialization;

namespace T2TOnline.Plugin.Campaign.Menus;

internal sealed partial class MenuViews
{
    private static readonly MessageType[] ClientTypes = { MessageType.MenuBaselineAck, MessageType.MenuScenePrepared };
    private readonly Dictionary<ulong, uint> _baselines = new();
    private readonly HashSet<ulong> _baselineReady = new();
    private readonly Dictionary<ulong, double> _baselineSince = new();
    private readonly List<(MenuEvent? Event, MenuAttachment? Attachment)> _staged = new();
    private uint _nextBaseline;
    private uint _incomingBaseline;
    private uint _incomingEpoch;
    private bool _baselineEnded;
    private uint _ackPending;

    public IReadOnlyCollection<MessageType> OwnsFromFriends => ClientTypes;

    public bool Restored(ulong peer) => !_off && _baselineReady.Contains(peer);

    private void BeginBaseline(ulong peer)
    {
        uint id = ++_nextBaseline;
        _baselines[peer] = id;
        _baselineSince[peer] = UnityEngine.Time.realtimeSinceStartupAsDouble;
        _baselineReady.Remove(peer);
        _preparedPeers.Remove(peer);
        uint epoch = _relay?.View?.Epoch ?? 0;
        _relay?.SendTo(peer, MessageType.MenuBaselineBegin, Channel.Events, w =>
        {
            w.WriteUInt32(id);
            w.WriteUInt32(epoch);
            w.WriteShortString(_nativeLoadWait ? _nativeDestination : string.Empty, 48);
        });
    }

    private void EndBaseline(ulong peer)
    {
        uint id = _baselines[peer];
        _relay?.SendTo(peer, MessageType.MenuBaselineEnd, Channel.Events, w => w.WriteUInt32(id));
    }

    public bool ReceiveFromFriend(ulong friend, MessageType type, ref BitReader reader)
    {
        uint id = reader.ReadUInt32();
        if (reader.IsOverrun || type is not (MessageType.MenuBaselineAck or MessageType.MenuScenePrepared)) return false;
        if (_baselines.TryGetValue(friend, out uint expected) && id == expected)
        {
            if (type == MessageType.MenuScenePrepared)
            {
                _preparedPeers.Add(friend);
                return true;
            }
            _baselineReady.Add(friend);
            if (!_hostWaiting || !_waitingPeers.Contains(friend)) ReleaseCover(friend);
        }

        return true;
    }

    private bool ReceiveBaseline(MessageType type, ref BitReader reader)
    {
        uint id = reader.ReadUInt32();
        uint epoch = type == MessageType.MenuBaselineBegin ? reader.ReadUInt32() : 0;
        string scene = type == MessageType.MenuBaselineBegin ? reader.ReadShortString(48) : string.Empty;
        if (reader.IsOverrun || id == 0) return false;
        if (type == MessageType.MenuBaselineRelease)
        {
            if (id == _coverBaseline) _coverBaseline = 0;
            return true;
        }
        if (type == MessageType.MenuBaselineBegin)
        {
            _expectedScene = scene;
            _coverBaseline = id;
            _coverStarted = UnityEngine.Time.realtimeSinceStartupAsDouble;
            _staged.Clear();
            _incomingBaseline = id;
            _incomingEpoch = epoch;
            _baselineEnded = false;
            _ackPending = 0;
        }
        else if (id == _incomingBaseline)
        {
            _baselineEnded = true;
        }

        return true;
    }

    private void StageOrApply(MenuEvent? menuEvent, MenuAttachment? attachment)
    {
        if (_incomingBaseline != 0)
        {
            if (_staged.Count >= 512)
            {
                SwitchOff("restoration exceeded the pending menu limit");
                return;
            }

            _staged.Add((menuEvent, attachment));
            return;
        }

        if (menuEvent != null)
        {
            MenuMirrorChange change = _mirror.Apply(menuEvent);
            Friend.Apply(change, menuEvent);
        }

        if (attachment != null) Friend.Attached(attachment);
    }

    private void ApplyBaseline()
    {
        if (_ackPending != 0 && !Friend.Opening && !Friend.Expecting && !_off &&
            !(_matches.PlayingHostMatch && Il2CppUI.TeamPresentation.IsPlaying && !T2TOnline.Plugin.Match.MatchIntro.JoiningFinishedIntro))
        {
            uint ack = _ackPending;
            if (_relay?.SendToHost(MessageType.MenuBaselineAck, Channel.Events, w => w.WriteUInt32(ack)) == true)
            {
                _ackPending = 0;
            }
        }

        if (_incomingBaseline == 0 || !_baselineEnded) return;
        HostView? target = _relay?.View;
        HostView? showing = _relay?.Showing;
        if (target != null && (showing?.Epoch != target.Epoch || target.Epoch < _incomingEpoch)) return;
        // The campaign match follower can acknowledge its target before hockey
        // has initialized. Menus must wait for real playback, not that early ack.
        if (target?.Screen == "match" && !_matches.PlayingHostMatch) return;
        uint id = _incomingBaseline;
        _incomingBaseline = 0;
        int errors = _errors;
        foreach (var item in _staged)
        {
            Run("restoring the host menu baseline", () => StageOrApply(item.Event, item.Attachment));
        }

        _staged.Clear();
        if (!_off && errors == _errors)
        {
            _ackPending = id;
        }
    }


    private void ResetBaselines()
    {
        ResetParity();
        _baselines.Clear();
        _baselineSince.Clear();
        _baselineReady.Clear();
        _staged.Clear();
        _incomingBaseline = 0;
        _baselineEnded = false;
        _ackPending = 0;
    }

    private void RetryBaselines()
    {
        if (_relay == null) return;
        double now = UnityEngine.Time.realtimeSinceStartupAsDouble;
        foreach (ulong peer in _relay.Friends)
        {
            if (_baselines.ContainsKey(peer) && !_baselineReady.Contains(peer) &&
                now - _baselineSince[peer] >= 30)
            {
                FriendJoined(peer);
            }
        }
    }
}
#endif
