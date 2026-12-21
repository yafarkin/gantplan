using GantPlan.Dtos;
using GantPlan.Dtos.Enums;
using GantPlan.Logic;

namespace GantPlan.Visualize;

public static class DistributionReportCalculator
{
    internal const string UnspecifiedRole = "Роль не указана";

    /// <summary>Сравнение со сроком проекта или квартальный срез, если срок не задан.</summary>
    public static DistributionReportDto Calculate(ProjectDto project, IReadOnlyCollection<string>? roles = null)
    {
        if (project.ExpectedEndDate is { } end)
            return Calculate(project, project.ProjectStart, end, roles, includeLaterWork: true);

        var quarter = CalendarQuarter.Containing(project.ProjectStart);
        return CalculatePeriod(project, quarter.Start, quarter.End, roles);
    }

    /// <summary>Срез назначений только за явно выбранные даты, обе границы включены.</summary>
    public static DistributionReportDto CalculatePeriod(ProjectDto project, DateOnly start, DateOnly end,
        IReadOnlyCollection<string>? roles = null) =>
        Calculate(project, start, end, roles, includeLaterWork: false);

    private static DistributionReportDto Calculate(ProjectDto project, DateOnly start, DateOnly end,
        IReadOnlyCollection<string>? roles, bool includeLaterWork)
    {
        project.ValidatePeriod();
        if (end < start || end == DateOnly.MaxValue) throw new ArgumentOutOfRangeException(nameof(end));
        const string noPlan = "Нет рассчитанного плана для отчёта по загрузке.";
        if (project.RootTask is null) throw new InvalidDataException(noPlan);

        var leaves = TaskTreeIndex.Build(project.RootTask).Leaves.Values;
        static bool HasDates(TaskDto task) => task.Plan is { PlannedStart: not null, PlannedFinish: not null };
        if ((project.RootTask.Plan is null && !leaves.Any(HasDates))
            || leaves.Any(t => !t.CanSkipTask && !HasDates(t)))
            throw new InvalidDataException(noPlan);

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var resource in project.Resources)
        {
            if (string.IsNullOrWhiteSpace(resource.Name) || !names.Add(resource.Name))
                throw new InvalidDataException($"Имя сотрудника отсутствует или повторяется: «{resource.Name}».");
        }

        var scheduled = leaves.Where(t => HasDates(t) && !t.Disabled && t.Fact?.IsPaused != true)
            .ToLookup(t => t.Plan!.ResourceName);
        if (scheduled.Where(group => group.Key is null || !names.Contains(group.Key)).SelectMany(group => group)
            .Any(t => t.Plan!.PlannedFinish >= start && (includeLaterWork || t.Plan.PlannedStart <= end)))
            throw new InvalidDataException("У задачи в периоде нет известного исполнителя. Нельзя определить загрузку.");

        static string RoleName(ResourceDto r) => string.IsNullOrWhiteSpace(r.Role) ? UnspecifiedRole : r.Role;
        var total = new DistributionDays(includeLaterWork);
        DateOnly? plannedFinish = null;
        var byRole = new SortedDictionary<string, DistributionDays>(StringComparer.Ordinal);
        var employees = new List<DistributionRowDto>();
        foreach (var resource in project.Resources.Where(r => roles is null || roles.Contains(r.Role))
                     .OrderBy(RoleName, StringComparer.Ordinal).ThenBy(r => r.Name, StringComparer.Ordinal))
        {
            var role = RoleName(resource);
            var tasks = scheduled[resource.Name];
            var finish = tasks.Max(t => t.Plan!.PlannedFinish);
            if (plannedFinish is null || finish > plannedFinish) plannedFinish = finish;
            var days = ReadDays(project, resource, tasks, start, end, includeLaterWork, finish);
            employees.Add(days.ToRow(role, resource.Name));
            if (!byRole.TryGetValue(role, out var roleDays)) byRole[role] = roleDays = new DistributionDays(includeLaterWork);
            roleDays.Add(days);
            total.Add(days);
        }

        var periodDays = end.DayNumber - start.DayNumber + 1;
        var global = new CalendarLogic(periodDays, start, project.GlobalCalendar, null);
        return new DistributionReportDto(start, end, project.ExpectedEndDate, plannedFinish,
            periodDays - global.NonWorkingDays.Count, total.ToRow(),
            byRole.Select(pair => pair.Value.ToRow(pair.Key)).ToArray(), employees.AsReadOnly());
    }

    private static DistributionDays ReadDays(ProjectDto project, ResourceDto resource, IEnumerable<TaskDto> tasks,
        DateOnly start, DateOnly end, bool includeLaterWork, DateOnly? plannedFinish)
    {
        var days = new DistributionDays(includeLaterWork);
        var last = includeLaterWork && plannedFinish > end ? plannedFinish.Value : end;
        if (resource.AvailFrom is { } from && from > start) start = from;
        if (resource.AvailTo is { } to && to < last) last = to;
        if (last < start) return days;
        if (last == DateOnly.MaxValue) throw new InvalidDataException("Слишком поздняя дата окончания плана.");

        var calendar = new CalendarLogic(last.DayNumber - start.DayNumber + 1, start, project.GlobalCalendar, resource.Calendar);
        // Расширяем календарь до конца работ, но ёмкость — только до конца периода.
        for (var day = start; day <= end && day <= last; day = day.AddDays(1))
        {
            if (calendar.IsWorkingDay(day.DayNumber - start.DayNumber)) days.AddAvailableDay();
        }

        var occupied = new HashSet<DateOnly>();
        foreach (var task in tasks)
        {
            var plan = task.Plan!;
            var first = plan.PlannedStart!.Value < start ? start : plan.PlannedStart.Value;
            var finish = plan.PlannedFinish!.Value > last ? last : plan.PlannedFinish.Value;
            var count = 0;
            var afterEnd = 0;
            WorkType? type = null;
            for (var date = first; date <= finish; date = date.AddDays(1))
            {
                if (!calendar.IsWorkingDay(date.DayNumber - start.DayNumber)) continue;
                if (!occupied.Add(date)) throw DataError(resource.Name, date, "Повтор даты в назначениях");
                type ??= ReadWorkType(task, resource.Name, date);
                count++;
                if (date > end) afterEnd++;
            }

            if (type.HasValue) days.AddTask(task, type.Value, count, afterEnd);
        }

        return days;
    }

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
