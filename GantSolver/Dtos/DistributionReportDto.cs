using GantPlan.Dtos.Enums;

namespace GantPlan.Dtos;

/// <summary>Распределение в человеко-днях. Обе даты периода включены.</summary>
public sealed record DistributionReportDto(
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    DateOnly? ExpectedEndDate,
    DateOnly? PlannedFinish,
    int GlobalWorkingDays,
    DistributionRowDto Total,
    IReadOnlyList<DistributionRowDto> Roles,
    IReadOnlyList<DistributionRowDto> Employees)
{
    /// <summary>При срезе по датам и в отсутствие срока перегруз не определён.</summary>
    public bool HasDeadlineComparison => Total.AfterEnd.HasValue;
}

/// <summary>
/// Показатели команды, роли или сотрудника. Нагрузка и перегруз
/// рассчитываются заново по суммарным дням каждой строки.
/// </summary>
public sealed record DistributionRowDto(
    string? Role,
    string? ResourceName,
    long Capacity,
    long Planned,
    long? AfterEnd,
    int? LateTaskCount,
    IReadOnlyDictionary<WorkType, long> ByType,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, long>> ByTag)
{
    public long InPeriod => Planned - (AfterEnd ?? 0);
    public long Free => Capacity - InPeriod;
    public long? Overload => AfterEnd.HasValue ? Math.Max(0, Planned - Capacity) : null;
    public decimal? LoadPercent => Capacity == 0 ? null : Math.Round(100m * Planned / Capacity, 2);

    /// <summary>При value = null возвращает число занятых дней без значения тега.</summary>
    public long TagCount(string key, string? value)
    {
        if (!ByTag.TryGetValue(key, out var values)) return value is null ? Planned : 0;
        return value is null ? Planned - values.Values.Sum() : values.GetValueOrDefault(value);
    }
}
