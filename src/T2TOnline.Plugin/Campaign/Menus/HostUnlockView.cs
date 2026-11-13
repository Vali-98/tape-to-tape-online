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
    private static bool _active;

    private static string Key(string id) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)).AsSpan(0, 8));

    public static void Read(AbstractMenu menu, List<KeyValuePair<string, NetValue>> values)
    {
        UnlockSystem? system = menu.TryCast<ChooseMetaMenu>()?.m_UnlockSystem ?? menu.TryCast<OldSquadMenu>()?.m_UnlockSystem;
        if (system?._unlockData == null)
        {
            return;
        }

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

        if (menu.TryCast<ChooseMetaMenu>() is { } squads)
        {
            string states = string.Concat(Il2CppLists.Items(squads.m_MetaItems).Where(i => i.CurrentSquad != null)
                .Select(i => Key(i.CurrentSquad.id) + (i.IsUnlocked ? "1" : "0")));
            if (Encoding.UTF8.GetByteCount(states) > NetValue.MaxStringBytes)
            {
                throw new InvalidOperationException("The host's squad view exceeds the menu limit.");
            }

            values.Add(new("hostSquads", NetValue.FromString(states)));
        }
    }

    public static void Follow(MenuData data)
    {
        if (!data.Flag(Prefix))
        {
            return;
        }

        Unlocked.Clear();
        for (int chunk = 0; chunk < Chunks; chunk++)
        {
            string keys = data.Text(Prefix + chunk);
            for (int i = 0; i + 16 <= keys.Length; i += 16)
            {
                Unlocked.Add(keys.Substring(i, 16));
            }
        }

        string squads = data.Text("hostSquads");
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
        Unlocked.Clear();
        Squads.Clear();
    }

    public static bool Access(UnlockSystem __instance, string id, ref bool __result)
    {
        if (!_active || MenuViews.Instance?.Following != true || !__instance.HasUnlockData(id))
        {
            return true;
        }

        __result = Unlocked.Contains(Key(id));
        return false;
    }

    public static void Squad(MetaTeamItem __instance)
    {
        if (!_active || MenuViews.Instance?.Following != true || __instance.CurrentSquad == null ||
            !Squads.TryGetValue(Key(__instance.CurrentSquad.id), out bool unlocked))
        {
            return;
        }

        __instance._IsUnlocked_k__BackingField = unlocked;
        __instance.m_Anim?.SetBool(MetaTeamItem.IS_UNLOCKED, unlocked);
    }
}
#endif
