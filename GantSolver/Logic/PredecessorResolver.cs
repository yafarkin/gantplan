using GantPlan.Dtos;

namespace GantPlan.Logic;

// Связи разворачиваются один раз на уровне листьев. В модель и жадный
// план попадают одни и те же ссылки, а исходные группы в JSON сохраняются.
public static class PredecessorResolver
{
    public static void Resolve(TaskTreeIndex treeIndex, IReadOnlyDictionary<string, TaskDto> leafTasksCopy)
    {
        var errors = new List<string>();
        var graph = Build(treeIndex, errors);
        if (errors.Count != 0) throw new Exception(string.Join("\n", errors));
        graph.Apply(leafTasksCopy);
    }

    internal static DependencyGraph Build(TaskTreeIndex tree, List<string> errors)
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

                foreach (var id in tree.ExpandToLeafIds([link.Id]))
                {
                    if (id == task.Id)
                    {
                        errors.Add($"Circular dependency: task {id} refers to itself via {link.Id}");
                        continue;
                    }

                    graph.Add(task, tree.Leaves[id], link.Type);
                }
            }
        }

        graph.BuildGroups(tree.Leaves.Values, errors);
        return graph;
    }
}
