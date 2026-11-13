#if HAS_INTEROP
using T2TOnline.Core.Lobby;
using T2TOnline.Core.Protocol;
namespace T2TOnline.Plugin.Online;
internal sealed partial class OnlineSession
{
    public BrowserIdentity BrowserIdentity() => new(ProtocolInfo.Version, _buildHex);
    public LobbyAdvert Advert { get; set; } = LobbyAdvert.Default;
    private void FindGamesCore() { }
}
internal sealed record LobbyAdvert(ListedState State, ListedMode Mode, ListedSave? Save)
{
    public static LobbyAdvert Default { get; } = new(ListedState.Lobby, ListedMode.Campaign, null);
}
#endif
