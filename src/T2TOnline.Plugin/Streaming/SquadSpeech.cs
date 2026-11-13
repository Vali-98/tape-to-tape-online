#if HAS_INTEROP
using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppState;
using Il2CppTape2Tape.Hockey.UI;
using Il2CppTape2Tape.Speech;
using T2TOnline.Core.Serialization;
using T2TOnline.Plugin.Campaign.Menus;
using T2TOnline.Plugin.Diagnostics;
using UnityEngine;

namespace T2TOnline.Plugin.Streaming;

/// <summary>Display-only fallback for squad dialogue invoked directly outside the event bridge.</summary>
internal static class SquadSpeech
{
    private const int Slots = 4;
    private static readonly string[][] Keys = Enumerable.Range(0, Slots)
        .Select(i => new[] { $"squadSpeech.{i}.name", $"squadSpeech.{i}.text", $"squadSpeech.{i}.pos", $"squadSpeech.{i}.ui" }).ToArray();
    private static readonly string[] Names = new string[Slots];
    private static readonly string[] Texts = new string[Slots];
    private static readonly Vector3[] Positions = new Vector3[Slots];
    private static readonly bool[] InUi = new bool[Slots];
    private static readonly string[] Shown = new string[Slots];
    private static readonly string[] ShownNames = new string[Slots];
    private static readonly double[] NextTry = new double[Slots];
    private static readonly SpeechBubbleAnchor?[] Anchors = new SpeechBubbleAnchor?[Slots];
    private static readonly Il2CppSystem.Threading.CancellationTokenSource?[] Cancels = new Il2CppSystem.Threading.CancellationTokenSource?[Slots];
    private static readonly SpeechBubbleController?[] Owners = new SpeechBubbleController?[Slots];
    private static SpeechBubbleController? _bubbles;
    private static SpeechBubbleController? _canadaBubbles;
    private static GolferPreTransformSpeech? _golfer;
    private static double _nextFind;
    private static bool _active;
    private static bool _failed;

    public static void HostStart()
    {
        _canadaBubbles = null;
        _bubbles = UnityEngine.Object.FindObjectOfType<SpeechBubbleController>();
        _golfer = UnityEngine.Object.FindObjectOfType<GolferPreTransformSpeech>();
        _nextFind = FrameClock.Seconds + 1;
    }

    public static void WatchCanada(SpeechBubbleController bubbles) => _canadaBubbles = bubbles;

    public static void ReadHost(Dictionary<string, NetValue> values)
    {
        Find(host: true);
        int slot = 0;
        Capture(_bubbles);
        if (_golfer?.m_SpeechBubbles is { } golfer && golfer.Pointer != _bubbles?.Pointer) Capture(golfer);
        if (_canadaBubbles != null && _canadaBubbles.Pointer != _bubbles?.Pointer && _canadaBubbles.Pointer != _golfer?.m_SpeechBubbles?.Pointer) Capture(_canadaBubbles);

        for (; slot < Slots; slot++)
        {
            values[Keys[slot][1]] = NetValue.FromString(string.Empty);
        }

        void Capture(SpeechBubbleController? controller)
        {
            if (controller?.m_Active is not { } active) return;
            var entries = active.GetEnumerator();
            while (slot < Slots && entries.MoveNext())
            {
                SpeechBubbleAnchor anchor = entries.Current.Key;
                var list = entries.Current.Value;
                var bubble = list?.Count > 0 ? list[list.Count - 1] : null;
                if (anchor == null || bubble?.View == null || !bubble.View.gameObject.activeInHierarchy || bubble.Line == null)
                {
                    continue;
                }

                bool canada = anchor.GetComponentInParent<CanadaCurseMenu>() != null;
                bool golfer = _golfer?.m_ShownAnchors?.Contains(anchor) == true;
                if (!canada && !golfer)
                {
                    continue;
                }

                string text = SpeechBubbleController.ResolveText(bubble.Line);
                Vector3 pos = anchor.transform.position + anchor.OffsetFromRoot;
                values[Keys[slot][0]] = NetValue.FromString(BitWriter.CutShortString(anchor.name));
                values[Keys[slot][1]] = NetValue.FromString(BitWriter.CutShortString(text ?? string.Empty));
                values[Keys[slot][2]] = NetValue.FromVector3(pos.x, pos.y, pos.z);
                values[Keys[slot][3]] = NetValue.FromBool(canada);
                slot++;
            }
        }
    }

    public static bool Take(string key, NetValue value)
    {
        if (!key.StartsWith("squadSpeech.", StringComparison.Ordinal))
        {
            return false;
        }

        for (int i = 0; i < Slots; i++)
        {
            if (key == Keys[i][0] && value.Kind == NetValueKind.Text) Names[i] = value.Text ?? string.Empty;
            if (key == Keys[i][1] && value.Kind == NetValueKind.Text) Texts[i] = value.Text ?? string.Empty;
            if (key == Keys[i][2] && value.Kind == NetValueKind.Vector3 && float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z)) Positions[i] = new Vector3(value.X, value.Y, value.Z);
            if (key == Keys[i][3] && value.Kind == NetValueKind.Flag) InUi[i] = value.WholeValue != 0;
        }

        return true;
    }

    public static void Begin()
    {
        End();
        _active = true;
        _failed = false;
    }

    public static void Tick()
    {
        if (!_active || _failed)
        {
            return;
        }

        try
        {
            Find();
            if (_bubbles == null)
            {
                return;
            }

            for (int i = 0; i < Slots; i++)
            {
                string text = Texts[i] ?? string.Empty;
                if (text.Length == 0)
                {
                    Clear(i);
                    continue;
                }

                if (text == Shown[i] && Names[i] == ShownNames[i])
                {
                    if (Anchors[i] != null)
                    {
                        Anchors[i]!.transform.position = Positions[i];
                    }

                    continue;
                }

                if (FrameClock.Seconds < NextTry[i]) continue;
                NextTry[i] = FrameClock.Seconds + 0.5;

                SpeechBubbleAnchor? original = InUi[i] ? Resources.FindObjectsOfTypeAll<SpeechBubbleAnchor>()
                    .FirstOrDefault(a => a.gameObject.activeInHierarchy && a.name == Names[i] && a.GetComponentInParent<CanadaCurseMenu>() != null) : null;
                if (InUi[i] && original == null)
                {
                    continue; // Canada's first menu may still be loading.
                }

                if (!InUi[i] && _golfer == null) _golfer = UnityEngine.Object.FindObjectOfType<GolferPreTransformSpeech>();
                SpeechBubbleController controller = original?.GetComponentInParent<CanadaCurseMenu>()?.m_Metadata?.SpeechBubbles
                    ?? _golfer?.m_SpeechBubbles ?? _bubbles;
                if (original != null && controller.m_Active?.ContainsKey(original) == true && controller.m_Active[original].Count > 0)
                {
                    continue; // Its native dialogue is already up; use the fallback only when missing.
                }

                Clear(i);
                var root = new GameObject("T2TOnlineSquadSpeech");
                SpeechBubbleAnchor anchor = root.AddComponent<SpeechBubbleAnchor>();
                anchor.transform.position = Positions[i];
                if (original != null)
                {
                    anchor.m_Rect = original.m_Rect;
                    anchor.m_SourceCanvas = original.m_SourceCanvas;
                    anchor.OffsetFromRoot = original.OffsetFromRoot;
                    CanadaViews.AnimateWhilePaused(original.GetComponentInParent<CanadaCurseMenu>());
                }

                Anchors[i] = anchor;
                Owners[i] = controller;
                var cancel = new Il2CppSystem.Threading.CancellationTokenSource();
                Cancels[i] = cancel;
                var line = new SpeechLineData { RawText = text, UseUnscaledTime = true, AdvanceMode = SpeechAdvanceMode.Manual };
                _ = controller.Show(anchor, line, cancel.Token, null!, null!, new Il2CppSystem.Nullable<AnchorSide>(), null!);
                Shown[i] = text;
                ShownNames[i] = Names[i];
            }
        }
        catch (Exception ex)
        {
            _failed = true;
            ModLog.Warn($"Squad dialogue fallback stopped: {ModLog.SafeErrorText(ex)}.");
            End();
        }
    }

    private static void Find(bool host = false)
    {
        if (FrameClock.Seconds < _nextFind)
        {
            return;
        }

        _nextFind = FrameClock.Seconds + 1;
        if (_bubbles == null) _bubbles = UnityEngine.Object.FindObjectOfType<SpeechBubbleController>();
        if (host && _golfer == null && _bubbles?.m_Active?.Count > 0) _golfer = UnityEngine.Object.FindObjectOfType<GolferPreTransformSpeech>();
    }

    private static void Clear(int i)
    {
        var cancel = Cancels[i];
        Cancels[i] = null;
        try
        {
            cancel?.Cancel();
            cancel?.Dispose();
        }
        catch (Exception ex)
        {
            ModLog.Trace($"Squad dialogue cancellation ended with {ModLog.SafeErrorText(ex)}.");
        }

        SpeechBubbleAnchor? anchor = Anchors[i];
        Anchors[i] = null;
        try
        {
            if (anchor != null)
            {
                if (Owners[i] != null) Owners[i]!.Clear(anchor);
                UnityEngine.Object.Destroy(anchor.gameObject);
            }
        }
        catch (Exception ex)
        {
            ModLog.Trace($"Squad dialogue cleanup ended with {ModLog.SafeErrorText(ex)}.");
        }

        Shown[i] = string.Empty;
        ShownNames[i] = string.Empty;
        Owners[i] = null;
    }

    public static void End()
    {
        _active = false;
        for (int i = 0; i < Slots; i++)
        {
            Clear(i);
            Names[i] = Texts[i] = string.Empty;
            NextTry[i] = 0;
        }

        _bubbles = null;
        _canadaBubbles = null;
        _golfer = null;
        _nextFind = 0;
    }
}
#endif
