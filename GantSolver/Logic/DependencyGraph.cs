using GantPlan.Dtos;
using GantPlan.Dtos.Enums;

namespace GantPlan.Logic;

internal sealed class DependencyGraph
{
    private readonly Dictionary<string, HashSet<TaskLinkDto>> _links = new();
    private readonly Dictionary<string, DateOnly> _startAfter = new();
    public AssigneeConstraints Assignees { get; } = new();
    public Dictionary<string, DateOnly> EarliestFinish { get; } = new();
    public HashSet<(string Task, string Closed, DateOnly Date)> ClosedTogether { get; } = [];
    public List<string[]> Groups { get; private set; } = [];
    public List<(string Task, string Reference)> FinishAfter { get; } = [];

    public IEnumerable<string> StartPredecessors(string id) =>
        _links.TryGetValue(id, out var links)
            ? links.Where(link => link.Type == LinkType.FinishToStart).Select(link => link.Id).Distinct()
            : [];

    public void Add(TaskDto task, TaskDto reference, TaskLinkDto link)
    {
        var type = link.Type;
        // Начало уже зафиксировано фактом. Условия на окончание всё ещё действуют.
        if (type == LinkType.FinishToStart && task.Fact?.IsProgress == true) return;

        if (task.CanSkipTask || reference.CanSkipTask)
        {
            if (!task.CanSkipTask && !reference.Disabled && reference.Fact?.FinishDate is { } finish
                && type == LinkType.FinishToStart)
            {
                KeepLatest(_startAfter, task.Id, finish.AddDays(1));
            }

            // Закрытую работу не двигаем. Для открытой стороны сохраняем
            // нижнюю границу, даже если равенство с фактом уже невозможно.
            if (type != LinkType.FinishToStart) ApplyClosure(task, reference, type);
            if (type == LinkType.FinishTogether) ApplyClosure(reference, task, type);
            return;
        }

        if (!_links.TryGetValue(task.Id, out var links)) _links[task.Id] = links = [];
        links.Add(link);
    }

    private void ApplyClosure(TaskDto task, TaskDto reference, LinkType type)
    {
        if (!task.CanSkipTask && !reference.Disabled &&
            reference.Fact?.Closure is { Type: TaskFactRecordType.Completed } closed)
        {
            KeepLatest(EarliestFinish, task.Id, closed.RecordedAt);
            if (type == LinkType.FinishTogether)
            {
                ClosedTogether.Add((task.Id, reference.Id, closed.RecordedAt));
            }
        }
    }

    private static void KeepLatest(Dictionary<string, DateOnly> dates, string id, DateOnly date)
    {
        if (!dates.TryGetValue(id, out var previous) || date > previous) dates[id] = date;
    }

    public void Apply(IReadOnlyDictionary<string, TaskDto> copies)
    {
        foreach (var (id, task) in copies)
        {
            var limit = task.Limit!;
            limit.SetResolvedLinks(_links.TryGetValue(id, out var links) ? links.ToArray() : []);
            if (_startAfter.TryGetValue(id, out var start) && (limit.StartAfter is null || limit.StartAfter < start))
            {
                limit.StartAfter = start;
            }
        }
    }

    // В графе конца работ каждое ребро означает End(A) >= End(B).
    // Равенство даёт два ребра. Внутри компоненты сильной связности
    // все концы равны, поэтому любое строгое ребро FinishToStart даёт конфликт.
    public void BuildGroups(IEnumerable<TaskDto> leaves, List<string> errors)
    {
        var edges = leaves.Where(t => !t.CanSkipTask).ToDictionary(t => t.Id, _ => new List<string>());
        foreach (var (id, links) in _links)
        {
            foreach (var link in links.DistinctBy(l => (l.Id, l.Type)))
            {
                edges[id].Add(link.Id);
                if (link.Type == LinkType.FinishTogether) edges[link.Id].Add(id);
            }
        }

        var component = StrongComponents(edges);
        var groups = edges.Keys.GroupBy(id => component[id]).ToDictionary(g => g.Key, g => g.ToArray());
        Groups = groups.Values.ToList();
        var reported = new HashSet<string>();
        foreach (var (id, links) in _links)
        {
            foreach (var link in links.DistinctBy(l => (l.Id, l.Type)))
            {
                if (component[id] == component[link.Id])
                {
                    if (link.Type == LinkType.FinishToStart && reported.Add(component[id]))
                    {
                        var members = groups[component[id]];
                        errors.Add($"Circular dependency: {string.Join(", ", members)} (FinishToStart: {id} -> {link.Id})");
                    }
                }
                else if (link.Type == LinkType.FinishAfter)
                {
                    FinishAfter.Add((id, link.Id));
                }
            }
        }
    }

    // Алгоритм Косарайю. Ключ компоненты — первая вершина обратного обхода.
    private static Dictionary<string, string> StrongComponents(Dictionary<string, List<string>> edges)
    {
        var reverse = edges.Keys.ToDictionary(id => id, _ => new List<string>());
        var order = new Stack<string>();
        var seen = new HashSet<string>();
        void Visit(string id)
        {
            if (!seen.Add(id)) return;
            foreach (var next in edges[id])
            {
                reverse[next].Add(id);
                Visit(next);
            }
            order.Push(id);
        }

        foreach (var id in edges.Keys) Visit(id);

        var component = new Dictionary<string, string>();
        void Assign(string id, string root)
        {
            if (!component.TryAdd(id, root)) return;
            foreach (var next in reverse[id]) Assign(next, root);
        }

        foreach (var id in order) Assign(id, id);
        return component;
    }
}
