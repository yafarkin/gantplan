using GantPlan.Dtos.Enums;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace GantPlan.Dtos;

/// <summary>Связь, заданная в <see cref="TaskLimitDto.Links"/> зависимой задачи.</summary>
/// <param name="Id">Идентификатор другой задачи или группы в дереве проекта.</param>
/// <param name="Type">Правило согласования дат задач.</param>
/// <param name="AssigneeRule">Правило выбора исполнителя. По умолчанию назначение независимо.</param>
public sealed record TaskLinkDto(string Id,
    [property: JsonConverter(typeof(StringEnumConverter))] LinkType Type,
    [property: JsonConverter(typeof(StringEnumConverter)), JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    AssigneeRule AssigneeRule = AssigneeRule.Any);
