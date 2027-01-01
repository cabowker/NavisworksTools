using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;

namespace NavisworksClashGrouping.Grouping;

public sealed class PlannedGroup
{
    public string Name { get; set; }
    public List<ClashResult> Results { get; } = new();

    /// <summary>True when a group with this name already exists and the clashes will be added to it.</summary>
    public bool MergesExisting { get; set; }

    public int Count => Results.Count;
}

/// <summary>What a rule set would do to one test. Nothing is written until it is applied.</summary>
public sealed class GroupingPlan
{
    public ClashTest Test { get; set; }
    public RuleSet RuleSet { get; set; }
    public List<PlannedGroup> Groups { get; } = new();

    /// <summary>Clashes the rules looked at (after the status filter).</summary>
    public int Considered { get; set; }

    /// <summary>Considered clashes left ungrouped because their group was below the minimum size.</summary>
    public int BelowMinimum { get; set; }

    /// <summary>Clashes from groups below the minimum size that went into the leftovers group.</summary>
    public int Leftovers { get; set; }

    /// <summary>Clashes skipped by the status filter.</summary>
    public int FilteredOut { get; set; }

    /// <summary>
    /// True when only the test's first clashes were read, for a quick preview. The group names are
    /// then examples: there can be more groups, and the counts and numbers aren't known. Don't apply it.
    /// </summary>
    public bool IsSample { get; set; }

    public int Grouped => Groups.Sum(g => g.Count);
}

public static class GroupPlanner
{
    /// <param name="sample">Stop after this many clashes, for a quick preview; 0 reads them all.</param>
    public static GroupingPlan Plan(GroupingContext ctx, ClashTest test, RuleSet set, int sample = 0)
    {
        var plan = new GroupingPlan { Test = test, RuleSet = set };
        foreach (var _ in PlanSteps(ctx, plan, sample, null)) { }
        return plan;
    }

    /// <summary>
    /// Fills in a plan that has its test and rules, yielding after each clash so a progress window
    /// can redraw. Each clash read advances <paramref name="progress"/> (may be null) by one.
    /// </summary>
    public static IEnumerable PlanSteps(GroupingContext ctx, GroupingPlan plan, int sample, JobProgress progress)
    {
        var test = plan.Test;
        var set = plan.RuleSet;
        var defs = set.Rules ?? new List<RuleDefinition>();
        var rules = CreateRules(defs);

        var candidates = set.Mode == RegroupMode.RegroupAll
            ? EachResult(test)
            : test.Children.OfType<ClashResult>();

        var statuses = new HashSet<string>(set.Statuses ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
        var eligible = new List<ClashInfo>();
        foreach (var r in candidates)
        {
            if (statuses.Count != 0 && !statuses.Contains(r.Status.ToString()))
            {
                plan.FilteredOut++;
                progress?.Advance();
                yield return null;
                continue;
            }
            if (sample > 0 && eligible.Count == sample)
            {
                plan.IsSample = true;
                break;
            }
            var clash = new ClashInfo(r);
            foreach (var rule in rules) rule.Prepare(clash, ctx);
            eligible.Add(clash);
            progress?.Advance();
            if (progress != null) progress.Count = $"{eligible.Count:N0} clashes read";
            yield return null;
        }
        plan.Considered = eligible.Count;
        if (eligible.Count == 0) yield break;

        if (progress != null) progress.Count = $"Sorting {eligible.Count:N0} clashes into groups…";
        yield return SlicedJob.Redraw;

        var buckets = new Dictionary<string, List<ClashResult>>(StringComparer.Ordinal);
        Partition(ctx, eligible, rules, 0, new List<string>(), set.Separator ?? " | ", buckets, test.DisplayName);

        bool keep = set.Mode == RegroupMode.UngroupedOnly;
        int min = plan.IsSample ? 1 : Math.Max(1, set.MinGroupSize); // a sample can't tell which groups end up too small

        // Existing groups, keyed by name without any leading number when numbering is on.
        var mergeInto = new Dictionary<string, string>(StringComparer.Ordinal); // base name → full existing name
        var oldNumber = new Dictionary<string, int>(StringComparer.Ordinal);    // base name → its number
        int highest = Math.Max(0, set.NumberStart - 1);
        foreach (var g in test.Children.OfType<ClashResultGroup>())
        {
            string full = g.DisplayName ?? string.Empty;
            string baseName = full;
            if (set.NumberGroups && TrySplitNumber(full, out int n, out string rest))
            {
                baseName = rest;
                highest = Math.Max(highest, n);
                if (!oldNumber.ContainsKey(rest)) oldNumber[rest] = n;
            }
            if (keep && !mergeInto.ContainsKey(baseName)) mergeInto[baseName] = full;
        }

        var accepted = new List<(string BaseName, List<ClashResult> Results, string Existing)>();
        var leftovers = new List<ClashResult>();
        foreach (var kv in buckets)
        {
            string baseName = WithPrefix(kv.Key, set);
            mergeInto.TryGetValue(baseName, out var existingName);

            // A clash joining an existing group never needs to meet the minimum size.
            if (kv.Value.Count < min && existingName == null)
            {
                leftovers.AddRange(kv.Value);
                continue;
            }
            accepted.Add((baseName, kv.Value, existingName));
        }

        // Single clashes can carry a number too (Renumber Groups). Don't give it to a new group.
        // After "Start over" only the clashes that stay loose count, as the rest start afresh.
        if (set.NumberGroups && !plan.IsSample)
        {
            var moving = new HashSet<Guid>(accepted.SelectMany(a => a.Results)
                .Concat(set.KeepLeftoversLoose ? Enumerable.Empty<ClashResult>() : leftovers).Select(r => r.Guid));
            foreach (var r in test.Children.OfType<ClashResult>())
                if ((keep || !moving.Contains(r.Guid)) &&
                    GroupRenumberer.TryReadNumber(r.DisplayName ?? string.Empty, set, test.Children.Count, out int n, out _, out _))
                    highest = Math.Max(highest, n);
        }

        // Number new groups in reading order, continuing after the highest number already used.
        // A group that comes back under the same name (e.g. after "Start over") keeps its number.
        int next = highest + 1;
        void Add(string baseName, List<ClashResult> results, string existing)
        {
            string name = existing
                          ?? (set.NumberGroups && plan.IsSample
                              ? new string('#', Math.Max(1, set.NumberDigits)) + (set.NumberSeparator ?? " - ") + baseName
                              : set.NumberGroups
                              ? FormatNumber(oldNumber.TryGetValue(baseName, out int reuse) ? reuse : next++, set) + baseName
                              : baseName);
            var g = new PlannedGroup { Name = name, MergesExisting = existing != null };
            g.Results.AddRange(results);
            plan.Groups.Add(g);
        }

        foreach (var a in accepted.OrderBy(a => a.BaseName, Comparer<string>.Create(NaturalCompare)))
            Add(a.BaseName, a.Results, a.Existing);

        // Clashes too few to make a group of their own: one leftovers group, numbered last,
        // or left loose if asked. Later runs add new leftovers to the same group.
        if (leftovers.Count > 0)
        {
            if (set.KeepLeftoversLoose)
                plan.BelowMinimum = leftovers.Count;
            else
            {
                string baseName = LeftoverBaseName(set);
                mergeInto.TryGetValue(baseName, out var existingName);
                Add(baseName, leftovers, existingName);
                plan.Leftovers = leftovers.Count;
            }
        }

        plan.Groups.Sort((a, b) => NaturalCompare(a.Name, b.Name));
    }

    private static readonly Regex LeadingNumber = new(@"^\s*(\d+)\s*(?:[-–—:.)]\s*|\s+)(.+)$", RegexOptions.Compiled);

    /// <summary>"007 - Level 1 | E-8" → 7 and "Level 1 | E-8".</summary>
    public static bool TrySplitNumber(string name, out int number, out string rest)
    {
        var m = LeadingNumber.Match(name ?? string.Empty);
        if (m.Success && int.TryParse(m.Groups[1].Value, out number))
        {
            rest = m.Groups[2].Value.Trim();
            return true;
        }
        number = 0;
        rest = name;
        return false;
    }

    public static string FormatNumber(int n, RuleSet set)
        => n.ToString().PadLeft(Math.Max(1, set.NumberDigits), '0') + (set.NumberSeparator ?? " - ");

    /// <summary>A group name with the rule set's prefix in front, e.g. "MEP | Level 1 | E-8".</summary>
    public static string WithPrefix(string key, RuleSet set)
        => string.IsNullOrWhiteSpace(set.Prefix) ? key : set.Prefix.Trim() + (set.Separator ?? " | ") + key;

    /// <summary>The leftovers group's name, without its number.</summary>
    public static string LeftoverBaseName(RuleSet set)
        => WithPrefix(string.IsNullOrWhiteSpace(set.LeftoverName) ? RuleSet.DefaultLeftoverName : set.LeftoverName.Trim(), set);

    /// <summary>The names the rules give these clashes (prefix included, no number), and how many
    /// clashes fall under each. Empty when the rule set has no rules.</summary>
    public static Dictionary<string, int> RuleNames(GroupingContext ctx, IEnumerable<ClashResult> results, RuleSet set)
    {
        var defs = set.Rules ?? new List<RuleDefinition>();
        var clashes = results.Select(r => new ClashInfo(r)).ToList();
        if (defs.Count == 0 || clashes.Count == 0) return new Dictionary<string, int>();

        var buckets = new Dictionary<string, List<ClashResult>>(StringComparer.Ordinal);
        Partition(ctx, clashes, CreateRules(defs), 0, new List<string>(), set.Separator ?? " | ", buckets, string.Empty);
        return buckets.ToDictionary(kv => WithPrefix(kv.Key, set), kv => kv.Value.Count, StringComparer.Ordinal);
    }

    private static List<GroupingRule> CreateRules(List<RuleDefinition> defs)
        => defs.Select((d, i) => GroupingRule.Create(d, defs.Take(i).Any(x => x.Kind == RuleKind.NearestGrid))).ToList();

    private static void Partition(GroupingContext ctx, List<ClashInfo> clashes, List<GroupingRule> rules,
        int depth, List<string> path, string sep, Dictionary<string, List<ClashResult>> output, string fallbackName)
    {
        if (depth >= rules.Count)
        {
            string key = path.Count > 0 ? string.Join(sep, path) : fallbackName;
            if (!output.TryGetValue(key, out var list)) output[key] = list = new List<ClashResult>();
            list.AddRange(clashes.Select(c => c.Result));
            return;
        }

        ctx.Progress?.Invoke($"Rule {depth + 1}/{rules.Count}: {clashes.Count} clash(es)…");
        var names = rules[depth].Assign(clashes, ctx);

        var subsets = new Dictionary<string, List<ClashInfo>>(StringComparer.Ordinal);
        for (int i = 0; i < clashes.Count; i++)
        {
            string n = Sanitize(names[i]);
            if (!subsets.TryGetValue(n, out var s)) subsets[n] = s = new List<ClashInfo>();
            s.Add(clashes[i]);
        }

        foreach (var kv in subsets)
        {
            path.Add(kv.Key);
            Partition(ctx, kv.Value, rules, depth + 1, path, sep, output, fallbackName);
            path.RemoveAt(path.Count - 1);
        }
    }

    private static string Sanitize(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "(blank)";
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length > 80 ? s.Substring(0, 77) + "…" : s;
    }

    public static List<ClashResult> AllResults(GroupItem container) => EachResult(container).ToList();

    /// <summary>Every clash, in groups or loose, read only as far as the caller goes.</summary>
    private static IEnumerable<ClashResult> EachResult(GroupItem container)
    {
        foreach (SavedItem child in container.Children)
        {
            if (child is ClashResult r) yield return r;
            else if (child is GroupItem sub)
                foreach (var inner in EachResult(sub)) yield return inner;
        }
    }

    /// <summary>Orders "Level 2" before "Level 10" and "A-3" before "A-12".</summary>
    public static int NaturalCompare(string a, string b)
    {
        var ra = Regex.Split(a ?? "", @"(\d+)");
        var rb = Regex.Split(b ?? "", @"(\d+)");
        for (int i = 0; i < Math.Min(ra.Length, rb.Length); i++)
        {
            int c;
            if (long.TryParse(ra[i], out var na) && long.TryParse(rb[i], out var nb))
                c = na.CompareTo(nb);
            else
                c = string.Compare(ra[i], rb[i], StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;
        }
        return ra.Length.CompareTo(rb.Length);
    }
}
