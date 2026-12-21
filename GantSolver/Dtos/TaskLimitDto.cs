using GantPlan.Dtos.Enums;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace GantPlan.Dtos;

public sealed record TaskLimitDto
{
    /// <summary>
    /// Work priority from 1 (highest) to 4 (lowest). Null or 0 means no priority.
    /// </summary>
    public int? Priority { get; set; }

    /// <summary>
    /// Work duration in days.
    /// Either this field **or** the <see cref="TShirt"/> size must be specified.
    /// </summary>
    public int? Duration { get; init; }
    
    /// <summary>
    /// Optional buffer time in person‑days.
    /// It’s simply added to the schedule and will be visualised on the chart later.
    /// Essentially it represents our uncertainty about the estimate.
    /// </summary>
    public int? Buffer { get; init; }

    /// <summary>
    /// The role capable of performing the task.
    /// Either this field **or** <see cref="ResourceName"/> must be specified.
    /// </summary>
    public string? ResourceRole { get; init; }

    /// <summary>
    /// The specific assignee for the task, if known.
    /// Either this field **or** <see cref="ResourceRole"/> must be specified.
    /// </summary>
    public string? ResourceName { get; init; }
    
    /// <summary>
    /// T‑shirt size – the metric to use when estimating work.
    /// Either this field **or** <see cref="Duration"/> must be specified.
    /// </summary>
    [JsonConverter(typeof(StringEnumConverter))]
    public TShirtType? TShirt { get; init; }

    private ICollection<string> _predecessorIds = [];

    /// <summary>
    /// Список предшественников из старого формата плана.
    /// Для новых связей используйте <see cref="Links"/> и <see cref="LinkType.FinishToStart"/>.
    /// </summary>
    [Obsolete("Use Links with LinkType.FinishToStart instead.")]
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public ICollection<string> PredecessorIds
    {
        get => _predecessorIds;
        set => _predecessorIds = value;
    }

    // Newtonsoft.Json сохраняет старое поле только для планов, где оно заполнено.
    public bool ShouldSerializePredecessorIds() => _predecessorIds.Count > 0;

    /// <summary>Связи с задачами и группами по их идентификаторам.</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public ICollection<TaskLinkDto> Links { get; set; } = [];

    /// <summary>
    /// Для каждой роли во всех вложенных задачах группы сохранять одного исполнителя.
    /// Порядок выполнения задач задаётся отдельно через <see cref="Links"/>.
    /// </summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool KeepAssigneePerRole { get; init; }

    internal IEnumerable<TaskLinkDto> AllLinks =>
        _predecessorIds.Select(id => new TaskLinkDto(id, LinkType.FinishToStart)).Concat(Links);

    internal void SetResolvedLinks(ICollection<TaskLinkDto> links)
    {
        _predecessorIds = [];
        Links = links;
    }

    /// <summary>
    /// (Optional) Due date for task - the last day the task may still be worked on (inclusive).
    /// </summary>
    public DateOnly? DueDate { get; set; }
    
    /// <summary>
    /// (Optional) The date after which the task can start.
    /// </summary>
    public DateOnly? StartAfter { get; set; }
}
