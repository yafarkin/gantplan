using GantPlan.Logic;

namespace Tests;

public sealed class SearchProgressTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);

    [Test]
    public void StagnationCanStartBeforeFirstSolution()
    {
        var state = new SearchProgressState(0.001);
        Assert.That(state.IsStalled(Seconds(59), Timeout), Is.False);
        Assert.That(state.IsStalled(Seconds(60), Timeout), Is.True);

        state.ObserveBound(500, Seconds(45));
        Assert.That(state.IsStalled(Seconds(104), Timeout), Is.False);
        Assert.That(state.IsStalled(Seconds(105), Timeout), Is.True);

        Assert.That(state.ObserveSolution(1000, 500, Seconds(106)), Is.True);
        Assert.That(state.IsStalled(Seconds(165), Timeout), Is.False);
    }

    [Test]
    public void SmallImprovementsAccumulateButDoNotIndividuallyResetTheClock()
    {
        var state = new SearchProgressState(0.001);
        Assert.That(state.ObserveSolution(10_000, 5_000, Seconds(0)), Is.True);
        Assert.That(state.ObserveSolution(9_997, 5_001, Seconds(30)), Is.False);
        Assert.That(state.Objective, Is.EqualTo(9_997));
        Assert.That(state.IsStalled(Seconds(60), Timeout), Is.True);

        Assert.That(state.ObserveSolution(9_990, 5_001, Seconds(61)), Is.True);
        Assert.That(state.IsStalled(Seconds(120), Timeout), Is.False);
        state.ObserveBound(5_005, Seconds(120));
        Assert.That(state.IsStalled(Seconds(121), Timeout), Is.False);
        Assert.That(state.IsStalled(Seconds(180), Timeout), Is.True);
    }

    [Test]
    public void EqualOrWorseObjectivesNeverResetTheClockEvenWithZeroThreshold()
    {
        var state = new SearchProgressState(0);
        Assert.That(state.ObserveSolution(0, -5, Seconds(0)), Is.True);
        Assert.That(state.ObserveSolution(0, -5, Seconds(30)), Is.False);
        Assert.That(state.ObserveSolution(1, -6, Seconds(59)), Is.False);
        Assert.That(state.Objective, Is.Zero);
        Assert.That(state.Bound, Is.EqualTo(-5));
        Assert.That(state.IsStalled(Seconds(60), Timeout), Is.True);
    }

    private static TimeSpan Seconds(int seconds) => TimeSpan.FromSeconds(seconds);
}
