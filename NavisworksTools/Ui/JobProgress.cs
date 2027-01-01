using System;
using System.Collections;
using System.Collections.ObjectModel;
using System.Diagnostics;

namespace NavisworksClashGrouping;

public enum ProgressRowState { Waiting, Working, Done }

/// <summary>One line of the progress list, such as a clash test.</summary>
public sealed class ProgressRow : ObservableBase
{
    public string Name { get; }
    /// <summary>How much work the row is, in any unit, as long as every row uses the same one.</summary>
    public int Size { get; }

    private string _detail = string.Empty;
    public string Detail { get => _detail; set => Set(ref _detail, value); }

    private ProgressRowState _state;
    public ProgressRowState State { get => _state; set => Set(ref _state, value); }

    public ProgressRow(string name, int size)
    {
        Name = string.IsNullOrWhiteSpace(name) ? "(unnamed)" : name;
        Size = Math.Max(1, size);
    }
}

/// <summary>What a long job reports while it runs. The progress window reads it between slices.</summary>
public sealed class JobProgress
{
    public ObservableCollection<ProgressRow> Rows { get; } = new();

    /// <summary>The line above the bar, such as "Reading clash test 4 of 15".</summary>
    public string Step { get; set; } = string.Empty;
    /// <summary>The running count under the bar.</summary>
    public string Count { get; set; } = string.Empty;

    /// <summary>False while stopping would leave something half done. The Cancel button is then off.</summary>
    public bool CanCancel { get; set; } = true;

    public ProgressRow Current { get; private set; }
    private long _finished, _total;
    private int _inRow;

    public void AddRow(ProgressRow row)
    {
        Rows.Add(row);
        _total += row.Size;
    }

    public void Start(ProgressRow row)
    {
        Current = row;
        _inRow = 0;
        row.State = ProgressRowState.Working;
    }

    /// <summary>One more unit of the current row's <see cref="ProgressRow.Size"/> is done.</summary>
    public void Advance() => _inRow++;

    public void Finish(ProgressRow row, string detail)
    {
        _finished += row.Size;
        _inRow = 0;
        row.Detail = detail;
        row.State = ProgressRowState.Done;
    }

    /// <summary>
    /// "0:42 so far, about 2 min left". The estimate takes the work left to go at the average speed
    /// so far, and waits until there is enough to go on.
    /// </summary>
    public static string TimeText(TimeSpan elapsed, double fraction)
    {
        string text = $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00} so far";
        if (elapsed.TotalSeconds < 3 || fraction < 0.03 || fraction >= 1) return text;
        double left = elapsed.TotalSeconds * (1 - fraction) / fraction;
        return text + (left < 10 ? ", a few seconds left"
            : left <= 50 ? $", about {Math.Ceiling(left / 10) * 10:0} sec left"
            : $", about {Math.Max(1, Math.Round(left / 60)):0} min left");
    }

    /// <summary>0 to 1.</summary>
    public double Fraction => _total == 0 ? 0 : Math.Min(1, (_finished + Math.Min(_inRow, Current?.Size ?? 0)) / (double)_total);
}

/// <summary>
/// Runs a job a slice at a time. The Navisworks API only works on the main thread, so long jobs
/// can't move to the background; instead they are iterators that yield after each small piece of
/// work, and the window redraws between slices.
/// </summary>
public sealed class SlicedJob : IDisposable
{
    /// <summary>Yield this before one long piece of work, so the window shows what it is first.</summary>
    public static readonly object Redraw = new();

    private readonly IEnumerator _steps;

    public SlicedJob(IEnumerable steps) => _steps = steps.GetEnumerator();

    /// <summary>Works for about <paramref name="milliseconds"/>. True once the job has finished.</summary>
    public bool RunFor(int milliseconds)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            if (!_steps.MoveNext()) return true;
            if (ReferenceEquals(_steps.Current, Redraw)) return false;
        } while (clock.ElapsedMilliseconds < milliseconds);
        return false;
    }

    /// <summary>Also runs the job's own clean-up (its finally blocks) when it was stopped early.</summary>
    public void Dispose() => (_steps as IDisposable)?.Dispose();
}
