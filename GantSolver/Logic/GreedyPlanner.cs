using GantPlan.Dtos;
using Slot = (int Start, int End, string Resource);

namespace GantPlan.Logic;

// Начальная подсказка для CP-SAT. Обрабатываем группу общего финиша целиком,
// когда известны даты её предшественников. Неудачный выбор на раннем шаге
// может помешать закончить подсказку. Тогда CP-SAT решит задачу без неё.
internal sealed class GreedyPlanner
{
    private readonly PlanningContext _context;
    private readonly int _horizon;
    private readonly Dictionary<string, Slot> _plan = new();
    private readonly Dictionary<string, List<(int Start, int End)>> _busy = new();
    private readonly ILookup<string, string> _after;
    private readonly Dictionary<AssigneeGroup, string> _owners = new();

    private GreedyPlanner(PlanningContext context, int horizon)
    {
        _context = context;
        _horizon = horizon;
        _after = context.Alignment.Dependencies.FinishAfter.ToLookup(l => l.Task, l => l.Reference);
        foreach (var resource in context.Project.Resources)
        {
            var intervals = _busy[resource.Name] = [];
            if (resource.AvailFrom is { } from) intervals.Add((int.MinValue, context.Offset(from)));
            if (resource.AvailTo is { } to) intervals.Add((context.Offset(to) + 1, int.MaxValue));
        }
    }

    public static Dictionary<string, Slot>? Build(PlanningContext context, int horizon = PlanningContext.MaxHorizon) =>
        new GreedyPlanner(context, horizon).Build();

    private Dictionary<string, Slot>? Build()
    {
        foreach (var (id, task) in _context.FixedTasks)
        {
            if (_context.CalcTaskEnd(task.Resource, task.Start, task.Duration) is not { } end || end > _horizon)
                return null;

            var person = task.Resource.Name;
            if (_busy[person].Any(b => b.Start < end && task.Start < b.End)) return null;
            Reserve(id, (task.Start, end, person));
        }

        var tasks = _context.Alignment.FlattenTasksToSolve;
        var pending = _context.Alignment.Dependencies.Groups
            .OrderByDescending(group => group.Any(_plan.ContainsKey))
            .ThenByDescending(group => group.Max(id => _context.Weights[tasks[id].Limit!.Priority ?? 0]))
            .ToList();

        bool Ready(string id) => _after[id].All(_plan.ContainsKey)
            && (_plan.ContainsKey(id) || _context.Alignment.Dependencies.StartPredecessors(id).All(_plan.ContainsKey));

        while (pending.Count > 0)
        {
            var group = pending.FirstOrDefault(g => g.All(Ready));
            if (group is null || !Schedule(group)) return null;
            pending.Remove(group);
        }

        return _plan;
    }

    private void Reserve(string id, Slot slot)
    {
        _plan.Add(id, slot);
        _busy[slot.Resource].Add((slot.Start, slot.End));
        if (_context.Alignment.Dependencies.Assignees.ByTask.TryGetValue(id, out var group))
            _owners[group] = slot.Resource;
    }

    private bool CanAssign(string id, string name)
    {
        if (!_context.Alignment.Dependencies.Assignees.ByTask.TryGetValue(id, out var group)) return true;
        if (_owners.TryGetValue(group, out var owner)) return owner == name;
        return !group.Different.Any(other => _owners.GetValueOrDefault(other) == name);
    }

    private bool Schedule(string[] group)
    {
        var minEnd = 0;
        var maxEnd = _horizon;
        foreach (var id in group)
        {
            if (_context.DueEnd(_context.Alignment.FlattenTasksToSolve[id]) is { } due)
                maxEnd = Math.Min(maxEnd, due);

            if (_context.Alignment.Dependencies.EarliestFinish.TryGetValue(id, out var closed))
                minEnd = Math.Max(minEnd, _context.Offset(closed) + 1);

            foreach (var reference in _after[id]) minEnd = Math.Max(minEnd, _plan[reference].End);
            if (_plan.TryGetValue(id, out var fixedSlot))
            {
                minEnd = Math.Max(minEnd, fixedSlot.End);
                maxEnd = Math.Min(maxEnd, fixedSlot.End);
            }
        }

        if (minEnd > maxEnd) return false;
        var open = group.Where(id => !_plan.ContainsKey(id)).ToArray();
        if (open.Length == 0) return true;

        var choices = new Dictionary<string, Dictionary<int, List<Slot>>>();
        foreach (var id in open)
        {
            var task = _context.Alignment.FlattenTasksToSolve[id];
            var earliest = Math.Max(0, _context.CalcMinStart(task));
            foreach (var predecessor in _context.Alignment.Dependencies.StartPredecessors(id))
                earliest = Math.Max(earliest, _plan[predecessor].End);

            // Для одиночной задачи достаточно первого окна каждого кандидата.
            // Для группы запоминаем первый старт для каждой возможной даты конца.
            var byEnd = choices[id] = new();
            foreach (var resource in _context.FindResourcesForTask(task))
            {
                if (!CanAssign(id, resource.Name)) continue;
                foreach (var slot in FreeSlots(task, resource, earliest, minEnd, maxEnd))
                {
                    if (!byEnd.TryGetValue(slot.End, out var slots)) byEnd[slot.End] = slots = [];
                    slots.Add(slot);
                    if (open.Length == 1) break;
                }
            }

            if (byEnd.Count == 0) return false;
        }

        foreach (var end in choices[open[0]].Keys.Order())
        {
            if (!open.All(id => choices[id].ContainsKey(end))) continue;
            var matching = Match(open, id => choices[id][end]);
            if (matching is null) continue;
            foreach (var (id, slot) in matching) Reserve(id, slot);
            return true;
        }

        return false;
    }

    // Две задачи с общим финишем не могут занять одного человека.
    // Увеличивающие пути позволяют освободить занятого кандидата для задачи,
    // у которой нет альтернатив. Полного перебора перестановок не требуется.
    private static Dictionary<string, Slot>? Match(string[] ids, Func<string, List<Slot>> candidates)
    {
        var owner = new Dictionary<string, string>();
        var assignment = new Dictionary<string, Slot>();
        bool Assign(string id, HashSet<string> visited)
        {
            foreach (var slot in candidates(id))
            {
                if (!visited.Add(slot.Resource)) continue;
                if (owner.TryGetValue(slot.Resource, out var other) && !Assign(other, visited)) continue;
                owner[slot.Resource] = id;
                assignment[id] = slot;
                return true;
            }

            return false;
        }

        return ids.All(id => Assign(id, [])) ? assignment : null;
    }

    private IEnumerable<Slot> FreeSlots(TaskDto task, ResourceDto resource, int earliest, int minEnd, int maxEnd)
    {
        var calendar = _context.Calendars[resource.Name];
        var duration = _context.CalcTaskLimitDuration(task, resource);
        var busy = _busy[resource.Name];
        var first = Math.Max(earliest, _context.HistoryEnd.GetValueOrDefault(resource.Name));
        var lastEnd = -1;
        for (var start = first; start < maxEnd; start++)
        {
            if (!calendar.IsWorkingDay(start)) continue;
            if (_context.CalcTaskEnd(resource, start, duration) is not { } end || end > maxEnd) yield break;
            if (end < minEnd || end == lastEnd) continue;
            var conflict = busy.Where(b => b.Start < end && start < b.End).Select(b => (int?)b.End).Max();
            if (conflict is { } until)
            {
                start = until - 1;
                continue;
            }

            lastEnd = end;
            yield return (start, end, resource.Name);
        }
    }
}
