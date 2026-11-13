using System.Numerics;
using T2TOnline.Core.Input;

namespace T2TOnline.Core.Tests.Input;

public sealed class SkatingPredictionTests
{
    [Fact]
    public void Responds_to_input_before_the_host_has_moved()
    {
        var prediction = new SkatingPrediction();
        prediction.Record(1, Vector2.UnitX);
        prediction.Record(1.08, Vector2.UnitX);
        Vector2 offset = prediction.Offset(1.08, Vector2.Zero, 8, 0.08f);
        Assert.InRange(offset.X, 0.01f, 1);
        Assert.Equal(0, offset.Y);
    }

    [Fact]
    public void Stale_input_and_clear_do_not_leave_a_moving_preview()
    {
        var prediction = new SkatingPrediction();
        prediction.Record(1, Vector2.UnitX);
        Assert.Equal(Vector2.Zero, prediction.Offset(1.2, Vector2.UnitX, 8, 0.1f));
        prediction.Clear();
        Assert.Equal(Vector2.Zero, prediction.Offset(1, Vector2.UnitX, 8, 0.1f));
    }

    [Fact]
    public void Bounds_lead_and_displacement_even_with_extreme_velocity()
    {
        var prediction = new SkatingPrediction();
        prediction.Record(0.9, Vector2.One);
        prediction.Record(1, Vector2.One);
        Vector2 offset = prediction.Offset(1, new Vector2(10000, 10000), 50, 100);
        Assert.InRange(offset.Length(), 0, SkatingPrediction.MaxOffset + 0.00001f);
        Assert.Equal(prediction.Offset(1, Vector2.Zero, 8, SkatingPrediction.MaxLeadSeconds),
            prediction.Offset(1, Vector2.Zero, 8, 100));
    }

    [Fact]
    public void Invalid_values_and_clock_reset_are_safe()
    {
        var prediction = new SkatingPrediction();
        prediction.Record(10, Vector2.UnitX);
        prediction.Record(1, Vector2.UnitY);
        Assert.Equal(Vector2.Zero, prediction.Offset(double.NaN, Vector2.Zero, 8, 0.1f));
        Assert.Equal(Vector2.Zero, prediction.Offset(1, Vector2.Zero, float.NaN, 0.1f));
        Assert.Equal(Vector2.Zero, prediction.Offset(1, Vector2.Zero, 8, float.NaN));
    }

    [Fact]
    public void Input_reversal_uses_the_recent_input_history()
    {
        var prediction = new SkatingPrediction();
        prediction.Record(1, Vector2.UnitX);
        prediction.Record(1.04, -Vector2.UnitX);
        prediction.Record(1.08, -Vector2.UnitX);
        Assert.True(prediction.Offset(1.08, Vector2.Zero, 8, 0.04f).X < 0);
    }

    [Fact]
    public void Uses_the_supplied_skater_acceleration()
    {
        var prediction = new SkatingPrediction();
        prediction.Record(1, Vector2.UnitX);
        prediction.Record(1.08, Vector2.UnitX);
        Assert.True(prediction.Offset(1.08, Vector2.Zero, 8, 0.08f, 40).X >
            prediction.Offset(1.08, Vector2.Zero, 8, 0.08f, 10).X);
    }
}
