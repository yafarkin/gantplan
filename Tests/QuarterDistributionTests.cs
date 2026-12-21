using GantPlan.Dtos;
using GantPlan.Dtos.Enums;
using GantPlan.Visualize;
using Newtonsoft.Json;

namespace Tests;

public sealed class QuarterDistributionTests
{
    private static readonly DateOnly Start = new(2027, 2, 1);

    [Test]
    public void CalendarQuarterEndsOnLastDayOfDecember()
    {
        var quarter = CalendarQuarter.Containing(new DateOnly(2026, 11, 12));
        Assert.That(quarter, Is.EqualTo((new DateOnly(2026, 10, 1), new DateOnly(2026, 12, 31))));
    }

    [Test]
    public void EachDeclaredWorkTypeHasItsOwnColumn()
    {
        foreach (var type in Enum.GetValues<WorkType>())
        {
            var project = new ProjectDto
            {
                Resources = [new ResourceDto { Name = "A" }],
                RootTask = Assignment("A", type.ToString(), 0, 1)
            };
            var report = QuarterDistributionExporter.Build(project, Start, Start);
            Assert.That(report, Does.Contain($"{type}, дни (%)").And.Contain("1 (100,00%)"));
            Assert.That(report, Does.Not.Contain("Не загружено"));
        }
    }

    [Test]
    public void SavedPlanRendersAllEightRowsAndEveryWorkType()
    {
        var project = SampleProject();
        var saved = JsonConvert.DeserializeObject<ProjectDto>(JsonConvert.SerializeObject(project))!;
        var report = QuarterDistributionExporter.Build(saved, Start, Start.AddDays(99), showEmpty: true);
        var header = report.Split('\n').Single(line => line.StartsWith("Команда / роль / сотрудник"));
        Assert.That(header.Split('│').Skip(2).Take(Enum.GetValues<WorkType>().Length).Select(cell => cell.Trim()),
            Is.EqualTo(Enum.GetValues<WorkType>().Select(type => $"{type}, дни (%)")));
        var rows = report.Split('\n').Where(line => line.Contains('│')).Skip(1)
            .Select(line => line.Split('│', StringSplitOptions.TrimEntries)).ToArray();
        var types = Enum.GetValues<WorkType>();
        var business = 2 + Array.IndexOf(types, WorkType.Business);
        var team = 2 + Array.IndexOf(types, WorkType.Team);
        string ActiveCells(string[] row) =>
            string.Join(" | ", row[0], row[1], row[business], row[team], row[^1]);

        Assert.That(rows.Select(ActiveCells), Is.EqualTo(new[]
        {
            "Итого | 300 | 120 (40,00%) | 75 (25,00%) | 105 (35,00%)",
            "Роль BE | 140 | 60 (42,86%) | 45 (32,14%) | 35 (25,00%)",
            "Роль FE | 100 | 30 (30,00%) | 20 (20,00%) | 50 (50,00%)",
            "Роль QA | 60 | 30 (50,00%) | 10 (16,67%) | 20 (33,33%)",
            "dev_be_1 (BE) | 50 | 20 (40,00%) | 15 (30,00%) | 15 (30,00%)",
            "dev_be_2 (BE) | 90 | 40 (44,44%) | 30 (33,33%) | 20 (22,22%)",
            "dev_fe_1 (FE) | 100 | 30 (30,00%) | 20 (20,00%) | 50 (50,00%)",
            "qa_1 (QA) | 60 | 30 (50,00%) | 10 (16,67%) | 20 (33,33%)"
        }));

        foreach (var row in rows)
        {
            Assert.That(row, Has.Length.EqualTo(types.Length + 3));
            Assert.That(row[2..^1].Where((_, i) => types[i] is not (WorkType.Business or WorkType.Team)),
                Is.All.EqualTo("0 (0,00%)"));
        }

        foreach (var block in new[] { rows[1..4], rows[4..] })
        {
            for (var column = 1; column < rows[0].Length; column++)
            {
                int Count(string[] cells) => int.Parse(cells[column].Split(' ')[0]);
                Assert.That(block.Sum(Count), Is.EqualTo(Count(rows[0])));
            }
        }

        var samePersonalCalendars = saved with { GlobalCalendar = null };
        var changed = QuarterDistributionExporter.Build(samePersonalCalendars, Start, Start.AddDays(99), showEmpty: true);
        Assert.That(changed.Split('\n').Skip(2), Is.EqualTo(report.Split('\n').Skip(2)));
        Assert.That(changed.Split('\n')[1], Is.Not.EqualTo(report.Split('\n')[1]));
    }

    [Test]
    public void CalendarAdapterHandlesFreeBeforeBetweenAndAfterTasksAndUnknownPlan()
    {
        var person = new ResourceDto
        {
            Name = "A",
            Calendar = new CalendarDto { NonWorkingDays = [new CalendarPeriod { From = Start.AddDays(2), To = Start.AddDays(2) }] }
        };
        var task = Assignment("A", "Business", 1, 1);
        var second = Assignment("A", "Team", 4, 1);
        var root = new TaskDto { Id = "root", Children = [task, second] };
        var project = new ProjectDto { RootTask = root, Resources = [person] };

        var report = QuarterDistributionExporter.Build(project, Start, Start.AddDays(7));
        Assert.That(report, Does.Contain("1 (20,00%)").And.Contain("3 (60,00%)").And.Contain("Роль не указана"));

        task.Tags![TaskTagKeys.WorkType] = "unknown";
        Assert.That(() => QuarterDistributionExporter.Build(project, Start, Start.AddDays(7)),
            Throws.TypeOf<InvalidDataException>().With.Message.Contains("02.02.2027"));
        task.Plan = null;
        second.Plan = null;
        Assert.That(() => QuarterDistributionExporter.Build(project, Start, Start.AddDays(7)),
            Throws.TypeOf<InvalidDataException>().With.Message.Contains("Нет рассчитанного плана"));
    }

    [Test]
    public void WorkTypesRemainDistinctAndFreeDaysHaveNoAssignment()
    {
        var business = Assignment("A", "Business", 0, 1);
        var other = Assignment("A", "Other", 1, 1);
        var team = Assignment("A", "Team", 2, 1);
        var none = Assignment("A", "None", 3, 1);
        var untagged = Assignment("A", "Untagged", 4, 1);
        untagged.Tags!.Clear();
        var outside = Assignment("A", "Other", 7, 1) with { Id = "outside" };
        var project = new ProjectDto
        {
            ProjectStart = Start,
            Resources = [new ResourceDto { Name = "A", Role = "FE" }],
            RootTask = new TaskDto { Id = "root", Children = [business, other, team, none, untagged, outside] }
        };
        var report = QuarterDistributionExporter.Build(project, Start, Start.AddDays(6), showEmpty: true);
        var row = report.Split('\n').Single(line => line.StartsWith("Итого"));
        var cells = row.Split('│', StringSplitOptions.TrimEntries);
        var expected = Enum.GetValues<WorkType>().Select(type => type switch
        {
            WorkType.None => "2 (40,00%)",
            WorkType.Business or WorkType.Team or WorkType.Other => "1 (20,00%)",
            _ => "0 (0,00%)"
        });
        Assert.That(cells.Take(2), Is.EqualTo(new[] { "Итого", "5" }));
        Assert.That(cells[2..^1], Is.EqualTo(expected));
        Assert.That(cells[^1], Is.EqualTo("0 (0,00%)"));
        Assert.That(report, Does.Not.Contain("Квоты").And.Not.Contain("Лимит"));

        var overlap = Assignment("A", "Other", 0, 1) with { Id = "overlap" };
        var conflicting = project with { RootTask = project.RootTask with
        {
            Children = [.. project.RootTask.Children, overlap]
        } };
        Assert.That(() => QuarterDistributionExporter.Build(conflicting, Start, Start.AddDays(6)),
            Throws.TypeOf<InvalidDataException>().With.Message.Contains("Повтор даты"));
    }

    [Test]
    public void RoleFilterAndZeroCapacityRowsAreRendered()
    {
        var project = SampleProject();
        var report = QuarterDistributionExporter.Build(project, Start, Start.AddDays(99), roles: ["BE"]);
        Assert.That(report, Does.Contain("Роль BE").And.Not.Contain("Роль FE"));

        var empty = QuarterDistributionExporter.Build(project, Start.AddDays(-7), Start.AddDays(-1), showEmpty: true);
        Assert.That(empty, Does.Contain("0 (—)").And.Contain("qa_1 (QA)"));
    }

    [Test]
    public void ArbitraryTagsAreCountedIndependentlyOfEachOtherAndWorkType()
    {
        var trueBusiness = Assignment("A", "Business", 0, 1);
        trueBusiness.Tags![TaskTagKeys.IsOkr] = "true";
        trueBusiness.Tags["Stream"] = "Platform";
        trueBusiness.Tags["Empty"] = "";
        var falseBusiness = Assignment("B", "Business", 0, 1);
        falseBusiness.Tags![TaskTagKeys.IsOkr] = "false";
        falseBusiness.Tags["Stream"] = "Product";
        var trueTeam = Assignment("B", "Team", 1, 1);
        trueTeam.Tags![TaskTagKeys.IsOkr] = "true";
        var unspecified = Assignment("A", "Other", 2, 1);
        var outside = Assignment("A", "Other", 3, 1) with { Id = "outside" };
        outside.Tags!["Future"] = "Later";
        var project = new ProjectDto
        {
            ProjectStart = Start,
            Resources = [new ResourceDto { Name = "A", Role = "BE" }, new ResourceDto { Name = "B", Role = "BE" }],
            RootTask = new TaskDto { Id = "root", Children = [trueBusiness, falseBusiness, trueTeam, unspecified, outside] }
        };
        var report = QuarterDistributionExporter.Build(project, Start, Start.AddDays(2), showEmpty: true);
        var lines = report.Split('\n').Where(line => line.Contains('│')).ToArray();

        var freeColumn = Array.IndexOf(lines[0].Split('│', StringSplitOptions.TrimEntries), "Не загружено, дни (%)");
        Assert.That(freeColumn, Is.GreaterThan(0));
        string[] Tail(string line) => line.Split('│', StringSplitOptions.TrimEntries)[(freeColumn + 1)..];

        Assert.That(Tail(lines[0]), Is.EqualTo(new[]
        {
            "Empty не указан, дни (%)",
            "IsOkr=false, дни (%)", "IsOkr=true, дни (%)", "IsOkr не указан, дни (%)",
            "Stream=Platform, дни (%)", "Stream=Product, дни (%)", "Stream не указан, дни (%)"
        }));
        Assert.That(Tail(lines[1]), Is.EqualTo(new[]
        {
            "4 (66,67%)", "1 (16,67%)", "2 (33,33%)", "1 (16,67%)",
            "1 (16,67%)", "1 (16,67%)", "2 (33,33%)"
        }));
        Assert.That(Tail(lines[2]), Is.EqualTo(Tail(lines[1])));
        Assert.That(Tail(lines[3]), Is.EqualTo(new[]
        {
            "2 (66,67%)", "0 (0,00%)", "1 (33,33%)", "1 (33,33%)",
            "1 (33,33%)", "0 (0,00%)", "1 (33,33%)"
        }));
        Assert.That(Tail(lines[4]), Is.EqualTo(new[]
        {
            "2 (66,67%)", "1 (33,33%)", "1 (33,33%)", "0 (0,00%)",
            "0 (0,00%)", "1 (33,33%)", "1 (33,33%)"
        }));
    }

    [Test]
    public void HidesEmptyRowsAndColumnsByDefault()
    {
        var task = Assignment("Alice", "Business", 0, 1);
        task.Tags!["Stream"] = "Platform";
        var project = new ProjectDto
        {
            ProjectStart = Start,
            Resources = [
                new ResourceDto { Name = "Alice", Role = "DEV" },
                new ResourceDto { Name = "Ben", Role = "DEV" },
                new ResourceDto { Name = "Absent", Role = "QA", AvailFrom = Start.AddDays(1) }
            ],
            RootTask = new TaskDto { Id = "root", Children = [task] }
        };
        var full = QuarterDistributionExporter.Build(project, Start, Start, showEmpty: true);
        Assert.That(full, Does.Contain("None, дни (%)").And.Contain("Роль QA").And.Contain("Absent (QA)")
            .And.Contain("Stream не указан"));

        var compact = QuarterDistributionExporter.Build(project, Start, Start);
        var rows = compact.Split('\n').Where(line => line.Contains('│'))
            .Select(line => string.Join(" | ", line.Split('│').Select(cell => cell.Trim()))).ToArray();
        Assert.That(rows, Is.EqualTo(new[]
        {
            "Команда / роль / сотрудник | Всего дней | Business, дни (%) | Не загружено, дни (%) | Stream=Platform, дни (%)",
            "Итого | 2 | 1 (50,00%) | 1 (50,00%) | 1 (50,00%)",
            "Роль DEV | 2 | 1 (50,00%) | 1 (50,00%) | 1 (50,00%)",
            "Alice (DEV) | 1 | 1 (100,00%) | 0 (0,00%) | 1 (100,00%)",
            "Ben (DEV) | 1 | 0 (0,00%) | 1 (100,00%) | 0 (0,00%)"
        }));

        var zero = QuarterDistributionExporter.Build(project, Start, Start, roles: ["QA"]);
        Assert.That(zero.Split('\n').Where(line => line.Contains('│')).Select(line => line.TrimEnd()),
            Is.EqualTo(new[] { "Команда / роль / сотрудник │ Всего дней", "Итого                      │          0" }));
    }

    [Test]
    public void MarkdownSharesConsoleRowsAndFiltersWithoutTerminalFormatting()
    {
        var report = QuarterDistributionExporter.Prepare(SampleProject(), Start, Start.AddDays(99), roles: ["BE"]);
        var console = report.ToConsole(boldTotal: true);
        var md = report.ToMarkdown();
        Assert.That(md, Does.StartWith("# Распределение рабочего времени")
            .And.Contain("Период 01.02.2027 – 11.05.2027 включительно.")
            .And.Contain("Роли в выборке — BE.").And.Not.Contain("Роль FE"));
        Assert.That(md.Contains('\u001b'), Is.False);
        Assert.That(md.Contains('│'), Is.False);
        var table = md.Split('\n', StringSplitOptions.TrimEntries).Where(line => line.StartsWith('|')).ToArray();
        Assert.That(table[1], Is.EqualTo("| :--- | ---: | ---: | ---: | ---: |"));
        Assert.That(table[2], Is.EqualTo("| **Итого** | **140** | **60 (42,86%)** | **45 (32,14%)** | **35 (25,00%)** |"));
        var cells = table.Where((_, i) => i != 1)
            .Select(line => line.Trim('|').Replace("**", "").Replace(@"\_", "_").Split('|', StringSplitOptions.TrimEntries));
        var expected = console.Replace("\u001b[1m", "").Replace("\u001b[0m", "").Split('\n')
            .Where(line => line.Contains('│')).Select(line => line.Split('│', StringSplitOptions.TrimEntries));
        Assert.That(cells, Is.EqualTo(expected));
    }

    [Test]
    public void MarkdownProtectsColumnsAndRowsFromMarkupInNamesAndTags()
    {
        const string name = "Аня|Борис\n[тест]";
        var task = Assignment(name, "Team", 0, 1);
        task.Tags!["Stream|A"] = "<core>&*Ops*";
        var project = new ProjectDto
        {
            Resources = [new ResourceDto { Name = name, Role = @"QA\Lead" }],
            RootTask = task
        };
        var md = QuarterDistributionExporter.Prepare(project, Start, Start).ToMarkdown();
        Assert.That(md, Does.Contain(@"Аня\|Борис \[тест\] (QA\\Lead)")
            .And.Contain(@"Stream\|A=&lt;core&gt;&amp;\*Ops\*"));
        Assert.That(md.Split('\n').Count(line => line.StartsWith('|')), Is.EqualTo(5));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void MarkdownHandlesZeroCapacityAndEmptyColumns(bool showEmpty)
    {
        var md = QuarterDistributionExporter.Prepare(SampleProject(), Start, Start,
            roles: ["missing"], showEmpty: showEmpty).ToMarkdown();
        Assert.That(md.Contains("0 (—)"), Is.EqualTo(showEmpty));
        foreach (var type in Enum.GetValues<WorkType>())
            Assert.That(md.Contains($"{type}, дни (%)"), Is.EqualTo(showEmpty));
        if (!showEmpty) Assert.That(md, Does.Contain("| **Итого** | **0** |"));
    }

    private static TaskDto Assignment(string person, string type, int offset, int days) => new()
    {
        Id = $"{person}-{type}",
        Tags = new Dictionary<string, string> { [TaskTagKeys.WorkType] = type },
        Plan = new TaskPlanDto
        {
            ResourceName = person,
            PlannedStart = Start.AddDays(offset),
            PlannedFinish = Start.AddDays(offset + days - 1)
        }
    };

    private static ProjectDto SampleProject()
    {
        var allWorking = new CalendarDto { WorkingDays = [new CalendarPeriod { From = Start, To = Start.AddDays(99) }] };
        ResourceDto Person(string name, string role, int offset) =>
            new() { Name = name, Role = role, Calendar = allWorking, AvailFrom = Start.AddDays(offset) };

        return new ProjectDto
        {
            ProjectStart = Start,
            GlobalCalendar = allWorking,
            Resources = [Person("dev_be_1", "BE", 50), Person("dev_be_2", "BE", 10),
                Person("dev_fe_1", "FE", 0), Person("qa_1", "QA", 40)],
            RootTask = new TaskDto
            {
                Id = "root",
                Children = [Assignment("dev_be_1", "Business", 50, 20), Assignment("dev_be_1", "Team", 70, 15),
                    Assignment("dev_be_2", "Business", 10, 40), Assignment("dev_be_2", "Team", 50, 30),
                    Assignment("dev_fe_1", "Business", 0, 30), Assignment("dev_fe_1", "Team", 30, 20),
                    Assignment("qa_1", "Business", 40, 30), Assignment("qa_1", "Team", 70, 10)]
            }
        };
    }
}
