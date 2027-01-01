using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;

namespace NavisworksClashGrouping.Grouping;

/// <summary>
/// A rule names a group for each clash in a set. Rules see the whole set at once so
/// clustering rules (proximity, shared element) can relate clashes to each other.
/// When rules are stacked, each lower rule runs separately inside every group the
/// rule above produced.
/// </summary>
public abstract class GroupingRule
{
    /// <summary>Returns one group name per clash, in the same order.</summary>
    public abstract string[] Assign(IReadOnlyList<ClashInfo> clashes, GroupingContext ctx);

    /// <summary>
    /// Looks up what <see cref="Assign"/> needs about one clash, ahead of time. That is the slow part,
    /// so doing it clash by clash lets a progress window keep up.
    /// </summary>
    public virtual void Prepare(ClashInfo clash, GroupingContext ctx) { }

    /// <param name="gridAbove">A Grid rule runs earlier in the stack, so clusters shouldn't be named after grids again.</param>
    public static GroupingRule Create(RuleDefinition d, bool gridAbove = false) => d.Kind switch
    {
        RuleKind.Level => new PerClashRule((c, ctx) => ctx.LevelName(c.Center)),
        RuleKind.NearestGrid => new PerClashRule((c, ctx) => ctx.GridName(c.Center)),
        RuleKind.Room => new PerClashRule((c, ctx) => ctx.RoomName(c.Center)),
        RuleKind.ModelPair => new PerClashRule((c, _) =>
            $"{GroupingContext.ModelFileName(c.Item1)} × {GroupingContext.ModelFileName(c.Item2)}"),
        RuleKind.Property => new PropertyRule(d.Side, d.Category, d.PropertyName),
        RuleKind.SharedElement => new SharedElementRule(d.Side),
        RuleKind.Proximity => new ProximityRule(d.Distance, d.Unit, nameByGrid: !gridAbove),
        RuleKind.Zone => new ZoneRule(d.Distance, d.Unit),
        _ => throw new ArgumentOutOfRangeException(nameof(d), d.Kind, "Unknown rule kind"),
    };
}

/// <summary>Rules whose answer depends only on the clash itself.</summary>
internal sealed class PerClashRule : GroupingRule
{
    private readonly Func<ClashInfo, GroupingContext, string> _name;
    private readonly Dictionary<ClashInfo, string> _known = new();
    public PerClashRule(Func<ClashInfo, GroupingContext, string> name) => _name = name;

    public override string[] Assign(IReadOnlyList<ClashInfo> clashes, GroupingContext ctx)
        => clashes.Select(c => _known.TryGetValue(c, out var name) ? name : _name(c, ctx)).ToArray();

    public override void Prepare(ClashInfo clash, GroupingContext ctx) => _known[clash] = _name(clash, ctx);
}

internal sealed class PropertyRule : GroupingRule
{
    private readonly ItemSide _side;
    private readonly string _category, _property;

    public PropertyRule(ItemSide side, string category, string property)
    {
        _side = side;
        _category = (category ?? string.Empty).Trim();
        _property = (property ?? string.Empty).Trim();
    }

    // The context remembers each property it has read.
    public override void Prepare(ClashInfo clash, GroupingContext ctx)
    {
        if (_side != ItemSide.Item2) ctx.FindProperty(clash.Item1, _category, _property);
        if (_side is ItemSide.Item2 or ItemSide.Pair) ctx.FindProperty(clash.Item2, _category, _property);
    }

    public override string[] Assign(IReadOnlyList<ClashInfo> clashes, GroupingContext ctx)
    {
        string missing = $"(no {_property})";
        string Read(ModelItem item) => ctx.FindProperty(item, _category, _property) ?? missing;

        return clashes.Select(c => _side switch
        {
            ItemSide.Item2 => Read(c.Item2),
            ItemSide.Pair => $"{Read(c.Item1)} × {Read(c.Item2)}",
            _ => Read(c.Item1),
        }).ToArray();
    }
}

/// <summary>
/// Sherlock-style "one element, all its clashes": repeatedly take the element that
/// still has the most ungrouped clashes and give it a group. This avoids the chain
/// effect of transitive flood-fill, where one long beam drags every clash into a
/// single giant group.
/// </summary>
internal sealed class SharedElementRule : GroupingRule
{
    private readonly ItemSide _side;
    public SharedElementRule(ItemSide side) => _side = side;

    // The context remembers each element's owner and key.
    public override void Prepare(ClashInfo clash, GroupingContext ctx)
    {
        if (_side != ItemSide.Item2 && clash.Item1 != null) ctx.ItemKey(ctx.ElementOwner(clash.Item1));
        if (_side != ItemSide.Item1 && clash.Item2 != null) ctx.ItemKey(ctx.ElementOwner(clash.Item2));
    }

    public override string[] Assign(IReadOnlyList<ClashInfo> clashes, GroupingContext ctx)
    {
        bool use1 = _side != ItemSide.Item2;
        bool use2 = _side != ItemSide.Item1;

        // element key -> clash indices; owner items so a multi-part element counts once
        var byElement = new Dictionary<string, List<int>>();
        var labelItem = new Dictionary<string, ModelItem>();
        void Register(ModelItem item, int i)
        {
            if (item == null) return;
            var owner = ctx.ElementOwner(item);
            var key = ctx.ItemKey(owner);
            if (!byElement.TryGetValue(key, out var list))
            {
                byElement[key] = list = new List<int>();
                labelItem[key] = owner;
            }
            list.Add(i);
        }

        for (int i = 0; i < clashes.Count; i++)
        {
            if (use1) Register(clashes[i].Item1, i);
            if (use2) Register(clashes[i].Item2, i);
        }

        var names = new string[clashes.Count];
        var usedLabels = new Dictionary<string, int>(StringComparer.Ordinal);
        int remaining = clashes.Count;
        while (remaining > 0)
        {
            string bestKey = null;
            int bestCount = 0;
            foreach (var kv in byElement)
            {
                int n = kv.Value.Count(i => names[i] == null);
                if (n > bestCount) { bestCount = n; bestKey = kv.Key; }
            }
            if (bestKey == null) break;

            // Two different elements can share a label (no Element ID); keep them apart.
            string label = ctx.ItemLabel(labelItem[bestKey]);
            usedLabels.TryGetValue(label, out int seen);
            usedLabels[label] = ++seen;
            if (seen > 1) label = $"{label} ({seen})";

            foreach (int i in byElement[bestKey])
            {
                if (names[i] != null) continue;
                names[i] = label;
                remaining--;
            }
            byElement.Remove(bestKey);
        }

        for (int i = 0; i < names.Length; i++) names[i] ??= "Unknown element";
        return names;
    }
}

/// <summary>
/// Clusters clashes whose bounding boxes are within a gap of each other, transitively.
/// Uses a spatial hash + union-find, so it scales to thousands of clashes.
/// Each cluster is named after the grid intersection nearest its centre when a grid
/// is active.
/// </summary>
internal sealed class ProximityRule : GroupingRule
{
    private readonly double _distance;
    private readonly LengthUnit _unit;

    private readonly bool _nameByGrid;

    public ProximityRule(double distance, LengthUnit unit, bool nameByGrid = true)
    {
        _nameByGrid = nameByGrid;
        _distance = Math.Max(0, distance);
        _unit = unit;
    }

    public override string[] Assign(IReadOnlyList<ClashInfo> clashes, GroupingContext ctx)
    {
        int n = clashes.Count;
        double gap = ctx.ToModelUnits(_distance, _unit);
        double half = gap / 2.0;

        var boxes = new BoundingBox3D[n];
        double meanExtent = 0;
        for (int i = 0; i < n; i++)
        {
            var b = clashes[i].Box;
            boxes[i] = new BoundingBox3D(
                new Point3D(b.Min.X - half, b.Min.Y - half, b.Min.Z - half),
                new Point3D(b.Max.X + half, b.Max.Y + half, b.Max.Z + half));
            var s = boxes[i].Size;
            meanExtent += Math.Max(s.X, Math.Max(s.Y, s.Z));
        }
        meanExtent /= Math.Max(1, n);
        double cell = Math.Max(meanExtent, 1e-6);

        var uf = new UnionFind(n);
        var hash = new Dictionary<(long, long, long), List<int>>();
        for (int i = 0; i < n; i++)
        {
            var b = boxes[i];
            long x0 = (long)Math.Floor(b.Min.X / cell), x1 = (long)Math.Floor(b.Max.X / cell);
            long y0 = (long)Math.Floor(b.Min.Y / cell), y1 = (long)Math.Floor(b.Max.Y / cell);
            long z0 = (long)Math.Floor(b.Min.Z / cell), z1 = (long)Math.Floor(b.Max.Z / cell);
            for (long x = x0; x <= x1; x++)
            for (long y = y0; y <= y1; y++)
            for (long z = z0; z <= z1; z++)
            {
                var k = (x, y, z);
                if (!hash.TryGetValue(k, out var bucket)) hash[k] = bucket = new List<int>();
                foreach (int j in bucket)
                    if (uf.Find(i) != uf.Find(j) && Overlap(b, boxes[j])) uf.Union(i, j);
                bucket.Add(i);
            }
        }

        // Name clusters, largest first so "Cluster near C-4" goes to the biggest one.
        var clusters = Enumerable.Range(0, n).GroupBy(uf.Find)
            .OrderByDescending(g => g.Count()).ToList();
        var names = new string[n];
        var used = new Dictionary<string, int>();
        int seq = 0;
        foreach (var cluster in clusters)
        {
            seq++;
            string baseName;
            if (_nameByGrid && ctx.Grid != null)
            {
                double cx = 0, cy = 0, cz = 0;
                foreach (int i in cluster) { cx += clashes[i].Center.X; cy += clashes[i].Center.Y; cz += clashes[i].Center.Z; }
                int c = cluster.Count();
                baseName = "Near " + ctx.GridName(new Point3D(cx / c, cy / c, cz / c));
            }
            else
            {
                baseName = $"Cluster {seq}";
            }

            used.TryGetValue(baseName, out int dup);
            used[baseName] = ++dup;
            string name = dup == 1 ? baseName : $"{baseName} ({dup})";
            foreach (int i in cluster) names[i] = name;
        }
        return names;
    }

    private static bool Overlap(BoundingBox3D a, BoundingBox3D b) =>
        a.Min.X <= b.Max.X && a.Max.X >= b.Min.X &&
        a.Min.Y <= b.Max.Y && a.Max.Y >= b.Min.Y &&
        a.Min.Z <= b.Max.Z && a.Max.Z >= b.Min.Z;

    private sealed class UnionFind
    {
        private readonly int[] _p;
        public UnionFind(int n) { _p = Enumerable.Range(0, n).ToArray(); }
        public int Find(int x) { while (_p[x] != x) x = _p[x] = _p[_p[x]]; return x; }
        public void Union(int a, int b) { a = Find(a); b = Find(b); if (a != b) _p[Math.Max(a, b)] = Math.Min(a, b); }
    }
}

/// <summary>Fixed 3-D cells (the old "By Intersection" mode).</summary>
internal sealed class ZoneRule : GroupingRule
{
    private readonly double _size;
    private readonly LengthUnit _unit;

    public ZoneRule(double size, LengthUnit unit)
    {
        _size = size;
        _unit = unit;
    }

    public override string[] Assign(IReadOnlyList<ClashInfo> clashes, GroupingContext ctx)
    {
        double cell = Math.Max(ctx.ToModelUnits(_size, _unit), 1e-6);
        return clashes.Select(c =>
            $"Zone [{(long)Math.Floor(c.Center.X / cell)},{(long)Math.Floor(c.Center.Y / cell)},{(long)Math.Floor(c.Center.Z / cell)}]")
            .ToArray();
    }
}
