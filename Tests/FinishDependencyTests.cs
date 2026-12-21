using GantPlan.Dtos;
using GantPlan.Dtos.Enums;
using GantPlan.Logic;
using Google.OrTools.Sat;
using Newtonsoft.Json;
using Planner.SourcePlans;
using static Tests.TaskTestData;

namespace Tests;

public sealed class FinishDependencyTests
{
    private static readonly DateOnly Monday = new(2026, 1, 5);
    private static readonly ResourceDto Dev = new() { Name = "D", Role = "dev" };
    private static readonly ResourceDto Qa = new() { Name = "Q", Role = "qa" };
    private static readonly ResourceDto Other = new() { Name = "X", Role = "other" };

    private static TaskDto Work(string id, int days, string person = "D",
        string[]? together = null, string[]? after = null, string[]? predecessors = null) => new()
    {
        Id = id, Name = id,
        Limit = new TaskLimitDto
        {
            ResourceName = person, Duration = days,
            Links = [
                .. (predecessors ?? []).Select(key => new TaskLinkDto(key, LinkType.FinishToStart)),
                .. (together ?? []).Select(key => new TaskLinkDto(key, LinkType.FinishTogether)),
                .. (after ?? []).Select(key => new TaskLinkDto(key, LinkType.FinishAfter))
            ]
        }
    };

    private static ProjectDto Project(params TaskDto[] tasks) => new()
    {
        ProjectStart = Monday,
        Resources = [Dev, Qa, Other],
        RootTask = new TaskDto { Id = "root", Name = "root", Tags = RequiredTags(), Children = tasks }
    };

    private static TaskFactDto Fact(TaskFactRecordType type, int offset, string person) => new()
    {
        Records = [new TaskFactRecordDto { Type = type, RecordedAt = Monday.AddDays(offset), ResourceName = person }]
    };

    private static Dictionary<string, (int Start, int End, string Resource)>? Greedy(ProjectDto project)
    {
        var alignment = new TaskAlignment();
        alignment.Alignment(project, DefaultWeights);
        var context = new PlanningContext(project, alignment, DefaultWeights);
        var facts = new FactProgress(context);
        facts.CalcHistoryEnd([]);
        facts.PrepareFixedTasks();
        return GreedyPlanner.Build(context);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ShorterQaStartsDuringDevelopmentEvenWhenListedFirst(bool hard)
    {
        var dev = Work("dev", 10);
        var qa = hard ? Work("qa", 3, "Q", together: ["dev"]) : Work("qa", 3, "Q", after: ["dev"]);
        var project = Project(qa, dev);
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(dev.Plan!.PlannedStart, Is.EqualTo(Monday));
        Assert.That(qa.Plan!.PlannedStart, Is.EqualTo(Monday.AddDays(9)));
        Assert.That(qa.Plan.PlannedFinish, Is.EqualTo(dev.Plan.PlannedFinish));
        Assert.That(qa.Plan.PlannedFinish, Is.EqualTo(Monday.AddDays(11)));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BusyTesterOnlyDelaysDevelopmentWithHardLink(bool hard)
    {
        var dev = Work("dev", 5);
        var qa = hard ? Work("qa", 2, "Q", together: ["dev"]) : Work("qa", 2, "Q", after: ["dev"]);
        var next = Work("next", 2, predecessors: ["dev"]);
        var project = Project(dev, qa, next) with { Resources = [Dev, Qa with { AvailFrom = Monday.AddDays(7) }] };
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(qa.Plan!.PlannedFinish, Is.EqualTo(Monday.AddDays(8)));
        Assert.That(dev.Plan!.PlannedFinish, Is.EqualTo(Monday.AddDays(hard ? 8 : 4)));
        Assert.That(next.Plan!.PlannedStart, Is.EqualTo(Monday.AddDays(hard ? 9 : 7)));
        Assert.That(Greedy(project)!["dev"].End, Is.EqualTo(hard ? 9 : 5));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void CalendarCanForceLaterFinish(bool hard)
    {
        var dev = Work("dev", 5);
        var qa = hard ? Work("qa", 2, "Q", together: ["dev"]) : Work("qa", 2, "Q", after: ["dev"]);
        var friday = Monday.AddDays(4);
        var project = Project(dev, qa) with
        {
            Resources = [Dev, Qa with { Calendar = new CalendarDto
            {
                NonWorkingDays = [new CalendarPeriod { From = friday, To = friday }]
            } }]
        };
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(dev.Plan!.PlannedFinish, Is.EqualTo(hard ? Monday.AddDays(7) : friday));
        Assert.That(qa.Plan!.PlannedStart, Is.EqualTo(Monday.AddDays(3)));
        Assert.That(qa.Plan.PlannedFinish, Is.EqualTo(Monday.AddDays(7)));
        Assert.That(Greedy(project)!["qa"].End, Is.EqualTo(8));
    }

    [Test]
    public void SoftLinkPrefersSmallerGapOverResourceOrderAtEqualPrimaryCost()
    {
        var qa = new TaskDto { Id = "qa", Name = "qa", Limit = new TaskLimitDto
            { Duration = 1, ResourceRole = "qa", Links = [new("dev", LinkType.FinishAfter)] } };
        var project = Project(Work("dev", 1), qa, Work("independent", 5, "X")) with
        {
            Resources = [Dev, Qa with { Name = "slow", Percent = 50 }, Qa, Other]
        };
        var solver = new Solver();
        Assert.That(solver.Solve(project), Is.True);
        Assert.That(solver.ObjectiveValue, Is.EqualTo(5));
        Assert.That(qa.Plan!.ResourceName, Is.EqualTo("Q"));
        Assert.That(qa.Plan.PlannedFinish, Is.EqualTo(Monday));
    }

    [Test]
    public void SoftLinkDoesNotRewardDelayingTheDeveloperToCloseAGap()
    {
        var dev = Work("dev", 1);
        var qa = Work("qa", 1, "Q", after: ["dev"]);
        qa.Limit!.StartAfter = Monday.AddDays(1);
        var project = Project(Work("other", 1), qa, dev);
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(dev.Plan!.PlannedFinish, Is.EqualTo(Monday));
        Assert.That(qa.Plan!.PlannedFinish, Is.EqualTo(Monday.AddDays(1)));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void GroupReferencesExpandToActiveLeavesAndPreserveSource(bool hard)
    {
        var first = Work("a", 2);
        var last = Work("b", 5, "X");
        var group = new TaskDto { Id = "group", Name = "group", Children = [first, last, Work("off", 20) with { Disabled = true }] };
        var qa = hard ? Work("qa", 1, "Q", together: ["group"]) : Work("qa", 1, "Q", after: ["group"]);
        var project = Project(qa, group);
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(qa.Plan!.PlannedFinish, Is.EqualTo(Monday.AddDays(4)));
        Assert.That(first.Plan!.PlannedFinish, Is.EqualTo(Monday.AddDays(hard ? 4 : 1)));
        Assert.That(qa.Limit!.Links.Select(l => l.Id), Is.EqualTo(new[] { "group" }));
    }

    [Test]
    public void TransitiveEqualityAndDuplicatesAreOrderIndependent()
    {
        var project = Project(Work("c", 1, "X", together: ["b", "b"]), Work("a", 4, together: ["b"]),
            Work("b", 2, "Q", together: ["a"]));
        var saved = JsonConvert.DeserializeObject<ProjectDto>(JsonConvert.SerializeObject(project))!;
        Assert.That(new Solver().Solve(saved), Is.True);
        Assert.That(saved.RootTask.Children.Select(t => t.Plan!.PlannedFinish), Is.All.EqualTo(Monday.AddDays(3)));
        Assert.That(Greedy(saved)!.Values.Select(s => s.End), Is.All.EqualTo(4));
    }

    [Test]
    public void MutualSoftLinksImplyEquality()
    {
        var project = Project(Work("a", 4, after: ["b"]), Work("b", 1, "Q", after: ["a"]));
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(project.RootTask.Children.Last().Plan!.PlannedFinish, Is.EqualTo(Monday.AddDays(3)));
        Assert.That(Greedy(project)!["b"].End, Is.EqualTo(4));
    }

    [Test]
    public void GreedyReservesDistinctPeopleForWholeGroupAndRespectsPredecessors()
    {
        var any = new TaskDto { Id = "any", Name = "any", Limit = new TaskLimitDto
            { ResourceRole = "dev", Duration = 3, Links = [new("pinned", LinkType.FinishTogether)] } };
        var project = Project(any, Work("pinned", 1, predecessors: ["prep"]), Work("prep", 3, "Q")) with
        {
            Resources = [Dev, Dev with { Name = "D2" }, Qa]
        };
        var plan = Greedy(project)!;
        Assert.That(plan["any"], Is.EqualTo((1, 4, "D2")));
        Assert.That(plan["pinned"], Is.EqualTo((3, 4, "D")));
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(any.Plan!.ResourceName, Is.EqualTo("D2"));
    }

    [Test]
    public void FixedMemberAnchorsGroupRegardlessOfLinkDirection()
    {
        var dev = Work("dev", 5, together: ["qa"]);
        dev.Fact = Fact(TaskFactRecordType.Started, 1, "D");
        var qa = Work("qa", 1, "Q");
        var project = Project(qa, dev);
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(qa.Plan!.PlannedFinish, Is.EqualTo(Monday.AddDays(7)));
        Assert.That(Greedy(project)!["qa"].End, Is.EqualTo(8));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void IncompatibleFixedFinishesAreInfeasible(bool hard)
    {
        var dev = Work("dev", 5);
        dev.Fact = Fact(TaskFactRecordType.Started, 0, "D");
        var qa = hard ? Work("qa", 1, "Q", together: ["dev"]) : Work("qa", 1, "Q", after: ["dev"]);
        qa.Fact = Fact(TaskFactRecordType.Started, 0, "Q");
        var solver = new Solver();
        Assert.That(solver.Solve(Project(dev, qa)), Is.False);
        Assert.That(solver.Status, Is.EqualTo(CpSolverStatus.Infeasible));
        Assert.That(Greedy(Project(dev, qa)), Is.Null);
    }

    [Test]
    public void SameAssigneeCannotFinishTwoTasksTogether()
    {
        var project = Project(Work("dev", 2), Work("qa", 1, together: ["dev"]));
        var solver = new Solver();
        Assert.That(solver.Solve(project), Is.False);
        Assert.That(solver.Status, Is.EqualTo(CpSolverStatus.Infeasible));
        Assert.That(solver.Warnings.Any(w => w.Contains("dev") && w.Contains("qa")), Is.True);
        Assert.That(Greedy(project), Is.Null);
    }

    [Test]
    public void HardLinkDoesNotOverrideDeadline()
    {
        var qa = Work("qa", 1, "Q", together: ["dev"]);
        qa.Limit!.DueDate = Monday.AddDays(2);
        var project = Project(Work("dev", 5), qa);
        Assert.That(new Solver().Solve(project), Is.False);
        Assert.That(Greedy(project), Is.Null);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void AlreadyClosedReferenceSetsLowerBoundButDoesNotReopen(bool hard)
    {
        var dev = Work("dev", 5);
        dev.Fact = Fact(TaskFactRecordType.Completed, 4, "D");
        var qa = hard ? Work("qa", 2, "Q", together: ["dev"]) : Work("qa", 2, "Q", after: ["dev"]);
        var project = Project(dev, qa);
        var solver = new Solver();
        Assert.That(solver.Solve(project), Is.True);
        Assert.That(qa.Plan!.PlannedFinish, Is.EqualTo(Monday.AddDays(4)));
        Assert.That(solver.Warnings, Is.Empty);
        project.FactDate = Monday.AddDays(4);
        Assert.That(solver.Solve(project), Is.True);
        Assert.That(dev.Plan!.PlannedFinish, Is.EqualTo(Monday.AddDays(4)));
        Assert.That(qa.Plan.PlannedFinish, Is.GreaterThan(dev.Plan.PlannedFinish));
        Assert.That(solver.Warnings.Any(w => w.Contains("FinishTogether") && w.Contains("dev")
            && w.Contains("qa")), Is.EqualTo(hard));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void PausedReferenceDoesNotBlock(bool hard)
    {
        var dev = Work("dev", 5);
        dev.Fact = Fact(TaskFactRecordType.Paused, 1, "D");
        var qa = hard ? Work("qa", 1, "Q", together: ["dev"]) : Work("qa", 1, "Q", after: ["dev"]);
        Assert.That(new Solver().Solve(Project(dev, qa)), Is.True);
        Assert.That(qa.Plan!.PlannedFinish, Is.EqualTo(Monday));
    }

    [TestCase(true, "missing")]
    [TestCase(false, "missing")]
    [TestCase(true, "qa")]
    [TestCase(false, "qa")]
    [TestCase(true, "root")]
    public void InvalidReferenceIsReportedBeforeSolving(bool hard, string id)
    {
        var qa = hard ? Work("qa", 1, "Q", together: [id]) : Work("qa", 1, "Q", after: [id]);
        var error = Assert.Throws<Exception>(() => new Solver().Solve(Project(Work("dev", 2), qa)));
        Assert.That(error.Message, Does.Contain("qa").And.Contain(id));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void MixedCycleWithStrictPrecedenceIsReported(bool direct)
    {
        var dev = Work("dev", 1, predecessors: ["qa"]);
        var qa = direct ? Work("qa", 1, "Q", together: ["dev"]) : Work("qa", 1, "Q", after: ["x"]);
        var x = Work("x", 1, "X", together: ["dev"]);
        var error = Assert.Throws<Exception>(() => new Solver().Solve(Project(dev, qa, x)));
        Assert.That(error.Message, Does.Contain("dev").And.Contain("qa"));
    }

    [Test]
    public void TypedPredecessorsMixWithLegacyIdsWithoutDuplicates()
    {
        var limit = JsonConvert.DeserializeObject<TaskLimitDto>("""
            {"Duration":1,"ResourceName":"Q","PredecessorIds":["dev","design"],
             "Links":[{"Id":"dev","Type":"FinishToStart"}]}
            """)!;
        var test = Work("qa", 1, "Q") with { Limit = limit };
        var project = Project(test, Work("dev", 1), Work("design", 3, "X"));
        var alignment = new TaskAlignment();
        alignment.Alignment(project, DefaultWeights);
        Assert.That(alignment.FlattenTasksToSolve["qa"].Limit!.Links, Is.EquivalentTo(new[]
        {
            new TaskLinkDto("dev", LinkType.FinishToStart), new TaskLinkDto("design", LinkType.FinishToStart)
        }));
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(test.Plan!.PlannedStart, Is.EqualTo(Monday.AddDays(3)));
        Assert.That(limit.Links, Has.Count.EqualTo(1));
        var restored = JsonConvert.DeserializeObject<ProjectDto>(JsonConvert.SerializeObject(project))!;
        Assert.That(new Solver().Solve(restored), Is.True);
        Assert.That(restored.RootTask.Children.First().Plan!.PlannedStart, Is.EqualTo(Monday.AddDays(3)));
    }

    [Test]
    public void TypedLinksRoundTripWithReadableNamesAndOldJsonNeedsNoLinks()
    {
        var limit = new TaskLimitDto { Links = [new("dev", LinkType.FinishTogether), new("x", LinkType.FinishAfter)] };
        var json = JsonConvert.SerializeObject(limit);
        Assert.That(json, Does.Contain("FinishTogether").And.Contain("FinishAfter"));
        Assert.That(JsonConvert.DeserializeObject<TaskLimitDto>(json)!.Links, Is.EqualTo(limit.Links));
        Assert.That(JsonConvert.DeserializeObject<TaskLimitDto>("{}")!.Links, Is.Empty);
    }

    [Test]
    public void UnknownLinkTypeIsNotSilentlyIgnored()
    {
        var qa = Work("qa", 1, "Q");
        qa.Limit!.Links = [new("dev", (LinkType)99)];
        var error = Assert.Throws<Exception>(() => new Solver().Solve(Project(qa, Work("dev", 1))));
        Assert.That(error.Message, Does.Contain("qa").And.Contain("99"));
    }

    [Test]
    public void SingleAssigneeCanDoSoftLinkedTasksSequentially()
    {
        var qa = Work("qa", 2, after: ["dev"]);
        var project = Project(qa, Work("dev", 3));
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(qa.Plan!.PlannedStart, Is.EqualTo(Monday.AddDays(3)));
        Assert.That(Greedy(project)!["qa"], Is.EqualTo((3, 5, "D")));
    }

    [Test]
    public void AllThreeTypesCanConstrainOneTask()
    {
        var qa = Work("qa", 2, "Q", together: ["review"], after: ["dev"], predecessors: ["prep"]);
        var project = Project(qa, Work("prep", 1, "Q"), Work("dev", 5), Work("review", 1, "X"));
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(qa.Plan!.PlannedStart, Is.EqualTo(Monday.AddDays(3)));
        Assert.That(qa.Plan.PlannedFinish, Is.EqualTo(Monday.AddDays(4)));
        var hint = Greedy(project)!;
        Assert.That(hint["review"].End, Is.EqualTo(hint["qa"].End));
        Assert.That(hint["qa"].End, Is.EqualTo(hint["dev"].End));
    }

    [Test]
    public void ClosedSourceOfSymmetricLinkAlsoProtectsRemainingTask()
    {
        var dev = Work("dev", 5, together: ["qa"]);
        dev.Fact = Fact(TaskFactRecordType.Completed, 4, "D");
        var qa = Work("qa", 1, "Q");
        var project = Project(qa, dev);
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(qa.Plan!.PlannedFinish, Is.EqualTo(Monday.AddDays(4)));
        Assert.That(Greedy(project)!["qa"].End, Is.EqualTo(5));
    }

    [Test]
    public void GroupCannotSilentlyDeclareLinksOnBehalfOfItsChildren()
    {
        var project = Project(Work("dev", 1), Work("qa", 1, "Q"));
        project = project with { RootTask = project.RootTask with
        {
            Limit = new TaskLimitDto { Links = [new("dev", LinkType.FinishTogether)] }
        } };
        var ex = Assert.Throws<Exception>(() => new Solver().Solve(project));
        Assert.That(ex.Message, Does.Contain("root").And.Contain("Links"));
    }

    [Test]
    public void SoftLinkToCanceledTaskDoesNotBlockAnotherPerson()
    {
        var dev = Work("dev", 5);
        dev.Fact = Fact(TaskFactRecordType.Canceled, 4, "D");
        var qa = Work("qa", 1, "Q", after: ["dev"]);
        Assert.That(new Solver().Solve(Project(dev, qa)), Is.True);
        Assert.That(qa.Plan!.PlannedStart, Is.EqualTo(Monday));
    }

    [Test]
    public void FixedStartIgnoresHistoricalStartDependencyButKeepsFinishLink()
    {
        var dev = Work("dev", 5, predecessors: ["qa"]);
        dev.Fact = Fact(TaskFactRecordType.Started, 0, "D");
        var qa = Work("qa", 1, "Q", together: ["dev"]);
        var project = Project(qa, dev);
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(qa.Plan!.PlannedFinish, Is.EqualTo(dev.Plan!.PlannedFinish));
    }

    [Test]
    public void DemoReplansAllThreeKindsAfterJsonRoundTrip()
    {
        var demo = DemoProject.Build();
        Assert.That(JsonConvert.SerializeObject(demo), Does.Not.Contain("PredecessorIds"));
        var solver = new Solver();
        foreach (var run in new[] { 1, 2 })
        {
            if (run == 2)
            {
                demo = JsonConvert.DeserializeObject<ProjectDto>(JsonConvert.SerializeObject(demo))!;
                demo.FactDate = new DateOnly(2026, 1, 17);
            }

            Assert.That(solver.Solve(demo, maxSeconds: 10), Is.True);
            var tasks = TaskTreeIndex.Build(demo.RootTask).Leaves;
            TaskPlanDto Plan(string id) => tasks[id].Plan!;
            Assert.That(Plan("1.2.3.10").PlannedFinish, Is.EqualTo(Plan("1.2.1.10").PlannedFinish));
            Assert.That(Plan("1.1.3.10").PlannedFinish, Is.GreaterThanOrEqualTo(Plan("1.1.1.10").PlannedFinish));
            Assert.That(Plan("1.1.3.10").PlannedFinish, Is.GreaterThanOrEqualTo(Plan("1.1.2.10").PlannedFinish));
            Assert.That(Plan("1.3.3.10").PlannedStart, Is.GreaterThan(Plan("1.3.2.10").PlannedFinish));
        }
    }
}
