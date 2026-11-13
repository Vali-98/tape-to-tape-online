using System;
using System.Numerics;

namespace T2TOnline.Core.Input;

/// <summary>A bounded, collision-free skating preview. It never changes authoritative state.</summary>
public sealed class SkatingPrediction
{
    /// <summary>Maximum time predicted beyond the displayed host state.</summary>
    public const float MaxLeadSeconds = 0.12f;

    /// <summary>Maximum visual separation in world units.</summary>
    public const float MaxOffset = 1f;

    private const int Capacity = 128;
    private readonly double[] _times = new double[Capacity];
    private readonly Vector2[] _inputs = new Vector2[Capacity];
    private int _head;
    private int _count;

    /// <summary>Forget inputs at a skater switch, pause, teleport or session boundary.</summary>
    public void Clear()
    {
        _head = _count = 0;
    }

    /// <summary>Store a local movement input on a monotonic seconds clock.</summary>
    public void Record(double now, Vector2 input)
    {
        if (!double.IsFinite(now) || !Finite(input))
        {
            return;
        }

        if (_count > 0 && now < _times[(_head - 1 + Capacity) % Capacity])
        {
            Clear();
        }

        _times[_head] = now;
        _inputs[_head] = input.LengthSquared() > 1 ? Vector2.Normalize(input) : input;
        _head = (_head + 1) % Capacity;
        _count = Math.Min(_count + 1, Capacity);
    }

    /// <summary>Integrate recent inputs from a host velocity; stale input produces no preview.</summary>
    public Vector2 Offset(double now, Vector2 velocity, float speed, float lead, float acceleration = -1)
    {
        if (_count == 0 || !double.IsFinite(now) || !Finite(velocity) || !float.IsFinite(speed) ||
            !float.IsFinite(lead) || !float.IsFinite(acceleration) || speed <= 0 ||
            Math.Abs(velocity.X) > 1000 || Math.Abs(velocity.Y) > 1000)
        {
            return Vector2.Zero;
        }

        double newest = _times[(_head - 1 + Capacity) % Capacity];
        if (now < newest || now - newest > 0.1)
        {
            return Vector2.Zero;
        }

        lead = Math.Clamp(lead, 0, MaxLeadSeconds);
        speed = Math.Clamp(speed, 0, 50);
        acceleration = acceleration < 0 ? speed * 4 : Math.Clamp(acceleration, 0, 500);
        Vector2 offset = Vector2.Zero;
        double time = now - lead;
        int cursor = (_head - _count + Capacity) % Capacity;
        int remaining = _count;
        Vector2 input = Vector2.Zero;
        int steps = 0;
        while (time < now && steps++ < Capacity + 32)
        {
            while (remaining > 0 && _times[cursor] <= time)
            {
                input = _inputs[cursor];
                cursor = (cursor + 1) % Capacity;
                remaining--;
            }

            double end = Math.Min(now, time + 1.0 / 120);
            if (remaining > 0)
            {
                end = Math.Min(end, _times[cursor]);
            }

            float dt = (float)(end - time);
            if (dt <= 0)
            {
                break;
            }
            Vector2 change = input * speed - velocity;
            float amount = acceleration * dt;
            float distance = change.Length();
            velocity += distance > amount ? change * (amount / distance) : change;
            offset += velocity * dt;
            time = end;
        }

        float length = offset.Length();
        return length > MaxOffset ? offset * (MaxOffset / length) : offset;
    }

    private static bool Finite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
}
