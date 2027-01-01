using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;

namespace NavisworksClashGrouping.Grouping;

/// <summary>
/// Writes groups by moving the existing clash results into ClashResultGroups, the
/// same way Clash Detective's own grouping does, inside one document transaction
/// (so it is a single Ctrl+Z).
///
/// An earlier version rebuilt a copy of the test and swapped it in. That is faster,
/// but the copied results keep their GUIDs, and Clash Detective's results list
/// (which tracks rows by GUID) then shows them as "Deregistered:". Moving keeps
/// every result the same object, so status, comments, assignments, viewpoints and
/// ACC issue links are untouched.
/// </summary>
public static class ClashGroupWriter
{
    /// <summary>Applies a plan to its (live) test. Returns the live test.</summary>
    public static ClashTest Apply(Document doc, GroupingPlan plan)
    {
        foreach (var _ in ApplySteps(doc, plan, null)) { }
        return plan.Test;
    }

    /// <summary>
    /// The same, yielding after each clash so a progress window can redraw. Run it to the end:
    /// stopping early leaves the undo step open half-way.
    /// </summary>
    public static IEnumerable ApplySteps(Document doc, GroupingPlan plan, JobProgress progress)
    {
        var target = new Dictionary<Guid, string>();
        foreach (var g in plan.Groups)
        foreach (var r in g.Results)
            target[r.Guid] = g.Name;

        bool keepExisting = (plan.RuleSet?.Mode ?? RegroupMode.UngroupedOnly) == RegroupMode.UngroupedOnly;
        return RebuildSteps(doc, plan.Test, target, keepExisting, pullFromGroups: false, "Group clashes", progress);
    }

    /// <summary>Moves every clash in the test back to the top level and removes the groups.</summary>
    public static ClashTest Explode(Document doc, ClashTest test)
        => Rebuild(doc, test, new Dictionary<Guid, string>(), keepExisting: false, pullFromGroups: false, "Ungroup clashes");

    /// <summary>
    /// Puts the given clashes into a named group (creating or extending it). Clashes
    /// already in another group are moved out of it. Used by Select &amp; Group.
    /// </summary>
    public static ClashTest AddToGroup(Document doc, ClashTest test, IEnumerable<ClashResult> results, string groupName)
    {
        var target = results.ToDictionary(r => r.Guid, _ => groupName);
        return Rebuild(doc, test, target, keepExisting: true, pullFromGroups: true, "Group selected clashes");
    }

    /// <param name="target">Clash GUID → group name for every clash that should end up in a group.</param>
    /// <param name="keepExisting">Keep existing groups (and merge same-named targets into them); otherwise empty and remove them.</param>
    /// <param name="pullFromGroups">When keeping groups, still move targeted clashes out of the group they are in.</param>
    private static ClashTest Rebuild(Document doc, ClashTest test, Dictionary<Guid, string> target,
        bool keepExisting, bool pullFromGroups, string undoName)
    {
        foreach (var _ in RebuildSteps(doc, test, target, keepExisting, pullFromGroups, undoName, null)) { }
        return test;
    }

    private static IEnumerable RebuildSteps(Document doc, ClashTest test, Dictionary<Guid, string> target,
        bool keepExisting, bool pullFromGroups, string undoName, JobProgress progress)
    {
        int moved = 0;
        void Moved()
        {
            if (progress == null) return;
            progress.Advance();
            progress.Count = $"{++moved:N0} clashes moved";
        }

        var dct = doc.GetClash().TestsData;

        using (var tx = doc.BeginTransaction(undoName))
        {
            var existingGroups = test.Children.OfType<ClashResultGroup>().ToList();

            // Destination groups by name: reuse existing ones when keeping them.
            var dest = new Dictionary<string, ClashResultGroup>(StringComparer.Ordinal);
            if (keepExisting)
                foreach (var g in existingGroups)
                    if (!dest.ContainsKey(g.DisplayName)) dest[g.DisplayName] = g;

            // Create the missing groups (appended after everything else, in natural order).
            var newNames = target.Values.Distinct(StringComparer.Ordinal)
                .Where(n => !dest.ContainsKey(n))
                .OrderBy(n => n, Comparer<string>.Create(GroupPlanner.NaturalCompare))
                .ToList();
            foreach (var name in newNames)
            {
                dct.TestsAddCopy(test, new ClashResultGroup { DisplayName = name });
                dest[name] = (ClashResultGroup)test.Children[test.Children.Count - 1];
                yield return null;
            }

            ClashResultGroup DestFor(ClashResult r)
                => target.TryGetValue(r.Guid, out var name) ? dest[name] : null;

            // 1. Loose clashes. Walk backwards so moving one doesn't shift the ones still to visit.
            for (int i = test.Children.Count - 1; i >= 0; i--)
            {
                if (test.Children[i] is not ClashResult r) continue;
                var to = DestFor(r);
                if (to == null) continue;
                dct.TestsMove(test, i, to, to.Children.Count);
                Moved();
                yield return null;
            }

            // 2. Clashes already inside a group.
            foreach (var g in existingGroups)
            {
                bool explode = !keepExisting;
                if (!explode && !pullFromGroups) continue;

                for (int i = g.Children.Count - 1; i >= 0; i--)
                {
                    if (g.Children[i] is not ClashResult r) continue;
                    var to = DestFor(r);
                    if (to != null && to.Equals(g)) continue;
                    if (to != null) dct.TestsMove(g, i, to, to.Children.Count);
                    else if (explode) dct.TestsMove(g, i, test, test.Children.Count);
                    else continue;
                    Moved();
                    yield return null;
                }

                // Remove groups this run emptied (or exploded). Leave any group the user had left empty.
                if (g.Children.Count == 0 && (explode || pullFromGroups))
                    dct.TestsRemove(test, g);
            }

            if (progress != null) progress.Count = "Finishing the test…";
            yield return SlicedJob.Redraw;
            tx.Commit();
        }
    }
}
