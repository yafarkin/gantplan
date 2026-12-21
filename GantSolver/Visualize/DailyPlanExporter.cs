using System.Text;
using GantPlan.Dtos;
using GantPlan.Dtos.Enums;
using GantPlan.Logic;

namespace GantPlan.Visualize;

// Подневный план каждого сотрудника. По умолчанию показываем весь проект.
public static class DailyPlanExporter
{
    public static string Build(
        ProjectDto project,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        IReadOnlyCollection<string>? roles = null)
    {
        var fromDate = startDate ?? project.ProjectStart;
        var tasksByResource = TaskTreeIndex.Build(project.RootTask).Leaves.Values
            .Where(t => t.Plan is { PlannedStart: not null, PlannedFinish: not null, ResourceName: not null })
            .Where(t => t.Plan!.PlannedFinish >= fromDate && (endDate is null || t.Plan.PlannedStart <= endDate))
            .OrderBy(t => t.Plan!.PlannedStart)
            .ToLookup(t => t.Plan!.ResourceName!);
        var resources = project.Resources.Where(r => roles is null || roles.Contains(r.Role)).ToList();
        var toDate = endDate ?? resources.SelectMany(r => tasksByResource[r.Name])
            .Select(t => t.Plan!.PlannedFinish!.Value).Append(fromDate).Max();
        if (toDate < fromDate)
        {
            throw new ArgumentOutOfRangeException(nameof(endDate));
        }

        var body = new StringBuilder();
        foreach (var resource in resources)
        {
            var tasks = tasksByResource[resource.Name];
            // Счётчик дней относится ко всей задаче, даже если в отчёт попала её часть.
            var firstDate = tasks.Select(t => t.Plan!.PlannedStart!.Value).Append(fromDate).Min();
            var lastDate = tasks.Select(t => t.Plan!.PlannedFinish!.Value).Append(toDate).Max();
            var calendar = new CalendarLogic(lastDate.DayNumber - firstDate.DayNumber + 1,
                firstDate, project.GlobalCalendar, resource.Calendar);

            body.AppendLine($"=== {resource.Name} ===");
            for (var day = fromDate; day <= toDate; day = day.AddDays(1))
            {
                var dateStr = FormatDate(day);
                if ((resource.AvailFrom is { } from && day < from)
                    || (resource.AvailTo is { } to && day > to))
                {
                    body.AppendLine($"{resource.Name}: {dateStr}; недоступен");
                    continue;
                }

                if (!calendar.IsWorkingDay(day.DayNumber - firstDate.DayNumber))
                {
                    body.AppendLine($"{resource.Name}: {dateStr}; не рабочий день");
                    continue;
                }

                var task = tasks.FirstOrDefault(t => day >= t.Plan!.PlannedStart && day <= t.Plan!.PlannedFinish);
                if (task is null)
                {
                    body.AppendLine($"{resource.Name}: {dateStr}; нет задач");
                    continue;
                }

                var start = task.Plan!.PlannedStart!.Value;
                var total = calendar.CalcWorkingDaysCount(start, task.Plan.PlannedFinish!.Value);
                var index = calendar.CalcWorkingDaysCount(start, day);
                body.AppendLine(FormatTaskLine(resource.Name, dateStr, task, index, total));
            }

            body.AppendLine();
        }

        return body.ToString();
    }

    private static string FormatTaskLine(string resourceName, string dateStr, TaskDto task, int index, int total)
    {
        var namePart = string.IsNullOrWhiteSpace(task.JiraKey)
            ? $"[{task.Name}]"
            : $"{task.JiraKey} [{task.Name}]";

        var size = task.Limit?.TShirt is { } tShirt && tShirt != TShirtType.None
            ? $" ({tShirt})"
            : string.Empty;

        return $"{resourceName}: {dateStr}; {namePart}{size}, {index}/{total}";
    }

    private static string FormatDate(DateOnly day) => $"{day:dd.MM.yyyy}, {DayAbbreviation(day.DayOfWeek)}.";

    private static string DayAbbreviation(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "пн",
        DayOfWeek.Tuesday => "вт",
        DayOfWeek.Wednesday => "ср",
        DayOfWeek.Thursday => "чт",
        DayOfWeek.Friday => "пт",
        DayOfWeek.Saturday => "сб",
        DayOfWeek.Sunday => "вс",
        _ => string.Empty
    };
}
