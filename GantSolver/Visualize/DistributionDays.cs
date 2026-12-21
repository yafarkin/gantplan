using GantPlan.Dtos;
using GantPlan.Dtos.Enums;

namespace GantPlan.Visualize;

// Накапливает дни до форматирования. У каждого листа ровно один исполнитель,
// поэтому число задач можно суммировать по сотрудникам и ролям.
internal sealed class DistributionDays(bool compareToDeadline)
{
    private readonly Dictionary<WorkType, long> _byType = new();
    private readonly Dictionary<string, Dictionary<string, long>> _byTag = new(StringComparer.Ordinal);
    private long _capacity;
    private long _planned;
    private long _afterEnd;
    private int _lateTasks;

    public void AddAvailableDay() => _capacity++;

    public void AddTask(TaskDto task, WorkType type, long days, long afterEnd)
    {
        _planned += days;
        _afterEnd += afterEnd;
        if (afterEnd > 0) _lateTasks++;
        _byType[type] = _byType.GetValueOrDefault(type) + days;
        if (task.Tags is null) return;
        foreach (var (key, value) in task.Tags)
        {
            if (key == TaskTagKeys.WorkType) continue;
            var values = GetOrCreateTag(key);
            if (!string.IsNullOrWhiteSpace(value))
                values[value] = values.GetValueOrDefault(value) + days;
        }
    }

    public void Add(DistributionDays days)
    {
        _capacity += days._capacity;
        _planned += days._planned;
        _afterEnd += days._afterEnd;
        _lateTasks += days._lateTasks;
        foreach (var (type, count) in days._byType)
            _byType[type] = _byType.GetValueOrDefault(type) + count;
        foreach (var (key, values) in days._byTag)
        {
            var totals = GetOrCreateTag(key);
            foreach (var (value, count) in values)
                totals[value] = totals.GetValueOrDefault(value) + count;
        }
    }

    private Dictionary<string, long> GetOrCreateTag(string key)
    {
        if (!_byTag.TryGetValue(key, out var values))
            _byTag[key] = values = new Dictionary<string, long>(StringComparer.Ordinal);
        return values;
    }

    public DistributionRowDto ToRow(string? role = null, string? person = null) =>
        new(role, person, _capacity, _planned, compareToDeadline ? _afterEnd : null,
            compareToDeadline ? _lateTasks : null, _byType.AsReadOnly(),
            _byTag.ToDictionary(pair => pair.Key,
                pair => (IReadOnlyDictionary<string, long>)pair.Value.AsReadOnly(), StringComparer.Ordinal).AsReadOnly());
}
