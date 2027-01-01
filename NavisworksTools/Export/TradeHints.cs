using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace NavisworksClashGrouping.Export;

/// <summary>
/// Which clash tests a viewpoint is likely about, going by the trades in the names. "Pressure vs
/// duct, resolve this" is about the test "06 - 02 Pressure vs 02 Duct". Tests against architecture or
/// structure come second, unless the viewpoint's name mentions them: their clashes are
/// everywhere, so one is nearly always close to the center of a view.
/// </summary>
public sealed class TradeHints
{
    /// <summary>
    /// Added to a clash's score (1 = half the height of the view) when its test isn't trade against
    /// trade; or when it is, and the viewpoint's name mentions a wall or other structure.
    /// </summary>
    private const double BuildingPenalty = 0.6;

    /// <summary>Added when the test has none of the trades in the viewpoint's name.</summary>
    private const double WrongTradePenalty = 2;

    private static readonly Regex Versus = new(@"\b(?:vs?|versus)\b\.?", RegexOptions.IgnoreCase);
    private static readonly Regex Building = new(
        @"\bA\s*(?:&|\+|/|and)\s*S\b|\b(?:arch\w*|struct\w*|walls?|ceilings?|slabs?|beams?|columns?|joists?|concrete|steel)\b",
        RegexOptions.IgnoreCase);

    private static readonly HashSet<string> Ignored = new(StringComparer.Ordinal)
    {
        "all", "and", "the", "of", "at", "to", "in", "on", "vs", "versus", "new", "old", "test", "tests",
        "clash", "clashes", "level", "levels", "lvl", "floor", "roof", "area", "zone", "this", "can", "dn", "up",
    };

    private static readonly Dictionary<string, string> Short = new(StringComparer.Ordinal)
    {
        ["dt"] = "duct", ["hvac"] = "duct", ["san"] = "waste", ["sanitary"] = "waste",
    };

    private sealed class Test
    {
        public List<HashSet<string>> Sides;
        public bool IsBuilding;
    }

    private readonly Dictionary<string, Test> _tests = new();
    private readonly HashSet<string> _trades;

    public TradeHints(IEnumerable<string> testNames)
    {
        foreach (var name in testNames.Select(n => n ?? string.Empty).Distinct())
            _tests[name] = new Test
            {
                Sides = Versus.Split(name).Select(side => new HashSet<string>(Words(Building.Replace(side, " ")))).ToList(),
                IsBuilding = Building.IsMatch(name),
            };
        _trades = new HashSet<string>(_tests.Values.SelectMany(t => t.Sides).SelectMany(s => s));
    }

    /// <summary>What one viewpoint's name says.</summary>
    public Hint Read(string viewpointName)
    {
        var found = new HashSet<string>();
        foreach (var word in Words(viewpointName))
        {
            string full = Short.TryGetValue(word, out var s) && _trades.Contains(s) ? s : word;
            var trade = _trades.Contains(full) ? full
                : _trades.FirstOrDefault(t => Math.Min(t.Length, full.Length) >= 4
                    && (t.StartsWith(full, StringComparison.Ordinal) || full.StartsWith(t, StringComparison.Ordinal)));
            if (trade != null) found.Add(trade);
        }
        return new Hint(this, found, Building.IsMatch(viewpointName ?? string.Empty));
    }

    private static IEnumerable<string> Words(string s)
        => Regex.Split((s ?? string.Empty).ToLowerInvariant(), "[^a-z]+").Where(w => w.Length >= 2 && !Ignored.Contains(w));

    public sealed class Hint
    {
        private readonly TradeHints _all;
        private readonly bool _building;

        /// <summary>The trades named, in the tests' own words.</summary>
        public HashSet<string> Trades { get; }

        internal Hint(TradeHints all, HashSet<string> trades, bool building)
        {
            _all = all;
            Trades = trades;
            _building = building;
        }

        /// <summary>True when the test has every trade named, two of them on opposite sides. Also true when none is named.</summary>
        public bool Fits(string testName) => Share(testName) >= 1;

        /// <summary>How much to hold against a clash of this test: 0 for a likely one.</summary>
        public double Penalty(string testName)
            => WrongTradePenalty * (1 - Share(testName))
               + (_all._tests.TryGetValue(testName ?? string.Empty, out var t) && t.IsBuilding != _building ? BuildingPenalty : 0);

        private double Share(string testName)
        {
            if (Trades.Count == 0) return 1;
            if (!_all._tests.TryGetValue(testName ?? string.Empty, out var t)) return 0;
            int has = Trades.Count(x => t.Sides.Any(s => s.Contains(x)));
            bool oneSide = has > 1 && t.Sides.Count(s => s.Overlaps(Trades)) < 2;
            return (oneSide ? 1 : has) / (double)Trades.Count;
        }
    }
}
