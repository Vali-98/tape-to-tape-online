#if HAS_INTEROP
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Il2CppBishopGames.UI;
using Il2CppTape2Tape.Hockey.UI;
using Il2CppUnlocks;
using T2TOnline.Core.Campaign;
using T2TOnline.Core.Serialization;
using T2TOnline.Plugin.Native;

namespace T2TOnline.Plugin.Campaign.Menus;

/// <summary>Read-only host access flags for menu construction; never replaces or saves a profile.</summary>
internal static class HostUnlockView
{
    private const string Prefix = "hostAccess";
    private const int Chunks = 16;
    private static readonly HashSet<string> Unlocked = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, bool> Squads = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> Keys = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, bool> AccessResults = new(StringComparer.Ordinal);
    private static readonly Dictionary<IntPtr, List<KeyValuePair<string, NetValue>>> HostSnapshots = new();
    private static MenuData? _lastData;
    private static readonly string[] LastChunks = new string[Chunks];
    private static string _lastSquads = string.Empty;
    private static bool _active;

    private static string Key(string id)
    {
        if (!Keys.TryGetValue(id, out string? key))
        {
            key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)).AsSpan(0, 8));
            if (Keys.Count < 2048)
            {
                Keys.Add(id, key);
            }
        }

        return key;
    }

    public static void ForgetHost(IntPtr menu) => HostSnapshots.Remove(menu);

    public static void Read(AbstractMenu menu, List<KeyValuePair<string, NetValue>> values)
    {
        UnlockSystem? system = menu.TryCast<ChooseMetaMenu>()?.m_UnlockSystem ?? menu.TryCast<OldSquadMenu>()?.m_UnlockSystem;
        if (system?._unlockData == null)
        {
            return;
        }

        if (!HostSnapshots.TryGetValue(menu.Pointer, out List<KeyValuePair<string, NetValue>>? snapshot))
        {
            snapshot = Capture(system);
            if (HostSnapshots.Count >= 4)
            {
                HostSnapshots.Clear();
            }

            HostSnapshots.Add(menu.Pointer, snapshot);
        }

        if (values.Count + snapshot.Count + 4 > MenuData.MaxValues)
        {
            throw new InvalidOperationException("The host's unlock view exceeds the menu limit.");
        }

        values.AddRange(snapshot);

        if (menu.TryCast<ChooseMetaMenu>() is { } squads)
        {
            string states = string.Concat(Il2CppLists.Items(squads.m_MetaItems).Where(i => i.CurrentSquad != null)
                .Select(i => Key(i.CurrentSquad.id) + (i.IsUnlocked ? "1" : "0")));
            if (states.Length > 4 * 255)
            {
                throw new InvalidOperationException("The host's squad view exceeds the menu limit.");
            }

            for (int chunk = 0; chunk < 4; chunk++)
            {
                int start = chunk * 255;
                values.Add(new("hostSquads" + chunk, NetValue.FromString(start < states.Length
                    ? states.Substring(start, Math.Min(255, states.Length - start)) : string.Empty)));
            }
        }
    }

    private static List<KeyValuePair<string, NetValue>> Capture(UnlockSystem system)
    {
        var values = new List<KeyValuePair<string, NetValue>>();
        var keys = new List<string>();
        var entries = system._unlockData.GetEnumerator();
        while (entries.MoveNext())
        {
            string id = entries.Current.Key;
            if (system.IsUnlocked(id))
            {
                keys.Add(Key(id));
            }
        }

        keys.Sort(StringComparer.Ordinal);
        // Fifteen fixed-width keys fit in a short string. Reject an oversized view
        // rather than silently showing a partial set of host unlocks.
        if (keys.Count > Chunks * 15 || values.Count + Chunks + 1 > MenuData.MaxValues)
        {
            throw new InvalidOperationException("The host's unlock view exceeds the menu limit.");
        }

        values.Add(new(Prefix, NetValue.FromBool(true)));
        for (int chunk = 0; chunk < Chunks; chunk++)
        {
            values.Add(new(Prefix + chunk, NetValue.FromString(string.Concat(keys.Skip(chunk * 15).Take(15)))));
        }

        return values;
    }

    public static void Follow(MenuData data)
    {
        if (ReferenceEquals(data, _lastData) || !data.Flag(Prefix))
        {
            return;
        }

        _lastData = data;
        bool changed = !_active;
        for (int chunk = 0; chunk < Chunks; chunk++)
        {
            string current = data.Text(Prefix + chunk);
            changed |= LastChunks[chunk] != current;
            LastChunks[chunk] = current;
        }

        string squads = data.Text("hostSquads0") + data.Text("hostSquads1") + data.Text("hostSquads2") + data.Text("hostSquads3");
        if (squads.Length == 0)
        {
            squads = data.Text("hostSquads");
        }
        changed |= squads != _lastSquads;
        if (!changed)
        {
            return;
        }

        _lastSquads = squads;
        AccessResults.Clear();
        Unlocked.Clear();
        for (int chunk = 0; chunk < Chunks; chunk++)
        {
            string keys = LastChunks[chunk];
            for (int i = 0; i + 16 <= keys.Length; i += 16)
            {
                Unlocked.Add(keys.Substring(i, 16));
            }
        }

        if (squads.Length > 0)
        {
            Squads.Clear();
            for (int i = 0; i + 17 <= squads.Length; i += 17)
            {
                Squads[squads.Substring(i, 16)] = squads[i + 16] == '1';
            }
        }

        _active = true;
    }

    public static void Clear()
    {
        _active = false;
        _lastData = null;
        _lastSquads = string.Empty;
        Array.Clear(LastChunks, 0, LastChunks.Length);
        HostSnapshots.Clear();
        Keys.Clear();
        AccessResults.Clear();
        Unlocked.Clear();
        Squads.Clear();
    }

    public static bool Access(UnlockSystem __instance, string id, ref bool __result)
    {
        if (!_active || MenuViews.Instance?.Following != true)
        {
            return true;
        }

        if (!AccessResults.TryGetValue(id, out bool unlocked))
        {
            if (!__instance.HasUnlockData(id))
            {
                return true;
            }

            unlocked = Unlocked.Contains(Key(id));
            if (AccessResults.Count < 2048)
            {
                AccessResults.Add(id, unlocked);
            }
        }

        __result = unlocked;
        return false;
    }

    public static void Squad(MetaTeamItem __instance)
    {
        if (!_active || MenuViews.Instance?.Following != true || __instance.CurrentSquad == null ||
            !Squads.TryGetValue(Key(__instance.CurrentSquad.id), out bool unlocked))
        {
            return;
        }

        if (__instance._IsUnlocked_k__BackingField != unlocked)
        {
            __instance._IsUnlocked_k__BackingField = unlocked;
            __instance.m_Anim?.SetBool(MetaTeamItem.IS_UNLOCKED, unlocked);
        }
    }
}
#endif
