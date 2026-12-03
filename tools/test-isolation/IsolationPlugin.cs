using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using MelonLoader;
using MelonLoader.Utils;

[assembly: MelonInfo(typeof(T2TTestIsolation.IsolationPlugin), "T2T Test Save Isolation", "1.0.0", "Local development")]
[assembly: MelonGame("Excellent Rectangle", "Tape to Tape")]
[assembly: MelonPriority(-10000)]
[assembly: HarmonyDontPatchAll]

namespace T2TTestIsolation;

/// <summary>Only installed in disposable test copies, never distributed with T2T Online.</summary>
public sealed class IsolationPlugin : MelonPlugin
{
    private static string _saves = string.Empty;
    private static string _online = string.Empty;
    private bool _installed;
    private bool _keyboardOnly;
    private Type? _rewired;
    private bool _routingInstalled;

    public override void OnInitializeMelon() => Install();

    private void Install()
    {
        if (_installed) return;
        try
        {
            string root = Path.GetFullPath(MelonEnvironment.GameRootDirectory);
            _keyboardOnly = File.Exists(Path.Combine(root, "keyboard-only.marker"));
            // An explicit marker prevents accidental installation in a normal game
            // from silently switching that game's save folder.
            if (!File.Exists(Path.Combine(root, "test-instance.marker")))
            {
                throw new InvalidOperationException("Missing test-instance.marker; refusing to run outside a prepared test copy.");
            }

            _saves = Path.Combine(root, "TestData", "Saves");
            _online = Path.Combine(root, "TestData", "T2TOnline");
            Directory.CreateDirectory(_saves);
            Directory.CreateDirectory(_online);

            // Resolve after interop generation. The isolation DLL itself has no
            // Unity/game assembly references to load during Melon discovery.
            Type application = Assembly.Load("UnityEngine.CoreModule").GetType("UnityEngine.Application", throwOnError: true)!;
            MethodInfo getter = AccessTools.PropertyGetter(application, "persistentDataPath")
                ?? throw new MissingMethodException("Application.persistentDataPath");
            HarmonyInstance.Patch(getter, prefix: new HarmonyMethod(typeof(IsolationPlugin), nameof(SavePathPrefix)));

            Type campaignFiles = AccessTools.TypeByName("T2TOnline.Plugin.Campaign.CampaignFiles")
                ?? throw new TypeLoadException("T2T Online campaign paths were not found.");
            MethodInfo findData = AccessTools.Method(campaignFiles, "FindDataFolder")
                ?? throw new MissingMethodException("CampaignFiles.FindDataFolder");
            HarmonyInstance.Patch(findData, prefix: new HarmonyMethod(typeof(IsolationPlugin), nameof(OnlinePathPrefix)));
            // The online DLL may have cached a path while being discovered.
            AccessTools.Field(campaignFiles, "_dataFolder")!.SetValue(null, _online);

            string actual = (string)getter.Invoke(null, null)!;
            if (!string.Equals(actual, _saves, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Unity save-path redirect did not take effect.");
            }

            _installed = true;
            LoggerInstance.Msg($"ISOLATION ACTIVE: saves={_saves}; online data={_online}");
            LoggerInstance.Msg(_keyboardOnly
                ? "TEST INPUT: keyboard/mouse only; physical joysticks remain discoverable but are unassigned and disabled locally."
                : "TEST INPUT: keyboard/mouse and controllers enabled.");
        }
        catch (Exception ex)
        {
            LoggerInstance.Error($"Save isolation failed; stopping this test process before gameplay: {ex}");
            // Continuing after a failed hook could load/write the real profile.
            Environment.Exit(31);
        }
    }

    public override void OnUpdate()
    {
        if (!_installed) return;
        if (_routingInstalled)
        {
            InputRouting.Enforce();
            return;
        }
        try
        {
            _rewired ??= Assembly.Load("Il2CppRewired_Core").GetType("Il2CppRewired.ReInput", throwOnError: true)!;
            if (AccessTools.Property(_rewired, "isReady").GetValue(null) is not true) return;
            InputRouting.Install(_keyboardOnly);
            _routingInstalled = true;
            LoggerInstance.Msg(_keyboardOnly ? "TEST INPUT: Host physical joysticks are unassigned; device discovery is unchanged." : "TEST INPUT: Client device discovery is unchanged.");
        }
        catch (Exception ex)
        {
            LoggerInstance.Error($"Test input isolation failed; stopping this test process: {ex}");
            Environment.Exit(32);
        }
    }

    private static bool SavePathPrefix(ref string __result)
    {
        __result = _saves;
        return false;
    }

    private static bool OnlinePathPrefix(ref string __result)
    {
        __result = _online;
        return false;
    }
}
