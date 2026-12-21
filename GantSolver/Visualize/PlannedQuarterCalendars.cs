using GantPlan.Dtos;
using GantPlan.Dtos.Enums;
using GantPlan.Logic;

namespace GantPlan.Visualize;

internal static class PlannedQuarterCalendars
{
    public static QuarterDistribution? Calculate(ProjectDto project, DateOnly start, DateOnly endExclusive,
        IReadOnlyCollection<string>? roles)
    {
        if (project.RootTask is null)
        {
            return null;
        }

        var leaves = TaskTreeIndex.Build(project.RootTask).Leaves.Values;
        bool HasDates(TaskDto task) => task.Plan is { PlannedStart: not null, PlannedFinish: not null };

        if ((project.RootTask.Plan is null && !leaves.Any(HasDates))
            || leaves.Any(t => !t.CanSkipTask && !HasDates(t)))
        {
            return null;
        }

        var resources = new Dictionary<string, ResourceDto>(StringComparer.Ordinal);
        foreach (var resource in project.Resources)
        {
            if (string.IsNullOrWhiteSpace(resource.Name) || !resources.TryAdd(resource.Name, resource))
            {
                throw new InvalidDataException($"Имя сотрудника отсутствует или повторяется: «{resource.Name}».");
            }
        }

        var scheduled = leaves.Where(HasDates).ToLookup(t => t.Plan!.ResourceName);
        if (scheduled.Where(group => group.Key is null || !resources.ContainsKey(group.Key))
            .SelectMany(group => group)
            .Any(t => t.Plan!.PlannedStart < endExclusive && t.Plan.PlannedFinish >= start))
        {
            throw new InvalidDataException("У задачи в периоде нет известного исполнителя. Нельзя определить загрузку.");
        }

        var calendars = resources.Values.Where(r => roles is null || roles.Contains(r.Role))
            .Select(r => new EmployeeCalendar(r.Name, r.Role,
                ReadDays(project, r, scheduled[r.Name], start, endExclusive)));

        return QuarterDistribution.Calculate(calendars);
    }

    private static IEnumerable<AssignedWork?> ReadDays(ProjectDto project, ResourceDto resource,
        IEnumerable<TaskDto> tasks, DateOnly start, DateOnly endExclusive)
    {
        var lastDay = endExclusive.AddDays(-1);

        if (resource.AvailFrom is { } from && from > start) start = from;
        if (resource.AvailTo is { } to && to < lastDay) lastDay = to;
        if (lastDay < start) yield break;

        var calendar = new CalendarLogic(lastDay.DayNumber - start.DayNumber + 1,
            start, project.GlobalCalendar, resource.Calendar);
        var occupied = new Dictionary<DateOnly, AssignedWork>();
        foreach (var task in tasks)
        {
            var plan = task.Plan!;
            var first = plan.PlannedStart!.Value < start ? start : plan.PlannedStart.Value;
            var last = plan.PlannedFinish!.Value > lastDay ? lastDay : plan.PlannedFinish.Value;
            for (var date = first; date <= last; date = date.AddDays(1))
            {
                if (!calendar.IsWorkingDay(date.DayNumber - start.DayNumber)) continue;
                if (!occupied.TryAdd(date, ReadAssignment(task, resource.Name, date)))
                {
                    throw DataError(resource.Name, date, "Повтор даты в назначениях");
                }
            }
        }

        for (var date = start; date <= lastDay; date = date.AddDays(1))
        {
            if (calendar.IsWorkingDay(date.DayNumber - start.DayNumber))
            {
                yield return occupied.TryGetValue(date, out var work) ? work : null;
            }
        }
    }

    private static AssignedWork ReadAssignment(TaskDto task, string employee, DateOnly date) =>
        new(ReadWorkType(task, employee, date), task.Tags);

    private static WorkType ReadWorkType(TaskDto task, string employee, DateOnly date)
    {
        var tag = task.Tags?.GetValueOrDefault(TaskTagKeys.WorkType);
        if (string.IsNullOrWhiteSpace(tag)) return WorkType.None;
        if (!Enum.TryParse<WorkType>(tag, out var type) || !Enum.IsDefined(type))
        {
            throw DataError(employee, date, $"Неизвестный тип занятости «{tag}»");
        }

        return type;
    }

    private static InvalidDataException DataError(string employee, DateOnly date, string reason) =>
        new($"{reason}. Сотрудник {employee}, дата {date:dd.MM.yyyy}.");
}
