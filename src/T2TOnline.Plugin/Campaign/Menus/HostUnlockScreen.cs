#if HAS_INTEROP
using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppData;
using Il2CppRogue;
using Il2CppRogue.BenchPowers;
using Il2CppRogue.BenchPowers.Repository;
using Il2CppRogue.Powerups.Repository;
using Il2CppRogue.Relics.Repository;
using Il2CppState;
using Il2CppTape2Tape.Hockey.UI;
using T2TOnline.Core.Campaign;
using T2TOnline.Core.Serialization;
using T2TOnline.Plugin.Native;
using UnityEngine;
using Il2CppList = Il2CppSystem.Collections.Generic;

namespace T2TOnline.Plugin.Campaign.Menus;

/// <summary>The host's actual reveal list, rebuilt as display data without granting anything.</summary>
internal static class HostUnlockScreen
{
    public const string Group = "hostUnlock";

    public static void Read(PermanentUnlockMenu menu, List<MenuItem> items)
    {
        foreach (PermanentUnlockData row in Il2CppLists.Items(menu.m_AllUnlocks))
        {
            ScriptableObject? power = row.UnlockedPowerUp;
            items.Add(new MenuItem(Group, new[]
            {
                Pair("squad", row.UnlockedSquad?.id), Pair("skater", row.UnlockedSkater?.id),
                Pair("powerType", power?.GetIl2CppType().FullName), Pair("powerName", power?.name),
                Pair("powerId", AssetId(power)), Pair("powerKind", Kind(power)),
                new KeyValuePair<string, NetValue>("difficulty", NetValue.FromInt(row.UnlockedDifficulty)),
                Pair("associatedSquad", row.AssociatedSquad?.id), Pair("team", row.AssociatedTeamOtherwise?.id),
            }));
        }
    }

    public static PermanentUnlockMenu.Metadata? Build(MenuData data, out string problem)
    {
        problem = string.Empty;
        List<MenuItem> rows = data.Group(Group).ToList();
        if (rows.Count == 0)
        {
            problem = "the host's reveal list has not arrived";
            return null;
        }

        // Loaded assets only: no profile replacement, unlock converter or grant calls.
        var squads = Resources.FindObjectsOfTypeAll<RunSquadScriptableObject>();
        var skaters = Resources.FindObjectsOfTypeAll<SkaterData>();
        var teams = Resources.FindObjectsOfTypeAll<TeamData>();
        var powers = rows.Any(r => r.Text("powerType").Length > 0) ? Resources.FindObjectsOfTypeAll<ScriptableObject>() : null;
        var result = new Il2CppList.List<PermanentUnlockData>();
        foreach (MenuItem row in rows)
        {
            string squadId = row.Text("squad"), skaterId = row.Text("skater"), type = row.Text("powerType");
            string associated = row.Text("associatedSquad"), teamId = row.Text("team");
            RunSquadScriptableObject? squad = squadId.Length == 0 ? null : squads.FirstOrDefault(s => s.id == squadId);
            SkaterData? skater = skaterId.Length == 0 ? null : skaters.FirstOrDefault(s => s.id == skaterId);
            RunSquadScriptableObject? owner = associated.Length == 0 ? null : squads.FirstOrDefault(s => s.id == associated);
            TeamData? team = teamId.Length == 0 ? null : teams.FirstOrDefault(t => t.id == teamId);
            string powerId = row.Text("powerId");
            ScriptableObject? power = type.Length == 0 ? null : powers?.FirstOrDefault(p => p != null &&
                (powerId.Length > 0 ? AssetId(p) == powerId : p.name == row.Text("powerName")) && p.GetIl2CppType().FullName == type);
            if (power == null && powerId.Length > 0)
            {
                power = row.Text("powerKind") switch
                {
                    "talent" => MenuGame.Repository<ITalentRepository>(p => new ITalentRepository(p))?.GetTalent(powerId, false),
                    "ability" => MenuGame.Repository<IAbilityRepository>(p => new IAbilityRepository(p))?.GetAbility(powerId, false),
                    "relic" => MenuGame.Repository<IRelicRepository>(p => new IRelicRepository(p))?.GetRelic(powerId, false),
                    "bench" => MenuGame.Repository<IBenchPowerRepository>(p => new IBenchPowerRepository(p))?.GetBenchPower(powerId, false),
                    _ => null,
                };
            }
            if ((squadId.Length > 0 && squad == null) || (skaterId.Length > 0 && skater == null) ||
                (type.Length > 0 && power == null) || (associated.Length > 0 && owner == null) || (teamId.Length > 0 && team == null))
            {
                problem = "an asset used by the host's unlock reveal is not loaded here yet";
                return null;
            }

            result.Add(new PermanentUnlockData
            {
                UnlockedSquad = squad!, UnlockedSkater = skater!, UnlockedPowerUp = power!,
                UnlockedDifficulty = (int)Math.Clamp(row.Whole("difficulty"), -1, 32),
                AssociatedSquad = owner!, AssociatedTeamOtherwise = team!,
            });
        }

        return new PermanentUnlockMenu.Metadata
        {
            Unlocks = result, ForceRelicsAsNewStartingRelics = data.Flag("unlock.forceRelics"),
            UseTransparentBackground = data.Flag("unlock.transparent"), SkipExitLoadingTransition = data.Flag("unlock.skipExit"),
        };
    }

    private static KeyValuePair<string, NetValue> Pair(string key, string? text) => new(key, NetValue.FromString(text ?? string.Empty));

    private static string AssetId(ScriptableObject? asset) => asset?.TryCast<Relic>()?.id ?? asset?.TryCast<PowerUp>()?.id ?? asset?.TryCast<BenchPower>()?.ID ?? string.Empty;

    private static string Kind(ScriptableObject? asset) => asset?.TryCast<Talent>() != null ? "talent" : asset?.TryCast<Ability>() != null ? "ability"
        : asset?.TryCast<Relic>() != null ? "relic" : asset?.TryCast<BenchPower>() != null ? "bench" : string.Empty;
}
#endif
