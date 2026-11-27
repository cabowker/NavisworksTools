using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;

namespace NavisworksClashGrouping.Grouping;

/// <summary>A property found on the clashing elements, with how useful it is for grouping.</summary>
public sealed class PropertyChoice
{
    public string Category { get; set; }
    public string Property { get; set; }

    /// <summary>Share of sampled clashes whose Item 1 / Item 2 has a value (0–1).</summary>
    public double Coverage1 { get; set; }
    public double Coverage2 { get; set; }

    public int DistinctValues { get; set; }
    public string Examples { get; set; }

    public string Display => $"{Category} › {Property}";
    public string CoverageText => $"Item 1 {Coverage1:P0} · Item 2 {Coverage2:P0} · {DistinctValues} value(s)";
    public ItemSide BestSide => Coverage2 > Coverage1 ? ItemSide.Item2 : ItemSide.Item1;
}

/// <summary>
/// Samples the elements in the selected tests' clashes and lists the properties they
/// actually carry, so nobody has to know or type "Element › System Name".
/// </summary>
public static class PropertyCatalog
{
    private static readonly HashSet<string> SkipCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "Geometry", "Transform", "Autodesk Material", "Revit Material", "Material", "Clash",
    };

    /// <summary>
    /// Lists the properties on the clashing elements. Fast because it reads each distinct
    /// element once (one pipe can sit in dozens of clashes), samples at most
    /// <paramref name="maxElements"/> elements per side, and remembers the result for
    /// these tests until the tests change.
    /// </summary>
    public static List<PropertyChoice> Scan(GroupingContext ctx, IEnumerable<ClashTest> tests, int maxElements = 120)
    {
        var testList = tests.ToList();
        string cacheKey = string.Join(",", testList.Select(t => t.Guid.ToString()).OrderBy(g => g));
        if (ctx.CatalogCache.TryGetValue(cacheKey, out var cached)) return cached;

        // Spread a clash sample across the whole list, then keep the distinct elements on each side.
        var clashes = Spread(testList.SelectMany(GroupPlanner.AllResults).ToList(), maxElements * 4);
        var side1 = new List<ModelItem>();
        var side2 = new List<ModelItem>();
        var seen1 = new HashSet<ModelItem>();
        var seen2 = new HashSet<ModelItem>();
        foreach (var r in clashes)
        {
            var o1 = ctx.ElementOwner(r.Item1);
            var o2 = ctx.ElementOwner(r.Item2);
            if (o1 != null && seen1.Add(o1)) side1.Add(o1);
            if (o2 != null && seen2.Add(o2)) side2.Add(o2);
        }
        side1 = Spread(side1, maxElements);
        side2 = Spread(side2, maxElements);
        if (side1.Count == 0 && side2.Count == 0) return new List<PropertyChoice>();

        // An element on both sides is read only once.
        var read = new Dictionary<ModelItem, List<KeyValuePair<(string, string), string>>>();
        var stats = new Dictionary<(string, string), Stat>();
        void Count(ModelItem owner, bool first)
        {
            if (!read.TryGetValue(owner, out var props)) read[owner] = props = ReadProperties(owner);
            foreach (var kv in props)
            {
                if (!stats.TryGetValue(kv.Key, out var s)) stats[kv.Key] = s = new Stat();
                if (first) s.Hits1++; else s.Hits2++;
                if (s.Values.Count < 200) s.Values.Add(kv.Value);
            }
        }
        foreach (var o in side1) Count(o, true);
        foreach (var o in side2) Count(o, false);

        double n1 = Math.Max(1, side1.Count), n2 = Math.Max(1, side2.Count);
        double n = Math.Max(side1.Count, side2.Count);
        var result = stats
            .Select(kv => new PropertyChoice
            {
                Category = kv.Key.Item1,
                Property = kv.Key.Item2,
                Coverage1 = kv.Value.Hits1 / n1,
                Coverage2 = kv.Value.Hits2 / n2,
                DistinctValues = kv.Value.Values.Count,
                Examples = string.Join(", ", kv.Value.Values.Take(3)),
            })
            // Useless for grouping: one value everywhere, or a different value on nearly every element (IDs, GUIDs).
            .Where(c => c.DistinctValues > 1 && c.DistinctValues <= Math.Max(3, n * 0.5))
            .OrderByDescending(c => Math.Max(c.Coverage1, c.Coverage2))
            .ThenBy(c => c.DistinctValues)
            .ToList();

        ctx.CatalogCache[cacheKey] = result;
        return result;
    }

    private static List<KeyValuePair<(string, string), string>> ReadProperties(ModelItem owner)
    {
        var list = new List<KeyValuePair<(string, string), string>>();
        var seen = new HashSet<(string, string)>();
        foreach (var cat in owner.PropertyCategories)
        {
            string cn = cat.DisplayName;
            if (string.IsNullOrWhiteSpace(cn) || SkipCategories.Contains(cn)) continue;
            foreach (var p in cat.Properties)
            {
                string pn = p.DisplayName;
                if (string.IsNullOrWhiteSpace(pn)) continue;
                string v;
                try { v = p.Value?.IsNone == false ? p.Value.ToDisplayString()?.Trim() : null; }
                catch { v = null; }
                if (string.IsNullOrEmpty(v)) continue;
                var key = (cn, pn);
                if (seen.Add(key)) list.Add(new KeyValuePair<(string, string), string>(key, v));
            }
        }
        return list;
    }

    /// <summary>Up to <paramref name="max"/> items spread evenly across the list.</summary>
    private static List<T> Spread<T>(List<T> items, int max)
    {
        if (items.Count <= max) return items;
        double step = items.Count / (double)max;
        return Enumerable.Range(0, max).Select(i => items[(int)(i * step)]).ToList();
    }

    private sealed class Stat
    {
        public int Hits1, Hits2;
        public HashSet<string> Values { get; } = new(StringComparer.Ordinal);
    }
}
