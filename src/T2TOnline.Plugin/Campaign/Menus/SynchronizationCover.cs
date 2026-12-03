#if HAS_INTEROP
using System;
using HarmonyLib;
using Il2CppMichsky.LSS;
using T2TOnline.Plugin.Campaign.Scenes;
using T2TOnline.Plugin.Diagnostics;
using T2TOnline.Plugin.Online;

namespace T2TOnline.Plugin.Campaign.Menus;

/// <summary>Retains the game's actual loading screen; never creates visual objects.</summary>
internal static class SynchronizationCover
{
    private static bool _installed;
    private static bool _releasing;
    private static bool _wanted;
    private static bool _hosting;
    private static bool _captureDestination;
    private static string _requestedMap = string.Empty;
    private static LoadingScreen? _held;
    private static string? _originalText;
    private static int _releasedScene = int.MinValue;
    public static bool HostBlocked => _held != null && _hosting;

    public static void Prepare()
    {
        if (_installed) return;
        var harmony = new HarmonyLib.Harmony("t2tonline.native-loading-parity");
        harmony.Patch(AccessTools.Method(typeof(LoadingScreenManager), "LoadScene", new[] { typeof(string), typeof(bool) }),
            prefix: new HarmonyMethod(typeof(SynchronizationCover), nameof(CaptureMapDestination)));
        harmony.Patch(AccessTools.Method(typeof(LoadingScreenManager), "LoadSceneAfterCleanup", new[] { typeof(string), typeof(bool) }),
            prefix: new HarmonyMethod(typeof(SynchronizationCover), nameof(CaptureMapDestination)));
        harmony.Patch(AccessTools.Method(typeof(LoadingScreen), nameof(LoadingScreen.RequestHideLoadingScreen)),
            prefix: new HarmonyMethod(typeof(SynchronizationCover), nameof(HidePrefix)));
        harmony.Patch(AccessTools.Method(typeof(LoadingScreen), "Update"),
            prefix: new HarmonyMethod(typeof(SynchronizationCover), nameof(UpdatePrefix)),
            postfix: new HarmonyMethod(typeof(SynchronizationCover), nameof(UpdatePostfix)));
        harmony.Patch(AccessTools.Method(typeof(LoadingScreen), "Awake"),
            postfix: new HarmonyMethod(typeof(SynchronizationCover), nameof(AwakePostfix)));
        _installed = true;
    }

    private static void CaptureMapDestination(string __0)
    {
        // sceneHelper is empty for Continue Run in this game build. Capture the
        // actual request, before its async cleanup/Instantiate creates the loader.
        // Limit this override to the map transition; other load paths are unchanged.
        _requestedMap = __0 == WorldMap.MapScene ? WorldMap.MapScene : string.Empty;
        if (_requestedMap.Length > 0 && CampaignRelay.Current is { Hosting: true, Friends.Count: > 0 })
            ModLog.Info("Loading screen: captured world-map destination from the scene request.");
    }

    public static void Show(bool visible, bool hosting)
    {
        _wanted = visible;
        _hosting = hosting;
        if (!visible && !_captureDestination) Release();
        else if (_held != null) Label(_held);
    }

    private static bool HidePrefix(LoadingScreen __instance)
    {
        if (_releasing || _releasedScene == WorldMap.SceneHandle) return true;
        var relay = CampaignRelay.Current;
        bool hosting = relay is { Hosting: true, Friends.Count: > 0 } && WorldMap.SceneName != WorldMap.TitleScene;
        if (hosting && _held == null)
        {
            MenuViews.Instance?.BeginNativeLoadWait(WorldMap.SceneName);
            _wanted = true;
        }

        if (!hosting && !(relay?.Following == true && _wanted)) return true;
        // Cold campaign rejoins initialize a map on their way to hockey. That
        // intermediate loader must finish so the next scene can start loading.
        if (!hosting && relay?.View?.Screen == "match" && WorldMap.SceneName == WorldMap.MapScene) return true;
        _hosting = hosting;
        if (_held == null)
        {
            _held = __instance;
            _originalText = __instance.statusObj?.text;
            __instance.PreventHideLoadingScreen();
            ModLog.Info("Loading screen: native hide retained until connected peers have prepared the scene.");
        }

        Label(__instance);
        return false;
    }

    private static void AwakePostfix(LoadingScreen __instance)
    {
        var relay = CampaignRelay.Current;
        bool hosting = relay is { Hosting: true, Friends.Count: > 0 };
        if (!hosting && relay?.Following != true) return;
        _releasedScene = int.MinValue;
        // Awake can run inside Instantiate before LoadScene writes sceneHelper.
        // Prevent fading immediately; capture the destination on the first Update.
        _captureDestination = true;
        _wanted = true;
        _hosting = hosting;
        _held = __instance;
        _originalText = __instance.statusObj?.text;
        __instance.PreventHideLoadingScreen();
        Label(__instance);
        ModLog.Info("Loading screen: native screen retained at initialization.");
    }

    private static void UpdatePrefix(LoadingScreen __instance)
    {
        if (_held != null && _held.Pointer == __instance.Pointer)
        {
            if (_captureDestination)
            {
                _captureDestination = false;
                string destination = LoadingScreen.sceneHelper ?? string.Empty;
                if (_requestedMap.Length > 0) destination = _requestedMap;
                if (destination == WorldMap.TitleScene || (!_hosting &&
                    CampaignRelay.Current?.View?.Screen == "match" && destination == WorldMap.MapScene))
                {
                    Release();
                    return;
                }

                if (_hosting) MenuViews.Instance?.BeginNativeLoadWait(destination);
                ModLog.Info($"Loading screen: synchronization destination is {destination}.");
            }
            // The automatic completion route need not call RequestHide.
            __instance.PreventHideLoadingScreen();
            Label(__instance);
        }
    }

    private static void UpdatePostfix(LoadingScreen __instance)
    {
        if (_held != null && _held.Pointer == __instance.Pointer) Label(__instance);
    }

    private static void Label(LoadingScreen screen)
    {
        if (screen.statusObj != null)
            screen.statusObj.text = _hosting ? "Waiting for Clients..." : "Synchronizing...";
    }

    private static void Release()
    {
        if (_held == null) return;
        LoadingScreen held = _held;
        _held = null;
        _releasedScene = WorldMap.SceneHandle;
        try
        {
            if (held.statusObj != null && _originalText != null) held.statusObj.text = _originalText;
            held.m_PreventHideLoadingScreen = false;
            _releasing = true;
            held.RequestHideLoadingScreen();
        }
        catch (Exception ex)
        {
            ModLog.Warn($"Native loading-screen release failed: {ModLog.SafeErrorText(ex)}");
        }
        finally
        {
            _originalText = null;
            _releasing = false;
        }
    }
}
#endif
