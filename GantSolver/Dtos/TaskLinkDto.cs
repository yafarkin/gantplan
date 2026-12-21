using GantPlan.Dtos.Enums;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace GantPlan.Dtos;

/// <summary>Связь, заданная в <see cref="TaskLimitDto.Links"/> зависимой задачи.</summary>
/// <param name="Id">Идентификатор другой задачи или группы в дереве проекта.</param>
/// <param name="Type">Правило согласования дат задач.</param>
public sealed record TaskLinkDto(string Id,
    [property: JsonConverter(typeof(StringEnumConverter))] LinkType Type);
