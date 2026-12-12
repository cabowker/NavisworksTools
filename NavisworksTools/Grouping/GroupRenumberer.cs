using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace NavisworksClashGrouping.Grouping;

/// <summary>An existing clash group, or a single clash outside any group, as the renumberer sees it.</summary>
public sealed class GroupEntry
{
    /// <summary>Position in the test, so the group can be found again when the name is written.</summary>
    public int Index { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>What the test's rules call the clashes inside → how many clashes. Null when not worked out.</summary>
    public IReadOnlyDictionary<string, int> RuleNames { get; set; }

    /// <summary>The user left this group out: its name stays, and its number isn't given to another group.</summary>
    public bool Excluded { get; set; }

    /// <summary>A clash that isn't in a group.</summary>
    public bool IsSingle { get; set; }

    /// <summary>A single clash whose status the rules skip (such as Resolved). Never renamed, but its number isn't reused.</summary>
    public bool Locked { get; set; }
}

public sealed class RenumberOptions
{
    /// <summary>Also rename groups whose name isn't one the rules would give.</summary>
    public bool RenameByRules { get; set; }

    /// <summary>Number every group again from the start; otherwise groups that have a number keep it.</summary>
    public bool RenumberAll { get; set; }

    /// <summary>Also name and number clashes that aren't in a group. They come after the groups.</summary>
    public bool IncludeSingles { get; set; }

    /// <summary>Whether this group or clash may get a new name.</summary>
    public bool Covers(GroupEntry g) => !g.Excluded && !g.Locked && (IncludeSingles || !g.IsSingle);
}

public sealed class PlannedRename
{
    public GroupEntry Group { get; set; }
    public string NewName { get; set; }

    /// <summary>Why the name changes, in a few words.</summary>
    public string Note { get; set; } = string.Empty;

    public bool Changed => !string.Equals(Group.Name, NewName, StringComparison.Ordinal);
}

/// <summary>
/// Works out new names for groups that already exist, in the Clash Grouper's format
/// ("001 - Level 1 | E-8"). Only names: nothing here moves a clash. Deliberately free of
/// Navisworks objects so it can be tested without Navisworks.
/// </summary>
public static class GroupRenumberer
{
    /// <summary>Names for the groups of one test, in the order given.</summary>
    public static List<PlannedRename> Plan(IReadOnlyList<GroupEntry> groups, RuleSet set, RenumberOptions options)
    {
        var items = groups.Select(g =>
        {
            var item = new Item { Group = g, Base = g.Name ?? string.Empty, Skip = !options.Covers(g) };
            if (set.NumberGroups && TryReadNumber(g.Name, set, groups.Count, out int n, out var rest, out bool exact))
            {
                item.Number = n;
                item.Base = rest;
                item.ExactFormat = exact;
            }
            if (string.IsNullOrWhiteSpace(item.Base)) item.Base = "Group";
            item.IsLeftovers = !g.IsSingle && IsLeftovers(item.Base, set);
            return item;
        }).ToList();

        if (options.RenameByRules) RenameByRules(items, set);
        if (set.NumberGroups) AssignNumbers(items, set, options.RenumberAll);

        return items.Select(i => new PlannedRename
        {
            Group = i.Group,
            NewName = i.Skip ? i.Group.Name
                : set.NumberGroups ? GroupPlanner.FormatNumber(i.NewNumber, set) + i.Base
                : i.Base,
            Note = i.Skip ? "Left out" : string.Join("; ", i.Notes),
        }).ToList();
    }

    private sealed class Item
    {
        public GroupEntry Group;
        public int? Number;
        public int NewNumber;
        public string Base;
        public bool ExactFormat, IsLeftovers, Skip;
        public List<string> Notes { get; } = new();
    }

    // ── Names ────────────────────────────────────────────────────────────

    private static void RenameByRules(List<Item> items, RuleSet set)
    {
        var toRename = new List<(Item Item, string Name, int Count, int Total)>();
        foreach (var i in items)
        {
            if (i.Skip || i.IsLeftovers) continue;
            var names = i.Group.RuleNames;
            if (names == null || names.Count == 0) continue;

            // Already called something the rules say about its clashes: the Grouper made it.
            if (names.Keys.Any(n => Same(n, i.Base))) continue;

            var top = names.OrderByDescending(n => n.Value)
                .ThenBy(n => n.Key, Comparer<string>.Create(GroupPlanner.NaturalCompare)).First();
            toRename.Add((i, top.Key, top.Value, names.Values.Sum()));
        }

        // Names that stay are taken. The group with the most clashes gets the plain name; single clashes come last.
        var renaming = new HashSet<Item>(toRename.Select(r => r.Item));
        var used = new HashSet<string>(items.Where(i => !renaming.Contains(i)).Select(i => i.Base), StringComparer.OrdinalIgnoreCase);
        foreach (var r in toRename.OrderBy(r => r.Item.Group.IsSingle ? 1 : 0).ThenByDescending(r => r.Count))
        {
            r.Item.Base = MakeUnique(r.Name, used);
            used.Add(r.Item.Base);
            r.Item.Notes.Add(r.Count == r.Total
                ? "Named by the rules"
                : $"Named after {r.Count} of its {r.Total} clashes");
        }
    }

    /// <summary>"Level 1 | Cluster 1" → "Level 1 | Cluster 2", anything else → "… (2)", until it is free.</summary>
    private static string MakeUnique(string name, HashSet<string> used)
    {
        if (!used.Contains(name)) return name;
        var cluster = Regex.Match(name, @"^(.*\bCluster )\d+$");
        for (int n = 2; ; n++)
        {
            var next = cluster.Success ? cluster.Groups[1].Value + n : $"{name} ({n})";
            if (!used.Contains(next)) return next;
        }
    }

    /// <summary>Equal apart from the counters the rules add to tell groups apart ("Cluster 2", "(3)"):
    /// those depend on every clash in the test, so they can't be worked out from one group.</summary>
    private static bool Same(string a, string b) => string.Equals(Plain(a), Plain(b), StringComparison.OrdinalIgnoreCase);

    private static string Plain(string s)
        => Regex.Replace(Regex.Replace(s, @"\bCluster \d+", "Cluster"), @" \(\d+\)(?= ?\||$)", string.Empty).Trim();

    private static bool IsLeftovers(string baseName, RuleSet set)
        => string.Equals(baseName, GroupPlanner.LeftoverBaseName(set), StringComparison.OrdinalIgnoreCase);

    // ── Numbers ──────────────────────────────────────────────────────────

    private static void AssignNumbers(List<Item> items, RuleSet set, bool renumberAll)
    {
        // Numbers on groups that were left out are spoken for.
        var used = new HashSet<int>(items.Where(i => i.Skip && i.Number != null).Select(i => i.Number.Value));
        var active = items.Where(i => !i.Skip).ToList();
        var needNumber = new List<Item>();
        int next = Math.Max(0, set.NumberStart);

        if (renumberAll)
        {
            needNumber = active;
        }
        else
        {
            // Keep every number that is already there. If two groups share one, the group that
            // already has the Grouper's format keeps it.
            foreach (var i in active.OrderBy(i => i.ExactFormat ? 0 : 1).ThenBy(i => i.Group.IsSingle ? 1 : 0).ThenBy(i => i.Group.Index))
            {
                if (i.Number != null && used.Add(i.Number.Value))
                {
                    i.NewNumber = i.Number.Value;
                    if (!i.ExactFormat) i.Notes.Add("Number kept, format fixed");
                }
                else needNumber.Add(i);
            }
            // Like the Grouper, carry on after the highest number instead of filling gaps:
            // a missing number may belong to a group that was dealt with and deleted.
            if (used.Count > 0) next = Math.Max(next, used.Max() + 1);
        }

        foreach (var i in needNumber
                     .OrderBy(i => i.Group.IsSingle ? 2 : i.IsLeftovers ? 1 : 0)
                     .ThenBy(i => i.Base, Comparer<string>.Create(GroupPlanner.NaturalCompare)))
        {
            while (!used.Add(next)) next++;
            i.NewNumber = next++;
            if (i.Number == null) i.Notes.Add("Number added");
            else if (!renumberAll) i.Notes.Add($"{i.Number} was used twice");
            else if (i.Number != i.NewNumber) i.Notes.Add($"Was number {i.Number}");
        }
    }

    /// <summary>
    /// Reads a group number, and only a group number: "007 - Level 1", "3. Kitchen" and "3) Kitchen"
    /// have one, "12 inch main", "3-hour wall" and "2.5 pipe" don't.
    /// GroupPlanner.TrySplitNumber is looser because it only ever meets names the Grouper made.
    /// </summary>
    /// <param name="exact">The name already has the Grouper's separator.</param>
    public static bool TryReadNumber(string name, RuleSet set, int groupCount, out int number, out string rest, out bool exact)
    {
        exact = false;
        if (!GroupPlanner.TrySplitNumber(name, out number, out rest)) return false;

        var text = name.Trim();
        int digits = text.TakeWhile(char.IsDigit).Count();
        var after = text.Substring(digits);

        // "2024 - Phase 1" isn't group 2024, unless there really are that many groups.
        int longest = Math.Max(set.NumberDigits, (Math.Max(0, set.NumberStart) + groupCount).ToString().Length);
        bool plausible = number.ToString().Length <= longest;

        var separator = string.IsNullOrEmpty(set.NumberSeparator) ? " - " : set.NumberSeparator;
        exact = after.StartsWith(separator, StringComparison.Ordinal) && digits >= Math.Max(1, set.NumberDigits);
        bool otherStyle = Regex.IsMatch(after, @"^(\s+[-–—:]\s+|[:.)]\s+)")     // "3 - ", "3. ", "3) ", "3: "
                          || (text[0] == '0' && digits > 1 && Regex.IsMatch(after, @"^[\s\-–—]")); // "003 ", "003-"

        if (plausible && (exact || otherStyle)) return true;
        number = 0;
        rest = name;
        exact = false;
        return false;
    }
}
