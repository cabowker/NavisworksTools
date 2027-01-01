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
    /// The saved viewpoint folders. Each viewpoint is matched to the clash or group it is named after
    /// (see <see cref="ViewpointMatcher"/>), or else to the one its camera looks at
    /// (<see cref="ViewpointLocator"/>). Fills <paramref name="roots"/>, yielding after each viewpoint.
    /// </summary>
    public static IEnumerable ReadViewpointTree(Document doc, List<ExportNode> roots, List<ClashRecord> records, JobProgress progress)
    {
        progress.Step = "Finding the clashes in your saved viewpoints…";
        yield return null;

        GroupItem root = null;
        try { root = doc.SavedViewpoints.RootItem; }
        catch (Exception ex) { Logger.Error("Reading saved viewpoints failed.", ex); }
        if (root == null) yield break;

        var matcher = new ViewpointMatcher(records);
        var locator = new ViewpointLocator(records);
        int byName = 0, byCamera = 0, unsure = 0, none = 0;

        IEnumerable Walk(GroupItem folder, ExportNode into, List<string> path)
        {
            foreach (SavedItem item in folder.Children)
            {
                if (item is SavedViewpoint vp)
                {
                    var match = matcher.Match(vp.DisplayName, path);
                    ExportNode node;
                    if (match.Clashes.Count > 0)
                    {
                        byName++;
                        node = NamedViewpoint(vp.DisplayName, match);
                    }
                    else
                    {
                        var seen = locator.Find(vp, match.Candidates ?? records);
                        if (seen.Items.Count > 0) byCamera++; else none++;
                        if (seen.Items.Count > 0 && !seen.IsSure) unsure++;
                        if (byCamera + none <= 100)
                            Logger.Info($"Export Clashes: viewpoint '{string.Join(" / ", path.Concat(new[] { vp.DisplayName }))}': "
                                + (seen.Items.Count > 0 ? $"likely '{seen.Items[0].Clashes[0].TestName} / {seen.Items[0].Name}'" : "nothing found") + $" ({seen.About}).");
                        node = seen.Items.Count > 0
                            ? SeenViewpoint(vp.DisplayName, seen)
                            : new ExportNode(ExportNodeKind.Viewpoint, vp.DisplayName, null, false,
                                match.Candidates != null ? match.Problem : "no clash in view");
                    }
                    if (into != null) into.Add(node); else roots.Add(node);
                    progress.Count = $"{byName + byCamera + none:N0} viewpoints read";
                    yield return null;
                }
                else if (item is GroupItem sub)
                {
                    var subNode = new ExportNode(ExportNodeKind.Folder, sub.DisplayName);
                    foreach (var _ in Walk(sub, subNode, new List<string>(path) { sub.DisplayName ?? string.Empty }))
                        yield return null;
                    if (subNode.Children.Count == 0) continue;
                    if (into != null) into.Add(subNode); else roots.Add(subNode);
                }
                // Animations and other saved items carry no clash; skip them.
            }
        }

        foreach (var _ in Walk(root, null, new List<string>())) yield return null;
        Logger.Info($"Export Clashes: viewpoints matched by name {byName}, by camera {byCamera} ({unsure} not sure), not at all {none}.");
    }

    private static ExportNode NamedViewpoint(string name, ViewpointMatch match)
    {
        if (!match.IsGroup)
            return new ExportNode(ExportNodeKind.Viewpoint, name, match.Clashes[0]);

        var node = new ExportNode(ExportNodeKind.Viewpoint, name);
        foreach (var r in match.Clashes) node.Add(new ExportNode(ExportNodeKind.Clash, r.ClashName, r));
        return node;
    }

    /// <summary>The best match first, then the alternatives. Ticking the viewpoint ticks the best match.</summary>
    private static ExportNode SeenViewpoint(string name, SeenClashes seen)
    {
        var node = new ExportNode(ExportNodeKind.Viewpoint, name) 
        {
            Likely = (seen.IsSure ? "likely " : "not sure, maybe ") + seen.Items[0].Name,
            IsUnsure = !seen.IsSure,
        };
        foreach (var item in seen.Items)
        {
            ExportNode child;
            if (item.IsGroup)
            {
                child = new ExportNode(ExportNodeKind.Group, item.Name);
                foreach (var r in item.Clashes) child.Add(new ExportNode(ExportNodeKind.Clash, r.ClashName, r));
            }
            else child = new ExportNode(ExportNodeKind.Clash, item.Name, item.Clashes[0]);
            child.IsAlternative = !ReferenceEquals(item, seen.Items[0]);
            node.Add(child);
        }
        return node;
    }
}
