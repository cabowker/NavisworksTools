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

    public static List<PropertyChoice> Scan(GroupingContext ctx, IEnumerable<ClashTest> tests, int maxClashes = 400)
    {
        var sample = tests.SelectMany(GroupPlanner.AllResults).ToList();
        if (sample.Count > maxClashes)
        {
            // Spread the sample across the whole list rather than taking the first N.
            double step = sample.Count / (double)maxClashes;
            sample = Enumerable.Range(0, maxClashes).Select(i => sample[(int)(i * step)]).ToList();
        }
        if (sample.Count == 0) return new List<PropertyChoice>();

        var stats = new Dictionary<(string, string), Stat>();
        void Read(ModelItem item, bool first)
        {
            if (item == null) return;
            var owner = ctx.ElementOwner(item);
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
                    if (!seen.Add(key)) continue;
                    if (!stats.TryGetValue(key, out var s)) stats[key] = s = new Stat();
                    if (first) s.Hits1++; else s.Hits2++;
                    if (s.Values.Count < 200) s.Values.Add(v);
                }
            }
        }

        foreach (var r in sample)
        {
            Read(r.Item1, true);
            Read(r.Item2, false);
        }

        double n = sample.Count;
        return stats
            .Select(kv => new PropertyChoice
            {
                Category = kv.Key.Item1,
                Property = kv.Key.Item2,
                Coverage1 = kv.Value.Hits1 / n,
                Coverage2 = kv.Value.Hits2 / n,
                DistinctValues = kv.Value.Values.Count,
                Examples = string.Join(", ", kv.Value.Values.Take(3)),
            })
            // Useless for grouping: one value everywhere, or a different value on nearly every element (IDs, GUIDs).
            .Where(c => c.DistinctValues > 1 && c.DistinctValues <= Math.Max(3, n * 0.5))
            .OrderByDescending(c => Math.Max(c.Coverage1, c.Coverage2))
            .ThenBy(c => c.DistinctValues)
            .ToList();
    }

    private sealed class Stat
    {
        public int Hits1, Hits2;
        public HashSet<string> Values { get; } = new(StringComparer.Ordinal);
    }
}
