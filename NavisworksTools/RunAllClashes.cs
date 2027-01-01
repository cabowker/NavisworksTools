using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using NavisworksClashGrouping.Grouping;

namespace NavisworksClashGrouping;

/// <summary>
/// "Run All Clashes" ribbon button: re-runs every Clash Detective test (folders included) and
/// reports what changed, so a coordinator doesn't have to open Clash Detective to update.
/// </summary>
public static class RunAllClashes
{
    public static void Run()
    {
        var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
        if (doc == null || doc.IsClear)
        {
            MessageBox.Show("Open a model first.", "Run All Clashes", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var tests = ClashTestTree.AllTests(doc);
        if (tests.Count == 0)
        {
            MessageBox.Show("This model has no clash tests yet.", "Run All Clashes", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var memory = GroupingMemory.Load(doc);
        memory.TryGetValue(GroupingMemory.DefaultKey, out var fallback);
        int own = tests.Count(t => memory.ContainsKey(t.Guid));
        int byDefault = fallback == null ? 0 : tests.Count - own;
        int skipped = tests.Count - own - byDefault;

        var ask = $"Run all {tests.Count} clash test{(tests.Count == 1 ? "" : "s")}";
        bool group = false;
        if (own + byDefault == 0)
        {
            ask += "?\n\nTip: group a test once in Group Clashes and this button will group new clashes for you afterwards." +
                   "\n\nOn big models this can take a few minutes, and Navisworks won't respond until it finishes.";
            if (MessageBox.Show(ask, "Run All Clashes", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                return;
        }
        else
        {
            ask += " and then group the new clashes?\n";
            if (own > 0) ask += $"\n   • {Tests(own)} use their own remembered rules";
            if (byDefault > 0) ask += $"\n   • {Tests(byDefault)} use the last rules you grouped with: {GroupingMemory.Describe(fallback)}";
            if (skipped > 0) ask += $"\n   • {Tests(skipped)} won't be grouped";
            ask += "\n\nNew clashes join the group they match, or start a new numbered group. Existing groups, comments and assignments are left as they are." +
                   "\n\nYes = run and group      No = run only" +
                   "\n\nOn big models this can take a few minutes. Navisworks won't respond while the tests run; a progress window shows the grouping.";
            var answer = MessageBox.Show(ask, "Run All Clashes", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) return;
            group = answer == MessageBoxResult.Yes;
        }

        var before = Count(doc);
        var clock = Stopwatch.StartNew();
        var old = Mouse.OverrideCursor;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            Logger.Info($"Run All Clashes: running {tests.Count} tests.");
            doc.GetClash().TestsData.TestsRunAllTests();
        }
        catch (Exception ex)
        {
            Logger.Error("Run All Clashes failed.", ex);
            MessageBox.Show($"Running the clash tests failed:\n{ex.Message}\n\nDetails are in {Logger.LogFilePath}",
                "Run All Clashes", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        finally
        {
            Mouse.OverrideCursor = old;
        }
        RegroupResult regroup = null;
        if (group)
        {
            regroup = new RegroupResult();
            var progress = new JobProgress();
            regroup.Cancelled = !Ui.ProgressWindow.Run(null, "Group New Clashes", progress,
                RegroupSteps(doc, memory, fallback, regroup, progress), HelpPages.ClashNGroup);
        }
        clock.Stop();

        var after = Count(doc);
        var time = clock.Elapsed.TotalMinutes >= 1 ? $"{(int)clock.Elapsed.TotalMinutes} min {clock.Elapsed.Seconds} s" : $"{clock.Elapsed.Seconds} s";
        var msg =
            $"Ran {after.Tests} test{(after.Tests == 1 ? "" : "s")} in {time}.\n\n" +
            $"Open clashes: {before.Open} → {after.Open}\n" +
            $"   New: {after.New}   Active: {after.Active}   Reviewed: {after.Reviewed}\n" +
            $"Approved: {after.Approved}   Resolved: {after.Resolved}" +
            (regroup == null ? "" : "\n\n" + regroup.Describe());
        Logger.Info("Run All Clashes: " + msg.Replace("\n", " "));
        MessageBox.Show(msg, "Run All Clashes", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static string Tests(int n) => n == 1 ? "1 test" : $"{n} tests";

    private sealed class RegroupResult
    {
        public int Tests, AddedToExisting, NewGroups, InNewGroups, Leftovers;
        public bool Cancelled;
        public int TestsToGroup;
        public List<string> Errors { get; } = new();

        public string Describe()
        {
            int total = AddedToExisting + InNewGroups;
            string s;
            if (total == 0)
                s = $"Grouping: no new loose clashes in the {Tests} grouped test{(Tests == 1 ? "" : "s")}.";
            else
            {
                s = $"Grouped {total} new clash{(total == 1 ? "" : "es")} in {Tests} test{(Tests == 1 ? "" : "s")}:";
                if (AddedToExisting > 0) s += $"\n   {AddedToExisting} added to existing groups";
                if (InNewGroups > 0) s += $"\n   {InNewGroups} in {NewGroups} new group{(NewGroups == 1 ? "" : "s")}";
                if (Leftovers > 0) s += $"\n   ({Leftovers} of them in the leftovers group)";
            }
            if (Cancelled)
                s += $"\nGrouping was cancelled after {Tests + Errors.Count} of {TestsToGroup} tests. The rest still have their new clashes loose.";
            if (Errors.Count > 0)
                s += $"\n{Errors.Count} test(s) couldn't be grouped; details are in {Logger.LogFilePath}";
            return s;
        }
    }

    /// <summary>
    /// Groups the loose clashes of each test with its own remembered rules, or the model default
    /// when it has none. New clashes join a matching existing group or start a new one; existing
    /// groups are never broken up.
    /// </summary>
    private static IEnumerable RegroupSteps(Document doc, Dictionary<Guid, RuleSet> memory, RuleSet fallback,
        RegroupResult result, JobProgress progress)
    {
        var work = new List<(Guid Guid, RuleSet Set, ProgressRow Row)>();
        foreach (var t in ClashTestTree.AllTests(doc))
        {
            if (!memory.TryGetValue(t.Guid, out var set)) set = fallback;
            if (set == null) continue;
            // Each loose clash counts twice: once when it is read, once when it is moved into its group.
            var row = new ProgressRow(t.DisplayName, 2 * t.Children.OfType<ClashResult>().Count());
            progress.AddRow(row);
            work.Add((t.Guid, set, row));
        }
        result.TestsToGroup = work.Count;

        for (int i = 0; i < work.Count; i++)
        {
            var (guid, set, row) = work[i];
            string which = $"Test {i + 1} of {work.Count}: ";
            progress.Step = which + "reading new clashes";
            progress.Count = string.Empty;
            progress.Start(row);
            yield return null;

            // Running and grouping replace the test objects; look each one up fresh.
            var test = ClashTestTree.AllTests(doc).FirstOrDefault(t => t.Guid == guid);
            if (test == null)
            {
                progress.Finish(row, "not found");
                continue;
            }

            set.Mode = RegroupMode.UngroupedOnly;
            var plan = new GroupingPlan { Test = test, RuleSet = set };
            Exception error = null;
            foreach (var step in UntilError(GroupOne(doc, plan, which, progress), ex => error = ex)) yield return step;
            progress.CanCancel = true;

            if (error != null)
            {
                Logger.Error($"Run All Clashes: regrouping '{row.Name}' failed.", error);
                result.Errors.Add(row.Name);
                progress.Finish(row, "couldn't be grouped");
                continue;
            }
            foreach (var g in plan.Groups)
            {
                if (g.MergesExisting) result.AddedToExisting += g.Count;
                else { result.NewGroups++; result.InNewGroups += g.Count; }
            }
            if (plan.Groups.Count > 0) result.Leftovers += plan.Leftovers;
            result.Tests++;
            progress.Finish(row, plan.Groups.Count == 0 ? "nothing to group" : $"{plan.Grouped:N0} grouped");
            yield return null;
        }
    }

    private static IEnumerable GroupOne(Document doc, GroupingPlan plan, string which, JobProgress progress)
    {
        // Fresh context per test: writing groups replaces objects a shared cache would hold.
        foreach (var step in GroupPlanner.PlanSteps(new GroupingContext(doc), plan, 0, progress)) yield return step;
        if (plan.Groups.Count == 0) yield break;

        progress.Step = which + "grouping new clashes";
        progress.CanCancel = false; // a test is grouped completely or not at all
        yield return SlicedJob.Redraw;
        foreach (var step in ClashGroupWriter.ApplySteps(doc, plan, progress)) yield return step;
    }

    /// <summary>Runs the steps, but ends at the first error and reports it, so the next test can go on.</summary>
    private static IEnumerable UntilError(IEnumerable steps, Action<Exception> report)
    {
        var e = steps.GetEnumerator();
        try
        {
            while (true)
            {
                try
                {
                    if (!e.MoveNext()) yield break;
                }
                catch (Exception ex)
                {
                    report(ex);
                    yield break;
                }
                yield return e.Current;
            }
        }
        finally
        {
            (e as IDisposable)?.Dispose();
        }
    }

    private sealed class Totals
    {
        public int Tests, New, Active, Reviewed, Approved, Resolved;
        public int Open => New + Active + Reviewed;
    }

    private static Totals Count(Document doc)
    {
        var t = new Totals();
        foreach (var test in ClashTestTree.AllTests(doc))
        {
            t.Tests++;
            foreach (var r in GroupPlanner.AllResults(test))
            {
                switch (r.Status)
                {
                    case ClashResultStatus.New: t.New++; break;
                    case ClashResultStatus.Active: t.Active++; break;
                    case ClashResultStatus.Reviewed: t.Reviewed++; break;
                    case ClashResultStatus.Approved: t.Approved++; break;
                    case ClashResultStatus.Resolved: t.Resolved++; break;
                }
            }
        }
        return t;
    }
}
