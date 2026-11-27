using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;

namespace NavisworksClashGrouping.Grouping;

/// <summary>A clash result plus the values the rules need, read once.</summary>
public sealed class ClashInfo
{
    public ClashResult Result { get; }
    public Point3D Center { get; }
    public BoundingBox3D Box { get; }
    public ModelItem Item1 { get; }
    public ModelItem Item2 { get; }

    public ClashInfo(ClashResult result)
    {
        Result = result;
        Center = result.Center;
        Item1 = result.Item1;
        Item2 = result.Item2;

        var bb = result.BoundingBox;
        if (bb == null || bb.IsEmpty)
        {
            const double h = 0.01;
            bb = new BoundingBox3D(new Point3D(Center.X - h, Center.Y - h, Center.Z - h),
                                   new Point3D(Center.X + h, Center.Y + h, Center.Z + h));
        }
        Box = bb;
    }
}

/// <summary>
/// Per-run shared state: document, unit scale, grid system and caches so each rule
/// reads model data (properties, rooms, item keys) at most once.
/// </summary>
public sealed class GroupingContext
{
    public Document Document { get; }
    public GridSystem Grid { get; }
    public Action<string> Progress { get; }

    private readonly Dictionary<ModelItem, string> _keyCache = new();
    private readonly Dictionary<(ModelItem, string, string), string> _propCache = new();
    private List<RoomInfo> _rooms;
    private List<GridLevel> _levels;

    public GroupingContext(Document doc, Action<string> progress = null)
    {
        Document = doc;
        Progress = progress;
        try { Grid = doc.Grids?.ActiveSystem; } catch { Grid = null; }
    }

    /// <summary>Converts a user distance to the document's model units.</summary>
    public double ToModelUnits(double value, LengthUnit unit)
    {
        var from = unit switch
        {
            LengthUnit.Millimeters => Units.Millimeters,
            LengthUnit.Meters => Units.Meters,
            LengthUnit.Inches => Units.Inches,
            _ => Units.Feet,
        };
        return value * UnitConversion.ScaleFactor(from, Document.Units);
    }

    // ── Item identity ────────────────────────────────────────────────────

    /// <summary>
    /// Stable identity for a model item. Uses the instance GUID when the source format
    /// provides one; otherwise the file name plus the child-index path, which (unlike
    /// display names) cannot collide between two different elements.
    /// </summary>
    public string ItemKey(ModelItem item)
    {
        if (item == null) return null;
        if (_keyCache.TryGetValue(item, out var k)) return k;

        var guid = item.InstanceGuid;
        if (guid != Guid.Empty)
        {
            k = guid.ToString("N");
        }
        else
        {
            var parts = new List<string>();
            var cur = item;
            while (cur.Parent != null)
            {
                parts.Add(IndexInParent(cur).ToString());
                cur = cur.Parent;
            }
            parts.Add(cur.DisplayName ?? "?");
            parts.Reverse();
            k = string.Join("/", parts);
        }

        _keyCache[item] = k;
        return k;
    }

    private static int IndexInParent(ModelItem item)
    {
        int i = 0;
        foreach (var sibling in item.Parent.Children)
        {
            if (sibling.Equals(item)) return i;
            i++;
        }
        return -1;
    }

    /// <summary>A readable name for an element: Revit "Name [Id]" when available.</summary>
    public string ItemLabel(ModelItem item)
    {
        if (item == null) return "Unknown";
        var owner = ElementOwner(item);
        string name = owner.DisplayName;
        if (string.IsNullOrWhiteSpace(name)) name = owner.ClassDisplayName ?? "Unknown";
        var id = FindProperty(owner, "Element ID", "Value", false)
                 ?? FindProperty(owner, "Element", "Id", false);
        return id != null ? $"{name} [{id}]" : name;
    }

    /// <summary>
    /// Clash results usually point at leaf geometry. Revit/IFC properties live on the
    /// first ancestor that is a real element; walk up to it.
    /// </summary>
    public ModelItem ElementOwner(ModelItem item)
    {
        if (item == null) return null;
        if (_ownerCache.TryGetValue(item, out var cached)) return cached;

        var owner = item;
        for (var cur = item; cur != null; cur = cur.Parent)
        {
            if (cur.PropertyCategories.FindCategoryByDisplayName("Element") != null ||
                cur.PropertyCategories.FindCategoryByDisplayName("Element ID") != null ||
                cur.PropertyCategories.FindCategoryByDisplayName("IFC") != null)
            {
                owner = cur;
                break;
            }
        }
        _ownerCache[item] = owner;
        return owner;
    }

    private readonly Dictionary<ModelItem, ModelItem> _ownerCache = new();

    /// <summary>Property lists already scanned, keyed by the set of tests. Cleared with the context.</summary>
    public Dictionary<string, List<PropertyChoice>> CatalogCache { get; } = new();

    // ── Properties ───────────────────────────────────────────────────────

    /// <summary>
    /// Display-string value of Category › Property on the item, searching up through
    /// its ancestors when <paramref name="searchAncestors"/> is true. Null when absent.
    /// </summary>
    public string FindProperty(ModelItem item, string category, string property, bool searchAncestors = true)
    {
        if (item == null) return null;
        var key = (item, category, property);
        if (_propCache.TryGetValue(key, out var cached)) return cached;

        string value = null;
        var cur = item;
        while (cur != null)
        {
            var p = cur.PropertyCategories.FindPropertyByDisplayName(category, property);
            if (p != null)
            {
                value = Clean(p.Value);
                if (!string.IsNullOrWhiteSpace(value)) break;
            }
            if (!searchAncestors) break;
            cur = cur.Parent;
        }

        _propCache[key] = value;
        return value;
    }

    private static string Clean(VariantData v)
    {
        if (v == null || v.IsNone) return null;
        var s = v.ToDisplayString();
        // Display strings for named constants look like "Type:Name"; keep it readable.
        return s?.Trim();
    }

    /// <summary>Source file name of the item (top of its model hierarchy).</summary>
    public static string ModelFileName(ModelItem item)
    {
        if (item == null) return "Unknown";
        var root = item;
        while (root.Parent != null) root = root.Parent;
        var name = root.DisplayName ?? "Unknown";
        int slash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
        return slash >= 0 ? name.Substring(slash + 1) : name;
    }

    // ── Grids ────────────────────────────────────────────────────────────

    /// <summary>
    /// The level whose elevation is at or below the point — the floor the clash is on.
    /// Navisworks' own ClosestIntersection().Level picks the nearest level, which sends
    /// ceiling-plenum clashes to the floor above; this does not.
    /// </summary>
    public string LevelName(Point3D p)
    {
        if (Grid == null) return "No active grid";
        _levels ??= Grid.Levels.OfType<GridLevel>().OrderBy(l => l.Elevation).ToList();
        if (_levels.Count == 0) return "No levels";

        GridLevel best = null;
        foreach (var l in _levels)
        {
            if (l.Elevation <= p.Z + 1e-6) best = l;
            else break;
        }
        return (best ?? _levels[0]).DisplayName ?? "Unnamed level";
    }

    public string GridName(Point3D p)
    {
        if (Grid == null) return "No active grid";
        try
        {
            // Navisworks names intersections "E-8 : T/ Garage Stairs"; the level after the
            // colon repeats the Level rule, so keep only the grid lines.
            var name = Grid.ClosestIntersection(p)?.DisplayName;
            if (string.IsNullOrWhiteSpace(name)) return "Off grid";
            int colon = name.IndexOf(" : ", StringComparison.Ordinal);
            return colon > 0 ? name.Substring(0, colon).Trim() : name.Trim();
        }
        catch
        {
            return "Off grid";
        }
    }

    // ── Rooms ────────────────────────────────────────────────────────────

    private sealed class RoomInfo
    {
        public string Name;
        public BoundingBox3D Box;
        public double Volume;
    }

    public string RoomName(Point3D p)
    {
        _rooms ??= FindRooms();
        if (_rooms.Count == 0) return "No rooms in model";

        // Smallest room box that contains the point (room boxes overlap at corners).
        RoomInfo best = null;
        foreach (var r in _rooms)
        {
            if (p.X < r.Box.Min.X || p.X > r.Box.Max.X ||
                p.Y < r.Box.Min.Y || p.Y > r.Box.Max.Y ||
                p.Z < r.Box.Min.Z || p.Z > r.Box.Max.Z) continue;
            if (best == null || r.Volume < best.Volume) best = r;
        }
        return best?.Name ?? "Outside rooms";
    }

    private List<RoomInfo> FindRooms()
    {
        Progress?.Invoke("Finding rooms and spaces…");
        var list = new List<RoomInfo>();
        foreach (var category in new[] { "Rooms", "Spaces", "MEP Spaces" })
        {
            ModelItemCollection found;
            try
            {
                var s = new Search();
                s.Selection.SelectAll();
                s.Locations = SearchLocations.DescendantsAndSelf;
                s.PruneBelowMatch = true;
                s.SearchConditions.Add(SearchCondition
                    .HasPropertyByDisplayName("Element", "Category")
                    .EqualValue(VariantData.FromDisplayString(category)));
                found = s.FindAll(Document, false);
            }
            catch (Exception ex)
            {
                Logger.Error($"Room search for '{category}' failed.", ex);
                continue;
            }

            foreach (ModelItem item in found)
            {
                var bb = item.BoundingBox(true);
                if (bb == null || bb.IsEmpty) continue;
                var name = FindProperty(item, "Element", "Name", false) ?? item.DisplayName ?? "Room";
                var number = FindProperty(item, "Element", "Number", false);
                var size = bb.Size;
                list.Add(new RoomInfo
                {
                    Name = string.IsNullOrWhiteSpace(number) ? name : $"{number} {name}",
                    Box = bb,
                    Volume = size.X * size.Y * size.Z,
                });
            }
        }
        return list;
    }
}
