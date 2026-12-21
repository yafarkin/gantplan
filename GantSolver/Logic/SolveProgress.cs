using System.Diagnostics;
using Google.OrTools.Sat;

namespace GantPlan.Logic;

// Значимый прогресс измеряется от предыдущего значимого улучшения.
// Несколько небольших шагов в одном направлении могут обновить таймер.
internal sealed class SearchProgressState(double relativeImprovement)
{
    private double? _objectiveAtProgress;
    private TimeSpan _lastProgress;

    public double? Objective { get; private set; }
    public double? Bound { get; private set; }

    public bool ObserveSolution(double objective, double bound, TimeSpan elapsed)
    {
        Objective = Math.Min(Objective ?? objective, objective);
        ObserveBound(bound);
        if (_objectiveAtProgress is { } previous && !Improved(previous - objective, previous))
        {
            return false;
        }

        _objectiveAtProgress = objective;
        _lastProgress = elapsed;
        return true;
    }

    public void ObserveBound(double bound) => Bound = Math.Max(Bound ?? bound, bound);

    public bool IsStalled(TimeSpan elapsed, TimeSpan timeout) =>
        elapsed - _lastProgress >= timeout;

    private bool Improved(double change, double previous) =>
        change > 0 && change >= relativeImprovement * Math.Max(1, Math.Abs(previous));
}

internal sealed class SolveProgress(
    CpSolver solver, TextWriter? output, TimeSpan? stopAfterNoProgress, double relativeImprovement)
    : CpSolverSolutionCallback
{
    private static readonly TimeSpan HeartbeatPeriod = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan WatchdogPeriod = TimeSpan.FromSeconds(1);
    private static readonly string[] NumberUnits = ["", "тыс", "млн", "млрд", "трлн"];
    private readonly object _gate = new();
    private readonly Stopwatch _clock = new();
    private readonly SearchProgressState _state = new(relativeImprovement);
    private TimeSpan _lastOutput;
    private int _solutionCount;

    public bool StopRequested { get; private set; }

    public CpSolverStatus Run(CpModel model)
    {
        solver.SetBestBoundCallback(OnBestBound);
        var period = stopAfterNoProgress is not { } timeout ? HeartbeatPeriod
            : timeout < WatchdogPeriod ? timeout : WatchdogPeriod;
        _clock.Start();
        var timer = new Timer(OnWatchdogTick, null, period, period);
        try
        {
            return solver.Solve(model, this);
        }
        finally
        {
            timer.DisposeAsync().AsTask().GetAwaiter().GetResult();
            solver.ClearBestBoundCallback();
        }
    }

    public override void OnSolutionCallback()
    {
        lock (_gate)
        {
            var elapsed = _clock.Elapsed;
            _solutionCount++;
            if (_state.ObserveSolution(ObjectiveValue(), BestObjectiveBound(), elapsed))
            {
                WriteSnapshot($"Решение #{_solutionCount}", elapsed);
            }
        }
    }

    private void OnBestBound(double bound)
    {
        lock (_gate)
        {
            _state.ObserveBound(bound);
        }
    }

    private void OnWatchdogTick(object? _)
    {
        lock (_gate)
        {
            if (StopRequested) return;
            var elapsed = _clock.Elapsed;
            if (stopAfterNoProgress is { } timeout && _state.IsStalled(elapsed, timeout))
            {
                StopRequested = true;
            }
            else
            {
                if (elapsed - _lastOutput >= HeartbeatPeriod)
                {
                    WriteSnapshot("Поиск продолжается", elapsed);
                }

                return;
            }
        }

        solver.StopSearch();
    }

    private void WriteSnapshot(string label, TimeSpan elapsed)
    {
        if (output is null) return;
        _lastOutput = elapsed;

        if (_state.Objective is { } objective && _state.Bound is { } bound)
        {
            var difference = Math.Max(0, objective - bound);
            var gap = objective == 0 ? Compact(difference) : $"{100 * difference / Math.Abs(objective):F2}%";
            output.WriteLine($"  {label} · цель {Compact(objective)}, нижняя граница {Compact(bound)}, разрыв {gap}, {elapsed.TotalSeconds:F1} с");
        }
        else
        {
            var boundInfo = _state.Bound is { } current ? $", нижняя граница {Compact(current)}" : "";
            output.WriteLine($"  {label} · ожидаем первое допустимое решение{boundInfo}, {elapsed.TotalSeconds:F1} с");
        }
    }

    internal static string Compact(double value)
    {
        var index = 0;
        while (Math.Abs(value) >= 1_000 && index < NumberUnits.Length - 1)
        {
            value /= 1_000;
            index++;
        }

        return $"{value:F2} {NumberUnits[index]}".TrimEnd();
    }
}
