using GantPlan.Dtos;
using GantPlan.Dtos.Enums;
using GantPlan.Visualize;

namespace Tests;

public sealed class DailyPlanExporterTests
{
    private static readonly DateOnly Start = new(2026, 10, 1); // четверг

    private static TaskDto Assignment(string id, WorkType type, int first, int last, string employee = "Анна") =>
        new()
        {
            Id = id,
            Name = id,
            Tags = new Dictionary<string, string> { [TaskTagKeys.WorkType] = type.ToString() },
            Plan = new TaskPlanDto
            {
                ResourceName = employee,
                PlannedStart = Start.AddDays(first),
                PlannedFinish = Start.AddDays(last)
            }
        };

    private static ProjectDto Project(params TaskDto[] tasks) => new()
    {
        ProjectStart = Start,
        Resources = [new ResourceDto { Name = "Анна", Role = "DEV" }],
        RootTask = new TaskDto { Id = "root", Children = tasks }
    };

    [Test]
    public void TextContainsOnlyPeopleAndTheirDays()
    {
        var task = Assignment("one", WorkType.Team, 0, 0);
        task.Tags!["Stream"] = "Platform";
        var daily = DailyPlanExporter.Build(Project(task, Assignment("two", WorkType.Other, 1, 1)));
        Assert.That(daily.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries), Is.EqualTo(new[]
        {
            "=== Анна ===",
            "Анна: 01.10.2026, чт.; [one], 1/1",
            "Анна: 02.10.2026, пт.; [two], 1/1"
        }));
    }

    [Test]
    public void ExplicitDatesKeepDayNumbersWithinTheFullTask()
    {
        var project = Project(Assignment("one", WorkType.None, 0, 5));
        var daily = DailyPlanExporter.Build(project, Start.AddDays(1), Start.AddDays(4));
        Assert.That(daily, Does.Not.Contain("01.10.2026").And.Not.Contain("06.10.2026"));
        Assert.That(daily, Does.Contain("02.10.2026, пт.; [one], 2/4").And.Contain("05.10.2026, пн.; [one], 3/4"));
    }

    [Test]
    public void AllResourcesHaveTheSameDateRangeIncludingUnavailableAndFreeDays()
    {
        var project = Project(Assignment("one", WorkType.Team, 0, 1)) with
        {
            Resources =
            [
                new ResourceDto { Name = "Анна", Role = "DEV" },
                new ResourceDto { Name = "Иван", Role = "QA", AvailTo = Start }
            ]
        };
        var daily = DailyPlanExporter.Build(project);
        Assert.That(daily, Does.Contain("=== Иван ===").And.Contain("Иван: 01.10.2026, чт.; нет задач")
            .And.Contain("Иван: 02.10.2026, пт.; недоступен"));
    }

    [Test]
    public void RoleFilterLimitsPeopleAndPlanEnd()
    {
        var project = Project(Assignment("one", WorkType.Other, 0, 0), Assignment("two", WorkType.None, 1, 1, "Иван"))
            with { Resources = [new ResourceDto { Name = "Анна", Role = "DEV" }, new ResourceDto { Name = "Иван", Role = "QA" }] };
        var daily = DailyPlanExporter.Build(project, roles: ["DEV"]);
        Assert.That(daily, Does.Contain("=== Анна ===").And.Not.Contain("Иван").And.Not.Contain("02.10.2026"));
    }

    [Test]
    public void DailySectionsKeepTheWholePlanAndUsePersonalCalendar()
    {
        var task = Assignment("Работа", WorkType.None, 1, 4) with
        {
            JiraKey = "X-1", Limit = new TaskLimitDto { TShirt = TShirtType.S }
        };
        var saturday = Start.AddDays(2);
        var project = Project(task, Assignment("Финиш", WorkType.None, 6, 6)) with
        {
            Resources = [new ResourceDto
            {
                Name = "Анна", Role = "DEV", AvailFrom = Start.AddDays(1),
                Calendar = new CalendarDto { WorkingDays = [new CalendarPeriod { From = saturday, To = saturday }] }
            }]
        };
        var daily = DailyPlanExporter.Build(project);
        Assert.That(daily.Split('\n', StringSplitOptions.TrimEntries).Where(line => line.StartsWith("Анна:")),
            Is.EqualTo(new[]
            {
                "Анна: 01.10.2026, чт.; недоступен",
                "Анна: 02.10.2026, пт.; X-1 [Работа] (S), 1/3",
                "Анна: 03.10.2026, сб.; X-1 [Работа] (S), 2/3",
                "Анна: 04.10.2026, вс.; не рабочий день",
                "Анна: 05.10.2026, пн.; X-1 [Работа] (S), 3/3",
                "Анна: 06.10.2026, вт.; нет задач",
                "Анна: 07.10.2026, ср.; [Финиш], 1/1"
            }));
    }
}
