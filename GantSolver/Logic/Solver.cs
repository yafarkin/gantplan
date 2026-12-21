using System.Diagnostics;
using GantPlan.Dtos;
using Google.OrTools.Sat;
using Google.OrTools.Util;
using LinearExpr = Google.OrTools.Sat.LinearExpr;

namespace GantPlan.Logic;

// Строит и решает CP-SAT модель (Google OR-Tools) распределения задач по
// ресурсам с учётом календарей (выходные/отпуска), зависимостей между
// задачами, ограничений по датам и приоритетов. Результат - расчётные
// start/end каждой задачи в днях от начала проекта, переведённые обратно
// в даты и разложенные по ресурсам.
//
// Части решения разнесены по классам: общее состояние и расчёты - в
// PlanningContext, план и факт (авто-прогресс, закрытие, граница истории)
// - в FactProgress, жадный план для подсказки - в
// GreedyPlanner. Здесь - сама модель, её решение и разбор результата.
public sealed class Solver
{
    // Веса приоритетов для целевой функции: чем выше приоритет задачи, тем
    // сильнее штраф за поздний старт (см. CreateStartEndVarsAndPriorityObjectives),
    // поэтому солвер стремится начинать такие задачи как можно раньше.
    // Приоритет - сильное пожелание, а не жёсткий порядок: жёсткий порядок
    // задаётся через Links.
    private const long PriorityMultiplier = 333;
    private const long Priority4 = PriorityMultiplier;
    private const long Priority3 = Priority4 * PriorityMultiplier;
    private const long Priority2 = Priority3 * PriorityMultiplier;
    private const long Priority1 = Priority2 * PriorityMultiplier;

    private readonly Dictionary<int, long> _weights = new()
    {
        { 1, Priority1 },
        { 2, Priority2 },
        { 3, Priority3 },
        { 4, Priority4 },
        { 0, 1 }
    };

    private PlanningContext _context = null!;
    private FactProgress _facts = null!;

    private CpModel _model = null!;
    private readonly Dictionary<string, IntVar> _starts = new();
    private readonly Dictionary<string, IntVar> _ends = new();
    private readonly Dictionary<(string task, string person), BoolVar> _personUses = new();
    // Вспомогательные переменные варианта "задачу делает этот ресурс" (см.
    // CreateOptionalTaskInterval) - нужны, чтобы подсказка солверу была
    // полной (см. AddGreedyHints).
    private readonly Dictionary<(string task, string person), OptionVars> _personOptions = new();
    private readonly Dictionary<string, List<IntervalVar>> _personIntervals = new();
    private readonly List<LinearExpr> _priorityObjectives = new();

    private readonly List<string> _warnings = new();
    private readonly List<TaskDto> _awaitingClosure = new();

    // См. GreedyPlanner.
    private Dictionary<string, (int Start, int End, string Resource)>? _greedyPlan;

    // Итог последнего Solve - для диагностики в консоли. Optimal - лучший
    // план доказан; Feasible - план найден, но лимит времени кончился до
    // доказательства оптимальности (следующий прогон может дать другой);
    // Infeasible - ограничения противоречат друг другу; Unknown - за лимит
    // времени не нашлось вообще ни одного плана (это ещё не значит, что
    // его нет).
    public CpSolverStatus Status { get; private set; }

    // Статус последнего этапа выбора между равноценными планами (см.
    // SolveTieBreak); null, если этап не запускался (первый этап не
    // доказал оптимум или не нашёл план).
    public CpSolverStatus? TieBreakStatus { get; private set; }

    public double ObjectiveValue { get; private set; }

    public double WallTimeSeconds { get; private set; }

    // Горизонт планирования в днях от ProjectStart - все start/end переменные
    // солвера ограничены диапазоном [0, Horizon]. Считается под проект
    // автоматически (см. CalcHorizon).
    public int Horizon { get; private set; }

    // Предупреждения о данных и ограничениях, в том числе при Infeasible.
    public IReadOnlyList<string> Warnings => [.._warnings];

    // Задачи, которые по плану уже должны были закончиться, но их закрытие
    // не подтверждено (см. TaskPlanDto.AwaitingClosure).
    public IReadOnlyList<TaskDto> AwaitingClosure => _awaitingClosure;

    public TextWriter? ProgressOutput { get; init; }

    public TimeSpan? StopAfterNoProgress { get; init; }

    // Доля улучшения цели найденного решения, достаточная для сброса таймера.
    public double RelativeImprovementThreshold { get; init; } = 0.001;

    public bool StoppedForStagnation { get; private set; }

    public bool Solve(ProjectDto project, int? maxSeconds = null)
    {
        if (StopAfterNoProgress is { } timeout
            && (timeout.TotalMilliseconds < 1 || timeout.TotalMilliseconds > uint.MaxValue - 1))
        {
            throw new ArgumentOutOfRangeException(nameof(StopAfterNoProgress));
        }

        if (!double.IsFinite(RelativeImprovementThreshold) || RelativeImprovementThreshold < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(RelativeImprovementThreshold));
        }

        Status = CpSolverStatus.Unknown;
        TieBreakStatus = null;
        ObjectiveValue = 0;
        WallTimeSeconds = 0;
        Horizon = 0;
        StoppedForStagnation = false;
        _warnings.Clear();
        _awaitingClosure.Clear();

        ProgressOutput?.WriteLine("Подготовка модели планирования…");
        var previous = new List<(TaskDto Task, TaskFactDto Fact)>();
        var solved = false;
        try
        {
            FactProgress.RemoveAutoFacts(project.RootTask, previous);
            solved = SolveCore(project, maxSeconds);
            return solved;
        }
        finally
        {
            if (!solved)
            {
                foreach (var (task, fact) in previous)
                {
                    task.Fact = fact;
                }
            }
        }
    }

    private bool SolveCore(ProjectDto project, int? maxSeconds)
    {
        // Разворачивает дерево задач проекта в плоский список задач,
        // которые нужно планировать (с учётом приоритетов/весов).
        var alignment = new TaskAlignment();
        alignment.Alignment(project, _weights);

        _context = new PlanningContext(project, alignment, _weights);
        _facts = new FactProgress(_context);
        _facts.CalcHistoryEnd(_warnings);
        _facts.PrepareFixedTasks();

        Horizon = CalcHorizon();
        _greedyPlan = GreedyPlanner.Build(_context, Horizon);
        _model = new CpModel();
        PrepareSolverConstraints();
        AddGreedyHints();

        // Цель солвера - минимизировать общий срок проекта (makespan, то есть
        // максимальный end среди всех планируемых задач) плюс сумму
        // приоритетных штрафов за поздний старт (см. _weights).
        var makespan = _model.NewIntVar(0, Horizon, "makespan");
        _model.AddMaxEquality(makespan, alignment.FlattenTasksToSolve.Select(t => _ends[t.Key]).ToArray());
        if (_greedyPlan is not null)
        {
            _model.AddHint(makespan, _greedyPlan.Values.Select(p => p.End).DefaultIfEmpty(0).Max());
        }

        var objective = makespan + LinearExpr.Sum(_priorityObjectives);
        _model.Minimize(objective);

        var solver = CreateCpSolver(maxSeconds);

        Status = SolveStage(solver, "Поиск лучшего плана", maxSeconds);
        WallTimeSeconds = solver.WallTime();

        var solved = Status is CpSolverStatus.Optimal or CpSolverStatus.Feasible;

        if (solved)
        {
            ObjectiveValue = solver.ObjectiveValue;

            if (Status == CpSolverStatus.Optimal)
            {
                solver = SolveTieBreak(solver, objective, maxSeconds);
            }

            PostFillAfterSolve(solver);
        }
        else if (Status == CpSolverStatus.Infeasible)
        {
            foreach (var group in alignment.Dependencies.Groups.Where(g => g.Length > 1))
            {
                _warnings.Add($"Проверьте общий финиш задач {string.Join(", ", group)}. Нужны разные исполнители и общий рабочий день.");
            }

            foreach (var (task, reference) in alignment.Dependencies.FinishAfter)
            {
                _warnings.Add($"Проверьте FinishAfter. Задача {task} должна закончиться не раньше {reference}.");
            }

            var assignments = alignment.Dependencies.Assignees;
            foreach (var group in assignments.Groups.Where(g => g.Members.Count > 1))
            {
                _warnings.Add($"Проверьте Same. Для задач {string.Join(", ", group.Members)} нужен один исполнитель.");
            }

            foreach (var (first, second) in assignments.DifferentPairs)
            {
                _warnings.Add($"Проверьте Different. Для задач {string.Join(", ", first.Members)} и " +
                              $"{string.Join(", ", second.Members)} нужны разные исполнители.");
            }
        }

        return solved;
    }

    private CpSolverStatus SolveStage(CpSolver solver, string stage, double? maxSeconds)
    {
        if (ProgressOutput is null && StopAfterNoProgress is null)
        {
            return solver.Solve(_model);
        }

        if (ProgressOutput is { } output)
        {
            if (maxSeconds is { } seconds)
            {
                var deadline = DateTimeOffset.Now.AddSeconds(seconds);
                output.WriteLine($"{stage} · поиск до {deadline:dd.MM.yyyy HH:mm:ss zzz} по лимиту {seconds:0.##} с.");
            }
            else
            {
                output.WriteLine($"{stage} · общий лимит времени этапа не задан.");
            }
        }

        using var progress = new SolveProgress(solver, ProgressOutput, StopAfterNoProgress, RelativeImprovementThreshold);
        var status = progress.Run(_model);
        if (progress.StopRequested && status is CpSolverStatus.Feasible or CpSolverStatus.Unknown)
        {
            StoppedForStagnation = true;
            var result = status == CpSolverStatus.Feasible
                ? "Используется лучшее найденное решение."
                : "На этом этапе допустимое решение не найдено.";
            ProgressOutput?.WriteLine($"  Поиск остановлен после {StopAfterNoProgress!.Value.TotalSeconds:G} с без значимого улучшения решения. {result}");
        }

        return status;
    }

    // Облегчённый presolve: таблицы AddElement CP-SAT раскладывает в десятки
    // тысяч ограничений, и пробинг по ним на больших планах (квартал,
    // десятки задач) съедал весь лимит времени - до поиска дело не
    // доходило, и план не находился вообще, хотя готовая подсказка уже
    // была. Без пробинга и с одной итерацией presolve допустимый план есть
    // сразу, а на длинном лимите качество решения то же.
    private const string SolverParameters = "cp_model_probing_level:0 max_presolve_iterations:1";

    private static CpSolver CreateCpSolver(double? maxSeconds)
    {
        var solver = new CpSolver
        {
            StringParameters = maxSeconds is null
                ? SolverParameters
                : FormattableString.Invariant($"{SolverParameters} max_time_in_seconds:{maxSeconds}")
        };

        return solver;
    }

    // Уточнение решения. Планов с одной и той же оптимальной целью обычно
    // несколько (например, две одинаковые задачи одного исполнителя можно
    // поставить в любом порядке), и солвер выбирает между ними как
    // получится - после мелкой правки входных данных план "прыгает".
    // Сохраняем оптимум первого этапа. Для FinishAfter уточняем даты
    // окончаний. Затем предпочитаем более ранние старты по порядку в дереве
    // и исполнителей по порядку в Resources. Отдельные этапы позволяют
    // не домножать большие веса приоритетов и избежать переполнения long.
    // Возвращает солвер, из которого брать итоговое решение.
    private CpSolver SolveTieBreak(CpSolver firstStage, LinearExpr objective, int? maxSeconds)
    {
        // Сохраняем целочисленный оптимум без потерь при преобразовании в double.
        _model.Add(objective == firstStage.Value(objective));

        var best = firstStage;
        var links = _context.Alignment.Dependencies.FinishAfter;
        if (links.Count > 0)
        {
            // Среди планов с той же основной целью сначала бережём ранний
            // финиш исходных задач. Иначе можно уменьшить разрыв простой
            // задержкой разработки. Сумма разрывов ограничена links.Count * Horizon.
            var sourceEnds = LinearExpr.Sum(links.Select(l => _ends[l.Reference]));
            var gaps = LinearExpr.Sum(links.Select(l => _ends[l.Task] - _ends[l.Reference]));
            var finishObjective = sourceEnds * ((long)links.Count * Horizon + 1) + gaps;
            best = Refine(best, finishObjective, "Согласование дат окончания", maxSeconds);
            if (TieBreakStatus != CpSolverStatus.Optimal) return best;
            _model.Add(finishObjective == best.Value(finishObjective));
        }

        var tasks = _context.Alignment.FlattenTasksToSolve.Keys.ToList();
        var resourceIndex = _context.Project.Resources
            .Select((r, i) => (r.Name, i))
            .ToDictionary(x => x.Name, x => x.i);

        // Чем раньше задача в дереве, тем больше её вес - так из двух
        // одинаковых задач раньше стартует первая, а первому в списке
        // исполнителю достаётся первая задача (вес исполнителя домножен на
        // вес задачи, иначе перестановка "A->john, B->doe" на "A->doe,
        // B->john" стоила бы столько же). Порядок стартов важнее выбора
        // исполнителя: множитель стартов больше максимально возможной
        // суммы по исполнителям.
        var taskWeight = tasks
            .Select((t, i) => (t, w: (long)(tasks.Count - i)))
            .ToDictionary(x => x.t, x => x.w);

        var resourceTerm = LinearExpr.WeightedSum(
            _personUses.Values,
            _personUses.Keys.Select(k => resourceIndex[k.person] * taskWeight[k.task]));
        var resourceTermMax = (long)tasks.Count * tasks.Count * _context.Project.Resources.Count + 1;

        var startTerm = LinearExpr.WeightedSum(
            tasks.Select(t => _starts[t]),
            tasks.Select(t => taskWeight[t]));

        return Refine(best, startTerm * resourceTermMax + resourceTerm, "Выбор между равноценными планами", maxSeconds);
    }

    private CpSolver Refine(CpSolver previous, LinearExpr objective, string stage, int? maxSeconds)
    {
        _model.ClearHints();
        foreach (var (key, start) in _starts)
        {
            // CP-SAT переиспользует одну константу для одинаковых стартов.
            if (!_context.FixedTasks.ContainsKey(key))
            {
                _model.AddHint(start, previous.Value(start));
            }

            _model.AddHint(_ends[key], previous.Value(_ends[key]));
        }

        foreach (var use in _personUses.Values)
        {
            _model.AddHint(use, previous.BooleanValue(use));
        }

        _model.Minimize(objective);
        var remaining = maxSeconds is null ? (double?)null : Math.Max(0, maxSeconds.Value - WallTimeSeconds);
        var solver = CreateCpSolver(remaining);
        var status = SolveStage(solver, stage, remaining);
        WallTimeSeconds += solver.WallTime();
        TieBreakStatus = status;

        // Если время вышло, найденный вариант может уступать предыдущему.
        return status is CpSolverStatus.Optimal or CpSolverStatus.Feasible
               && solver.Value(objective) <= previous.Value(objective) ? solver : previous;
    }

    // Жадный план может отдать задачу быстрому
    // исполнителю, которого выгоднее освободить для приоритетной задачи.
    // Его срок не ограничивает ни допустимые планы, ни оптимум.
    //
    // Для любых допустимых назначений и порядка работ сдвинем задачи влево
    // до первого возможного старта. Это не ухудшает цель и не нарушает
    // DueDate/AvailTo. После последней границы старта и конца фиксированных
    // работ в каждый общий рабочий день продвигается хотя бы одна задача:
    // первая из оставшихся по зависимостям и очередям исполнителей.
    // Для группы с общим финишем берём максимум длительностей её участников
    // в общих рабочих днях. К концу такого окна каждый участник на своём
    // ресурсе может закончить, старт определится отсчётом назад. Сумма
    // оценок всех задач остаётся верхней границей и для таких групп.
    private int CalcHorizon()
    {
        var day = (_context.FactOffset ?? -1) + 1;
        foreach (var finish in _context.Alignment.Dependencies.EarliestFinish.Values)
        {
            day = Math.Max(day, _context.Offset(finish) + 1);
        }

        var calendars = new HashSet<CalendarLogic>();
        long remaining = 0;
        foreach (var (key, task) in _context.Alignment.FlattenTasksToSolve)
        {
            if (_context.FixedTasks.TryGetValue(key, out var fixedTask))
            {
                var end = _context.CalcTaskEnd(fixedTask.Resource, fixedTask.Start, fixedTask.Duration);
                day = Math.Max(day, end ?? PlanningContext.MaxHorizon);
                continue;
            }

            day = Math.Max(day, _context.CalcMinStart(task));
            var longest = 0;
            foreach (var resource in _context.FindResourcesForTask(task))
            {
                calendars.Add(_context.Calendars[resource.Name]);
                day = Math.Max(day, _context.HistoryEnd.GetValueOrDefault(resource.Name));
                if (resource.AvailFrom is { } from)
                {
                    day = Math.Max(day, _context.Offset(from));
                }

                longest = Math.Max(longest, _context.CalcTaskLimitDuration(task, resource));
            }

            remaining += longest;
        }

        while (remaining > 0 && day < PlanningContext.MaxHorizon)
        {
            if (calendars.All(c => c.IsWorkingDay(day)))
            {
                remaining--;
            }

            day++;
        }

        return Math.Clamp(day, 1, PlanningContext.MaxHorizon);
    }

    // Подсказка солверу - жадный план (см. GreedyPlanner), причём полная:
    // значения всех переменных модели, а не только стартов и выбора
    // исполнителя. С частичной подсказкой CP-SAT вынужден сам достраивать
    // остальное и на больших планах (квартал, десятки задач) не успевал
    // найти за лимит времени вообще ни одного плана; с полной - допустимый
    // план есть сразу, и всё время уходит на его улучшение. Если жадный
    // план нарушает DueDate, солвер просто отбросит подсказку и будет искать
    // сам.
    private void AddGreedyHints()
    {
        if (_greedyPlan is null)
        {
            return;
        }

        foreach (var (taskKey, (start, end, resource)) in _greedyPlan)
        {
            _model.AddHint(_ends[taskKey], end);

            if (_context.FixedTasks.ContainsKey(taskKey))
            {
                continue;
            }

            _model.AddHint(_starts[taskKey], start);
            foreach (var person in _context.Project.Resources)
            {
                if (!_personUses.TryGetValue((taskKey, person.Name), out var use))
                {
                    continue;
                }

                var chosen = person.Name == resource;
                _model.AddHint(use, chosen);

                // AddElement действует безусловно - конец по таблице
                // определён и у невыбранных исполнителей; длительность
                // интервала у невыбранного ни на что не влияет, берём любую
                // допустимую.
                var option = _personOptions[(taskKey, person.Name)];
                _model.AddHint(option.ResourceEnd, option.EndTable[start]);
                _model.AddHint(option.Size, chosen ? end - start : option.MinSize);
            }
        }
    }

    private sealed record OptionVars(IntVar ResourceEnd, IntVar Size, long[] EndTable, long MinSize);

    private sealed class HorizonExceededException(string message) : Exception(message);

    // Переносит найденное солвером решение обратно в доменные объекты:
    // переводит целочисленные start/end в даты, определяет исполнителя
    // каждой задачи и дописывает автоматический прогресс по FactDate (см.
    // FactProgress.AddAutoFacts). Plan у планируемых задач всегда
    // перезаписывается - это результат расчёта, а не входные данные.
    private void PostFillAfterSolve(CpSolver solver)
    {
        foreach (var (key, task) in _context.Alignment.OriginalTasks)
        {
            if (!_starts.ContainsKey(key))
            {
                continue;
            }

            var start = (int)solver.Value(_starts[key]);
            var end = (int)solver.Value(_ends[key]);

            // Исполнитель: у начатой задачи - тот, кто её делает (менять
            // исполнителя "задним числом" нельзя); иначе - тот ресурс, для
            // которого солвер выставил use-переменную в 1 (см.
            // CreateOptionalTaskInterval).
            var fixedTask = _context.FixedTasks.GetValueOrDefault(key);
            var resource = fixedTask?.Resource
                           ?? _context.Project.Resources.FirstOrDefault(r =>
                               _personUses.TryGetValue((key, r.Name), out var use) && solver.Value(use) == 1)
                           ?? throw new Exception($"Can't find resource for task {key}");

            var duration = fixedTask?.Duration ?? _context.CalcTaskLimitDuration(task, resource);

            // Конец "по рабочим дням" раньше фактического - значит, задачу
            // дотянуло правило закрытия (см. PlanningContext.CalcTaskEnd).
            var awaitingClosure = end > _context.Calendars[resource.Name].CalcEndOffset(start, duration);

            task.Plan = new TaskPlanDto
            {
                IsAuto = true,
                ResourceName = resource.Name,
                PlannedStart = _context.ToDate(start),
                // end - день, следующий за последним днём задачи.
                PlannedFinish = _context.ToDate(end - 1),
                AwaitingClosure = awaitingClosure
            };

            if (awaitingClosure)
            {
                _awaitingClosure.Add(task);
            }

            _facts.AddAutoFacts(task, start, end, duration, resource, isStarted: fixedTask is not null);
        }

        foreach (var (task, closed, date) in _context.Alignment.Dependencies.ClosedTogether)
        {
            var finish = _context.Alignment.OriginalTasks[task].Plan!.PlannedFinish;
            if (finish != date)
            {
                _warnings.Add($"FinishTogether: задача {closed} закрыта {date:dd.MM.yyyy}, " +
                              $"окончание {task} запланировано на {finish:dd.MM.yyyy}.");
            }
        }

        _facts.FillFinishedTasksPlan();
        PostFillContainerTasks(_context.Project.RootTask);
    }

    // У составных (родительских) задач нет собственных start/end в модели -
    // солвер планирует только листовые задачи. План родителя - это агрегат
    // по дочерним: минимальное начало и максимальное окончание, рекурсивно
    // снизу вверх.
    private void PostFillContainerTasks(TaskDto task)
    {
        if (!task.HasChild)
        {
            return;
        }

        foreach (var child in task.Children)
        {
            PostFillContainerTasks(child);
        }

        var plans = task.Children
            .Where(c => !c.Disabled && c.Fact?.IsPaused != true)
            .Select(c => c.Plan)
            .OfType<TaskPlanDto>()
            .ToList();

        task.Plan = new TaskPlanDto
        {
            IsAuto = true,
            PlannedStart = plans.Min(p => p.PlannedStart),
            PlannedFinish = plans.Max(p => p.PlannedFinish)
        };
    }

    // Порядок построения модели важен: сначала создаются переменные start/end
    // и целевые слагаемые по приоритетам (на них ссылаются все остальные
    // ограничения), затем зависимости между задачами и рамки по датам, затем
    // недоступность ресурсов и интервалы задач. Правила назначения
    // используют переменные выбора исполнителя, созданные вместе с интервалами.
    private void PrepareSolverConstraints()
    {
        CreateStartEndVarsAndPriorityObjectives();
        CreateDependencyBetweenTasks();
        CreateResourceRestrictions();
        CreateTasksIntervals();
        CreateAssigneeConstraints();
    }

    private void CreateAssigneeConstraints()
    {
        var rules = _context.Alignment.Dependencies.Assignees;
        if (rules.Groups.Count == 0) return;

        // AddExactlyOne выбирает один ресурс. Сумма признаков выбора с весами
        // 1..N даёт его номер, одинаковый во всех задачах. Новые переменные
        // и дополнительные подсказки для CP-SAT не нужны.
        var index = _context.Project.Resources.Select((r, i) => (r.Name, Number: i + 1L))
            .ToDictionary(r => r.Name, r => r.Number);
        LinearExpr Assignee(string id, AssigneeGroup group) =>
            LinearExpr.Sum(group.Candidates
                .Where(name => _personUses.ContainsKey((id, name)))
                .Select(name => _personUses[(id, name)] * index[name]));

        // Единственный кандидат уже закреплён через FindResourcesForTask,
        // в том числе у групп с фактическим исполнителем.
        var choices = new Dictionary<AssigneeGroup, LinearExpr>();
        foreach (var group in rules.Groups.Where(g => g.Candidates.Count > 1))
        {
            var choice = Assignee(group.Members[0], group);
            choices.Add(group, choice);
            foreach (var id in group.Members.Skip(1))
            {
                _model.Add(Assignee(id, group) == choice);
            }
        }

        foreach (var (first, second) in rules.DifferentPairs)
        {
            if (choices.TryGetValue(first, out var a) && choices.TryGetValue(second, out var b))
            {
                _model.Add(a != b);
            }
        }
    }

    // Для каждой планируемой задачи перебирает всех кандидатов-ресурсов
    // (см. PlanningContext.FindResourcesForTask) и строит для каждого из них
    // "опциональный" интервал (задействуется только если солвер выберет
    // именно этот ресурс). Рабочая длительность задачи (в бизнес-днях)
    // переводится в календарную по календарю ресурса (см.
    // CreateOptionalTaskInterval). Для задачи выбирается ровно один ресурс
    // (AddExactlyOne), а для каждого ресурса все его интервалы (включая
    // "перерывы" из CreateResourceRestrictions) не должны пересекаться
    // (AddNoOverlap).
    private void CreateTasksIntervals()
    {
        foreach (var (taskKey, task) in _context.Alignment.FlattenTasksToSolve)
        {
            if (_context.FixedTasks.TryGetValue(taskKey, out var fixedTask))
            {
                CreateFixedTaskInterval(taskKey, fixedTask);
                continue;
            }

            var useList = new List<ILiteral>();
            foreach (var resource in _context.FindResourcesForTask(task))
            {
                var use = CreateOptionalTaskInterval(taskKey, task, resource);
                if (use is not null)
                {
                    useList.Add(use);
                }
            }

            if (useList.Count == 0)
            {
                throw new HorizonExceededException(
                    $"Task {taskKey} doesn't fit into the planning horizon ({Horizon} days) for any resource");
            }

            _model.AddExactlyOne(useList);
        }

        foreach (var intervals in _personIntervals.Values)
        {
            _model.AddNoOverlap(intervals);
        }
    }

    // Задача в работе: старт, исполнитель и остаток известны (см.
    // FactProgress.PrepareFixedTasks), так что и конец - константа.
    private void CreateFixedTaskInterval(string taskKey, FixedTask fixedTask)
    {
        var resource = fixedTask.Resource;
        var end = _context.CalcTaskEnd(resource, fixedTask.Start, fixedTask.Duration);
        if (end is null || end > Horizon)
        {
            throw new HorizonExceededException(
                $"Task {taskKey} is in progress and doesn't fit into the planning horizon ({Horizon} days)");
        }

        _model.Add(_ends[taskKey] == end.Value);
        _personIntervals[resource.Name].Add(
            _model.NewIntervalVar(fixedTask.Start, end.Value - fixedTask.Start, end.Value, $"fix_{taskKey}_{resource.Name}"));
    }

    // Длительность задачи у конкретного ресурса фиксирована, поэтому для
    // каждого возможного старта s конец задачи по календарю ресурса
    // известен заранее: endTable[s] (см. PlanningContext.CalcTaskEnd - туда
    // же входит и правило закрытия). Связь start -> end задаётся одним
    // AddElement вместо поштучного учёта каждого нерабочего дня. Старт в
    // нерабочий день, раньше границы истории исполнителя (см.
    // FactProgress.CalcHistoryEnd) или такой, что задача не влезает в
    // горизонт, помечен в таблице как NoEnd и запрещён, если выбран этот
    // ресурс, - иначе солвер "выгодно" начинал бы задачи в субботу: конец
    // тот же, а start в целевой функции меньше. Последний день задачи по
    // построению тоже всегда рабочий.
    // Возвращает литерал "задачу делает этот ресурс" или null, если у
    // ресурса нет ни одного допустимого старта.
    private BoolVar? CreateOptionalTaskInterval(string taskKey, TaskDto task, ResourceDto resource)
    {
        var noEnd = Horizon + 1;

        var duration = _context.CalcTaskLimitDuration(task, resource);
        var calendar = _context.Calendars[resource.Name];
        var historyEnd = _context.HistoryEnd.GetValueOrDefault(resource.Name);

        // Индекс таблицы - значение start, его домен [0, Horizon].
        var endTable = new long[Horizon + 1];
        Array.Fill(endTable, noEnd);
        for (var s = Math.Max(0, historyEnd); s < Horizon; s++)
        {
            if (calendar.IsWorkingDay(s) && _context.CalcTaskEnd(resource, s, duration) is { } end && end <= Horizon)
            {
                endTable[s] = end;
            }
        }

        var sizes = Enumerable.Range(0, Horizon)
            .Where(s => endTable[s] != noEnd)
            .Select(s => endTable[s] - s)
            .ToList();

        if (sizes.Count == 0)
        {
            return null;
        }

        var use = _model.NewBoolVar($"use_{taskKey}_{resource.Name}");
        _personUses[(taskKey, resource.Name)] = use;

        // AddElement действует безусловно (таблица определена для любого
        // start), а вот запрет NoEnd и связь с общим end задачи - только
        // если задачу делает именно этот ресурс.
        var resourceEnd = _model.NewIntVarFromDomain(
            Domain.FromValues(endTable.Distinct().ToArray()), $"end_{taskKey}_{resource.Name}");
        _model.AddElement(_starts[taskKey], endTable, resourceEnd);
        _model.Add(resourceEnd != noEnd).OnlyEnforceIf(use);
        _model.Add(_ends[taskKey] == resourceEnd).OnlyEnforceIf(use);

        var size = _model.NewIntVar(sizes.Min(), sizes.Max(), $"size_{taskKey}_{resource.Name}");
        _personIntervals[resource.Name].Add(
            _model.NewOptionalIntervalVar(_starts[taskKey], size, _ends[taskKey], use, $"opt_{taskKey}_{resource.Name}"));
        _personOptions[(taskKey, resource.Name)] = new OptionVars(resourceEnd, size, endTable, sizes.Min());

        return use;
    }

    // Фиктивные "занятые" интервалы на периоды, когда ресурс вообще
    // недоступен на проекте (AvailFrom/AvailTo). Эти интервалы складываются
    // в _personIntervals вместе с интервалами задач, поэтому общий
    // AddNoOverlap в CreateTasksIntervals автоматически не даёт солверу
    // назначить задачу на период недоступности ресурса.
    private void CreateResourceRestrictions()
    {
        _personIntervals.Clear();

        foreach (var resource in _context.Project.Resources)
        {
            _personIntervals[resource.Name] = [];

            // Ресурс недоступен до AvailFrom - "занимаем" его фиктивным
            // интервалом с начала горизонта до AvailFrom.
            if (resource.AvailFrom > _context.Project.ProjectStart)
            {
                var dateShift = _context.Offset(resource.AvailFrom.Value);
                var breakInterval = _model.NewIntervalVar(0, dateShift, dateShift, $"brk_from_{resource.Name}");
                _personIntervals[resource.Name].Add(breakInterval);
            }

            // Ресурс недоступен после AvailTo - "занимаем" его до конца
            // горизонта. AvailTo - последний доступный день включительно
            // (так же его понимают DailyPlanExporter/QuarterDistributionExporter),
            // поэтому занято со следующего дня.
            if (resource.AvailTo.HasValue)
            {
                var from = Math.Max(0, _context.Offset(resource.AvailTo.Value) + 1);

                var dur = Horizon - from;
                if (dur > 0)
                {
                    var breakInterval = _model.NewIntervalVar(from, dur, Horizon, $"brk_to_{resource.Name}");
                    _personIntervals[resource.Name].Add(breakInterval);
                }
            }
        }
    }

    // Жёсткие ограничения по датам: задача не может начаться раньше, чем
    // закончатся все её незавершённые предшественники (FS-зависимость), а
    // также должна укладываться в DueDate/StartAfter, если они заданы.
    private void CreateDependencyBetweenTasks()
    {
        // Связи по окончанию действуют и для задач с фиксированным стартом.
        var dependencies = _context.Alignment.Dependencies;
        foreach (var group in dependencies.Groups)
        {
            foreach (var id in group.Skip(1))
            {
                _model.Add(_ends[id] == _ends[group[0]]);
            }
        }

        foreach (var (task, reference) in dependencies.FinishAfter)
        {
            _model.Add(_ends[task] >= _ends[reference]);
        }

        foreach (var (task, finish) in dependencies.EarliestFinish)
        {
            _model.Add(_ends[task] >= _context.Offset(finish) + 1);
        }

        foreach (var (taskKey, task) in _context.Alignment.FlattenTasksToSolve)
        {
            // Старт уже начатой задачи - константа из факта (см.
            // FactProgress.PrepareFixedTasks): что было, то было,
            // предшественники и StartAfter на него уже не влияют. DueDate
            // по-прежнему действует - он ограничивает конец.
            var fixedTask = _context.FixedTasks.GetValueOrDefault(taskKey);

            if (_context.DueEnd(task, _warnings) is { } dueEnd)
            {
                _model.Add(_ends[taskKey] <= dueEnd);
            }

            if (fixedTask is not null)
            {
                continue;
            }

            foreach (var predecessorId in dependencies.StartPredecessors(taskKey))
            {
                // В графе остаются только предшественники с переменными в модели.
                Debug.Assert(!_context.Alignment.FlattenTasksCopy[predecessorId].CanSkipTask,
                    $"Predecessor {predecessorId} should have been filtered out by PredecessorResolver");

                _model.Add(_starts[taskKey] >= _ends[predecessorId]);
            }

            var minStart = _context.CalcMinStart(task);
            if (minStart > 0)
            {
                _model.Add(_starts[taskKey] >= minStart);
            }
        }
    }

    // Создаёт по паре переменных start/end (в днях от ProjectStart, в
    // пределах горизонта) на каждую планируемую задачу - на них дальше
    // ссылаются все остальные ограничения. У уже начатой задачи start -
    // константа из факта (см. FactProgress.PrepareFixedTasks). Заодно
    // формирует слагаемое целевой функции "start * вес приоритета": чем
    // важнее задача, тем дороже обходится солверу сдвигать её начало вправо.
    private void CreateStartEndVarsAndPriorityObjectives()
    {
        _starts.Clear();
        _ends.Clear();
        _personUses.Clear();
        _personOptions.Clear();
        _priorityObjectives.Clear();

        foreach (var (taskKey, task) in _context.Alignment.FlattenTasksToSolve)
        {
            var startIntVar = _context.FixedTasks.TryGetValue(taskKey, out var fixedTask)
                ? _model.NewConstant(fixedTask.Start)
                : _model.NewIntVar(0, Horizon, $"start_{taskKey}");

            var endIntVar = _model.NewIntVar(0, Horizon, $"end_{taskKey}");
            _starts[taskKey] = startIntVar;
            _ends[taskKey] = endIntVar;

            var po = startIntVar * _weights[task.Limit!.Priority ?? 0];
            _priorityObjectives.Add(po);
        }
    }
}
