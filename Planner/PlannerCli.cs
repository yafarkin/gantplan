using System.CommandLine;
using System.Globalization;

namespace Planner;

internal sealed record SolveOptions(int MaxSeconds, bool StopOnStall, bool ShowEmpty, bool DailyPlan, bool ReportMd = false);
internal sealed record ReportOptions(string Path, DateOnly? Start, DateOnly? End, bool ShowEmpty, bool DailyPlan,
    bool ReportMd = false);

internal static class PlannerCli
{
    public static RootCommand Create(Func<SolveOptions, Task<int>> solve, Func<ReportOptions, Task<int>> report)
    {
        var seconds = new Argument<int>("seconds")
        {
            Description = "Лимит времени решения в секундах.",
            DefaultValueFactory = _ => 120,
            CustomParser = result =>
            {
                var text = result.Tokens.Single().Value;
                if (int.TryParse(text, out var value) && value > 0) return value;
                result.AddError($"Некорректный аргумент «{text}». Ожидается положительное число секунд.");
                return 0;
            }
        };

        var stopOnStall = new Option<bool>("--stop-on-stall")
        {
            Description = "Остановить поиск после минуты без значимого улучшения."
        };
        var showEmpty = new Option<bool>("--show-empty")
        {
            Recursive = true,
            Description = "Показать пустые строки и столбцы таблицы распределения."
        };
        var dailyPlan = new Option<bool>("--daily-plan")
        {
            Recursive = true,
            Description = "Записать расписание по сотрудникам и дням в daily_plan.txt."
        };
        var reportMd = new Option<bool>("--report-md")
        {
            Recursive = true,
            Description = "Записать таблицу распределения рабочего времени в distribution.md."
        };

        var root = new RootCommand("Рассчитать план проекта и показать распределение рабочего времени.")
        {
            Arguments = { seconds },
            Options = { stopOnStall, showEmpty, dailyPlan, reportMd }
        };
        root.SetAction((result, _) => solve(new SolveOptions(result.GetValue(seconds),
            result.GetValue(stopOnStall), result.GetValue(showEmpty), result.GetValue(dailyPlan), result.GetValue(reportMd))));

        var path = new Argument<string>("file")
        {
            Description = "Путь к рассчитанному плану.",
            DefaultValueFactory = _ => "project.json"
        };
        var period = new Argument<(DateOnly Start, DateOnly End)?>("start end")
        {
            Description = "Обе даты периода включительно (ГГГГ-ММ-ДД ГГГГ-ММ-ДД).",
            Arity = new ArgumentArity(0, 2),
            CustomParser = result =>
            {
                var tokens = result.Tokens;
                if (tokens.Count == 0) return null;
                if (tokens.Count == 2 && TryDate(tokens[0].Value, out var start) && TryDate(tokens[1].Value, out var end))
                {
                    if (start <= end && end != DateOnly.MaxValue) return (start, end);
                    result.AddError("Некорректная дата окончания периода.");
                }
                else
                {
                    result.AddError("Укажите обе даты периода в формате ГГГГ-ММ-ДД или пропустите обе.");
                }

                return null;
            }
        };
        var saved = new Command("report", "Показать сохранённый план без запуска решателя (также --report).")
        {
            Aliases = { "--report" },
            Arguments = { path, period }
        };
        saved.SetAction((result, _) =>
        {
            var dates = result.GetValue(period);
            return report(new ReportOptions(result.GetRequiredValue(path), dates?.Start, dates?.End,
                result.GetValue(showEmpty), result.GetValue(dailyPlan), result.GetValue(reportMd)));
        });
        root.Subcommands.Add(saved);
        return root;
    }

    private static bool TryDate(string text, out DateOnly date) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}
