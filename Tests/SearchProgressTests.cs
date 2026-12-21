using GantPlan.Logic;

namespace Tests;

public sealed class SearchProgressTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);

    [Test]
    public void BoundUpdatesDoNotPreventStoppingBeforeFirstSolution()
    {
        var state = new SearchProgressState(0.001);
        Assert.That(state.IsStalled(Seconds(59), Timeout), Is.False);
        Assert.That(state.IsStalled(Seconds(60), Timeout), Is.True);

        state.ObserveBound(500);
        state.ObserveBound(600);
        Assert.That(state.Bound, Is.EqualTo(600));
        Assert.That(state.IsStalled(Seconds(60), Timeout), Is.True);

        Assert.That(state.ObserveSolution(1000, 600, Seconds(61)), Is.True);
        Assert.That(state.IsStalled(Seconds(120), Timeout), Is.False);
        Assert.That(state.IsStalled(Seconds(121), Timeout), Is.True);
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
        state.ObserveBound(5_500);
        Assert.That(state.IsStalled(Seconds(121), Timeout), Is.True);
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

    [TestCase(15, 15, "")]
    [TestCase(12_500, 12.5, "тыс")]
    [TestCase(-1_500_000, -1.5, "млн")]
    [TestCase(2_000_000_000, 2, "млрд")]
    [TestCase(1_500_000_000_000, 1.5, "трлн")]
    public void CompactFormatsObjectiveAndBound(double value, double scaled, string suffix)
    {
        Assert.That(SolveProgress.Compact(value), Is.EqualTo($"{scaled:F2} {suffix}".TrimEnd()));
    }

    private static TimeSpan Seconds(int seconds) => TimeSpan.FromSeconds(seconds);
}
