#if HAS_INTEROP
using T2TOnline.Core.Lobby;
using T2TOnline.Plugin.Diagnostics;

namespace T2TOnline.Plugin.Online;

internal sealed partial class OnlineSession
{
    /// <summary>Completes the asynchronous direct host/create or client/connect step on the game thread.</summary>
    private void PollDirect()
    {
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
