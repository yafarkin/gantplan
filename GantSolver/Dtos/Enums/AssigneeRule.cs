namespace GantPlan.Dtos.Enums;

/// <summary>Ограничение на исполнителя независимо от дат связанных задач.</summary>
public enum AssigneeRule
{
    /// <summary>Выбор исполнителя не зависит от назначения другой задачи.</summary>
    Any = 0,

    /// <summary>Задачу должен выполнить другой человек, например при проверке кода.</summary>
    Different = 1,

    /// <summary>Задачу должен выполнить тот же человек, что и связанную задачу.</summary>
    Same = 2
}
