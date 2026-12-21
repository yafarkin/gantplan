using GantPlan.Dtos;
using GantPlan.Dtos.Enums;

namespace Planner.SourcePlans;

public static class DemoProject
{
    public static ProjectDto Build()
    {
        var project = new ProjectDto
        {
            // Старт проекта = старт самой ранней (уже выполненной) задачи
            // DEMO-050 - иначе на диаграмме перед DEMO-050 висел бы пустой
            // отрезок времени без единой задачи.
            ProjectStart = new DateOnly(2025, 11, 24),
            // Планируем закончить в декабре. В отчёте будет видна работа,
            // которую солверу пришлось поставить на январь и февраль.
            ExpectedEndDate = new DateOnly(2025, 12, 31),
            // Дата среза "на сегодня" - по ней солвер сам отмечает прогресс
            // (старт по плану и остаток, записи IsAuto), а задачи, которые
            // по плану уже должны были закончиться без подтверждённого
            // закрытия, помечает "ждёт подтверждения закрытия" (см.
            // FactDateShouldAutoStartButRequireClosureConfirmationTest). Дата - не
            // раньше самой поздней Fact-отметки в DEMO-075 (иначе
            // получилось бы "сегодня раньше, чем последняя отметка о
            // прогрессе", что бессмысленно).
            FactDate = new DateOnly(2025, 12, 3),
            BaseJiraUrl = "https://example.atlassian.net/browse/",
            RootTask = new TaskDto
            {
                Id = "1",
                Name = "Demo project",
                // Обязательный тег (см. RequiredTaskTags) - выставлен один раз
                // на корне и наследуется вниз всем задачам, у которых свой не задан.
                Tags = new Dictionary<string, string> { [TaskTagKeys.IsOkr] = "false" },
                Children =
                [
                    // DEMO-050 - уже полностью выполненная задача (Fact
                    // содержит Completed по каждому листу), даты целиком в
                    // прошлом (до 2026 года). У Solver'а для неё нет ни
                    // одной переменной start/end (TaskDto.CanSkipTask == true
                    // из-за Fact.IsFinished), поэтому она в принципе не может
                    // измениться при пересчёте - Plan/Fact ниже выставлены
                    // руками, как если бы их когда-то записал предыдущий
                    // прогон солвера + отметки о факте выполнения.
                    new TaskDto
                    {
                        Id = "1.0",
                        Name = "Business feature 0",
                        JiraKey = "DEMO-050",
                        Tags = new() { [TaskTagKeys.WorkType] = WorkType.Business.ToString() },
                        Children = [
                            new TaskDto
                            {
                                Id = "1.0.1.10",
                                Name = "BF-0. Backend development",
                                JiraKey = "DEMO-051",
                                Limit = new TaskLimitDto { ResourceRole = "dev-be", Duration = 5 },
                                Plan = new TaskPlanDto
                                {
                                    ResourceName = "developer 1",
                                    PlannedStart = new DateOnly(2025, 11, 24),
                                    PlannedFinish = new DateOnly(2025, 11, 28)
                                },
                                Fact = new TaskFactDto
                                {
                                    Records =
                                    [
                                        new TaskFactRecordDto
                                        {
                                            RecordedAt = new DateOnly(2025, 11, 24),
                                            Type = TaskFactRecordType.Started,
                                            ResourceName = "developer 1",
                                            Duration = 5
                                        },
                                        new TaskFactRecordDto
                                        {
                                            RecordedAt = new DateOnly(2025, 11, 28),
                                            Type = TaskFactRecordType.Completed,
                                            ResourceName = "developer 1"
                                        }
                                    ]
                                }
                            },
                            new TaskDto
                            {
                                Id = "1.0.2.10",
                                Name = "BF-0. Frontend development",
                                JiraKey = "DEMO-052",
                                Limit = new TaskLimitDto { ResourceRole = "dev-fe", Duration = 3 },
                                Plan = new TaskPlanDto
                                {
                                    ResourceName = "developer 3",
                                    PlannedStart = new DateOnly(2025, 11, 24),
                                    PlannedFinish = new DateOnly(2025, 11, 26)
                                },
                                Fact = new TaskFactDto
                                {
                                    Records =
                                    [
                                        new TaskFactRecordDto
                                        {
                                            RecordedAt = new DateOnly(2025, 11, 24),
                                            Type = TaskFactRecordType.Started,
                                            ResourceName = "developer 3",
                                            Duration = 3
                                        },
                                        new TaskFactRecordDto
                                        {
                                            RecordedAt = new DateOnly(2025, 11, 26),
                                            Type = TaskFactRecordType.Completed,
                                            ResourceName = "developer 3"
                                        }
                                    ]
                                }
                            },
                            new TaskDto
                            {
                                Id = "1.0.3.10",
                                Name = "BF-0. Testing",
                                Limit = new TaskLimitDto
                                {
                                    ResourceRole = "qa",
                                    Duration = 2,
                                    Links = [
                                        new("1.0.1.10", LinkType.FinishToStart),
                                        new("1.0.2.10", LinkType.FinishToStart)
                                    ]
                                },
                                Plan = new TaskPlanDto
                                {
                                    ResourceName = "qa 1",
                                    PlannedStart = new DateOnly(2025, 12, 1),
                                    PlannedFinish = new DateOnly(2025, 12, 2)
                                },
                                Fact = new TaskFactDto
                                {
                                    Records =
                                    [
                                        new TaskFactRecordDto
                                        {
                                            RecordedAt = new DateOnly(2025, 12, 1),
                                            Type = TaskFactRecordType.Started,
                                            ResourceName = "qa 1",
                                            Duration = 2
                                        },
                                        new TaskFactRecordDto
                                        {
                                            RecordedAt = new DateOnly(2025, 12, 2),
                                            Type = TaskFactRecordType.Completed,
                                            ResourceName = "qa 1"
                                        }
                                    ]
                                }
                            }
                        ]
                    },
                    // DEMO-075 - начата ещё в 2025-м, сразу вслед за DEMO-050
                    // (теми же людьми - dev-be/dev-fe/qa у нас всего по одному
                    // человеку до начала 2026-го, так что раньше своего
                    // освобождения от DEMO-050 они физически не могли на неё
                    // переключиться), до сих пор в работе (Fact.IsProgress ==
                    // true) и без приоритета. У каждой задачи - роль в Limit
                    // ("кто-то из dev/qa"), а конкретный человек - только в
                    // единственной Fact-записи (ResourceName) - так это и
                    // работает по-настоящему: солвер запрещает менять
                    // исполнителя уже начатой задаче (см.
                    // Solver.FindResourcesForTask) и жёстко фиксирует старт
                    // остатка датой этой записи (см. Solver.PrepareFixedTasks).
                    // Дата записи стоит практически сразу после освобождения
                    // от DEMO-050 - если оставить между ними большой зазор,
                    // солвер вставит туда DEMO-100 (см. ниже), а не заставит
                    // её ждать; а остаток (Duration) выбран заметно больше,
                    // чем расстояние от даты записи до конца декабря - иначе
                    // он бы весь уместился в декабре и не "перетёк" в январь.
                    new TaskDto
                    {
                        Id = "1.05",
                        Name = "Business feature 0.5",
                        JiraKey = "DEMO-075",
                        Tags = new() { [TaskTagKeys.WorkType] = WorkType.Business.ToString() },
                        Children = [
                            // сделано примерно половина (60 дней оценка, 30 осталось).
                            // Started идёт первой записью, до InProgress-чекпоинта -
                            // без неё Solver.PostFillAfterSolve раньше считал, что
                            // задачу "ещё не трогали", и молча дописывал вторую,
                            // пересчитанную с нуля из Limit.Duration оценку остатка
                            // (баг, найденный на реальном двойном прогоне Planner -
                            // см. Solver.cs, hasAnyProgressRecord).
                            new TaskDto
                            {
                                Id = "1.05.1.10",
                                Name = "BF-0.5. Backend development",
                                JiraKey = "DEMO-076",
                                Limit = new TaskLimitDto { ResourceRole = "dev-be", Duration = 60 },
                                Fact = new TaskFactDto
                                {
                                    Records =
                                    [
                                        new TaskFactRecordDto
                                        {
                                            RecordedAt = new DateOnly(2025, 11, 24),
                                            Type = TaskFactRecordType.Started,
                                            ResourceName = "developer 1",
                                            Duration = 60
                                        },
                                        new TaskFactRecordDto
                                        {
                                            RecordedAt = new DateOnly(2025, 11, 29),
                                            Type = TaskFactRecordType.InProgress,
                                            ResourceName = "developer 1",
                                            Duration = 30
                                        }
                                    ]
                                }
                            },
                            // сделано примерно треть (42 дня оценка, 28 осталось)
                            new TaskDto
                            {
                                Id = "1.05.2.10",
                                Name = "BF-0.5. Frontend development",
                                JiraKey = "DEMO-077",
                                Limit = new TaskLimitDto { ResourceRole = "dev-fe", Duration = 42 },
                                Fact = new TaskFactDto
                                {
                                    Records =
                                    [
                                        new TaskFactRecordDto
                                        {
                                            RecordedAt = new DateOnly(2025, 11, 24),
                                            Type = TaskFactRecordType.Started,
                                            ResourceName = "developer 3",
                                            Duration = 42
                                        },
                                        new TaskFactRecordDto
                                        {
                                            RecordedAt = new DateOnly(2025, 11, 27),
                                            Type = TaskFactRecordType.InProgress,
                                            ResourceName = "developer 3",
                                            Duration = 28
                                        }
                                    ]
                                }
                            },
                            // только-только начата - вся оценка ещё впереди
                            new TaskDto
                            {
                                Id = "1.05.3.10",
                                Name = "BF-0.5. Testing",
                                Limit = new TaskLimitDto { ResourceRole = "qa", Duration = 25 },
                                Fact = new TaskFactDto
                                {
                                    Records =
                                    [
                                        new TaskFactRecordDto
                                        {
                                            RecordedAt = new DateOnly(2025, 12, 3),
                                            Type = TaskFactRecordType.Started,
                                            ResourceName = "qa 1",
                                            Duration = 25
                                        }
                                    ]
                                }
                            }
                        ]
                    },
                    new TaskDto
                    {
                        Id = "1.1",
                        Name = "Business feature 1",
                        JiraKey = "DEMO-100",
                        Tags = new() { [TaskTagKeys.WorkType] = WorkType.Business.ToString() },
                        // Priority только затем, чтобы вниз по дереву
                        // унаследовался всем трём задачам ниже (см.
                        // TaskAttributeInheritance) - у самого контейнера
                        // start/end в модели солвера нет, он никогда не
                        // решается напрямую.
                        Limit = new TaskLimitDto { Priority = 1 },
                        Children = [
                            new TaskDto
                            {
                                Id = "1.1.1.10",
                                Name = "BF-1. Backend development",
                                JiraKey = "DEMO-101",
                                Limit = new TaskLimitDto
                                {
                                    // тот же человек, что уже занят на
                                    // DEMO-075 - несмотря на приоритет 1,
                                    // задача не сможет стартовать раньше, чем
                                    // он освободится (см. AddNoOverlap).
                                    // Если оставить только роль, солвер мог
                                    // бы взять свободного "developer 2" и
                                    // запустить эту задачу сразу же.
                                    ResourceRole = "dev-be",
                                    ResourceName = "developer 1",
                                    TShirt = TShirtType.L
                                }
                            },
                            new TaskDto
                            {
                                Id = "1.1.2.10",
                                Name = "BF-1. Frontend development",
                                JiraKey = "DEMO-102",
                                Limit = new TaskLimitDto
                                {
                                    ResourceRole = "dev-fe",
                                    ResourceName = "developer 3",
                                    TShirt = TShirtType.M
                                }
                            },
                            new TaskDto
                            {
                                Id = "1.1.3.10",
                                Name = "BF-1. Testing",
                                JiraKey = "DEMO-103",
                                Limit = new TaskLimitDto
                                {
                                    ResourceRole = "qa",
                                    ResourceName = "qa 1",
                                    TShirt = TShirtType.M,
                                    // QA можно начать параллельно. Если тестировщик занят,
                                    // разработчики могут закончить раньше и взять другую работу.
                                    Links = [
                                        new("1.1.1.10", LinkType.FinishAfter),
                                        new("1.1.2.10", LinkType.FinishAfter)
                                    ]
                                }
                            }
                        ]
                    },
                    new TaskDto
                    {
                        Id = "1.2",
                        Name = "Business feature 2",
                        JiraKey = "DEMO-200",
                        Tags = new() { [TaskTagKeys.WorkType] = WorkType.Business.ToString() },
                        Children = [
                            new TaskDto
                            {
                                Id = "1.2.1.10",
                                Name = "BF-2. Backend development",
                                JiraKey = "DEMO-201",
                                Limit = new TaskLimitDto
                                {
                                    Priority = 1,
                                    ResourceRole = "dev-be",
                                    TShirt = TShirtType.M
                                }
                            },
                            new TaskDto
                            {
                                Id = "1.2.3.10",
                                Name = "BF-2. Testing",
                                JiraKey = "DEMO-203",
                                Limit = new TaskLimitDto
                                {
                                    ResourceRole = "qa",
                                    TShirt = TShirtType.S,
                                    // Общий день сдачи. QA короче и стартует позже разработки.
                                    Links = [new("1.2.1.10", LinkType.FinishTogether)]
                                }
                            }
                        ]
                    },
                    new TaskDto
                    {
                        Id = "1.3",
                        Name = "Technical feature 1",
                        JiraKey =  "DEMO-300",
                        Tags = new() { [TaskTagKeys.WorkType] = WorkType.Team.ToString() },
                        Children = [
                            new TaskDto
                            {
                                Id = "1.3.2.10",
                                Name = "TF-1. Frontend development",
                                JiraKey = "DEMO-301",
                                Limit = new TaskLimitDto
                                {
                                    ResourceRole = "dev-fe",
                                    TShirt = TShirtType.S
                                }
                            },
                            new TaskDto
                            {
                                Id = "1.3.3.10",
                                Name = "TF-1. Testing",
                                Limit = new TaskLimitDto
                                {
                                    ResourceRole = "qa",
                                    TShirt = TShirtType.M,
                                    // Тестирование начинается после окончания разработки.
                                    Links = [new("1.3.2.10", LinkType.FinishToStart)]
                                }
                            }
                        ]
                    },
                    new TaskDto
                    {
                        Id = "1.4",
                        Name = "Technical feature 2",
                        JiraKey = "DEMO-400",
                        Tags = new() { [TaskTagKeys.WorkType] = WorkType.Team.ToString() },
                        Children = [
                            new TaskDto
                            {
                                Id = "1.4.1.10",
                                Name = "TF-2. Backend development",
                                JiraKey = "DEMO-401",
                                Limit = new TaskLimitDto
                                {
                                    ResourceRole = "dev-be",
                                    TShirt = TShirtType.M
                                }
                            },
                            new TaskDto
                            {
                                Id = "1.4.2.10",
                                Name = "TF-2. Frontend development",
                                JiraKey = "DEMO-402",
                                Limit = new TaskLimitDto
                                {
                                    ResourceRole = "dev-fe",
                                    TShirt = TShirtType.S
                                }
                            },
                            new TaskDto
                            {
                                Id = "1.4.3.10",
                                Name = "TF-2. Testing",
                                Limit = new TaskLimitDto
                                {
                                    ResourceRole = "qa",
                                    TShirt = TShirtType.S,
                                    Links = [
                                        new("1.4.1.10", LinkType.FinishToStart),
                                        new("1.4.2.10", LinkType.FinishToStart)
                                    ]
                                }
                            }
                        ]
                    },
                    ReviewExample()
                ]
            },
            GlobalCalendar = new CalendarDto
            {
                NonWorkingDays = new List<CalendarPeriod>
                {
                    new CalendarPeriod
                    {
                        From = new DateOnly(2026, 1, 1),
                        To = new DateOnly(2026, 1, 11)
                    }
                }
            },
            Resources = new List<ResourceDto>
            {
                // Занятость developer 1/3 и qa 1 на DEMO-050 отдельным
                // AvailFrom не проставляем - её закрывает граница истории
                // исполнителя: до его последнего подтверждённого закрытия
                // ничего неначатого ему не ставится (см. Solver.CalcHistoryEnd).
                new()
                {
                    Name = "developer 1",
                    Role = "dev-be",
                    AvailTo = new DateOnly(2026, 2, 17),
                },
                new()
                {
                    Name = "developer 2",
                    Role = "dev-be",
                    AvailFrom = new DateOnly(2026, 1, 19),
                },
                new()
                {
                    Name = "developer 3",
                    Role = "dev-fe",
                    Calendar = new ()
                    {
                        NonWorkingDays = new  List<CalendarPeriod>
                        {
                            new ()
                            {
                                From = new DateOnly(2026, 1, 20),
                                To = new DateOnly(2026, 1, 21)
                            }
                        }
                    }
                },
                new()
                {
                    Name = "qa 1",
                    Role = "qa"
                },
                new()
                {
                    Name = "qa 2",
                    Role = "qa",
                    AvailFrom = new DateOnly(2026, 1, 19)
                }
            }
        };

        return project;
    }

    // Участников выбирает солвер. На двух итерациях разработки и проверки
    // сохраняем пару DEV/QA. Ревью выполняет другой разработчик вне этой группы.
    private static TaskDto ReviewExample()
    {
        static TaskDto Step(int number, string name, string role, int days, params TaskLinkDto[] links) => new()
        {
            Id = $"1.5.{number}", JiraKey = $"DEMO-50{number}", Name = name,
            Limit = new TaskLimitDto { ResourceRole = role, Duration = days, Links = links }
        };

        return new TaskDto
        {
            Id = "1.5", JiraKey = "DEMO-500", Name = "Order export",
            Tags = new() { [TaskTagKeys.WorkType] = WorkType.Business.ToString() },
            Children = [
                new TaskDto
                {
                    Id = "1.5.build", Name = "Implementation and acceptance testing",
                    Limit = new TaskLimitDto { KeepAssigneePerRole = true },
                    Children = [
                        Step(1, "Implement export", "dev-be", 3),
                        Step(2, "Test exported files", "qa", 2,
                            new TaskLinkDto("1.5.1", LinkType.FinishAfter)),
                        Step(3, "Fix export defects", "dev-be", 2,
                            new TaskLinkDto("1.5.2", LinkType.FinishToStart)),
                        Step(4, "Retest exported files", "qa", 1,
                            new TaskLinkDto("1.5.3", LinkType.FinishToStart))
                    ]
                },
                Step(5, "Code review", "dev-be", 1,
                    new TaskLinkDto("1.5.build", LinkType.FinishToStart, AssigneeRule.Different)),
                Step(6, "Address review comments", "dev-be", 1,
                    new TaskLinkDto("1.5.5", LinkType.FinishToStart),
                    new TaskLinkDto("1.5.build", LinkType.FinishToStart, AssigneeRule.Same)),
                Step(7, "Review changes", "dev-be", 1,
                    new TaskLinkDto("1.5.6", LinkType.FinishToStart),
                    new TaskLinkDto("1.5.5", LinkType.FinishToStart, AssigneeRule.Same)),
                Step(8, "Verify release", "qa", 1,
                    new TaskLinkDto("1.5.7", LinkType.FinishToStart),
                    new TaskLinkDto("1.5.build", LinkType.FinishToStart, AssigneeRule.Same))
            ]
        };
    }
}
