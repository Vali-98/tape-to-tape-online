#if HAS_INTEROP
using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppRogue;
using Il2CppRogue.Relics.Controllers;
using T2TOnline.Core.Serialization;
using T2TOnline.Plugin.Campaign.Scenes;
using T2TOnline.Plugin.Diagnostics;
using UnityEngine;

namespace T2TOnline.Plugin.Streaming;

/// <summary>Mirror existing warning/eruption sprites, never the attack controller or its damage.</summary>
internal static class OctopusVisuals
{
    private const int MaxControllers = 2;
    private const int MaxSlots = 16;
    private static readonly List<OctopusAttackRelicController> Controllers = new();
    private static readonly Visual[] Visuals = MakeVisuals();
    private static readonly Dictionary<string, (Visual Visual, int Field)> Fields = MakeFields();
    private static readonly string[] ConfigKeys = { "octopus.0.config", "octopus.1.config" };
    private static readonly string[] ConfigIds = new string[MaxControllers];
    private static readonly OctopusAttackRelic?[] Configs = new OctopusAttackRelic?[MaxControllers];
    private static readonly double[] NextFind = new double[MaxControllers];
    private static readonly Material?[] Materials = new Material?[MaxControllers];
    private static readonly string?[,] ClipNames = new string?[MaxControllers, 4];
    private static readonly float[,] ClipValues = new float[MaxControllers, 4];
    private static readonly Dictionary<IntPtr, string[]> HostClipNames = new();
    private static readonly string[][] ClipKeys = Enumerable.Range(0, MaxControllers * 4)
        .Select(i => new[] { $"octopus.{i / 4}.clip.{i % 4}.name", $"octopus.{i / 4}.clip.{i % 4}.value" }).ToArray();
    private static int _count;
    private static bool _active;
    private static bool _failed;

    public static void Install(HarmonyLib.Harmony harmony, List<string> failed)
    {
        ScenePatches.Postfix(harmony, failed, typeof(OctopusAttackRelicController), "OnInitialize", typeof(OctopusVisuals), nameof(Initialized));
        ScenePatches.Postfix(harmony, failed, typeof(OctopusAttackRelicController), "OnDestroy", typeof(OctopusVisuals), nameof(Destroyed));
    }

    private static void Initialized(OctopusAttackRelicController __instance)
    {
        if (Controllers.Count < 8 && !Controllers.Any(c => c.Pointer == __instance.Pointer)) Controllers.Add(__instance);
    }

    private static void Destroyed(OctopusAttackRelicController __instance) => Controllers.RemoveAll(c => c.Pointer == __instance.Pointer);

    public static void ReadHost(Dictionary<string, NetValue> values)
    {
        int owner = 0;
        foreach (OctopusAttackRelicController controller in Controllers)
        {
            if (owner >= MaxControllers) break;
            if (controller.Config == null || controller.Team == null) continue;
            values[ConfigKeys[owner]] = NetValue.FromString(controller.Config.id);
            for (int slot = 0; slot < MaxSlots; slot++)
            {
                var tentacle = controller._pool != null && slot < controller._pool.Count ? controller._pool[slot] : null;
                Capture(values, Visuals[(owner * MaxSlots + slot) * 2], tentacle?.renderer);
                SpriteRenderer? eruption = tentacle?.eruptRenderer;
                Capture(values, Visuals[(owner * MaxSlots + slot) * 2 + 1], eruption);
                if (eruption != null && eruption.gameObject.activeInHierarchy && eruption.sharedMaterial != null)
                {
                    CaptureClip(owner, eruption.sharedMaterial, values);
                }
            }

            owner++;
        }

        values["octopus.count"] = NetValue.FromInt(owner);
    }

    private static void Capture(Dictionary<string, NetValue> values, Visual visual, SpriteRenderer? renderer)
    {
        if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
        {
            values[visual.Keys[0]] = NetValue.Null;
            return;
        }

        Transform t = renderer.transform;
        Vector3 pos = t.position, scale = t.lossyScale;
        Quaternion rot = t.rotation;
        Color color = renderer.color;
        values[visual.Keys[0]] = NetValue.FromVector3(pos.x, pos.y, pos.z);
        values[visual.Keys[1]] = NetValue.FromVector3(scale.x, scale.y, scale.z);
        values[visual.Keys[2]] = NetValue.FromQuaternion(rot.x, rot.y, rot.z, rot.w);
        values[visual.Keys[3]] = NetValue.FromColor(color.r, color.g, color.b, color.a);
        values[visual.Keys[4]] = NetValue.FromInt(renderer.sortingLayerID);
        values[visual.Keys[5]] = NetValue.FromInt(renderer.gameObject.layer);
    }

    public static bool Take(string key, NetValue value)
    {
        if (!key.StartsWith("octopus.", StringComparison.Ordinal)) return false;
        if (key == "octopus.count" && value.Kind == NetValueKind.Whole) _count = (int)Math.Clamp(value.WholeValue, 0, MaxControllers);
        for (int i = 0; i < MaxControllers; i++)
        {
            if (key == ConfigKeys[i] && value.Kind == NetValueKind.Text && ConfigIds[i] != value.Text)
            {
                ConfigIds[i] = value.Text ?? string.Empty;
                Configs[i] = null;
                NextFind[i] = 0;
            }

            for (int clip = 0; clip < 4; clip++)
            {
                if (key == ClipKeys[i * 4 + clip][0] && value.Kind == NetValueKind.Text && value.Text?.Length <= 64) ClipNames[i, clip] = value.Text;
                if (key == ClipKeys[i * 4 + clip][1] && value.Kind == NetValueKind.Single32 && double.IsFinite(value.Number) && Math.Abs(value.Number) < 100000) ClipValues[i, clip] = (float)value.Number;
            }
        }

        if (Fields.TryGetValue(key, out var field))
        {
            Visual v = field.Visual;
            if (field.Field == 0 && value.Kind == NetValueKind.Null) v.Active = false;
            else if (field.Field is 0 or 1 && value.Kind == NetValueKind.Vector3 && Finite(value))
            {
                Vector3 vector = new(value.X, value.Y, value.Z);
                if (field.Field == 0 && vector.sqrMagnitude < 25_000_000) { v.Position = vector; v.Active = true; }
                else if (field.Field == 1 && vector.sqrMagnitude < 7500) v.Scale = vector;
            }
            else if (field.Field == 2 && value.Kind == NetValueKind.Rotation && Finite(value) && float.IsFinite(value.W)) v.Rotation = new Quaternion(value.X, value.Y, value.Z, value.W).normalized;
            else if (field.Field == 3 && value.Kind == NetValueKind.Colour && Finite(value) && float.IsFinite(value.W)) v.Color = new Color(value.X, value.Y, value.Z, Mathf.Clamp01(value.W));
            else if (field.Field == 4 && value.Kind == NetValueKind.Whole && value.WholeValue is >= int.MinValue and <= int.MaxValue) v.SortingLayer = (int)value.WholeValue;
            else if (field.Field == 5 && value.Kind == NetValueKind.Whole && value.WholeValue is >= 0 and <= 31) v.Layer = (int)value.WholeValue;
        }

        return true;
    }

    private static bool Finite(NetValue value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static void CaptureClip(int owner, Material material, Dictionary<string, NetValue> values)
    {
        if (!HostClipNames.TryGetValue(material.Pointer, out string[]? names))
        {
            var found = new List<string>();
            Shader shader = material.shader;
            for (int i = 0; i < shader.GetPropertyCount() && found.Count < 4; i++)
            {
                string name = shader.GetPropertyName(i);
                var type = shader.GetPropertyType(i);
                if (name.Contains("clip", StringComparison.OrdinalIgnoreCase) && type is UnityEngine.Rendering.ShaderPropertyType.Float or UnityEngine.Rendering.ShaderPropertyType.Range)
                {
                    found.Add(name);
                }
            }

            names = found.ToArray();
            if (HostClipNames.Count >= 8) HostClipNames.Clear();
            HostClipNames[material.Pointer] = names;
        }

        for (int i = 0; i < names.Length; i++)
        {
            values[ClipKeys[owner * 4 + i][0]] = NetValue.FromString(names[i]);
            values[ClipKeys[owner * 4 + i][1]] = NetValue.FromFloat(material.GetFloat(names[i]));
        }
    }

    public static void Begin()
    {
        End();
        _active = true;
        _failed = false;
    }

    public static void Tick()
    {
        if (!_active || _failed) return;
        try
        {
            foreach (Visual v in Visuals)
            {
                bool show = v.Active && v.Owner < _count;
                if (!show)
                {
                    if (v.Root != null && v.Root.activeSelf) v.Root.SetActive(false);
                    continue;
                }

                OctopusAttackRelic? config = Configs[v.Owner];
                if (config == null)
                {
                    if (FrameClock.Seconds < NextFind[v.Owner]) continue;
                    NextFind[v.Owner] = FrameClock.Seconds + 1;
                    config = Resources.FindObjectsOfTypeAll<OctopusAttackRelic>().FirstOrDefault(c => c.id == ConfigIds[v.Owner]);
                    Configs[v.Owner] = config;
                    if (config == null) continue;
                }

                if (v.Root == null)
                {
                    v.Root = new GameObject("T2TOnlineTentacleVisual");
                    v.Root.SetActive(false);
                    v.Renderer = v.Root.AddComponent<SpriteRenderer>();
                    v.Renderer.sprite = v.Eruption ? config.tentacleEmergeSprite : config.groundWarningSprite;
                    v.Renderer.sortingOrder = v.Eruption ? config.tentacleSortingOrder : config.sortingOrder;
                    if (v.Eruption && config.tentacleEmergeMaterial != null)
                    {
                        Materials[v.Owner] ??= new Material(config.tentacleEmergeMaterial);
                        v.Renderer.sharedMaterial = Materials[v.Owner];
                    }
                }

                if (v.Eruption && Materials[v.Owner] is { } material)
                {
                    for (int clip = 0; clip < 4; clip++)
                    {
                        string? name = ClipNames[v.Owner, clip];
                        if (name != null && material.HasProperty(name)) material.SetFloat(name, ClipValues[v.Owner, clip]);
                    }
                }

                bool wasShown = v.Root.activeSelf;
                if (!wasShown) v.Root.SetActive(true);
                v.Root.transform.position = wasShown ? Vector3.Lerp(v.Root.transform.position, v.Position, Mathf.Clamp01(Time.unscaledDeltaTime * 30)) : v.Position;
                v.Root.transform.rotation = v.Rotation;
                v.Root.transform.localScale = v.Scale;
                v.Renderer!.color = v.Color;
                v.Renderer.sortingLayerID = v.SortingLayer;
                v.Root.layer = v.Layer;
            }
        }
        catch (Exception ex)
        {
            _failed = true;
            End();
            ModLog.Warn($"Tentacle visuals stopped: {ModLog.SafeErrorText(ex)}.");
        }
    }

    public static void End()
    {
        _active = false;
        _count = 0;
        foreach (Visual v in Visuals)
        {
            if (v.Root != null) UnityEngine.Object.Destroy(v.Root);
            v.Root = null;
            v.Renderer = null;
            v.Active = false;
        }

        Array.Clear(Configs, 0, Configs.Length);
        Array.Clear(ConfigIds, 0, ConfigIds.Length);
        Array.Clear(NextFind, 0, NextFind.Length);
        for (int i = 0; i < Materials.Length; i++)
        {
            if (Materials[i] != null) UnityEngine.Object.Destroy(Materials[i]);
            Materials[i] = null;
        }

        Array.Clear(ClipNames, 0, ClipNames.Length);
        Array.Clear(ClipValues, 0, ClipValues.Length);
    }

    private static Visual[] MakeVisuals() => Enumerable.Range(0, MaxControllers * MaxSlots * 2)
        .Select(i => new Visual(i / (MaxSlots * 2), i % (MaxSlots * 2))).ToArray();

    private static Dictionary<string, (Visual, int)> MakeFields()
    {
        var result = new Dictionary<string, (Visual, int)>(StringComparer.Ordinal);
        foreach (Visual v in Visuals) for (int i = 0; i < v.Keys.Length; i++) result.Add(v.Keys[i], (v, i));
        return result;
    }

    private sealed class Visual
    {
        public Visual(int owner, int index)
        {
            Owner = owner;
            Eruption = index % 2 == 1;
            Keys = new[] { $"octopus.{owner}.{index}.p", $"octopus.{owner}.{index}.s", $"octopus.{owner}.{index}.r", $"octopus.{owner}.{index}.c", $"octopus.{owner}.{index}.sort", $"octopus.{owner}.{index}.layer" };
        }

        public int Owner { get; }
        public bool Eruption { get; }
        public string[] Keys { get; }
        public bool Active { get; set; }
        public Vector3 Position { get; set; }
        public Vector3 Scale { get; set; } = Vector3.one;
        public Quaternion Rotation { get; set; } = Quaternion.identity;
        public Color Color { get; set; } = Color.white;
        public int SortingLayer { get; set; }
        public int Layer { get; set; }
        public GameObject? Root { get; set; }
        public SpriteRenderer? Renderer { get; set; }
    }
}
#endif
