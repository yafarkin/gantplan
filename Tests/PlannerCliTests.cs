using Planner;

namespace Tests;

public sealed class PlannerCliTests
{
    [TestCase("", 30, false, false, false)]
    [TestCase("120 --stop-on-stall --show-empty", 120, true, true, false)]
    [TestCase("--daily-plan 45 --show-empty", 45, false, true, true)]
    public async Task SolveFlagsAreIndependent(string command, int seconds, bool stop, bool showEmpty, bool daily)
    {
        SolveOptions? received = null;
        var root = PlannerCli.Create(options =>
        {
            received = options;
            return Task.FromResult(0);
        }, _ => throw new AssertionException("Неожиданный запуск отчёта"));

        Assert.That(await root.Parse(command).InvokeAsync(), Is.Zero);
        Assert.That(received, Is.EqualTo(new SolveOptions(seconds, stop, showEmpty, daily)));
    }

    [TestCase("--report")]
    [TestCase("report")]
    public async Task SavedReportUnderstandsBothSpellings(string command)
    {
        ReportOptions? received = null;
        var root = PlannerCli.Create(_ => throw new AssertionException("Неожиданный запуск решателя"), options =>
        {
            received = options;
            return Task.FromResult(0);
        });
        Assert.That(await root.Parse(command).InvokeAsync(), Is.Zero);
        Assert.That(received, Is.EqualTo(new ReportOptions("project.json", null, null, false, false)));

        string[] args = ["--daily-plan", command, "my plan.json", "2027-01-01", "2027-03-31", "--show-empty"];
        Assert.That(await root.Parse(args).InvokeAsync(), Is.Zero);
        Assert.That(received, Is.EqualTo(new ReportOptions("my plan.json", new DateOnly(2027, 1, 1),
            new DateOnly(2027, 3, 31), true, true)));
    }

    [TestCase("bad")]
    [TestCase("0")]
    [TestCase("-1")]
    [TestCase("--unknown")]
    [TestCase("30 60")]
    [TestCase("--report plan.json 2027-01-01")]
    [TestCase("--report plan.json 2027-02-29 2027-03-01")]
    [TestCase("--report plan.json 2027-01-01 invalid")]
    [TestCase("--report plan.json 2027-02-01 2027-01-01")]
    [TestCase("--report plan.json 2027-01-01 9999-12-31")]
    public void InvalidArgumentsAreRejectedByParser(string command)
    {
        var root = PlannerCli.Create(_ => Task.FromResult(0), _ => Task.FromResult(0));
        Assert.That(root.Parse(command).Errors, Is.Not.Empty);
    }
}
