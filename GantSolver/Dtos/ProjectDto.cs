using Newtonsoft.Json;

namespace GantPlan.Dtos;

public sealed record ProjectDto
{
    public DateOnly ProjectStart { get; init; }

    /// <summary>
    /// Ожидаемый последний день проекта включительно. Определяет доступную
    /// ёмкость отчёта, но не ограничивает поиск расписания.
    /// Без этой даты перегруз проекта не рассчитывается.
    /// </summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public DateOnly? ExpectedEndDate { get; init; }

    public void ValidatePeriod()
    {
        if (ExpectedEndDate is { } end && (end < ProjectStart || end == DateOnly.MaxValue))
        {
            throw new InvalidDataException("Укажите ExpectedEndDate не раньше ProjectStart и до 9999-12-31.");
        }
    }

    public DateOnly? FactDate { get; set; }

    public TaskDto RootTask { get; init; } = null!;

    public ICollection<ResourceDto> Resources { get; init; } = [];

    public CalendarDto? GlobalCalendar { get; init; }

    /// <summary>
    /// Базовый URL для ссылок на задачи в Jira, например
    /// "https://mycompany.atlassian.net/browse/" (со слэшем в конце - к нему
    /// просто конкатенируется <see cref="TaskDto.JiraKey"/>). Не участвует
    /// ни в одном ограничении солвера - используется только при
    /// визуализации, чтобы сделать номер задачи кликабельной ссылкой. Если
    /// не задан, JiraKey показывается обычным текстом.
    /// </summary>
    public string? BaseJiraUrl { get; set; }
}
