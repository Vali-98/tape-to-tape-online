#if HAS_INTEROP
using System;
using Il2CppSkaters;
using Il2CppState;
using T2TOnline.Core.Input;
using T2TOnline.Plugin.Diagnostics;
using T2TOnline.Plugin.Startup;
using UnityEngine;
using Planar = System.Numerics.Vector2;

namespace T2TOnline.Plugin.Streaming;

/// <summary>
/// Experimental collision-free movement preview. Only a separate mesh is displaced;
/// the original skater, replay state, rigidbody and gameplay stay authoritative.
/// </summary>
internal static class ClientSkatingPreview
{
    private static readonly SkatingPrediction Model = new();
    private static Vector2 _stick;
    private static double _inputAt = double.NegativeInfinity;
    private static double _blockedUntil;
    private static float _roundTrip;
    private static Forward? _skater;
    private static MeshRenderer? _source;
    private static MeshFilter? _sourceMesh;
    private static GameObject? _copy;
    private static MeshRenderer? _renderer;
    private static MeshFilter? _mesh;
    private static MaterialPropertyBlock? _properties;
    private static Camera? _camera;
    private static bool _restore;
    private static bool _previousForceOff;
    private static bool _failed;
    private static Vector3 _lastPosition;
    private static double _lastRenderTime;
    private static Vector3 _offset;
    private static float _speed;
    private static float _acceleration;
    private static readonly Il2CppSystem.Collections.Generic.List<Material> MaterialScratch = new();
    private static double _nextStats;
    private static long _shownFrames;

    public static void SamplePad(float x, float y, bool ordinarySkating, long roundTripMicros)
    {
        if (!ModSettings.ClientMovementPrediction)
        {
            return;
        }

        _inputAt = FrameClock.Seconds;
        _stick = new Vector2(x, y);
        _roundTrip = Math.Clamp(roundTripMicros / 1_000_000f, 0, 0.3f);
        if (!ordinarySkating)
        {
            _blockedUntil = _inputAt + 0.25;
        }
    }

    // Called before replay advances, also when paused/held. The original renderer is
    // never left hidden while a stream waits for data or the prediction toggle is off.
    public static void BeforeFrame()
    {
        if (_restore && _source != null)
        {
            _source.forceRenderingOff = _previousForceOff;
        }

        _restore = false;
        if (_renderer != null)
        {
            _renderer.enabled = false;
        }
    }

    public static void Render(bool live, float bufferSeconds, double renderedTime, float timeScale)
    {
        if (!live || !ModSettings.ClientMovementPrediction || _failed)
        {
            return;
        }

        try
        {
            double now = FrameClock.Seconds;
            int? state = HudModel.CurrentGameState();
            bool playing = state is (int)GameState.TeamHasPuck or (int)GameState.DuringShot or
                (int)GameState.DuringPass or (int)GameState.PuckForGrabs;
            if (!playing || timeScale < 0.99f || now - _inputAt > 0.1 || now < _blockedUntil)
            {
                ResetMotion();
                return;
            }

            Skater? controlled = PlayerProxies.ControlledSkaterOfRewired(PlayerProxies.YourRewired);
            if (controlled == null)
            {
                ResetMotion();
                return;
            }

            if (_skater == null || _skater.Pointer != controlled.Pointer)
            {
                Forward? selected = controlled.TryCast<Forward>();
                if (selected == null)
                {
                    ResetMotion();
                    return;
                }

                Select(selected);
            }

            Forward skater = _skater!;
            if (skater._meshRenderer != null && (_source == null || _source.Pointer != skater._meshRenderer.Pointer))
            {
                Select(skater);
            }
            if (_camera == null)
            {
                _camera = Camera.main;
            }

            if (_source == null || _sourceMesh == null || _renderer == null || _mesh == null || _copy == null ||
                !_source.enabled || _source.forceRenderingOff || !_source.gameObject.activeInHierarchy || _camera == null)
            {
                return;
            }

            Vector3 position = skater.transform.position;
            double dt = renderedTime - _lastRenderTime;
            Vector3 moved = position - _lastPosition;
            _lastPosition = position;
            _lastRenderTime = renderedTime;
            if (dt <= 0 || dt > 0.1 || moved.sqrMagnitude > 4)
            {
                ResetMotion();
                return;
            }

            if (now >= _nextStats)
            {
                // Read the real skater's derived stats, without invoking movement,
                // state transitions, gameplay events or any physics callbacks.
                _speed = skater.getMaxVelocity();
                _acceleration = skater.GetAcceleration();
                _nextStats = now + 1;
            }

            Vector3 right = _camera.transform.right;
            Vector3 forward = _camera.transform.forward;
            right.y = forward.y = 0;
            Vector3 direction = right.normalized * _stick.x + forward.normalized * _stick.y;
            if (direction.sqrMagnitude < 0.02f)
            {
                direction = Vector3.zero;
            }

            Model.Record(now, new Planar(direction.x, direction.z));
            var velocity = new Planar(moved.x / (float)dt, moved.z / (float)dt);
            // Cap the lead even on a high-latency link. This is a preview, not a
            // substitute for host input acknowledgements and reconciliation.
            float lead = Math.Clamp(bufferSeconds + _roundTrip * 0.5f, 0.025f, SkatingPrediction.MaxLeadSeconds);
            Planar predicted = Model.Offset(now, velocity, _speed, lead, _acceleration);
            Vector3 wanted = new(predicted.X, 0, predicted.Y);
            _offset = Vector3.Lerp(_offset, wanted, 1 - Mathf.Exp(-(float)dt / 0.035f));
            if (_offset.sqrMagnitude < 0.000001f)
            {
                return;
            }

            Transform source = _source.transform;
            _copy.transform.SetPositionAndRotation(source.position + _offset, source.rotation);
            _copy.transform.localScale = source.lossyScale;
            _mesh.sharedMesh = _sourceMesh.sharedMesh;
            // Mesh/atlas materials and indexed overrides must describe the same
            // source frame. Skin hashes do not track material-instance changes.
            MaterialScratch.Clear();
            _source.GetSharedMaterials(MaterialScratch);
            _renderer.SetSharedMaterials(MaterialScratch);
            if (_properties != null)
            {
                _source.GetPropertyBlock(_properties);
                _renderer.SetPropertyBlock(_properties);
                for (int material = 0; material < MaterialScratch.Count; material++)
                {
                    _source.GetPropertyBlock(_properties, material);
                    _renderer.SetPropertyBlock(_properties, material);
                }
            }
            _renderer.sortingOrder = _source.sortingOrder;
            _renderer.sortingLayerID = _source.sortingLayerID;
            _previousForceOff = _source.forceRenderingOff;
            _source.forceRenderingOff = true;
            _restore = true;
            _renderer.enabled = true;
            if (_shownFrames++ == 0)
            {
                ModLog.Info("Skating preview: active for the local gamepad; only a separate visual mesh moves ahead of the host.");
            }
        }
        catch (Exception ex)
        {
            BeforeFrame();
            _failed = true;
            ModLog.Warn($"Skating preview disabled for this match: {ModLog.SafeErrorText(ex)}.");
        }
    }

    private static void Select(Forward skater)
    {
        BeforeFrame();
        _skater = skater;
        _source = skater._meshRenderer;
        _sourceMesh = _source?.GetComponent<MeshFilter>();
        _camera = Camera.main;
        _nextStats = 0;
        _lastPosition = skater.transform.position;
        _lastRenderTime = 0;
        ResetMotion();
        if (_copy == null)
        {
            _copy = new GameObject("T2TOnlineSkatingPreview");
            _mesh = _copy.AddComponent<MeshFilter>();
            _renderer = _copy.AddComponent<MeshRenderer>();
            _properties = new MaterialPropertyBlock();
            _renderer.enabled = false;
        }

        if (_source != null && _renderer != null)
        {
            _copy.layer = _source.gameObject.layer;
            _renderer.sharedMaterials = _source.sharedMaterials;
            _renderer.shadowCastingMode = _source.shadowCastingMode;
            _renderer.receiveShadows = _source.receiveShadows;
        }
    }

    private static void ResetMotion()
    {
        Model.Clear();
        _offset = Vector3.zero;
    }

    public static void End()
    {
        BeforeFrame();
        if (_copy != null)
        {
            UnityEngine.Object.Destroy(_copy);
        }

        _copy = null;
        _mesh = null;
        _renderer = null;
        _properties = null;
        _source = null;
        _sourceMesh = null;
        _skater = null;
        _camera = null;
        _failed = false;
        _shownFrames = 0;
        _inputAt = double.NegativeInfinity;
        _blockedUntil = 0;
        ResetMotion();
    }
}
#endif
