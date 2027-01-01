using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NavisworksClashGrouping.Grouping;

namespace NavisworksClashGrouping.Export;

/// <summary>The clashes a viewpoint stands for, or why there are none.</summary>
public sealed class ViewpointMatch
{
    public static readonly ViewpointMatch None = new() { Problem = "no matching clash or group" };

    /// <summary>One clash, or every clash of a group. Empty when nothing matched.</summary>
    public IReadOnlyList<ClashRecord> Clashes { get; set; } = Array.Empty<ClashRecord>();
    public bool IsGroup { get; set; }
    public string Problem { get; set; }

    /// <summary>The clashes that share the name, when it fits more than one clash or group; else null.</summary>
    public IReadOnlyList<ClashRecord> Candidates { get; set; }
}

/// <summary>
/// Finds the clash or clash group a saved viewpoint was made from, by name. (When the name doesn't
/// say, <see cref="ViewpointLocator"/> goes by the camera.) Viewpoints made from Clash Detective carry the name of
/// the clash or group, often with something added (" - Overview"), and sit in folders named after the
/// test and sometimes the group. A viewpoint has a GUID, but its own, not the clash's. The same names turn up in many
/// tests, so the folder decides which test is meant.
/// </summary>
public sealed class ViewpointMatcher
{
    private readonly List<TestNames> _tests;
    private readonly TestNames _all;

    public ViewpointMatcher(IReadOnlyList<ClashRecord> records)
    {
        _tests = records.GroupBy(r => r.TestGuid).Select(t => new TestNames(t.First().TestName, t)).ToList();
        _all = new TestNames(null, records);
    }

    /// <param name="folders">The folders the viewpoint is in, outermost first.</param>
    public ViewpointMatch Match(string name, IReadOnlyList<string> folders)
    {
        // The innermost folder named after a test says which test to look in.
        for (int i = folders.Count - 1; i >= 0; i--)
        {
            var tests = _tests.Where(t => Key(t.Name) == Key(folders[i])).ToList();
            if (tests.Count == 0) tests = _tests.Where(t => Unnumbered(t.Name) == Unnumbered(folders[i])).ToList();
            if (tests.Count == 1) return tests[0].Find(name, folders);
        }
        return _all.Find(name, folders);
    }

    /// <summary>The names in one test (or in all of them together).</summary>
    private sealed class TestNames
    {
        public string Name { get; }
        private readonly Dictionary<string, List<ClashRecord>> _clashes;
        private readonly Dictionary<string, List<List<ClashRecord>>> _groups, _groupsUnnumbered;

        public TestNames(string name, IEnumerable<ClashRecord> records)
        {
            Name = name;
            var list = records.ToList();
            var groups = list.Where(r => r.GroupName != null).GroupBy(r => (r.TestGuid, r.GroupGuid)).Select(g => g.ToList()).ToList();
            _clashes = list.GroupBy(r => Key(r.ClashName)).ToDictionary(g => g.Key, g => g.ToList());
            _groups = groups.GroupBy(g => Key(g[0].GroupName)).ToDictionary(g => g.Key, g => g.ToList());
            _groupsUnnumbered = groups.GroupBy(g => Unnumbered(g[0].GroupName)).ToDictionary(g => g.Key, g => g.ToList());
        }

        public ViewpointMatch Find(string name, IReadOnlyList<string> folders)
        {
            if (Key(name).Length == 0) return ViewpointMatch.None;

            // "0001 - Level 3 | E-7 - Overview" is a view of "0001 - Level 3 | E-7".
            string plain = WithoutSuffix(name);
            return Group(_groups, Key(name)) ?? Clash(name, folders)
                ?? Group(_groups, Key(plain)) ?? Clash(plain, folders)
                // Renumbered since the viewpoint was made: "004 - Level 1 | E-8" is now "007 - Level 1 | E-8".
                ?? Group(_groupsUnnumbered, Unnumbered(name)) ?? Group(_groupsUnnumbered, Unnumbered(plain))
                ?? GroupFolder(folders) ?? ViewpointMatch.None;
        }

        /// <summary>A viewpoint with any other name, in a folder named after a group.</summary>
        private ViewpointMatch GroupFolder(IReadOnlyList<string> folders)
            => folders.Reverse().Select(f => Group(_groups, Key(f)) ?? Group(_groupsUnnumbered, Unnumbered(f)))
                .FirstOrDefault(m => m != null);

        private ViewpointMatch Clash(string name, IReadOnlyList<string> folders)
        {
            if (!_clashes.TryGetValue(Key(name), out var clashes)) return null;
            if (clashes.Count > 1)
            {
                // The viewpoint's folder can also name the clash's group.
                var inFolder = clashes.Where(c => c.GroupName != null && folders.Any(f => Key(f) == Key(c.GroupName))).ToList();
                if (inFolder.Count == 1) clashes = inFolder;
            }
            return clashes.Count == 1
                ? new ViewpointMatch { Clashes = clashes }
                : new ViewpointMatch { Problem = $"{clashes.Count} clashes share this name", Candidates = clashes };
        }

        private static ViewpointMatch Group(Dictionary<string, List<List<ClashRecord>>> byName, string key)
            => !byName.TryGetValue(key, out var groups) ? null
            : groups.Count == 1 ? new ViewpointMatch { Clashes = groups[0], IsGroup = true }
            : new ViewpointMatch { Problem = $"{groups.Count} groups share this name", Candidates = groups.SelectMany(g => g).ToList() };
    }

    /// <summary>Upper/lower case and spacing don't count.</summary>
    private static string Key(string s) => Regex.Replace(s ?? string.Empty, @"\s+", " ").Trim().ToUpperInvariant();

    /// <summary>The name without what a tool added at the end, such as " - Overview".</summary>
    private static string WithoutSuffix(string s)
    {
        int at = s.LastIndexOf(" - ", StringComparison.Ordinal);
        return at > 0 ? s.Substring(0, at) : s;
    }

    private static string Unnumbered(string s) => GroupPlanner.TrySplitNumber(s, out _, out var rest) ? Key(rest) : Key(s);
}
