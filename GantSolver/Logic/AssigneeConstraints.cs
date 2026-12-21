using GantPlan.Dtos;
using GantPlan.Dtos.Enums;

namespace GantPlan.Logic;

// Связи исполнителей симметричны и не зависят от того, в каком порядке
// планируются задачи. У каждой компоненты Same один общий выбор человека.
internal sealed class AssigneeGroup
{
    public List<string> Members { get; } = [];
    public HashSet<string> Candidates { get; } = [];
    public HashSet<AssigneeGroup> Different { get; } = [];
}

internal sealed class AssigneeConstraints
{
    public Dictionary<string, AssigneeGroup> ByTask { get; } = new();
    public List<AssigneeGroup> Groups { get; } = [];
    public List<(AssigneeGroup First, AssigneeGroup Second)> DifferentPairs { get; } = [];

    private readonly Dictionary<string, HashSet<string>> _same = new();
    private readonly List<(string Task, string Reference)> _different = [];

    private static bool Participates(TaskDto task) => !task.Disabled && task.Fact?.IsPaused != true
        && task.Fact?.Closure?.Type != TaskFactRecordType.Canceled;

    private static string? Role(TaskDto task, IReadOnlyCollection<ResourceDto> resources)
    {
        if (task.Limit is null) return null;
        if (task.Fact?.IsFinished == true)
            return FactProgress.FindCompletedBy(task, resources)?.Role ?? task.Limit.ResourceRole;

        var name = PlanningContext.AssignedResourceName(task);
        return resources.FirstOrDefault(r => r.Name == name)?.Role ?? task.Limit.ResourceRole;
    }

    // Сроки зависят от всей группы, а Same внутри смешанной группы
    // связывает только задачи своей роли. Условие на исполнителя проверяем
    // даже при известной дате старта или закрытии одного из участников.
    public HashSet<string>? ConnectLink(TaskDto task, TaskLinkDto link, TaskDto[] targets, bool isGroup,
        IReadOnlyCollection<ResourceDto> resources, List<string> errors)
    {
        if (link.AssigneeRule == AssigneeRule.Any || !Participates(task)) return null;

        var members = targets.Where(Participates).Where(t => !task.CanSkipTask || !t.CanSkipTask).ToArray();
        if (members.Length == 0) return null;
        if (isGroup && link.AssigneeRule == AssigneeRule.Same)
        {
            var role = Role(task, resources);
            members = members.Where(t => Role(t, resources) == role).ToArray();
            if (members.Length == 0)
                errors.Add($"Task {task.Id}: Same has no matching role {role} in group {link.Id}");
        }

        foreach (var member in members) Connect(task.Id, member.Id, link.AssigneeRule);
        return members.Select(t => t.Id).ToHashSet();
    }

    private void Connect(string a, string b, AssigneeRule rule)
    {
        _same.TryAdd(a, []);
        _same.TryAdd(b, []);
        if (rule == AssigneeRule.Same)
        {
            _same[a].Add(b);
            _same[b].Add(a);
        }
        else
        {
            _different.Add((a, b));
        }
    }

    public void Build(TaskTreeIndex tree, IReadOnlyCollection<ResourceDto> resources,
        IEnumerable<string[]> finishGroups, List<string> errors)
    {
        ConnectChildren(tree, resources, errors);
        BuildGroups(tree, resources, errors);
        CheckConflicts(finishGroups, errors);
        PropagateKnownOwners(errors);
        _same.Clear();
        _different.Clear();
    }

    private void ConnectChildren(TaskTreeIndex tree, IReadOnlyCollection<ResourceDto> resources, List<string> errors)
    {
        // Правило группы распространяется на все уровни Children и не
        // создаёт зависимостей по датам между задачами одной роли.
        foreach (var group in tree.AllTasks.Values.Where(t => t.HasChild && t.Limit?.KeepAssigneePerRole == true))
        {
            var leaves = tree.ExpandToLeafIds([group.Id]).Select(id => tree.Leaves[id]).Where(Participates);
            foreach (var role in leaves.GroupBy(t => Role(t, resources)))
            {
                if (role.All(t => t.CanSkipTask)) continue;
                if (string.IsNullOrWhiteSpace(role.Key))
                {
                    errors.Add($"Group {group.Id}: KeepAssigneePerRole requires a known role for {role.First().Id}");
                    continue;
                }

                var first = role.First();
                foreach (var other in role.Skip(1)) Connect(first.Id, other.Id, AssigneeRule.Same);
            }
        }
    }

    private void BuildGroups(TaskTreeIndex tree, IReadOnlyCollection<ResourceDto> resources, List<string> errors)
    {
        foreach (var id in _same.Keys)
        {
            if (ByTask.ContainsKey(id)) continue;
            var group = new AssigneeGroup();
            Groups.Add(group);
            var pending = new Stack<string>();
            pending.Push(id);
            while (pending.TryPop(out var member))
            {
                if (!ByTask.TryAdd(member, group)) continue;
                var task = tree.Leaves[member];
                IEnumerable<string> names;
                if (task.Fact?.IsFinished == true)
                {
                    var owner = FactProgress.FindCompletedBy(task, resources);
                    if (owner is null)
                        errors.Add($"Task {member}: cannot determine the assignee. Specify ResourceName in Completed");
                    names = owner is null ? [] : [owner.Name];
                }
                else
                {
                    names = PlanningContext.Candidates(task, resources).Select(r => r.Name);
                }

                if (group.Members.Count == 0) group.Candidates.UnionWith(names);
                else group.Candidates.IntersectWith(names);
                group.Members.Add(member);
                foreach (var next in _same[member]) pending.Push(next);
            }

            if (group.Candidates.Count == 0 && group.Members.Count > 1)
                errors.Add($"Same: no common assignee for tasks {string.Join(", ", group.Members)}");
        }
    }

    private void CheckConflicts(IEnumerable<string[]> finishGroups, List<string> errors)
    {
        foreach (var (a, b) in _different)
        {
            var first = ByTask[a];
            var second = ByTask[b];
            if (first == second)
            {
                errors.Add($"Conflicting Same and Different rules for tasks {a}, {b}");
                continue;
            }

            if (!first.Different.Add(second)) continue;
            second.Different.Add(first);
            DifferentPairs.Add((first, second));
        }

        foreach (var finish in finishGroups.Where(g => g.Length > 1))
        {
            foreach (var conflict in finish.Where(ByTask.ContainsKey).GroupBy(id => ByTask[id]).Where(g => g.Count() > 1))
                errors.Add($"Same conflicts with FinishTogether for tasks {string.Join(", ", conflict)}");
        }
    }

    private void PropagateKnownOwners(List<string> errors)
    {
        // Закреплённые люди и фактические назначения ограничивают обе стороны
        // Different. Если остался один кандидат, распространяем и его выбор.
        var fixedGroups = new Queue<AssigneeGroup>(Groups.Where(g => g.Candidates.Count == 1));
        while (fixedGroups.TryDequeue(out var group))
        {
            if (group.Candidates.Count == 0) continue;
            var owner = group.Candidates.Single();
            foreach (var other in group.Different)
            {
                if (!other.Candidates.Remove(owner)) continue;
                if (other.Candidates.Count == 1) fixedGroups.Enqueue(other);
                if (other.Candidates.Count == 0)
                    errors.Add($"Different: no distinct assignees for tasks {string.Join(", ", group.Members)} and {string.Join(", ", other.Members)}");
            }
        }
    }
}
