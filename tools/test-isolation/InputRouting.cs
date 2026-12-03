using System;
using Il2CppInterop.Runtime;
using Il2CppRewired;
using MelonLoader;

namespace T2TTestIsolation;

internal static class InputRouting
{
    private static bool _keyboardOnly;
    private static Il2CppSystem.Action? _inputCallback;

    public static void Install(bool keyboardOnly)
    {
        _keyboardOnly = keyboardOnly;
        if (!keyboardOnly)
        {
            foreach (Joystick joystick in ReInput.controllers.GetJoysticks()) joystick.enabled = true;
        }
        Enforce();
        _inputCallback = DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(Enforce));
        ReInput.add_InputSourceUpdateEvent(_inputCallback);
    }

    public static void Enforce()
    {
        if (!ReInput.isReady) return;
        try
        {
            if (!_keyboardOnly)
            {
                ReInput.configuration.ignoreInputWhenAppNotInFocus = false;
                return;
            }

            ReInput.configuration.autoAssignJoysticks = false;
            ReInput.configuration.reassignJoystickToPreviousOwnerOnReconnect = false;
            foreach (Joystick joystick in ReInput.controllers.GetJoysticks())
            {
                // Physical joysticks only. Remote CustomControllers stay intact.
                joystick.enabled = false;
                if (ReInput.controllers.IsJoystickAssigned(joystick))
                {
                    ReInput.controllers.RemoveJoystickFromAllPlayers(joystick, false);
                    MelonLogger.Msg("Test isolation: unassigned a physical joystick locally; custom controllers are unchanged.");
                }
            }
        }
        catch (Exception ex)
        {
            MelonLogger.Error($"Test input isolation failed: {ex}");
            Environment.Exit(32);
        }
    }
}
