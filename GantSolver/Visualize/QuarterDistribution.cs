using GantPlan.Dtos;
using GantPlan.Dtos.Enums;

namespace GantPlan.Visualize;

internal readonly record struct AssignedWork(WorkType Type, IReadOnlyDictionary<string, string>? Tags);

internal sealed record EmployeeCalendar(string Name, string? Role, IEnumerable<AssignedWork?> WorkDays);

internal sealed class DistributionDays
{
    private readonly Dictionary<WorkType, long> _byType = new();
    private readonly Dictionary<string, Dictionary<string, long>> _byTag = new(StringComparer.Ordinal);

    public long Capacity { get; private set; }
    public long Free { get; private set; }
    public IEnumerable<string> TagKeys => _byTag.Keys;

    public IEnumerable<string> TagValues(string key) =>
        _byTag.TryGetValue(key, out var values) ? values.Keys : [];

    public long TagCount(string key, string? value)
    {
        if (!_byTag.TryGetValue(key, out var values))
        {
            return value is null ? Capacity - Free : 0;
        }

        return value is null ? Capacity - Free - values.Values.Sum() : values.GetValueOrDefault(value);
    }

    public long Count(WorkType type) => _byType.GetValueOrDefault(type);

    public void Add(AssignedWork? work)
    {
        Capacity++;
        if (work is not { } assignment)
        {
            Free++;
            return;
        }

        _byType[assignment.Type] = Count(assignment.Type) + 1;
        if (assignment.Tags is null) return;

        foreach (var (key, value) in assignment.Tags)
        {
            if (key == TaskTagKeys.WorkType) continue;

            var values = GetOrCreateTag(key);
            if (!string.IsNullOrWhiteSpace(value))
            {
                values[value] = values.GetValueOrDefault(value) + 1;
            }
        }
    }

    public void Add(DistributionDays days)
    {
        Capacity += days.Capacity;
        Free += days.Free;
        foreach (var (type, count) in days._byType)
        {
            _byType[type] = Count(type) + count;
        }

        foreach (var (key, values) in days._byTag)
        {
            var totals = GetOrCreateTag(key);
            foreach (var (value, count) in values)
            {
                totals[value] = totals.GetValueOrDefault(value) + count;
            }
        }
    }

    private Dictionary<string, long> GetOrCreateTag(string key)
    {
        if (!_byTag.TryGetValue(key, out var values))
        {
            _byTag.Add(key, values = new Dictionary<string, long>(StringComparer.Ordinal));
        }

        return values;
    }
}

internal sealed record DistributionRow(string Label, DistributionDays Days);

internal sealed record QuarterDistribution(
    DistributionRow Total, IReadOnlyList<DistributionRow> Roles, IReadOnlyList<DistributionRow> Employees)
{
    private const string UnspecifiedRole = "Роль не указана";

    public static QuarterDistribution Calculate(IEnumerable<EmployeeCalendar> calendars)
    {
        var total = new DistributionDays();
        var roles = new SortedDictionary<string, DistributionDays>(StringComparer.Ordinal);
        var employees = new List<DistributionRow>();

        foreach (var person in calendars.OrderBy(e => RoleName(e.Role), StringComparer.Ordinal)
                     .ThenBy(e => e.Name, StringComparer.Ordinal))
        {
            var role = RoleName(person.Role);
            if (!roles.TryGetValue(role, out var roleDays))
            {
                roles.Add(role, roleDays = new DistributionDays());
            }

            var days = new DistributionDays();
            foreach (var work in person.WorkDays)
            {
                days.Add(work);
            }

            employees.Add(new DistributionRow($"{person.Name} ({role})", days));
            roleDays.Add(days);
            total.Add(days);
        }

        return new QuarterDistribution(new DistributionRow("Итого", total),
            roles.Select(r => new DistributionRow(r.Key == UnspecifiedRole ? r.Key : $"Роль {r.Key}", r.Value)).ToArray(),
            employees);
    }

    private static string RoleName(string? role) => string.IsNullOrWhiteSpace(role) ? UnspecifiedRole : role;
}
