using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;

namespace NavisworksClashGrouping.Export;

/// <summary>A clash, or a whole group, that a viewpoint shows.</summary>
public sealed class SeenItem
{
    public string Name { get; set; }
    public bool IsGroup { get; set; }
    public IReadOnlyList<ClashRecord> Clashes { get; set; }
}

/// <summary>
/// Finds the clashes a saved viewpoint shows when its name doesn't say: those nearest to the center
/// of its view. Clashes whose elements the viewpoint hides, or that its section planes
/// cut away, are passed over. The result is a good guess, not a certainty, so the next
/// nearest ones are returned too for the user to pick from.
/// </summary>
public sealed class ViewpointLocator
{
    /// <summary>The best match and the alternatives listed under it.</summary>
    private const int MaxItems = 11;

    /// <summary>Checking for hidden elements is slow, so only the nearest clashes are checked.</summary>
    private const int MaxChecked = 500;

    private readonly Dictionary<(Guid, Guid), List<ClashRecord>> _groups;

    public ViewpointLocator(IReadOnlyList<ClashRecord> records)
        => _groups = records.Where(r => r.GroupName != null)
            .GroupBy(r => (r.TestGuid, r.GroupGuid)).ToDictionary(g => g.Key, g => g.ToList());

    /// <param name="among">The clashes to choose from.</param>
    /// <param name="about">What was found, for the log.</param>
    /// <returns>Best first; empty when no clash is in view.</returns>
    public List<SeenItem> Find(SavedViewpoint saved, IReadOnlyList<ClashRecord> among, out string about)
    {
        var items = new List<SeenItem>();
        try
        {
            var view = saved.Viewpoint;
            var camera = Camera(view);
            var inView = camera.InView(among.Select(r => r.Center).ToList());

            var hidden = inView.Count > 0 ? Hidden(saved) : null;
            var clip = Clip(view);
            var ranked = new List<(ClashRecord Clash, double Score)>();
            int passedOver = 0;
            foreach (var (index, score) in inView.Take(MaxChecked))
            {
                var r = among[index];
                int hiddenSides = hidden == null ? 0 : (IsHidden(r.Item1, hidden) ? 1 : 0) + (IsHidden(r.Item2, hidden) ? 1 : 0);
                if (hiddenSides == 2 || (clip != null && clip(r.Center))) { passedOver++; continue; }
                ranked.Add((r, score + hiddenSides));
            }

            var seenGroups = new HashSet<(Guid, Guid)>();
            foreach (var (r, _) in ranked.OrderBy(x => x.Score))
            {
                if (items.Count == MaxItems) break;
                if (r.GroupName == null)
                    items.Add(new SeenItem { Name = r.ClashName, Clashes = new[] { r } });
                else if (seenGroups.Add((r.TestGuid, r.GroupGuid)))
                    items.Add(new SeenItem { Name = r.GroupName, IsGroup = true, Clashes = _groups[(r.TestGuid, r.GroupGuid)] });
            }

            about = $"{inView.Count} clashes in view, {passedOver} hidden or cut away"
                + (ranked.Count > 0 ? $", best score {ranked.Min(x => x.Score):0.###}" : string.Empty)
                + $"; {(camera.Perspective ? "perspective" : "orthographic")}, orbit distance {camera.Focal?.ToString("0.#") ?? "none"}"
                + $", hides items: {hidden != null}, sectioned: {clip != null}, colors: {saved.ContainsAppearanceOverrides}";
        }
        catch (Exception ex)
        {
            Logger.Error("Finding the clashes in a viewpoint failed.", ex);
            about = "could not be read";
        }
        return items;
    }

    private static ViewCamera Camera(Viewpoint v)
    {
        var p = v.Position;
        var q = v.Rotation;
        return new ViewCamera
        {
            Position = new[] { p.X, p.Y, p.Z },
            Rotation = new[] { q.A, q.B, q.C, q.D },
            Perspective = v.Projection == ViewpointProjection.Perspective,
            HeightField = v.HeightField,
            Aspect = v.AspectRatio,
            Focal = v.HasFocalDistance ? v.FocalDistance : null,
        };
    }

    // ── Hidden elements ──────────────────────────────────────────────────

    /// <summary>The items the viewpoint hides; null when it doesn't record any.</summary>
    private static HashSet<ModelItem> Hidden(SavedViewpoint saved)
    {
        if (!saved.ContainsVisibilityOverrides) return null;
        var items = saved.GetVisibilityOverrides()?.Hidden;
        return items == null || items.Count == 0 ? null : new HashSet<ModelItem>(items);
    }

    private static bool IsHidden(ModelItem item, HashSet<ModelItem> hidden)
        => item != null && item.AncestorsAndSelf.Any(hidden.Contains);

    // ── Section planes ───────────────────────────────────────────────────

#if NAVIS_2024
    /// <summary>The 2024 API doesn't give a viewpoint's section planes, so they are ignored.</summary>
    private static Func<double[], bool> Clip(Viewpoint view) => null;
#else
    /// <summary>Says whether the viewpoint's section cuts a point away; null when it isn't sectioned.</summary>
    private static Func<double[], bool> Clip(Viewpoint view)
    {
        var planes = view.ClipPlanes;
        if (planes == null || !planes.Enabled || ClipsMeans.Value is not { } cutAway) return null;
        return c => planes.Clips(new Point3D(c[0], c[1], c[2])) == cutAway;
    }

    /// <summary>
    /// What ClipPlaneSet.Clips returns for a point that is cut away. The API help doesn't say, so
    /// this asks about a known box once. Null (sections are then ignored) if the answer isn't clear.
    /// </summary>
    private static readonly Lazy<bool?> ClipsMeans = new(() =>
    {
        try
        {
            var set = new ClipPlaneSet { Mode = ClipPlaneSetMode.Box, Enabled = true };
            set.Box = new BoundingBox3D(new Point3D(-1, -1, -1), new Point3D(1, 1, 1));
            bool inside = set.Clips(new Point3D(0, 0, 0)), outside = set.Clips(new Point3D(50, 50, 50));
            Logger.Info($"Export Clashes: section check: inside {inside}, outside {outside}.");
            return inside == outside ? null : outside;
        }
        catch (Exception ex)
        {
            Logger.Error("The section check failed; sections are ignored.", ex);
            return null;
        }
    });
#endif
}
