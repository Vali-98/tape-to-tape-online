#if HAS_INTEROP
using T2TOnline.Core.Lobby;
using T2TOnline.Plugin.Diagnostics;

namespace T2TOnline.Plugin.Online;

internal sealed partial class OnlineSession
{
    private System.Threading.Tasks.Task? _reconnectSocket;
    private System.TimeSpan _nextSocketReconnect;
    private System.TimeSpan _socketLostAt = System.TimeSpan.MinValue;

    /// <summary>Completes the asynchronous direct host/create or client/connect step on the game thread.</summary>
    private void PollDirect()
    {
        if (_directEntered && _friend != null && _direct != null && !_solo && _host == null)
        {
            if (_direct.HasHostConnection)
            {
                _socketLostAt = System.TimeSpan.MinValue;
            }
            else if (_everJoined)
            {
                if (_socketLostAt == System.TimeSpan.MinValue)
                {
                    _socketLostAt = _clock.Elapsed;
                    Run(_flow.Handle(LobbyEvent.LinkLost, Now));
                }
                else if (_clock.Elapsed - _socketLostAt >= System.TimeSpan.FromSeconds(15))
                {
                    ModLog.Warn("Direct online: the host transport has been closed for 15 seconds; leaving the session.");
                    EndFriend();
                    _socketLostAt = System.TimeSpan.MinValue;
                    _reconnectSocket = null;
                    NotifyText(T2TOnline.Core.Lobby.NoticeId.SessionOver, "Connection to the host was lost.", "Connection to the host was lost.");
                    return;
                }
            }

            if (_reconnectSocket is { IsCompleted: true })
            {
                bool connected = _reconnectSocket.IsCompletedSuccessfully;
                _ = _reconnectSocket.Exception;
                _reconnectSocket = null;
                _nextSocketReconnect = _clock.Elapsed + System.TimeSpan.FromSeconds(2);
                if (connected)
                {
                    _relinking = true;
                    StartFriendSession(1);
                    ModLog.Info("Direct online: transport restored; requesting a fresh session and presentation baseline.");
                }
            }

            if (!_direct.HasHostConnection && _reconnectSocket == null && _clock.Elapsed >= _nextSocketReconnect)
            {
                _reconnectSocket = _direct.ConnectAsync(Startup.ModSettings.DirectHost, Startup.ModSettings.DirectPort, Startup.ModSettings.DirectName);
            }
        }

        if (_directCreated)
        {
            _directCreated = false;
            Run(_flow.Handle(LobbyEvent.LobbyCreated, Now));
        }

        if (_directConnect == null || !_directConnect.IsCompleted || _directEntered)
        {
            return;
        }

        if (_directConnect.IsFaulted)
        {
            ModLog.Warn("Direct online: couldn't connect to the configured host.");
            _failure = LobbyFailure.Unreachable;
            Run(_flow.Handle(LobbyEvent.LobbyFailed, Now));
            return;
        }

        _directEntered = true;
        _self = _direct!.SelfId;
        _helloHost = 1;
        _hostSteamId = 1;
        _hostName = _direct.NameOf(1);
        _joinName = _hostName;
        _failureHost = _hostName;
        _failureHostId = 1;
        ModLog.Info("Direct online: connected to the configured host.");
        Run(_flow.Handle(LobbyEvent.LobbyEntered, Now));
    }
}
#endif
