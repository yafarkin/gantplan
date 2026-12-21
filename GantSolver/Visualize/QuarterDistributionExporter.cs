using System.Globalization;
using System.Text;
using GantPlan.Dtos;
using GantPlan.Dtos.Enums;
using GantPlan.Logic;

namespace GantPlan.Visualize;

public static class QuarterDistributionExporter
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    public static string Build(ProjectDto project, DateOnly quarterStart, DateOnly quarterEnd,
        IReadOnlyCollection<string>? roles = null, bool boldTotal = false, bool showEmpty = false)
    {
        if (quarterEnd < quarterStart)
        {
            throw new ArgumentOutOfRangeException(nameof(quarterEnd));
        }

        var endExclusive = quarterEnd.AddDays(1);
        var report = PlannedQuarterCalendars.Calculate(project, quarterStart, endExclusive, roles);
        if (report is null)
        {
            throw new InvalidDataException("Нет рассчитанного плана для отчёта по загрузке.");
        }

        var periodDays = endExclusive.DayNumber - quarterStart.DayNumber;
        var globalCalendar = new CalendarLogic(periodDays, quarterStart, project.GlobalCalendar, null);
        var sb = new StringBuilder();
        sb.AppendLine($"Период {quarterStart:dd.MM.yyyy} – {quarterEnd:dd.MM.yyyy} включительно.");
        sb.AppendLine($"Рабочих дней по глобальному календарю — {periodDays - globalCalendar.NonWorkingDays.Count}.");
        if (roles is not null) sb.AppendLine($"Роли в выборке — {string.Join(", ", roles)}.");
        sb.AppendLine("Распределение рабочего времени (чел.-дн.)");
        AppendTable(sb, report, boldTotal, showEmpty);

        return sb.ToString();
    }

    private static void AppendTable(StringBuilder sb, QuarterDistribution report, bool boldTotal, bool showEmpty)
    {
        var totals = report.Total.Days;
        var tagColumns = totals.TagKeys.Order(StringComparer.Ordinal)
            .SelectMany(key => totals.TagValues(key).Order(StringComparer.Ordinal)
                .Select(value => new TagColumn(key, value)).Append(new TagColumn(key, null)));
        DistributionColumn[] columns =
        [
            .. Enum.GetValues<WorkType>().Select(type => new DistributionColumn(
                $"{type}, дни (%)", days => days.Count(type))),
            new("Не загружено, дни (%)", days => days.Free),
            .. tagColumns.Select(column => new DistributionColumn(
                column.Label, days => days.TagCount(column.Key, column.Value)))
        ];

        var roles = report.Roles;
        var employees = report.Employees;
        if (!showEmpty)
        {
            columns = columns.Where(column => column.Count(totals) > 0).ToArray();
            roles = roles.Where(row => row.Days.Capacity > 0).ToArray();
            employees = employees.Where(row => row.Days.Capacity > 0).ToArray();
        }

        string[] header = ["Команда / роль / сотрудник", "Всего дней", .. columns.Select(column => column.Label)];
        var rows = new[] { report.Total }.Concat(roles).Concat(employees)
            .Select(row => RowCells(row, columns)).Prepend(header).ToArray();
        var widths = header.Select((_, col) => rows.Max(row => row[col].Length)).ToArray();
        var separator = string.Join("─┼─", widths.Select(width => new string('─', width)));

        for (var index = 0; index < rows.Length; index++)
        {
            if (index == 1 || index == 2 || index == 2 + roles.Count)
            {
                sb.AppendLine(separator);
            }

            var line = string.Join(" │ ", rows[index].Select((cell, col) =>
                col == 0 ? cell.PadRight(widths[col]) : cell.PadLeft(widths[col])));
            sb.AppendLine(index == 1 && boldTotal ? $"\u001b[1m{line}\u001b[0m" : line);
        }
    }

    private static string[] RowCells(DistributionRow row, IEnumerable<DistributionColumn> columns)
    {
        var days = row.Days;
        return [row.Label, days.Capacity.ToString(Russian),
            .. columns.Select(column => FormatCell(column.Count(days), days.Capacity))];
    }

    private sealed record DistributionColumn(string Label, Func<DistributionDays, long> Count);

    private sealed record TagColumn(string Key, string? Value)
    {
        public string Label => Value is null
            ? $"{ConsoleText(Key)} не указан, дни (%)"
            : $"{ConsoleText(Key)}={ConsoleText(Value)}, дни (%)";

        private static string ConsoleText(string text) =>
            new(text.Select(c => char.IsControl(c) || c == '│' ? ' ' : c).ToArray());
    }

    private static string FormatCell(long count, long capacity)
    {
        var percent = capacity == 0 ? "—" : (100m * count / capacity).ToString("F2", Russian) + "%";
        return $"{count} ({percent})";
    }
}
