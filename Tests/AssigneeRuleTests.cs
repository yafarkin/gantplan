using GantPlan.Dtos;
using GantPlan.Dtos.Enums;
using GantPlan.Logic;
using Newtonsoft.Json;
using Planner.SourcePlans;
using static GantPlan.Dtos.Enums.AssigneeRule;
using static Tests.TaskTestData;

namespace Tests;

public sealed class AssigneeRuleTests
{
    private static readonly DateOnly Monday = new(2026, 1, 5);
    private static readonly ResourceDto Alice = DevResource("Alice");
    private static readonly ResourceDto Bob = DevResource("Bob");
    private static readonly ResourceDto Eva = new() { Name = "Eva", Role = "qa" };
    private static readonly ResourceDto Max = new() { Name = "Max", Role = "qa" };

    private static TaskLinkDto After(string id, AssigneeRule rule = Any) => new(id, LinkType.FinishToStart, rule);

    private static TaskDto Work(string id, string? person = null, string role = "dev",
        TaskLinkDto[]? links = null, int days = 1) => new()
    {
        Id = id, Name = id, Tags = RequiredTags(),
        Limit = new TaskLimitDto
        {
            ResourceName = person, ResourceRole = person is null ? role : null,
            Duration = days, Links = links ?? []
        }
    };

    private static TaskDto Group(string id, bool keep, params TaskDto[] children) => new()
    {
        Id = id, Name = id, Children = children, Limit = new TaskLimitDto { KeepAssigneePerRole = keep }
    };

    private static ProjectDto Project(params TaskDto[] tasks) => new()
    {
        ProjectStart = Monday, Resources = [Alice, Bob, Eva, Max], RootTask = Group("root", false, tasks)
    };

    private static TaskFactDto Fact(TaskFactRecordType type, string? person) => new()
    {
        Records = [new TaskFactRecordDto { Type = type, ResourceName = person, RecordedAt = Monday }]
    };

    private static Dictionary<string, (int Start, int End, string Resource)> Greedy(ProjectDto project)
    {
        var alignment = new TaskAlignment();
        alignment.Alignment(project, DefaultWeights);
        var context = new PlanningContext(project, alignment, DefaultWeights);
        var facts = new FactProgress(context);
        facts.CalcHistoryEnd([]);
        facts.PrepareFixedTasks();
        var result = GreedyPlanner.Build(context, 60);
        Assert.That(result, Is.Not.Null);
        return result!;
    }

    private static void Invalid(ProjectDto project, params string[] pieces)
    {
        var errors = ProjectValidator.Validate(TaskTreeIndex.Build(project.RootTask), DefaultWeights, project.Resources);
        Assert.That(errors, Is.Not.Empty);
        foreach (var piece in pieces) Assert.That(string.Join(" ", errors), Does.Contain(piece));
    }

    [Test]
    public void AuthorReviewerAndTesterContinueTheirOwnWork()
    {
        var dev = Work("dev");
        var review = Work("review", links: [After("dev", Different)]);
        var fix = Work("fix", links: [After("review"), After("dev", Same)]);
        var again = Work("review2", links: [After("fix"), After("review", Same)]);
        var qa = Work("qa", role: "qa", links: [After("review")]);
        var retest = Work("retest", role: "qa", links: [After("qa", Same), After("review2")]);
        var project = Project(retest, qa, again, fix, review, dev);
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(dev.Plan!.ResourceName, Is.Not.EqualTo(review.Plan!.ResourceName));
        Assert.That(review.Plan.PlannedStart, Is.GreaterThan(dev.Plan.PlannedFinish));
        Assert.That(fix.Plan!.ResourceName, Is.EqualTo(dev.Plan.ResourceName));
        Assert.That(again.Plan!.ResourceName, Is.EqualTo(review.Plan.ResourceName));
        Assert.That(retest.Plan!.ResourceName, Is.EqualTo(qa.Plan!.ResourceName));
        var hint = Greedy(project);
        Assert.That(hint["dev"].Resource, Is.Not.EqualTo(hint["review"].Resource));
        Assert.That(hint["review2"].Resource, Is.EqualTo(hint["review"].Resource));
        Assert.That(hint["fix"].Resource, Is.EqualTo(hint["dev"].Resource));
    }

    [TestCase(Same, "Bob")]
    [TestCase(Different, "Alice")]
    public void PinnedSuccessorRestrictsTheChoiceOfAuthor(AssigneeRule rule, string expected)
    {
        var dev = Work("dev");
        var review = Work("review", "Bob", links: [After("dev", rule)]);
        var project = Project(dev, review);
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(dev.Plan!.ResourceName, Is.EqualTo(expected));
        Assert.That(Greedy(project)["dev"].Resource, Is.EqualTo(expected));
    }

    [Test]
    public void SameIsEnforcedEvenWhenAnotherPersonIsFreeAndBothChoicesAreDynamic()
    {
        var dev = Work("dev", days: 2);
        var next = Work("next", links: [new("dev", LinkType.FinishAfter, Same)]);
        var project = Project(dev, next);
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(next.Plan!.ResourceName, Is.EqualTo(dev.Plan!.ResourceName));
        Assert.That(next.Plan.PlannedStart, Is.GreaterThan(dev.Plan.PlannedFinish));
        Assert.That(Greedy(project)["next"].Start, Is.EqualTo(2));
    }

    [Test]
    public void DifferentCanBeCombinedWithCommonFinish()
    {
        var a = Work("a", days: 3);
        var b = Work("b", links: [new("a", LinkType.FinishTogether, Different)]);
        Assert.That(new Solver().Solve(Project(a, b)), Is.True);
        Assert.That(a.Plan!.ResourceName, Is.Not.EqualTo(b.Plan!.ResourceName));
        Assert.That(a.Plan.PlannedFinish, Is.EqualTo(b.Plan.PlannedFinish));
    }

    [Test]
    public void SolverMayChooseAnotherAuthorToMeetReviewerDeadline()
    {
        var dev = Work("dev");
        var review = Work("review", links: [After("dev", Different)]);
        review.Limit!.DueDate = Monday.AddDays(1);
        var project = Project(dev, review) with { Resources = [Alice, Bob with { AvailTo = Monday }] };
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(dev.Plan!.ResourceName, Is.EqualTo("Bob"));
        Assert.That(review.Plan!.ResourceName, Is.EqualTo("Alice"));
    }

    [TestCase(Same, "Bob")]
    [TestCase(Different, "Alice")]
    public void CompletedWorkUsesActualAssigneeEvenIfLimitSaysOtherwise(AssigneeRule rule, string expected)
    {
        var dev = Work("dev", "Alice") with { Fact = Fact(TaskFactRecordType.Completed, "Bob") };
        var next = Work("next", links: [After("dev", rule)]);
        var project = Project(dev, next);
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(next.Plan!.ResourceName, Is.EqualTo(expected));
        Assert.That(next.Plan.PlannedStart, Is.EqualTo(Monday.AddDays(1)));
        Assert.That(Greedy(project)["next"].Resource, Is.EqualTo(expected));
    }

    [Test]
    public void ReassignmentAndSecondSolveUseLatestManualOwner()
    {
        var dev = Work("dev", days: 2) with { Fact = Fact(TaskFactRecordType.Started, "Alice") };
        var fix = Work("fix", links: [After("dev", Same)]);
        var project = Project(dev, fix) with { FactDate = Monday.AddDays(1) };
        var solver = new Solver();
        Assert.That(solver.Solve(project), Is.True);
        Assert.That(fix.Plan!.ResourceName, Is.EqualTo("Alice"));
        dev.Fact!.Records.Add(new TaskFactRecordDto
        {
            Type = TaskFactRecordType.ChangedAssignee, RecordedAt = Monday.AddDays(1), ResourceName = "Bob"
        });
        Assert.That(solver.Solve(project), Is.True);
        Assert.That(dev.Plan!.ResourceName, Is.EqualTo("Bob"));
        Assert.That(fix.Plan!.ResourceName, Is.EqualTo("Bob"));
    }

    [Test]
    public void AlreadyStartedReviewStillRequiresAnotherPerson()
    {
        var a = Work("a", "Alice");
        var b = Work("b", links: [After("a", Different)]) with { Fact = Fact(TaskFactRecordType.Started, "Alice") };
        Invalid(Project(a, b), "Different", "a", "b");
    }

    [Test]
    public void NestedChildrenKeepOnePersonPerRoleWithoutAddingDateLinks()
    {
        var dev = Work("dev") with { Fact = Fact(TaskFactRecordType.Started, "Bob") };
        var qa = Work("qa", role: "qa") with { Fact = Fact(TaskFactRecordType.Started, "Max") };
        var fix = Work("fix");
        var retest = Work("retest", role: "qa");
        var group = Group("feature", true, dev, qa, Group("nested", false, fix, retest));
        var other = Work("external");
        var project = Project(group, other);
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(fix.Plan!.ResourceName, Is.EqualTo("Bob"));
        Assert.That(retest.Plan!.ResourceName, Is.EqualTo("Max"));
        Assert.That(retest.Plan.PlannedStart, Is.EqualTo(fix.Plan.PlannedStart));
        Assert.That(other.Plan!.ResourceName, Is.EqualTo("Alice"));
        var hint = Greedy(project);
        Assert.That(hint["fix"].Resource, Is.EqualTo("Bob"));
        Assert.That(hint["retest"].Resource, Is.EqualTo("Max"));
    }

    [Test]
    public void GroupPolicyUsesCompletedAuthorAndIgnoresInactiveChildren()
    {
        var old = Work("old") with { Fact = Fact(TaskFactRecordType.Completed, "Bob") };
        var follow = Work("follow");
        var project = Project(Group("batch", true, old, follow,
            Work("disabled", "Alice") with { Disabled = true },
            Work("paused", "Alice") with { Fact = Fact(TaskFactRecordType.Paused, "Alice") },
            Work("canceled", "Alice") with { Fact = Fact(TaskFactRecordType.Canceled, "Alice") }));
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(follow.Plan!.ResourceName, Is.EqualTo("Bob"));
        Assert.That(follow.Plan.PlannedStart, Is.EqualTo(Monday.AddDays(1)));
    }

    [Test]
    public void SameOnMixedGroupMatchesOwnRoleButWaitsForEveryMember()
    {
        var group = Group("batch", false, Work("dev", "Bob"), Work("qa", "Max", days: 3));
        var fix = Work("fix", links: [After("batch", Same)]);
        var retest = Work("retest", role: "qa", links: [After("batch", Same)]);
        var project = Project(group, fix, retest);
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(fix.Plan!.ResourceName, Is.EqualTo("Bob"));
        Assert.That(retest.Plan!.ResourceName, Is.EqualTo("Max"));
        Assert.That(fix.Plan.PlannedStart, Is.EqualTo(Monday.AddDays(3)));
    }

    [Test]
    public void DifferentFromGroupExcludesEveryAuthor()
    {
        var review = Work("review", links: [After("batch", Different)]);
        var project = Project(Group("batch", false, Work("dev1", "Alice"), Work("dev2", "Bob")), review)
            with { Resources = [Alice, Bob, DevResource("Chris")] };
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(review.Plan!.ResourceName, Is.EqualTo("Chris"));
        Assert.That(Greedy(project)["review"].Resource, Is.EqualTo("Chris"));
    }

    [Test]
    public void GroupPolicyIsOptIn()
    {
        var a = Work("a");
        var b = Work("b");
        Assert.That(new Solver().Solve(Project(a, b)), Is.True);
        Assert.That(a.Plan!.ResourceName, Is.Not.EqualTo(b.Plan!.ResourceName));
    }

    [Test]
    public void ChainOfSameCannotAlsoBeDifferent()
    {
        var a = Work("first");
        var b = Work("middle", links: [After("first", Same)]);
        var c = Work("last", links: [After("middle", Same), After("first", Different)]);
        Invalid(Project(a, b, c), "Same", "Different", "first", "last");
    }

    [Test]
    public void DifferentNeedsAtLeastTwoCandidates()
    {
        Invalid(Project(Work("dev"), Work("review", links: [After("dev", Different)]))
            with { Resources = [Alice] }, "Different", "dev", "review");
    }

    [Test]
    public void ThreeMutuallyDistinctAssignmentsCannotFitTwoDevelopers()
    {
        var project = Project(Work("author"), Work("review", links: [After("author", Different)]),
            Work("audit", links: [After("author", Different), After("review", Different)]));
        var solver = new Solver();
        Assert.That(solver.Solve(project), Is.False);
        Assert.That(solver.Status, Is.EqualTo(Google.OrTools.Sat.CpSolverStatus.Infeasible));
        Assert.That(solver.Warnings, Has.Some.Contains("Different"));
    }

    [Test]
    public void SameRequiresCompatibleRoles()
    {
        Invalid(Project(Work("a"), Work("b", role: "qa", links: [After("a", Same)])), "Same", "a", "b");
    }

    [Test]
    public void UnknownHistoricalOwnerCannotSatisfyExplicitRule()
    {
        var old = Work("old") with { Fact = Fact(TaskFactRecordType.Completed, null) };
        Invalid(Project(old, Work("next", links: [After("old", Same)])), "old", "ResourceName");
    }

    [Test]
    public void SameCannotShareFinish()
    {
        Invalid(Project(Work("a"), Work("b", links: [new("a", LinkType.FinishTogether, Same)])),
            "Same", "FinishTogether");
    }

    [Test]
    public void InvalidEnumIsReported()
    {
        Invalid(Project(Work("a"), Work("b", links: [After("a", (AssigneeRule)99)])), "99", "b");
    }

    [Test]
    public void GroupPolicyRejectsTwoPinnedPeopleInTheSameRole()
    {
        Invalid(Project(Group("g", true, Work("first", "Alice"), Work("next", "Bob"))),
            "Same", "first", "next");
    }

    [Test]
    public void SameToGroupWithoutTheRequestedRoleIsInvalid()
    {
        Invalid(Project(Group("devs", false, Work("dev")), Work("qa", role: "qa", links: [After("devs", Same)])),
            "Same", "qa", "devs");
    }

    [Test]
    public void RuleOnLeafCannotBeMistakenForGroupPolicy()
    {
        var task = Work("leaf");
        Invalid(Project(task with { Limit = task.Limit! with { KeepAssigneePerRole = true } }),
            "leaf", "KeepAssigneePerRole");
    }

    [Test]
    public void GroupOwnerIsChosenForAllStepsWithTheirAvailabilityInMind()
    {
        var a = Work("a");
        var b = Work("b", links: [After("a")]);
        var project = Project(Group("batch", true, a, b)) with
        {
            Resources = [Alice with { AvailTo = Monday }, Bob]
        };
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(a.Plan!.ResourceName, Is.EqualTo("Bob"));
        Assert.That(b.Plan!.ResourceName, Is.EqualTo("Bob"));
    }

    [Test]
    public void DisabledReferencesDoNotExcludeReviewers()
    {
        var ignored = Work("old", "Alice") with { Disabled = true };
        var next = Work("review", "Alice", links: [After("old", Different)]);
        Assert.That(new Solver().Solve(Project(ignored, next)), Is.True);
        Assert.That(next.Plan!.ResourceName, Is.EqualTo("Alice"));
    }

    [Test]
    public void ReplanningTheDemoKeepsAuthorReviewerAndQaForEachIteration()
    {
        var project = DemoProject.Build();
        foreach (var run in new[] { 1, 2 })
        {
            if (run == 2)
            {
                project = JsonConvert.DeserializeObject<ProjectDto>(JsonConvert.SerializeObject(project))!;
                project.FactDate = new DateOnly(2026, 1, 17);
            }

            Assert.That(new Solver().Solve(project, maxSeconds: 10), Is.True);
            var leaves = TaskTreeIndex.Build(project.RootTask).Leaves;
            string? Owner(int step) => leaves[$"1.5.{step}"].Plan!.ResourceName;
            Assert.That(Owner(1), Is.Not.EqualTo(Owner(5)));
            Assert.That(Owner(3), Is.EqualTo(Owner(1)));
            Assert.That(Owner(6), Is.EqualTo(Owner(1)));
            Assert.That(Owner(7), Is.EqualTo(Owner(5)));
            Assert.That(Owner(4), Is.EqualTo(Owner(2)));
            Assert.That(Owner(8), Is.EqualTo(Owner(2)));
        }
    }

    [Test]
    public void OldAndNewJsonKeepRulesAndDefaults()
    {
        var legacy = JsonConvert.DeserializeObject<TaskLinkDto>("""{"Id":"a","Type":"FinishToStart"}""")!;
        Assert.That(legacy.AssigneeRule, Is.EqualTo(Any));
        Assert.That(JsonConvert.SerializeObject(legacy), Does.Not.Contain("AssigneeRule"));
        var project = Project(Group("batch", true, Work("a"), Work("b")), Work("r", links: [After("batch", Different)]));
        var json = JsonConvert.SerializeObject(project);
        Assert.That(json, Does.Contain("\"Different\"").And.Contain("KeepAssigneePerRole"));
        var saved = JsonConvert.DeserializeObject<ProjectDto>(json)!;
        Assert.That(new Solver().Solve(saved), Is.True);
        var tasks = TaskTreeIndex.Build(saved.RootTask).Leaves;
        Assert.That(tasks["a"].Plan!.ResourceName, Is.EqualTo(tasks["b"].Plan!.ResourceName));
        Assert.That(tasks["a"].Plan!.ResourceName, Is.Not.EqualTo(tasks["r"].Plan!.ResourceName));
    }
}
