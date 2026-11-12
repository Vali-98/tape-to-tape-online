#if HAS_INTEROP
using System;
using Il2CppBishopGames.UI;
using Il2CppInterop.Runtime;
using Il2CppTMPro;
using T2TOnline.Core.Diagnostics;
using T2TOnline.Core.Protocol;
using T2TOnline.Plugin.Campaign;
using T2TOnline.Plugin.NativeLobby.Widgets;
using T2TOnline.Plugin.Startup;
using UnityEngine;
using UnityEngine.UI;

namespace T2TOnline.Plugin.NativeLobby;

/// <summary>The direct-only Join screen, built inside the same native shell as the host lobby.</summary>
internal sealed class DirectJoinScreen
{
    private readonly LobbyScreens _owner;
    private readonly ILobbyActions _actions;
    private TMP_InputField _host = null!;
    private TMP_InputField _name = null!;
    private TextMeshProUGUI _status = null!;
    private ListRow _join = null!;
    private ListRow _back = null!;
    private bool _joining;

    public DirectJoinScreen(LobbyScreens owner, ILobbyActions actions)
    {
        _owner = owner;
        _actions = actions;
    }

    public void Build(ShellParts parts)
    {
        LobbyUi.Set(parts.Title, "JOIN DIRECT");
        LobbyUi.Show(parts.Tabs, false);
        LobbyUi.Show(parts.ScrollView, false);
        LobbyUi.Show(parts.Details, false);

        RectTransform panel = LobbyUi.New(parts.Content, "DirectConnectPanel");
        LobbyUi.Fill(panel, 240, 40, 240, 40);
        panel.SetAsLastSibling();
        TextMeshProUGUI hostLabel = LobbyUi.Label(LobbyFont.Section, panel, "HostLabel", 28, align: TextAlignmentOptions.MidlineLeft);
        LobbyUi.At(hostLabel.rectTransform, 0.5f, 0.5f, 0, 235, 820, 44);
        LobbyUi.Set(hostLabel, $"HOST IP  •  TCP {ModSettings.DirectPort}");
        _host = MakeInput(panel, "HostInput", 0, 175, 820, "127.0.0.1", 128);

        TextMeshProUGUI nameLabel = LobbyUi.Label(LobbyFont.Section, panel, "NameLabel", 28, align: TextAlignmentOptions.MidlineLeft);
        LobbyUi.At(nameLabel.rectTransform, 0.5f, 0.5f, 0, 95, 820, 44);
        LobbyUi.Set(nameLabel, "DISPLAY NAME");
        _name = MakeInput(panel, "NameInput", 0, 35, 820, "Player", LobbyBoardMessage.MaxNameBytes);

        _status = LobbyUi.Label(LobbyFont.Body, panel, "Status", 24, 18, TextAlignmentOptions.TopLeft, LobbyUi.BodyText);
        LobbyUi.At(_status.rectTransform, 0.5f, 0.5f, 0, -65, 820, 70);
        _status.textWrappingMode = TextWrappingModes.Normal;

        _join = ListRow.Make(panel, "JoinDirect", withParts: false);
        LobbyUi.At(LobbyUi.RectOf(_join.Root), 0.5f, 0.5f, 0, -160, 390, ListRow.PlainHeight);
        _join.ShowPlain("JOIN");
        LobbyClicks.Bind(_join.Button, Join);
        _back = ListRow.Make(panel, "Back", withParts: false);
        LobbyUi.At(LobbyUi.RectOf(_back.Root), 0.5f, 0.5f, 0, -240, 390, ListRow.PlainHeight);
        _back.ShowPlain("BACK");
        LobbyClicks.Bind(_back.Button, Back);
        ListRow.Link(new AbstractNavigable[] { _join.Button, _back.Button });
    }

    public void Opened()
    {
        _joining = false;
        _host.text = ModSettings.DirectHost;
        _name.text = ModSettings.DirectName;
        LobbyUi.Set(_status, "Enter the host PC's IP address. The host must already be in Hosting a Lobby.");
        SetButtons(true);
        LobbyShell.SetDefaultNavigables(_join.Button);
        AbstractNavigableUtils.SelectOnNextFrame(_join.Button, AbstractNavigable.ESelectFx.Default);
    }

    public void Tick(double now) => _ = _joining;

    public void Back()
    {
        if (_joining)
        {
            _actions.CancelJoin();
            JoinEnded();
            return;
        }

        _owner.CloseBrowser();
    }

    public void Closed()
    {
        LobbyClicks.Forget(_join.Button);
        LobbyClicks.Forget(_back.Button);
        _joining = false;
    }

    public void LandOn(ulong lobby) => _ = _actions;

    public void JoinEnded()
    {
        _joining = false;
        SetButtons(true);
        LobbyUi.Set(_status, "Connection ended. Check the address and try again.");
    }

    public void Joining(ulong lobby, string hostName)
    {
        _joining = true;
        SetButtons(false);
        LobbyUi.Set(_status, "Connecting directly...");
    }

    private void Join()
    {
        if (_joining)
        {
            return;
        }

        if (!ModSettings.TrySetDirectConnection(_host.text, _name.text, out string problem))
        {
            LobbyUi.Set(_status, problem);
            return;
        }

        _joining = true;
        SetButtons(false);
        LobbyUi.Set(_status, "Connecting directly...");
        _actions.Meter.Press();
        _actions.JoinLobby(0);
    }

    private void SetButtons(bool ready)
    {
        _join.Button.IsNavigable = ready;
        _host.interactable = ready;
        _name.interactable = ready;
        _join.ShowPlain(ready ? "JOIN" : "CONNECTING...");
        _back.ShowPlain(ready ? "BACK" : "CANCEL");
    }

    private static TMP_InputField MakeInput(Transform parent, string objectName, float x, float y, float width, string hint, int limit)
    {
        Image background = LobbyUi.Picture(parent, objectName, null, LobbyUi.Well, raycast: true);
        LobbyUi.At(background.rectTransform, 0.5f, 0.5f, x, y, width, 58);
        TMP_InputField input = background.gameObject.AddComponent(Il2CppType.Of<TMP_InputField>())?.TryCast<TMP_InputField>()
            ?? throw new InvalidOperationException($"{objectName} can't be an input field");
        TextMeshProUGUI text = LobbyUi.Label(LobbyFont.Body, background.transform, "Text", 28, align: TextAlignmentOptions.MidlineLeft);
        LobbyUi.Fill(text.rectTransform, 18, 4, 18, 4);
        text.raycastTarget = false;
        TextMeshProUGUI placeholder = LobbyUi.Label(LobbyFont.Body, background.transform, "Placeholder", 28, align: TextAlignmentOptions.MidlineLeft, color: LobbyUi.Disabled);
        LobbyUi.Fill(placeholder.rectTransform, 18, 4, 18, 4);
        LobbyUi.Set(placeholder, hint);
        placeholder.raycastTarget = false;
        input.textViewport = background.rectTransform;
        input.textComponent = text;
        input.placeholder = placeholder;
        input.targetGraphic = background;
        input.lineType = TMP_InputField.LineType.SingleLine;
        input.characterLimit = limit;
        input.richText = false;
        return input;
    }

    public static string SquadName(string id)
    {
        try
        {
            string name = CampaignGame.SquadName(id);
            return string.IsNullOrEmpty(name) ? SafeText.Clean(id, 32) : name;
        }
        catch (Exception)
        {
            return SafeText.Clean(id, 32);
        }
    }
}
#endif
