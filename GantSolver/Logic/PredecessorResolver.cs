using GantPlan.Dtos;
using GantPlan.Dtos.Enums;

namespace GantPlan.Logic;

// Связи разворачиваются один раз на уровне листьев. В модель и жадный
// план попадают одни и те же ссылки, а исходные группы в JSON сохраняются.
public static class PredecessorResolver
{
    public static void Resolve(TaskTreeIndex treeIndex, IReadOnlyDictionary<string, TaskDto> leafTasksCopy,
        IReadOnlyCollection<ResourceDto>? resources = null)
    {
        var errors = new List<string>();
        var graph = Build(treeIndex, errors, resources ?? []);
        if (errors.Count != 0) throw new Exception(string.Join("\n", errors));
        graph.Apply(leafTasksCopy);
    }

    internal static DependencyGraph Build(TaskTreeIndex tree, List<string> errors,
        IReadOnlyCollection<ResourceDto> resources)
    {
        var graph = new DependencyGraph();
        foreach (var task in tree.Leaves.Values)
        {
            if (task.Limit is not { } limit) continue;

            foreach (var link in limit.AllLinks)
            {
                if (link is null || string.IsNullOrWhiteSpace(link.Id) || !tree.Contains(link.Id))
                {
                    errors.Add($"Task {task.Id} refers to unknown predecessor {link?.Id}");
                    continue;
                }

                if (!Enum.IsDefined(link.Type))
                {
                    errors.Add($"Task {task.Id} has invalid link type {link.Type} for {link.Id}");
                    continue;
                }

                if (!Enum.IsDefined(link.AssigneeRule))
                {
                    errors.Add($"Task {task.Id} has invalid AssigneeRule {link.AssigneeRule} for {link.Id}");
                    continue;
                }

                var targets = tree.ExpandToLeafIds([link.Id]).Select(id => tree.Leaves[id]).ToArray();
                if (targets.Any(t => t.Id == task.Id))
                {
                    errors.Add($"Circular dependency: task {task.Id} refers to itself via {link.Id}");
                    continue;
                }

                var restricted = graph.Assignees.ConnectLink(task, link, targets, tree.AllTasks[link.Id].HasChild,
                    resources, errors);
                foreach (var target in targets)
                {
                    var rule = restricted?.Contains(target.Id) == true ? link.AssigneeRule : AssigneeRule.Any;
                    graph.Add(task, target, link with { Id = target.Id, AssigneeRule = rule });
                }
            }
        }

        graph.BuildGroups(tree.Leaves.Values, errors);
        return graph;
    }
}
