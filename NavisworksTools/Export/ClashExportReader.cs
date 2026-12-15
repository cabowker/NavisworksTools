using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using NavisworksClashGrouping.Grouping;

namespace NavisworksClashGrouping.Export;

/// <summary>Builds the exporter's two trees: Clash Detective's tests, and the saved viewpoints.</summary>
public static class ClashExportReader
{
    /// <summary>
    /// Test › group › clash, as Clash Detective shows them. Fills <paramref name="roots"/> and
    /// <paramref name="records"/>, yielding after each clash so a progress window can redraw.
    /// </summary>
    public static IEnumerable ReadClashTree(Document doc, List<ExportNode> roots, List<ClashRecord> records, JobProgress progress)
    {
        progress.Step = "Finding clash tests…";
        var work = new List<(ClashTest Test, ProgressRow Row)>();
        foreach (var test in ClashTestTree.AllTests(doc))
        {
            var row = new ProgressRow(test.DisplayName, test.Children.Count);
            progress.AddRow(row);
            work.Add((test, row));
            yield return null;
        }

        for (int i = 0; i < work.Count; i++)
        {
            var (test, row) = work[i];
            int before = records.Count;
            progress.Step = $"Reading clash test {i + 1} of {work.Count}";
            progress.Start(row);
            yield return null;

            var testNode = new ExportNode(ExportNodeKind.Test, test.DisplayName);
            foreach (SavedItem child in test.Children)
            {
                if (child is ClashResultGroup g)
                {
                    var groupNode = testNode.Add(new ExportNode(ExportNodeKind.Group, g.DisplayName));
                    foreach (var r in Results(g))
                    {
                        groupNode.Add(Leaf(ClashRecord.From(test, g, r), records));
                        progress.Count = $"{records.Count:N0} clashes read";
                        yield return null;
                    }
                }
                else if (child is ClashResult r)
                {
                    testNode.Add(Leaf(ClashRecord.From(test, null, r), records));
                    progress.Count = $"{records.Count:N0} clashes read";
                }
                progress.Advance();
                yield return null;
            }
            if (testNode.Children.Count > 0) roots.Add(testNode);
            progress.Finish(row, Clashes(records.Count - before));
        }

        progress.Step = "Reading saved viewpoints…";
        yield return null;
    }

    public static string Clashes(int n) => n == 1 ? "1 clash" : $"{n:N0} clashes";

    private static IEnumerable<ClashResult> Results(GroupItem container)
    {
        foreach (SavedItem child in container.Children)
        {
            if (child is ClashResult r) yield return r;
            else if (child is GroupItem sub)
                foreach (var inner in Results(sub)) yield return inner;
        }
    }

    private static ExportNode Leaf(ClashRecord rec, List<ClashRecord> records)
    {
        records.Add(rec);
        return new ExportNode(ExportNodeKind.Clash, rec.ClashName, rec);
    }

    /// <summary>
    /// The saved viewpoint folders, with each viewpoint matched to the clash or group it was made
    /// from (see <see cref="ViewpointMatcher"/>). A viewpoint of a group lists the group's clashes.
    /// </summary>
    public static List<ExportNode> ReadViewpointTree(Document doc, List<ClashRecord> records)
    {
        var matcher = new ViewpointMatcher(records);
        var clashGuids = new HashSet<Guid>(records.SelectMany(r => new[] { r.ClashGuid, r.GroupGuid }).Where(g => g != Guid.Empty));
        int groups = 0, single = 0, unmatched = 0, sharedGuids = 0;
        var roots = new List<ExportNode>();
        GroupItem root;
        try { root = doc.SavedViewpoints.RootItem; }
        catch (Exception ex)
        {
            Logger.Error("Reading saved viewpoints failed.", ex);
            return roots;
        }

        void Walk(GroupItem folder, ExportNode into, List<string> path)
        {
            foreach (SavedItem item in folder.Children)
            {
                if (clashGuids.Contains(item.Guid)) sharedGuids++;
                if (item is SavedViewpoint vp)
                {
                    var match = matcher.Match(vp.DisplayName, path);
                    if (match.IsGroup) groups++;
                    else if (match.Clashes.Count > 0) single++;
                    else if (++unmatched <= 25)
                        Logger.Info($"Export Clashes: viewpoint '{string.Join(" / ", path.Concat(new[] { vp.DisplayName }))}': {match.Problem}.");
                    var node = ViewpointNode(vp.DisplayName, match);
                    if (into != null) into.Add(node); else roots.Add(node);
                }
                else if (item is GroupItem sub)
                {
                    var subNode = new ExportNode(ExportNodeKind.Folder, sub.DisplayName);
                    Walk(sub, subNode, new List<string>(path) { sub.DisplayName ?? string.Empty });
                    if (subNode.Children.Count == 0) continue;
                    if (into != null) into.Add(subNode); else roots.Add(subNode);
                }
                // Animations and other saved items carry no clash; skip them.
            }
        }

        Walk(root, null, new List<string>());
        Logger.Info($"Export Clashes: {groups} viewpoints match a group, {single} a clash, {unmatched} nothing. Viewpoints or folders with a clash's GUID: {sharedGuids}.");
        if (unmatched > 0 && records.FirstOrDefault(r => r.GroupName != null) is { } sample)
            Logger.Info($"Export Clashes: for comparison, a group is '{sample.TestName} / {sample.GroupName}'.");
        return roots;
    }

    private static ExportNode ViewpointNode(string name, ViewpointMatch match)
    {
        if (match.Clashes.Count == 0)
            return new ExportNode(ExportNodeKind.Viewpoint, name, null, false, match.Problem);
        if (!match.IsGroup)
            return new ExportNode(ExportNodeKind.Viewpoint, name, match.Clashes[0]);

        var node = new ExportNode(ExportNodeKind.Viewpoint, name);
        foreach (var r in match.Clashes) node.Add(new ExportNode(ExportNodeKind.Clash, r.ClashName, r));
        return node;
    }
}
