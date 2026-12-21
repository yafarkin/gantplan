using GantPlan.Dtos;

namespace GantPlan.Logic;

// Разворачивает PredecessorIds листовых копий: id группы задач превращается
// в id всех её листьев (см. TaskTreeIndex.ExpandToLeafIds), а предшественники,
// которые не будут решаться, не имеют переменных в модели. Для закрытых
// листьев сохраняем границу старта на копии задачи, в том числе при смене ресурса.
public static class PredecessorResolver
{
    public static void Resolve(TaskTreeIndex treeIndex, IReadOnlyDictionary<string, TaskDto> leafTasksCopy)
    {
        foreach (var task in leafTasksCopy.Values)
        {
            var expandedIds = treeIndex.ExpandToLeafIds(task.Limit!.PredecessorIds);

            var resolvedIds = new List<string>();
            foreach (var leafId in expandedIds)
            {
                var predecessor = leafTasksCopy[leafId];
                if (!predecessor.CanSkipTask)
                {
                    resolvedIds.Add(leafId);
                }
                else if (!predecessor.Disabled && predecessor.Fact?.FinishDate is { } finish
                         && (task.Limit.StartAfter is null || task.Limit.StartAfter <= finish))
                {
                    task.Limit.StartAfter = finish.AddDays(1);
                }
            }

            task.Limit.PredecessorIds = resolvedIds.ToArray();
        }
    }
}
