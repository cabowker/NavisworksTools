using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using NavisworksClashGrouping.Grouping;

namespace NavisworksClashGrouping.Export;

/// <summary>Builds the exporter's two trees: Clash Detective's tests, and the saved viewpoints.</summary>
public static class ClashExportReader
{
    /// <summary>Test › group › clash, as Clash Detective shows them. Fills <paramref name="records"/>.</summary>
    public static List<ExportNode> ReadClashTree(Document doc, List<ClashRecord> records)
    {
        var roots = new List<ExportNode>();
        foreach (var test in ClashTestTree.AllTests(doc))
        {
            var testNode = new ExportNode(ExportNodeKind.Test, test.DisplayName);
            foreach (SavedItem child in test.Children)
            {
                if (child is ClashResultGroup g)
                {
                    var groupNode = testNode.Add(new ExportNode(ExportNodeKind.Group, g.DisplayName));
                    foreach (var r in GroupPlanner.AllResults(g))
                        groupNode.Add(Leaf(ClashRecord.From(test, g, r), records));
                }
                else if (child is ClashResult r)
                {
                    testNode.Add(Leaf(ClashRecord.From(test, null, r), records));
                }
            }
            if (testNode.Children.Count > 0) roots.Add(testNode);
        }
        return roots;
    }

    private static ExportNode Leaf(ClashRecord rec, List<ClashRecord> records)
    {
        records.Add(rec);
        return new ExportNode(ExportNodeKind.Clash, rec.ClashName, rec);
    }

    /// <summary>
    /// The saved viewpoint folders, with each viewpoint matched to the clash it was made
    /// from. Saved viewpoints store no element list, so a viewpoint can only be exported
    /// when it matches a clash. Viewpoints made from Clash Detective carry the clash's
    /// name and sit in folders named after the test and group, which settles which clash
    /// it is when several tests reuse a name such as "Clash1".
    /// </summary>
    public static List<ExportNode> ReadViewpointTree(Document doc, List<ClashRecord> records)
    {
        var byName = records
            .GroupBy(r => r.ClashName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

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
                if (item is SavedViewpoint vp)
                {
                    var node = MatchViewpoint(vp.DisplayName, path, byName);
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
        return roots;
    }

    private static ExportNode MatchViewpoint(string name, List<string> folders,
        Dictionary<string, List<ClashRecord>> byName)
    {
        if (!byName.TryGetValue(name ?? string.Empty, out var candidates) || candidates.Count == 0)
            return new ExportNode(ExportNodeKind.Viewpoint, name, null, false, "no matching clash");

        if (candidates.Count == 1)
            return new ExportNode(ExportNodeKind.Viewpoint, name, candidates[0]);

        bool InPath(string s) => !string.IsNullOrEmpty(s) &&
                                 folders.Any(f => string.Equals(f, s, StringComparison.OrdinalIgnoreCase));

        // Prefer a clash whose test and group both appear in the folder path, then just the test.
        var best = candidates.Where(c => InPath(c.TestName) && (c.GroupName == null || InPath(c.GroupName))).ToList();
        if (best.Count != 1) best = candidates.Where(c => InPath(c.TestName)).ToList();
        if (best.Count == 1)
            return new ExportNode(ExportNodeKind.Viewpoint, name, best[0]);

        return new ExportNode(ExportNodeKind.Viewpoint, name, null, false,
            $"{candidates.Count} clashes share this name");
    }
}
