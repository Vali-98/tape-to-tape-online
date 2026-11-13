#if HAS_INTEROP
// Local input device synchronization for direct sessions.
using System;
using Il2CppBishopGames.Input;
using T2TOnline.Core.Diagnostics;
using T2TOnline.Plugin.Diagnostics;
using T2TOnline.Plugin.Input;
namespace T2TOnline.Plugin.Online;
internal sealed partial class OnlineSession
{
    internal const string SoloKey = "Ctrl+F6";
    internal const string DropKey = "Ctrl+F5";
    private string _padName = string.Empty;
    private string _padLine = string.Empty;
    private (string Name, byte Ours, int Theirs, string Host) _padLineFor;
    public Action? BeforeSessionStarts { get; set; }
    private void TellPadDevice(ulong steamId, VirtualController pad) => _host?.SendPadDevice(steamId, (byte)pad.DeviceType);

    /// <summary>Host: a friend picked up another pad family mid-session: their virtual pad's button prompts follow, and they're told.</summary>
    private void PadDeviceChanged(ulong steamId, string tag, byte deviceType)
    {
        if (!_pads.TryGetValue(steamId, out RemotePad? remote) || remote.Pad is not VirtualPad pad)
        {
            return;
        }

        // Said only when the family read here changes: a device type that maps to the same gamepad family (anything that
        // isn't one reads as Xbox) changes nothing here, so a friend flipping between such values can't fill the log.
        EInputDeviceType family = VirtualPad.GamepadTypeFrom(deviceType);
        if (family != pad.DeviceType)
        {
            ModLog.Info($"Online: {tag} picked up another pad ({VirtualPad.FamilyName(family)}); their button prompts here follow it.");
            pad.SetDeviceType(family);
        }

        TellPadDevice(steamId, pad);
    }

    /// <summary>
    /// Friend, every frame: when our pad is another family than the host was told (the pad was swapped: unplugged, and
    /// another one picked up), the host is told, so its button prompts for us follow. The pad's name is kept for
    /// the status box.
    /// </summary>
    private void SyncPadDevice()
    {
        if (_friend == null || _localPad is not { IsDetached: true } pad)
        {
            return;
        }

        if (_friend.SetPadDevice((byte)pad.DeviceType))
        {
            _padName = SafeText.Clean(pad.Joystick.name, 48);
            ModLog.Info($"Online: your pad is now \"{_padName}\" ({VirtualPad.FamilyName(pad.DeviceType)}); telling {(_solo ? "the one-PC test's host" : HostTag())}, " +
                "so the button prompts for you there match it.");
        }
    }

    /// <summary>Friend: notes our pad's name for the status box (a pad found, picked up again or swapped).</summary>
    private void NotePadName()
    {
        _padName = _localPad == null ? string.Empty : SafeText.Clean(_localPad.Joystick.name, 48);
    }

    /// <summary>Friend: the host said which family it reads our pad as (logged when it changes).</summary>
    private void PadDeviceSeen(byte deviceType)
    {
        string where = _solo ? "Online one-PC test" : "Online";
        if (_localKeyboard != null)
        {
            ModLog.Info($"{where}: {(_solo ? "the host side" : $"{HostTag()}'s game")} reads your keyboard as {VirtualPad.FamilyName((EInputDeviceType)deviceType)}.");
            _nextStatus = TimeSpan.Zero;
            return;
        }

        ModLog.Info($"{where}: {(_solo ? "the host side" : $"{HostTag()}'s game")} reads your pad as {VirtualPad.FamilyName(VirtualPad.GamepadTypeFrom(deviceType))} " +
            $"(button prompts for you there); your pad here is \"{_padName}\".");
        _nextStatus = TimeSpan.Zero;
    }

    /// <summary>
    /// Friend: the status box's line about our pad: which pad the mod reads and sends, and which family the host
    /// reads it as once the host has said. Made again only when one of those changed.
    /// </summary>
    private string PadLine()
    {
        if (_friend != null && _localKeyboard != null)
        {
            // A keyboard has no family to swap: which keys go, and that the host reads them as a keyboard.
            int keys = _localKeyboard.Controls.Elements.Count;
            return _friend.HostDeviceType < 0 ? $"   your keyboard: {keys} keys and buttons go to {(_solo ? "the host side" : _hostName)}"
                : $"   your keyboard: {keys} keys and buttons · {(_solo ? "read" : $"{_hostName}'s game reads them")} as a keyboard";
        }

        if (_friend == null || _localPad == null)
        {
            return string.Empty;
        }

        (string Name, byte Ours, int Theirs, string Host) now = (_padName, _friend.DeviceType, _friend.HostDeviceType, _hostName);
        if (now == _padLineFor && _padLine.Length > 0)
        {
            return _padLine;
        }

        _padLineFor = now;
        string name = now.Name.Length > 0 ? now.Name : "a gamepad";
        string ours = VirtualPad.FamilyName(VirtualPad.GamepadTypeFrom(now.Ours));
        _padLine = now.Theirs < 0 ? $"   your pad: {name} ({ours})"
            : $"   your pad: {name} · {(_solo ? "read" : $"{now.Host}'s game reads it")} as {VirtualPad.FamilyName(VirtualPad.GamepadTypeFrom((byte)now.Theirs))}";
        return _padLine;
    }
}
#endif
