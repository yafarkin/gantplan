using System.Diagnostics;
using System.Runtime.InteropServices;
using GantPlan.Dtos;
using GantPlan.Logic;
using GantPlan.Visualize;
using Google.OrTools.Sat;
using Newtonsoft.Json;
using Planner;
using Planner.SourcePlans;

return await PlannerCli.Create(RunSolver, ShowSavedReport).Parse(args).InvokeAsync();

static async Task<int> RunSolver(SolveOptions options)
{
    ProjectDto project;

    if (File.Exists("project.json"))
    {
        Console.WriteLine("Reading project.json");
        var inputJson = File.ReadAllText("project.json");
        project = JsonConvert.DeserializeObject<ProjectDto>(inputJson)!;

        project.FactDate = new DateOnly(2026, 1, 17);
    }
    else
    {
        project = DemoProject.Build();
    }

    var s = new Solver
    {
        ProgressOutput = Console.Out,
        StopAfterNoProgress = options.StopOnStall ? TimeSpan.FromMinutes(1) : null
    };
    var maxSeconds = options.MaxSeconds;
    var solved = s.Solve(project, maxSeconds);

    Console.WriteLine(solved
        ? $"Solver: {s.Status}, objective {s.ObjectiveValue:F0}, horizon {s.Horizon} days, {s.WallTimeSeconds:F1}s"
        : $"Solver: {s.Status}, horizon {s.Horizon} days, {s.WallTimeSeconds:F1}s");

    if (s.TieBreakStatus is { } tieBreak and not CpSolverStatus.Optimal)
    {
        Console.WriteLine($"  Выбор между равноценными планами не завершён ({tieBreak}) - порядок равноценных задач может меняться.");
    }

    if (s.Status == CpSolverStatus.Feasible && !s.StoppedForStagnation)
    {
        Console.WriteLine($"  Оптимальность не доказана за {maxSeconds} с - план может отличаться от прогона к прогону; " +
                          $"увеличить лимит можно первым аргументом: dotnet run -- {Math.Min(int.MaxValue, 2L * maxSeconds)}");
    }

    foreach (var warning in s.Warnings)
    {
        Console.WriteLine($"  ! {warning}");
    }

    if (!solved)
    {
        if (!s.StoppedForStagnation)
        {
            Console.WriteLine(s.Status == CpSolverStatus.Infeasible
                ? "  Ограничения противоречат друг другу: проверьте DueDate/StartAfter, AvailFrom/AvailTo, " +
                  "зависимости по старту и финишу, уже начатые задачи (их старт и исполнитель зафиксированы)."
                : "  За лимит времени не найдено ни одного плана - увеличьте лимит или упростите модель.");
        }

        // Останавливаемся здесь, а не проваливаемся дальше: project - тот же
        // (непроверенный/неполный) объект, каким был до Solve, перезаписывать
        // им уже существующий валидный project.json нечем, а генерировать
        // timeline.html без Plan-дат - только вводить в заблуждение. Ненулевой
        // код возврата - чтобы вызывающий скрипт (в т.ч. CI) мог отличить
        // "не решилось" от "всё нормально", а не только читать текст в консоли.
        Console.WriteLine("Sorry, I couldn't solve this project");
        return 1;
    }

    // Закрытие задач подтверждается только вручную (запись Completed в Fact) -
    // пока его нет, задача считается несделанной и держит исполнителя и
    // последователей (см. Solver.CalcTaskEnd).
    if (s.AwaitingClosure.Count > 0)
    {
        Console.WriteLine($"Ждут подтверждения закрытия на {project.FactDate:dd.MM.yyyy} ({s.AwaitingClosure.Count}):");
        foreach (var task in s.AwaitingClosure)
        {
            var key = string.IsNullOrWhiteSpace(task.JiraKey) ? task.Id : task.JiraKey;
            Console.WriteLine($"  {key,-12} {task.Name} ({task.Plan!.ResourceName})");
        }
    }

    // Берём календарный квартал, в который попадает начало плана.
    var (qs, qe) = CalendarQuarter.Containing(project.ProjectStart);

    var reportOk = await WriteDistribution(project, qs, qe, options.ShowEmpty, options.ReportMd);
    if (options.DailyPlan)
    {
        await WriteDailyPlan(project);
    }

    var jsonSettings = new JsonSerializerSettings
    {
        NullValueHandling = NullValueHandling.Ignore,
        Formatting = Formatting.Indented
    };

    var outputJson = JsonConvert.SerializeObject(project, jsonSettings);
    await File.WriteAllTextAsync("project.json", outputJson);

    var treeContext = TaskTreeDataPreparer.Prepare(project);
    TaskTreeDataPreparer.GenerateHtml("Templates/task_tree_template.html", "timeline.html", treeContext);
    RevealFile("timeline.html");

    return options.ReportMd && !reportOk ? 1 : 0;
}

static async Task WriteDailyPlan(ProjectDto project, DateOnly? start = null, DateOnly? end = null)
{
    const string path = "daily_plan.txt";
    await File.WriteAllTextAsync(path, DailyPlanExporter.Build(project, start, end));
    Console.WriteLine($"Подневный план записан в {Path.GetFullPath(path)}");
}

static async Task<int> ShowSavedReport(ReportOptions options)
{
    try
    {
        var saved = JsonConvert.DeserializeObject<ProjectDto>(await File.ReadAllTextAsync(options.Path))
            ?? throw new InvalidDataException("Файл плана пуст.");
        var quarter = CalendarQuarter.Containing(saved.ProjectStart);
        if (!await WriteDistribution(saved, options.Start ?? quarter.Start, options.End ?? quarter.End,
                options.ShowEmpty, options.ReportMd))
        {
            return 1;
        }

        if (options.DailyPlan)
        {
            await WriteDailyPlan(saved, options.Start, options.End);
        }

        return 0;
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                       or JsonException or InvalidDataException)
    {
        Console.Error.WriteLine(exception.Message);
        return 1;
    }
}

static async Task<bool> WriteDistribution(ProjectDto project, DateOnly start, DateOnly end, bool showEmpty, bool reportMd)
{
    const string path = "distribution.md";
    try
    {
        var report = QuarterDistributionExporter.Prepare(project, start, end, showEmpty: showEmpty);
        Console.WriteLine(report.ToConsole(
            boldTotal: !Console.IsOutputRedirected && Environment.GetEnvironmentVariable("TERM") != "dumb"));
        if (reportMd)
        {
            await File.WriteAllTextAsync(path, report.ToMarkdown());
            Console.WriteLine($"Отчёт по распределению записан в {Path.GetFullPath(path)}");
        }
        return true;
    }
    catch (InvalidDataException exception)
    {
        Console.Error.WriteLine($"Таблица загрузки недоступна. {exception.Message}");
        return false;
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"Не удалось записать {path}. {exception.Message}");
        return false;
    }
}

static void RevealFile(string fullPath)
{
    if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
    {
        return;
    }

    ProcessStartInfo psi;

    if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
    {
        psi = new ProcessStartInfo(fullPath)
        {
            UseShellExecute = true
        };
    }
    else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
    {
        psi = new ProcessStartInfo
        {
            FileName = "open",
            ArgumentList = {"-R", fullPath},
            UseShellExecute = false
        };
    }
    else
    {
        psi = new ProcessStartInfo
        {
            FileName = "xdg-open",
            ArgumentList = { fullPath },
            UseShellExecute = false,
            CreateNoWindow = true
        };
    }

    Process.Start(psi);
}
