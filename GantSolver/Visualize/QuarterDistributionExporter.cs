using System.Globalization;
using System.Text;
using GantPlan.Dtos;
using GantPlan.Dtos.Enums;

namespace GantPlan.Visualize;

public sealed class QuarterDistributionExporter
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    private const string Title = "Распределение рабочего времени (чел.-дн.)";
    private readonly string[] _details;
    private readonly string[][] _rows;
    private readonly int _roleCount;

    private QuarterDistributionExporter(string[] details, string[][] rows, int roleCount)
    {
        _details = details;
        _rows = rows;
        _roleCount = roleCount;
    }

    public static string Build(ProjectDto project, IReadOnlyCollection<string>? roles = null,
        bool boldTotal = false, bool showEmpty = false) =>
        Prepare(project, roles, showEmpty).ToConsole(boldTotal);

    public static string Build(ProjectDto project, DateOnly quarterStart, DateOnly quarterEnd,
        IReadOnlyCollection<string>? roles = null, bool boldTotal = false, bool showEmpty = false) =>
        Prepare(project, quarterStart, quarterEnd, roles, showEmpty).ToConsole(boldTotal);

    public static QuarterDistributionExporter Prepare(ProjectDto project,
        IReadOnlyCollection<string>? roles = null, bool showEmpty = false) =>
        PrepareTable(DistributionReportCalculator.Calculate(project, roles), roles, showEmpty);

    public static QuarterDistributionExporter Prepare(ProjectDto project, DateOnly quarterStart, DateOnly quarterEnd,
        IReadOnlyCollection<string>? roles = null, bool showEmpty = false) =>
        PrepareTable(DistributionReportCalculator.CalculatePeriod(project, quarterStart, quarterEnd, roles),
            roles, showEmpty);

    private static QuarterDistributionExporter PrepareTable(DistributionReportDto report,
        IReadOnlyCollection<string>? selectedRoles, bool showEmpty)
    {
        var details = new List<string>
        {
            $"Период {report.PeriodStart:dd.MM.yyyy} – {report.PeriodEnd:dd.MM.yyyy} включительно.",
            $"Рабочих дней по глобальному календарю — {report.GlobalWorkingDays}."
        };
        if (selectedRoles is not null) details.Add($"Роли в выборке — {string.Join(", ", selectedRoles)}.");
        var finish = report.PlannedFinish?.ToString("dd.MM.yyyy", Russian) ?? "—";
        if (report.ExpectedEndDate is null)
        {
            details.Add($"Окончание по плану — {finish}.");
            details.Add("Внимание! Поле ExpectedEndDate не задано. Перегруз проекта не рассчитан.");
        }
        else if (!report.HasDeadlineComparison)
        {
            details.Add($"Срез за указанные даты. Ожидаемое окончание — {report.ExpectedEndDate:dd.MM.yyyy}. " +
                        $"Окончание по плану — {finish}. Для оценки перегруза запустите report без дат.");
        }
        else
        {
            details.Add($"Ожидаемое окончание — {report.PeriodEnd:dd.MM.yyyy}. Окончание по плану — {finish}.");
            if (report.Total.AfterEnd > 0)
            {
                details.Add($"Внимание! За сроком — {report.Total.AfterEnd} чел.-дн. Задач за сроком — {report.Total.LateTaskCount}.");
                details.Add($"Перегруз команды — {report.Total.Overload} чел.-дн. " +
                            $"Перегружено сотрудников — {report.Employees.Count(r => r.Overload > 0)}.");
            }
        }

        var totals = report.Total;
        var tagColumns = totals.ByTag.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .SelectMany(pair => pair.Value.Keys.Order(StringComparer.Ordinal)
                .Select(value => new TagColumn(pair.Key, value)).Append(new TagColumn(pair.Key, null)));
        DistributionColumn[] columns =
        [
            .. Enum.GetValues<WorkType>().Select(type => new DistributionColumn(
                $"{type}, дни (%)", row => row.ByType.GetValueOrDefault(type))),
            new("Не загружено, дни (%)", row => row.Free),
            .. tagColumns.Select(column => new DistributionColumn(
                column.Label, row => row.TagCount(column.Key, column.Value)))
        ];

        var roles = report.Roles;
        var employees = report.Employees;
        if (!showEmpty)
        {
            columns = columns.Where(column => column.Count(totals) > 0).ToArray();
            roles = roles.Where(row => row.Capacity > 0 || row.Planned > 0).ToArray();
            employees = employees.Where(row => row.Capacity > 0 || row.Planned > 0).ToArray();
        }

        var metrics = new List<(string Label, Func<DistributionRowDto, string> Format)>
        {
            (report.HasDeadlineComparison ? "Доступно" : "Всего дней", row => row.Capacity.ToString(Russian))
        };
        if (report.HasDeadlineComparison)
        {
            metrics.Add(("Запланировано", row => row.Planned.ToString(Russian)));
            metrics.Add(("Загрузка", row => row.LoadPercent is { } percent ? percent.ToString("F2", Russian) + "%" : "—"));
            if (showEmpty || employees.Any(row => row.Overload > 0))
                metrics.Add(("Перегруз", row => row.Overload?.ToString(Russian) ?? "—"));
            if (showEmpty || totals.AfterEnd > 0)
            {
                metrics.Add(("За сроком", row => row.AfterEnd?.ToString(Russian) ?? "—"));
                metrics.Add(("Задач за сроком", row => row.LateTaskCount?.ToString(Russian) ?? "—"));
            }
        }

        string[] header = ["Команда / роль / сотрудник", .. metrics.Select(m => m.Label), .. columns.Select(c => c.Label)];
        var rows = new[] { report.Total }.Concat(roles).Concat(employees)
            .Select(row => new[] { Label(row) }.Concat(metrics.Select(m => m.Format(row)))
                .Concat(columns.Select(c => FormatCell(c.Count(row), row.Capacity))).ToArray())
            .Prepend(header).ToArray();
        return new QuarterDistributionExporter(details.ToArray(), rows, roles.Count);
    }

    private static string Label(DistributionRowDto row) => row switch
    {
        { ResourceName: not null } => $"{row.ResourceName} ({row.Role})",
        { Role: null } => "Итого",
        { Role: DistributionReportCalculator.UnspecifiedRole } => row.Role,
        _ => $"Роль {row.Role}"
    };

    public string ToConsole(bool boldTotal = false)
    {
        var sb = new StringBuilder();
        foreach (var detail in _details) sb.AppendLine(detail);
        sb.AppendLine(Title);
        var widths = _rows[0].Select((_, col) => _rows.Max(row => row[col].Length)).ToArray();
        var separator = string.Join("─┼─", widths.Select(width => new string('─', width)));

        for (var index = 0; index < _rows.Length; index++)
        {
            if (index == 1 || index == 2 || index == 2 + _roleCount)
            {
                sb.AppendLine(separator);
            }

            var line = string.Join(" │ ", _rows[index].Select((cell, col) =>
                col == 0 ? cell.PadRight(widths[col]) : cell.PadLeft(widths[col])));
            sb.AppendLine(index == 1 && boldTotal ? $"\u001b[1m{line}\u001b[0m" : line);
        }

        return sb.ToString();
    }

    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {Title}").AppendLine();
        foreach (var detail in _details)
        {
            var text = MarkdownText(detail);
            sb.AppendLine(detail.StartsWith("Внимание!", StringComparison.Ordinal) ? $"**{text}**  " : $"{text}  ");
        }
        sb.AppendLine();

        void WriteRow(IEnumerable<string> cells) =>
            sb.Append("| ").AppendJoin(" | ", cells).AppendLine(" |");

        WriteRow(_rows[0].Select(MarkdownText));
        WriteRow(_rows[0].Select((_, i) => i == 0 ? ":---" : "---:"));
        WriteRow(_rows[1].Select(cell => $"**{MarkdownText(cell)}**"));
        foreach (var row in _rows.Skip(2)) WriteRow(row.Select(MarkdownText));
        return sb.ToString();
    }

    private static string MarkdownText(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '\\' or '|' or '*' or '_' or '`' or '[' or ']' or '~') sb.Append('\\');
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                default: sb.Append(char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c); break;
            }
        }

        return sb.ToString();
    }

    private sealed record DistributionColumn(string Label, Func<DistributionRowDto, long> Count);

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
