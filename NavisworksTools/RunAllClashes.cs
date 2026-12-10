using System;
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
        int remembered = tests.Count(t => memory.ContainsKey(t.Guid));
        var ask = $"Run all {tests.Count} clash test{(tests.Count == 1 ? "" : "s")}?";
        if (remembered > 0)
            ask += $"\n\n{remembered} test{(remembered == 1 ? " has" : "s have")} remembered grouping. Their new clashes will be grouped the same way afterwards; existing groups are left alone.";
        ask += "\n\nOn big models this can take a few minutes, and Navisworks won't respond until it finishes.";
        if (MessageBox.Show(ask,
                "Run All Clashes", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;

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
        if (remembered > 0)
        {
            Mouse.OverrideCursor = Cursors.Wait;
            try { regroup = Regroup(doc, memory); }
            finally { Mouse.OverrideCursor = old; }
        }
        clock.Stop();

        var after = Count(doc);
        var time = clock.Elapsed.TotalMinutes >= 1 ? $"{(int)clock.Elapsed.TotalMinutes} min {clock.Elapsed.Seconds} s" : $"{clock.Elapsed.Seconds} s";
        var msg =
            $"Ran {after.Tests} test{(after.Tests == 1 ? "" : "s")} in {time}.\n\n" +
            $"Open clashes: {before.Open} → {after.Open}\n" +
            $"   New: {after.New}   Active: {after.Active}   Reviewed: {after.Reviewed}\n" +
            $"Approved: {after.Approved}   Resolved: {after.Resolved}" +
            (regroup == null ? "" :
                $"\n\nGrouped {regroup.Clashes} new clash{(regroup.Clashes == 1 ? "" : "es")} into {regroup.Groups} group{(regroup.Groups == 1 ? "" : "s")} " +
                $"across {regroup.Tests} test{(regroup.Tests == 1 ? "" : "s")} with remembered rules." +
                (regroup.Errors.Count > 0 ? $"\n{regroup.Errors.Count} test(s) couldn't be grouped; details are in {Logger.LogFilePath}" : ""));
        Logger.Info("Run All Clashes: " + msg.Replace("\n", " "));
        MessageBox.Show(msg, "Run All Clashes", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private sealed class RegroupResult
    {
        public int Tests, Groups, Clashes;
        public List<string> Errors { get; } = new();
    }

    /// <summary>Groups the loose clashes of each test with its remembered rules (existing groups kept).</summary>
    private static RegroupResult Regroup(Document doc, Dictionary<Guid, RuleSet> memory)
    {
        var result = new RegroupResult();
        foreach (var guid in memory.Keys)
        {
            // Running replaced the test objects; look each one up fresh.
            var test = ClashTestTree.AllTests(doc).FirstOrDefault(t => t.Guid == guid);
            if (test == null) continue;
            try
            {
                var set = memory[guid];
                set.Mode = RegroupMode.UngroupedOnly;
                // Fresh context per test: writing groups replaces objects a shared cache would hold.
                var plan = GroupPlanner.Plan(new GroupingContext(doc), test, set);
                if (plan.Groups.Count > 0)
                {
                    ClashGroupWriter.Apply(doc, plan);
                    result.Groups += plan.Groups.Count;
                    result.Clashes += plan.Grouped;
                }
                result.Tests++;
            }
            catch (Exception ex)
            {
                Logger.Error($"Run All Clashes: regrouping '{test.DisplayName}' failed.", ex);
                result.Errors.Add(test.DisplayName);
            }
        }
        return result;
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
