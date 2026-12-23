using System;
using System.Collections;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace NavisworksClashGrouping.Ui;

/// <summary>
/// Shows how far a long job is and lets the user cancel it. Modal, so nothing in Navisworks can
/// change the model or the clashes while the job reads them.
/// </summary>
public partial class ProgressWindow : Window
{
    private const int SliceMs = 80;
    /// <summary>A job that finishes within this never shows the window.</summary>
    private const int QuietMs = 400;

    private readonly JobProgress _progress;
    private readonly SlicedJob _job;
    private ProgressRow _shown;
    private bool _finished, _cancelled;
    private Exception _error;

    private ProgressWindow(string title, JobProgress progress, SlicedJob job)
    {
        InitializeComponent();
        HelpPages.OpenOnF1(this, HelpPages.ExportClashes); // only exports show progress so far
        Title = title;
        _progress = progress;
        _job = job;
        RowList.ItemsSource = progress.Rows;
        ShowProgress();
        ContentRendered += (_, _) => Next();
    }

    /// <summary>
    /// Runs <paramref name="steps"/> to the end. False when the user cancelled it. Anything the job
    /// throws comes out of here. <paramref name="owner"/> null means the Navisworks window.
    /// </summary>
    public static bool Run(Window owner, string title, JobProgress progress, IEnumerable steps)
    {
        using var job = new SlicedJob(steps);

        var old = Mouse.OverrideCursor;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            if (job.RunFor(QuietMs)) return true;
        }
        finally
        {
            Mouse.OverrideCursor = old;
        }

        var w = new ProgressWindow(title, progress, job);
        if (owner != null) w.Owner = owner;
        else
        {
            try { new WindowInteropHelper(w).Owner = Autodesk.Navisworks.Api.Application.Gui.MainWindow.Handle; }
            catch { w.WindowStartupLocation = WindowStartupLocation.CenterScreen; }
        }
        w.ShowDialog();
        if (w._error != null) ExceptionDispatchInfo.Capture(w._error).Throw();
        return w._finished;
    }

    // Background comes after drawing and input, so the window repaints and Cancel works between slices.
    private void Next() => Dispatcher.BeginInvoke(new Action(Slice), DispatcherPriority.Background);

    private void Slice()
    {
        if (_finished || _cancelled) return;
        try
        {
            _finished = _job.RunFor(SliceMs);
        }
        catch (Exception ex)
        {
            _error = ex;
        }
        if (_finished || _error != null)
        {
            Close();
            return;
        }
        ShowProgress();
        Next();
    }

    private void ShowProgress()
    {
        StepText.Text = _progress.Step;
        CountText.Text = _progress.Count;
        Bar.Value = _progress.Fraction;
        PercentText.Text = $"{(int)(_progress.Fraction * 100)}%";
        if (_progress.Current == null || _progress.Current == _shown) return;
        _shown = _progress.Current;
        RowList.ScrollIntoView(_shown);
    }

    /// <summary>The Cancel button, Esc and the window's X all end up here.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_finished && _error == null) _cancelled = true;
    }
}
