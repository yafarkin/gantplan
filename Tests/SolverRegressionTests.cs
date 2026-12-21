using GantPlan.Dtos;
using GantPlan.Dtos.Enums;
using GantPlan.Logic;
using Google.OrTools.Sat;
using Newtonsoft.Json;
using NUnit.Framework;
using static GantPlan.Dtos.TaskFactRecordType;

namespace Tests;

public sealed class SolverRegressionTests
{
    private static readonly DateOnly Monday = new(2026, 1, 5);
    private static readonly ResourceDto Alice = new() { Name = "Alice", Role = "dev" };
    private static readonly ResourceDto Bob = new() { Name = "Bob", Role = "dev" };

    private static TaskDto Leaf(string id, int days, string? person = null, params string[] predecessors) => new()
    {
        Id = id, Name = id,
        Limit = new TaskLimitDto
        {
            Duration = days, ResourceName = person, ResourceRole = person is null ? "dev" : null,
            Links = predecessors.Select(id => new TaskLinkDto(id, LinkType.FinishToStart)).ToArray()
        }
    };

    private static ProjectDto Project(params TaskDto[] tasks) => new()
    {
        ProjectStart = Monday,
        Resources = [Alice, Bob],
        RootTask = new TaskDto
        {
            Id = "root", Name = "root", Children = tasks,
            Tags = TaskTestData.RequiredTags()
        }
    };

    private static TaskFactRecordDto Record(TaskFactRecordType type, int offset, int? duration = null,
        string? person = "Alice") => new()
    {
        Type = type, RecordedAt = Monday.AddDays(offset), ResourceName = person, Duration = duration
    };

    [TestCase(false)]
    [TestCase(true)]
    public void UrgentTaskCanUseOnlyFastResource(bool urgentFirst)
    {
        var urgent = Leaf("urgent", 1);
        urgent.Limit!.DueDate = Monday;
        var longTask = Leaf("long", 5);
        var project = (urgentFirst ? Project(urgent, longTask) : Project(longTask, urgent)) with
        {
            Resources = [Alice with { AvailTo = Monday.AddDays(4) }, Bob with { Percent = 10 }]
        };
        var solver = new Solver();
        Assert.That(solver.Solve(project), Is.True, $"{solver.Status}, horizon {solver.Horizon}");
        Assert.That(urgent.Plan!.PlannedFinish, Is.EqualTo(Monday));
        Assert.That(longTask.Plan!.ResourceName, Is.EqualTo("Bob"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void PriorityOneCanStartImmediatelyAfterPreparation(bool preparationFirst)
    {
        var prep = Leaf("prep", 1, "Chris");
        var high = Leaf("high", 1, "Alice", "prep");
        high.Limit!.Priority = 1;
        var longTask = Leaf("long", 5);
        var project = (preparationFirst ? Project(prep, longTask, high) : Project(longTask, prep, high)) with
        {
            Resources = [Alice with { AvailTo = Monday.AddDays(7) }, Bob with { Percent = 10 },
                new ResourceDto { Name = "Chris", Role = "qa" }]
        };
        var solver = new Solver();
        Assert.That(solver.Solve(project), Is.True);
        Assert.That(high.Plan!.PlannedStart, Is.EqualTo(Monday.AddDays(1)),
            $"{solver.Status}, horizon {solver.Horizon}, objective {solver.ObjectiveValue}");
    }

    [Test]
    public void CompletedPredecessorConstrainsAnotherResource()
    {
        var old = Leaf("old", 5, "Alice");
        old.Fact = new TaskFactDto { Records = [Record(Completed, 4)] };
        var next = Leaf("next", 3, "Bob", "old");
        var project = Project(old, next) with { FactDate = Monday.AddDays(4) };
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(next.Plan!.PlannedStart, Is.EqualTo(Monday.AddDays(7)));
        Assert.That(next.Fact, Is.Null);
    }

    [Test]
    public void ManualClosureClearsCalculatedAwaitingClosure()
    {
        var old = Leaf("old", 5, "Alice");
        var project = Project(old, Leaf("next", 3, "Alice", "old")) with { FactDate = Monday.AddDays(15) };
        var solver = new Solver();
        Assert.That(solver.Solve(project), Is.True);
        Assert.That(old.Plan!.AwaitingClosure, Is.True);
        old.Fact!.Records.Add(Record(Completed, 4));
        Assert.That(solver.Solve(project), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(old.Plan!.AwaitingClosure, Is.False);
            Assert.That(old.Plan.PlannedFinish, Is.EqualTo(Monday.AddDays(4)));
        });
    }

    [Test]
    public void SameFixedStartOnTwoResourcesAllowsTieBreak()
    {
        var first = Leaf("one", 1);
        var second = Leaf("two", 1);
        first.Fact = new TaskFactDto { Records = [Record(Started, 0, 1)] };
        second.Fact = new TaskFactDto { Records = [Record(Started, 0, 1, "Bob")] };
        var solver = new Solver();
        Assert.That(solver.Solve(Project(first, second, Leaf("free", 1))), Is.True);
        Assert.That(solver.TieBreakStatus, Is.EqualTo(CpSolverStatus.Optimal));
    }

    [Test]
    public void ZeroRemainingWithoutFactDateProducesOrderedDates()
    {
        var task = Leaf("active", 5);
        task.Fact = new TaskFactDto { Records = [Record(InProgress, 4, 0)] };
        Assert.That(new Solver().Solve(Project(task)), Is.True);
        Assert.That(task.Plan!.PlannedFinish, Is.EqualTo(Monday.AddDays(7)));
        Assert.That(task.Plan.PlannedStart, Is.EqualTo(Monday.AddDays(7)));
        Assert.That(task.Plan.AwaitingClosure, Is.True);
    }

    [Test]
    public void ResumeWithoutEstimateUsesResumeDate()
    {
        var task = Leaf("active", 10);
        task.Fact = new TaskFactDto { Records = [Record(Started, 0, 5), Record(Paused, 1), Record(Started, 7)] };
        Assert.That(new Solver().Solve(Project(task)), Is.True);
        Assert.That(task.Plan!.PlannedStart, Is.EqualTo(Monday.AddDays(7)));
    }

    [Test]
    public void ClosureReplacesCalculatedDatesAfterJsonRoundTrip()
    {
        var task = Leaf("old", 5, "Alice");
        var project = Project(task, Leaf("next", 2, "Bob", "old"));
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(task.Plan!.AwaitingClosure, Is.False);

        project = JsonConvert.DeserializeObject<ProjectDto>(JsonConvert.SerializeObject(project))!;
        var old = project.RootTask.Children.First();
        old.Fact = new TaskFactDto { Records = [Record(Started, 0), Record(Completed, 2)] };
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(old.Plan!.PlannedFinish, Is.EqualTo(Monday.AddDays(2)));
    }

    [Test]
    public void GroupDependencyUsesLatestClosureAndRespectsLaterStartAfter()
    {
        var first = Leaf("first", 1, "Alice");
        first.Fact = new TaskFactDto { Records = [Record(Completed, 4)] };
        var second = Leaf("second", 1, "Alice");
        second.Fact = new TaskFactDto { Records = [Record(Completed, 1)] };
        var group = new TaskDto { Id = "group", Name = "group", Children = [first, second] };
        var early = Leaf("early", 1, "Bob", "group");
        early.Limit!.StartAfter = Monday.AddDays(2);
        var late = Leaf("late", 1, "Bob", "group");
        late.Limit!.StartAfter = Monday.AddDays(9);
        Assert.That(new Solver().Solve(Project(group, early, late)), Is.True);
        Assert.That(early.Plan!.PlannedStart, Is.EqualTo(Monday.AddDays(7)));
        Assert.That(late.Plan!.PlannedStart, Is.EqualTo(Monday.AddDays(9)));
        Assert.That(early.Limit.StartAfter, Is.EqualTo(Monday.AddDays(2)));
    }

    [Test]
    public void CanceledWorkCountsTowardsHistory()
    {
        var old = Leaf("old", 5, "Alice");
        old.Fact = new TaskFactDto { Records = [Record(Started, 0), Record(Canceled, 2)] };
        var next = Leaf("next", 1, "Alice");
        Assert.That(new Solver().Solve(Project(old, next)), Is.True);
        Assert.That(next.Plan!.PlannedStart, Is.EqualTo(Monday.AddDays(3)));
        Assert.That(old.Plan!.PlannedFinish, Is.EqualTo(Monday.AddDays(2)));
    }

    [Test]
    public void ChangedAssigneeOverridesPinnedResource()
    {
        var task = Leaf("active", 8, "Alice");
        task.Fact = new TaskFactDto
        {
            Records = [Record(InProgress, 1, 3), Record(ChangedAssignee, 1, person: "Bob")]
        };
        Assert.That(new Solver().Solve(Project(task)), Is.True);
        Assert.That(task.Plan!.ResourceName, Is.EqualTo("Bob"));
        Assert.That(task.Plan.PlannedStart, Is.EqualTo(Monday.AddDays(2)));
        Assert.That(task.Plan.PlannedFinish, Is.EqualTo(Monday.AddDays(4)));
    }

    [Test]
    public void AmbiguousStartedTaskNeedsAnExplicitAssignee()
    {
        var task = Leaf("ambiguous", 3);
        task.Fact = new TaskFactDto { Records = [Record(Started, 0, person: null)] };
        var ex = Assert.Throws<Exception>(() => new Solver().Solve(Project(task)));
        Assert.That(ex.Message, Does.Contain("ambiguous").And.Contain("ResourceName"));
    }

    [TestCase(null)]
    [TestCase(0)]
    [TestCase(-1)]
    public void InvalidEstimateIsReportedDuringValidation(int? duration)
    {
        var task = Leaf("invalid", 1) with { Limit = new TaskLimitDto { Duration = duration, ResourceName = "Alice" } };
        var ex = Assert.Throws<Exception>(() => new TaskAlignment().Alignment(Project(task), TaskTestData.DefaultWeights));
        Assert.That(ex.Message, Does.Contain("invalid").And.Contain("Duration"));
    }

    [Test]
    public void ConflictingDeadlinesAreInfeasible()
    {
        var first = Leaf("first", 1, "Alice");
        var second = Leaf("second", 1, "Alice");
        first.Limit!.DueDate = second.Limit!.DueDate = Monday;
        var solver = new Solver();
        Assert.That(solver.Solve(Project(first, second)), Is.False);
        Assert.That(solver.Status, Is.EqualTo(CpSolverStatus.Infeasible));
        Assert.That(solver.TieBreakStatus, Is.Null);
        Assert.That(solver.Warnings, Is.Empty);
        Assert.That(first.Plan, Is.Null);
        Assert.That(second.Plan, Is.Null);
    }

    [Test]
    public void FailedReplanPreservesLastPlanAndFactsButResetsDiagnostics()
    {
        var task = Leaf("work", 3, "Alice");
        var project = Project(task) with { FactDate = Monday };
        var solver = new Solver { StopAfterNoProgress = TimeSpan.FromMinutes(1) };
        Assert.That(solver.Solve(project), Is.True);
        Assert.That(solver.Status, Is.EqualTo(CpSolverStatus.Optimal));
        Assert.That(solver.ObjectiveValue, Is.EqualTo(3));
        Assert.That(solver.TieBreakStatus, Is.EqualTo(CpSolverStatus.Optimal));
        var plan = task.Plan;
        var records = task.Fact!.Records.ToArray();
        Assert.That(records, Has.Length.EqualTo(1));

        task.Limit!.DueDate = Monday.AddDays(1);
        Assert.That(solver.Solve(project), Is.False);
        Assert.Multiple(() =>
        {
            Assert.That(solver.Status, Is.EqualTo(CpSolverStatus.Infeasible));
            Assert.That(solver.ObjectiveValue, Is.Zero);
            Assert.That(solver.TieBreakStatus, Is.Null);
            Assert.That(solver.StoppedForStagnation, Is.False);
            Assert.That(task.Plan, Is.EqualTo(plan));
            Assert.That(task.Fact?.Records, Is.EqualTo(records));
        });
    }

    [Test]
    public void StagnationStopsSearchWithOrWithoutAnIncumbent()
    {
        // Много перестановок. Проверяем причину остановки без требований
        // к числу решений, найденных до срабатывания таймера.
        var tasks = Enumerable.Range(0, 35).Select(i => Leaf($"work{i}", i % 4 + 1)).ToArray();
        var solver = new Solver
        {
            StopAfterNoProgress = TimeSpan.FromMilliseconds(50),
            RelativeImprovementThreshold = 1
        };
        var solved = solver.Solve(Project(tasks), maxSeconds: 5);
        Assert.That(solver.StoppedForStagnation, Is.True);
        Assert.That(solver.Status, Is.EqualTo(solved ? CpSolverStatus.Feasible : CpSolverStatus.Unknown));
        Assert.That(solver.TieBreakStatus, Is.Null);
        Assert.That(tasks.All(t => t.Plan is not null), Is.EqualTo(solved));
    }

    [Test]
    public void PriorityOverridesReverseTreeOrder()
    {
        var tasks = new int?[] { null, 4, 3, 2, 1 }.Select(priority =>
        {
            var task = Leaf($"p{priority}", 1, "Alice");
            task.Limit!.Priority = priority;
            return task;
        }).ToArray();
        var solver = new Solver();
        Assert.That(solver.Solve(Project(tasks)), Is.True);
        Assert.That(tasks.Select(t => t.Plan!.PlannedStart), Is.EqualTo(new[]
        {
            Monday.AddDays(4), Monday.AddDays(3), Monday.AddDays(2), Monday.AddDays(1), Monday
        }));
        Assert.That(solver.ObjectiveValue, Is.EqualTo(5 + 4 + 3 * 333 + 2 * 110_889 + 36_926_037));
    }

    [TestCase(null, 1L)]
    [TestCase(0, 1L)]
    [TestCase(4, 333L)]
    [TestCase(3, 110_889L)]
    [TestCase(2, 36_926_037L)]
    [TestCase(1, 12_296_370_321L)]
    public void OneDayDelayCostsExactlyOnePriorityWeight(int? priority, long weight)
    {
        var task = Leaf("delayed", 1, "Alice");
        task.Limit!.Priority = priority;
        task.Limit.StartAfter = Monday.AddDays(1);
        var solver = new Solver();
        Assert.That(solver.Solve(Project(task)), Is.True);
        Assert.That(solver.ObjectiveValue, Is.EqualTo(2 + weight));
    }

    [Test]
    public void PriorityFiveIsInvalid()
    {
        var task = Leaf("invalid", 1);
        task.Limit!.Priority = 5;
        var ex = Assert.Throws<Exception>(() => new Solver().Solve(Project(task)));
        Assert.That(ex.Message, Does.Contain("Priority 5").And.Contain("invalid"));
    }

    [Test]
    public void ConfidenceAndBufferApplyBeforeRoundingForPartialCapacity()
    {
        var task = new TaskDto
        {
            Id = "estimate", Name = "estimate",
            Limit = new TaskLimitDto { TShirt = TShirtType.M, Buffer = 2, ResourceName = "Alice" }
        };
        var project = Project(task) with { Resources = [Alice with { Confidence = 50, Percent = 75 }] };
        Assert.That(new Solver().Solve(project), Is.True);
        // M при 50% даёт 6 дней. Округление вверх (6 + 2) / 0.75 даёт 11 рабочих дней.
        Assert.That(task.Plan!.PlannedFinish, Is.EqualTo(Monday.AddDays(14)));
    }

    [TestCase(3, true)]
    [TestCase(4, false)]
    public void WorkMustFitInsideInclusiveAvailabilityWindow(int days, bool fits)
    {
        var task = Leaf("pinned", days, "Alice");
        var project = Project(task) with
        {
            Resources = [Alice with { AvailFrom = Monday.AddDays(2), AvailTo = Monday.AddDays(4) }]
        };
        var solver = new Solver();
        Assert.That(solver.Solve(project), Is.EqualTo(fits));
        if (fits)
        {
            Assert.That(task.Plan!.PlannedStart, Is.EqualTo(Monday.AddDays(2)));
            Assert.That(task.Plan.PlannedFinish, Is.EqualTo(Monday.AddDays(4)));
        }
        else
        {
            Assert.That(solver.Status, Is.EqualTo(CpSolverStatus.Infeasible));
        }
    }

    [Test]
    public void ContainersIgnoreStaleDatesOfPausedAndDisabledChildren()
    {
        var disabled = Leaf("disabled", 1) with { Disabled = true };
        disabled.Plan = new TaskPlanDto { PlannedStart = Monday.AddDays(-2), PlannedFinish = Monday };
        var paused = Leaf("paused", 1);
        paused.Fact = new TaskFactDto { Records = [Record(Paused, 0)] };
        paused.Plan = new TaskPlanDto { PlannedStart = Monday, PlannedFinish = Monday.AddDays(15) };
        var group = new TaskDto { Id = "inactive", Name = "inactive", Children = [disabled, paused] };
        var active = Leaf("active", 2);
        var project = Project(group, active);
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(project.RootTask.Plan!.PlannedStart, Is.EqualTo(Monday));
        Assert.That(project.RootTask.Plan.PlannedFinish, Is.EqualTo(Monday.AddDays(1)));
        Assert.That(group.Plan?.PlannedStart, Is.Null);
        Assert.That(group.Plan?.PlannedFinish, Is.Null);
    }
}
