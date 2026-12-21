using GantPlan.Dtos;
using GantPlan.Dtos.Enums;
using GantPlan.Logic;
using GantPlan.Visualize;
using Newtonsoft.Json;

namespace Tests;

public sealed class DistributionReportTests
{
    private static readonly DateOnly Start = new(2026, 4, 1);
    private static readonly DateOnly End = new(2026, 6, 30);
    private static readonly ResourceDto Alice = new() { Name = "Alice", Role = "DEV" };

    private static TaskDto Work(string id, DateOnly from, DateOnly to, string person = "Alice",
        string type = "Business") => new()
    {
        Id = id, Name = id,
        Tags = new() { [TaskTagKeys.WorkType] = type },
        Plan = new TaskPlanDto { PlannedStart = from, PlannedFinish = to, ResourceName = person }
    };

    private static ProjectDto Project(params TaskDto[] tasks) => new()
    {
        ProjectStart = Start, ExpectedEndDate = End, Resources = [Alice],
        RootTask = new TaskDto { Id = "root", Children = tasks }
    };

    private static ProjectDto September()
    {
        var first = Work("first", Start, new DateOnly(2026, 7, 10));
        var second = Work("second", new DateOnly(2026, 7, 13), new DateOnly(2026, 9, 15), type: "Team");
        second.Tags!["Stream"] = "Export";
        return Project(first, second);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MissingOrNullEndDateKeepsQuarterAndExplicitlyMarksOverloadUnknown(bool explicitNull)
    {
        var json = Newtonsoft.Json.Linq.JObject.FromObject(September());
        if (explicitNull) json["ExpectedEndDate"] = null;
        else json.Remove("ExpectedEndDate");
        var project = json.ToObject<ProjectDto>()!;
        Assert.That(project.ExpectedEndDate, Is.Null);
        Assert.That(JsonConvert.SerializeObject(project), Does.Not.Contain("ExpectedEndDate"));

        var dto = DistributionReportCalculator.Calculate(project);
        Assert.That(dto.PeriodStart, Is.EqualTo(Start));
        Assert.That(dto.PeriodEnd, Is.EqualTo(End));
        Assert.That(dto.PlannedFinish, Is.EqualTo(new DateOnly(2026, 9, 15)));
        Assert.That(dto.HasDeadlineComparison, Is.False);
        Assert.That(dto.Total.Planned, Is.EqualTo(65));
        Assert.That(dto.Total.Overload, Is.Null);
        Assert.That(dto.Total.AfterEnd, Is.Null);
        Assert.That(dto.Total.LateTaskCount, Is.Null);
        var report = QuarterDistributionExporter.Prepare(project, showEmpty: true);
        foreach (var text in new[] { report.ToConsole(), report.ToMarkdown() })
        {
            Assert.That(text, Does.Contain("ExpectedEndDate").And.Contain("Перегруз проекта не рассчитан")
                .And.Contain("15.09.2026").And.Not.Contain("За сроком"));
        }
    }

    [Test]
    public void MidQuarterStartUsesQuarterOnlyForLegacyProjects()
    {
        var project = September() with { ProjectStart = new DateOnly(2026, 6, 29) };
        var full = DistributionReportCalculator.Calculate(project);
        Assert.That(full.PeriodStart, Is.EqualTo(project.ProjectStart));
        Assert.That(full.Total.Capacity, Is.EqualTo(2));
        Assert.That(full.Total.Planned, Is.EqualTo(57));
        Assert.That(full.Total.Overload, Is.EqualTo(55));
        var legacy = DistributionReportCalculator.Calculate(project with { ExpectedEndDate = null });
        Assert.That(legacy.PeriodStart, Is.EqualTo(Start));
        Assert.That(legacy.Total.Capacity, Is.EqualTo(65));
    }

    [Test]
    public void CustomWindowRemainsAnInclusiveSlice()
    {
        var dto = DistributionReportCalculator.CalculatePeriod(September(), End, End.AddDays(1));
        Assert.That(dto.HasDeadlineComparison, Is.False);
        Assert.That(dto.ExpectedEndDate, Is.EqualTo(End));
        Assert.That(dto.PlannedFinish, Is.EqualTo(new DateOnly(2026, 9, 15)));
        Assert.That(dto.Total.Planned, Is.EqualTo(2));
        Assert.That(dto.Total.AfterEnd, Is.Null);
        Assert.That(dto.Total.Overload, Is.Null);
    }

    [Test]
    public void ProjectEndBeforeStartIsRejectedBySolverAndReport()
    {
        var project = September() with { ExpectedEndDate = Start.AddDays(-1) };
        Assert.That(() => new Solver().Solve(project), Throws.TypeOf<InvalidDataException>().With.Message.Contains("ExpectedEndDate"));
        Assert.That(() => DistributionReportCalculator.Calculate(project), Throws.TypeOf<InvalidDataException>());
    }

    [Test]
    public void ExpectedEndDateIsInclusiveAndDoesNotLimitTheSolver()
    {
        var task = new TaskDto
        {
            Id = "a", Name = "a", Tags = TaskTestData.RequiredTags(),
            Limit = new TaskLimitDto { ResourceName = "Alice", Duration = 2 }
        };
        var project = Project(task) with { ExpectedEndDate = Start };
        Assert.That(new Solver().Solve(project), Is.True);
        Assert.That(task.Plan!.PlannedFinish, Is.EqualTo(Start.AddDays(1)));
        var saved = JsonConvert.DeserializeObject<ProjectDto>(JsonConvert.SerializeObject(project))!;
        var report = DistributionReportCalculator.Calculate(saved);
        Assert.That(report.Total.Capacity, Is.EqualTo(1));
        Assert.That(report.Total.AfterEnd, Is.EqualTo(1));
        Assert.That(report.Total.LoadPercent, Is.EqualTo(200m));
    }

    [Test]
    public void ReportCountsBothCrossingAndEntirelyLateTasksAtAllLevels()
    {
        var report = DistributionReportCalculator.Calculate(September());
        Assert.That(report.PeriodStart, Is.EqualTo(Start));
        Assert.That(report.PeriodEnd, Is.EqualTo(End));
        Assert.That(report.PlannedFinish, Is.EqualTo(new DateOnly(2026, 9, 15)));
        Assert.That(report.GlobalWorkingDays, Is.EqualTo(65));
        foreach (var row in new[] { report.Total, report.Roles.Single(), report.Employees.Single() })
        {
            Assert.That(row.Capacity, Is.EqualTo(65));
            Assert.That(row.Planned, Is.EqualTo(120));
            Assert.That(row.LoadPercent, Is.EqualTo(184.62m));
            Assert.That(row.Free, Is.Zero);
            Assert.That(row.Overload, Is.EqualTo(55));
            Assert.That(row.AfterEnd, Is.EqualTo(55));
            Assert.That(row.LateTaskCount, Is.EqualTo(2));
            Assert.That(row.ByType[WorkType.Business], Is.EqualTo(73));
            Assert.That(row.ByType[WorkType.Team], Is.EqualTo(47));
            Assert.That(row.TagCount("Stream", "Export"), Is.EqualTo(47));
            Assert.That(row.TagCount("Stream", null), Is.EqualTo(73));
        }
    }

    [Test]
    public void PastTheDeadlineDoesNotNecessarilyMeanOverCapacity()
    {
        var project = Project(Work("late", End.AddDays(1), End.AddDays(2)));
        var total = DistributionReportCalculator.Calculate(project).Total;
        Assert.That(total.Free, Is.EqualTo(65));
        Assert.That(total.Planned, Is.EqualTo(2));
        Assert.That(total.Overload, Is.Zero);
        Assert.That(total.AfterEnd, Is.EqualTo(2));
        Assert.That(total.LateTaskCount, Is.EqualTo(1));
        Assert.That(QuarterDistributionExporter.Prepare(project).ToConsole(), Does.Contain("За сроком"));
    }

    [Test]
    public void FreeCapacityElsewhereDoesNotHideAnOverloadedPerson()
    {
        var project = September() with { Resources = [Alice, Alice with { Name = "Bob" }, new ResourceDto { Name = "Eve", Role = "QA" }] };
        var report = DistributionReportCalculator.Calculate(project);
        Assert.That(report.Total.Capacity, Is.EqualTo(195));
        Assert.That(report.Total.Overload, Is.Zero);
        Assert.That(report.Total.AfterEnd, Is.EqualTo(55));
        Assert.That(report.Roles.Single(r => r.Role == "DEV").Overload, Is.Zero);
        Assert.That(report.Employees.Single(r => r.ResourceName == "Alice").Overload, Is.EqualTo(55));
        Assert.That(QuarterDistributionExporter.Prepare(project).ToConsole(), Does.Contain("Перегруз"));
        var qa = DistributionReportCalculator.Calculate(project, ["QA"]);
        Assert.That(qa.Total.Planned, Is.Zero);
        Assert.That(qa.Total.AfterEnd, Is.Zero);
        Assert.That(qa.PlannedFinish, Is.Null);
    }

    [Test]
    public void ResourceStartingAfterDeadlineIsVisibleEvenWithZeroCapacity()
    {
        var project = Project(Work("late", End.AddDays(1), End.AddDays(1))) with
        {
            Resources = [Alice with { AvailFrom = End.AddDays(1) }]
        };
        var row = DistributionReportCalculator.Calculate(project).Employees.Single();
        Assert.That(row.Capacity, Is.Zero);
        Assert.That(row.LoadPercent, Is.Null);
        Assert.That(row.Overload, Is.EqualTo(1));
        Assert.That(row.AfterEnd, Is.EqualTo(1));
        Assert.That(QuarterDistributionExporter.Prepare(project).ToMarkdown(), Does.Contain("Alice (DEV)").And.Contain("1 (—)"));
    }

    [Test]
    public void CalendarOverridesAndAvailabilityApplyOnBothSidesOfTheDeadline()
    {
        var project = Project(Work("cross", Start.AddDays(-2), Start.AddDays(7))) with
        {
            ExpectedEndDate = Start.AddDays(1),
            GlobalCalendar = new CalendarDto { NonWorkingDays = [new CalendarPeriod { From = Start, To = Start.AddDays(2) }] },
            Resources = [Alice with
            {
                AvailTo = Start.AddDays(5),
                Calendar = new CalendarDto { WorkingDays = [new CalendarPeriod { From = Start.AddDays(1), To = Start.AddDays(3) }] }
            }]
        };
        // Четверг до срока, пятница, рабочая суббота и понедельник после.
        var row = DistributionReportCalculator.Calculate(project).Total;
        Assert.That(row.Capacity, Is.EqualTo(1));
        Assert.That(row.Planned, Is.EqualTo(4));
        Assert.That(row.AfterEnd, Is.EqualTo(3));
        Assert.That(row.LateTaskCount, Is.EqualTo(1));
    }

    [Test]
    public void OnlyActiveAssignmentsAndCompletedHistorySinceProjectStartCount()
    {
        var done = Work("done", Start.AddDays(-2), Start) with
        {
            Fact = new TaskFactDto { Records = [new TaskFactRecordDto { Type = TaskFactRecordType.Completed, RecordedAt = Start }] }
        };
        var paused = Work("paused", End, End.AddDays(2)) with
        {
            Fact = new TaskFactDto { Records = [new TaskFactRecordDto { Type = TaskFactRecordType.Paused, RecordedAt = End }] }
        };
        var project = Project(done, paused, Work("disabled", Start, End.AddDays(10)) with { Disabled = true });
        var result = DistributionReportCalculator.Calculate(project);
        Assert.That(result.Total.Planned, Is.EqualTo(1));
        Assert.That(result.Total.AfterEnd, Is.Zero);
        Assert.That(result.PlannedFinish, Is.EqualTo(Start));
    }

    [Test]
    public void OverlapsAfterDeadlineAreDetected()
    {
        var date = End.AddDays(1);
        Assert.That(() => DistributionReportCalculator.Calculate(Project(Work("a", date, date), Work("b", date, date))),
            Throws.TypeOf<InvalidDataException>().With.Message.Contains("Повтор даты"));
    }

    [Test]
    public void BothFormatsShowTheFullVolumeAndTheOriginalEndDate()
    {
        var report = QuarterDistributionExporter.Prepare(September());
        foreach (var text in new[] { report.ToConsole(), report.ToMarkdown() })
        {
            Assert.That(text, Does.Contain("30.06.2026").And.Contain("15.09.2026")
                .And.Contain("184,62%").And.Contain("73 (112,31%)").And.Contain("47 (72,31%)")
                .And.Contain("Stream=Export").And.Contain("Перегруз").And.Contain("За сроком")
                .And.Contain("55 чел.-дн.").And.Contain("Задач за сроком — 2"));
        }
    }

    [Test]
    public void OnTimeFinishIsZeroOverloadRatherThanUnknown()
    {
        var project = Project(Work("on-time", Start, End));
        var report = DistributionReportCalculator.Calculate(project);
        Assert.That(report.HasDeadlineComparison, Is.True);
        Assert.That(report.PlannedFinish, Is.EqualTo(End));
        Assert.That(report.Total.Overload, Is.Zero);
        Assert.That(report.Total.AfterEnd, Is.Zero);
        Assert.That(report.Total.LateTaskCount, Is.Zero);
        Assert.That(report.Total.LoadPercent, Is.EqualTo(100m));
        Assert.That(QuarterDistributionExporter.Build(project), Does.Not.Contain("Внимание!"));
    }

    [Test]
    public void ReportDtoSurvivesJsonRoundTripIncludingTagAndRoleBreakdowns()
    {
        var report = DistributionReportCalculator.Calculate(September());
        var saved = JsonConvert.DeserializeObject<DistributionReportDto>(JsonConvert.SerializeObject(report))!;
        Assert.That(saved.ExpectedEndDate, Is.EqualTo(End));
        Assert.That(saved.Total.Overload, Is.EqualTo(55));
        Assert.That(saved.Roles.Single().ByType[WorkType.Team], Is.EqualTo(47));
        Assert.That(saved.Employees.Single().TagCount("Stream", "Export"), Is.EqualTo(47));
    }
}
