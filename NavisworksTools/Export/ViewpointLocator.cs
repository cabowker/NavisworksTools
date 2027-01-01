using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;

namespace NavisworksClashGrouping.Export;

/// <summary>A clash, or the clashes of a group, that a viewpoint shows.</summary>
public sealed class SeenItem
{
    public string Name { get; set; }
    public bool IsGroup { get; set; }

    /// <summary>For a group, only those in view.</summary>
    public IReadOnlyList<ClashRecord> Clashes { get; set; }
}

/// <summary>What a viewpoint shows, best first; empty when no clash is in view.</summary>
public sealed class SeenClashes
{
    public List<SeenItem> Items { get; } = new();

    /// <summary>False when the best match is weak, so the user should check it.</summary>
    public bool IsSure { get; set; }

    /// <summary>How it was decided, for the log.</summary>
    public string About { get; set; }
}

/// <summary>
/// Finds the clashes a saved viewpoint shows when its name isn't that of a clash or group: those
/// nearest to the center of its view, preferring the trades its name mentions and trade against
/// trade over walls and floors (<see cref="TradeHints"/>). Clashes whose elements the viewpoint
/// hides, or that its section planes cut away, are passed over. The result is a good guess, not a
/// certainty, so the next best ones are returned too for the user to pick from.
/// </summary>
public sealed class ViewpointLocator
{
    /// <summary>The best match and the alternatives listed under it.</summary>
    private const int MaxItems = 11;

    /// <summary>Checking for hidden elements is slow, so only the best clashes are checked.</summary>
    private const int MaxChecked = 500;

    /// <summary>A match further from the center than this is not sure. 1 is half the height of the view.</summary>
    private const double SureWithin = 0.5;

    /// <summary>With more than this many clashes or groups about as good as the best, it is not sure (an overview, say).</summary>
    private const int MaxRivals = 10;

    private readonly Dictionary<(Guid, Guid), int> _groupSizes;
    private readonly TradeHints _hints;

    public ViewpointLocator(IReadOnlyList<ClashRecord> records)
    {
        _groupSizes = records.Where(r => r.GroupName != null)
            .GroupBy(r => (r.TestGuid, r.GroupGuid)).ToDictionary(g => g.Key, g => g.Count());
        _hints = new TradeHints(records.Select(r => r.TestName));
    }

    /// <param name="among">The clashes to choose from.</param>
    public SeenClashes Find(SavedViewpoint saved, IReadOnlyList<ClashRecord> among)
    {
        var result = new SeenClashes();
        try
        {
            var view = saved.Viewpoint;
            var camera = Camera(view);
            var hint = _hints.Read(saved.DisplayName);
            var penalties = among.Select(r => r.TestName).Distinct().ToDictionary(t => t ?? string.Empty, hint.Penalty);
            var inView = camera.InView(among.Select(r => r.Center).ToList())
                .Select(x => (Clash: among[x.Index], x.Score, Total: x.Score + penalties[among[x.Index].TestName ?? string.Empty]))
                .OrderBy(x => x.Total).ToList();

            var hidden = inView.Count > 0 ? Hidden(saved) : null;
            var clip = Clip(view);
            int HiddenSides(ClashRecord r)
                => hidden == null ? 0 : (IsHidden(r.Item1, hidden) ? 1 : 0) + (IsHidden(r.Item2, hidden) ? 1 : 0);
            bool Shows(ClashRecord r) => HiddenSides(r) < 2 && (clip == null || !clip(r.Center));

            var ranked = new List<(ClashRecord Clash, double Score, double Total)>();
            int passedOver = 0;
            foreach (var x in inView.Take(MaxChecked))
            {
                if (!Shows(x.Clash)) { passedOver++; continue; }
                ranked.Add((x.Clash, x.Score, x.Total + HiddenSides(x.Clash)));
            }
            ranked = ranked.OrderBy(x => x.Total).ToList();

            // One entry per group, where its best clash is.
            var best = ranked.GroupBy(x => x.Clash.GroupName == null
                    ? (x.Clash.TestGuid, x.Clash.ClashGuid) : (x.Clash.TestGuid, x.Clash.GroupGuid))
                .Select(g => g.First()).ToList();
            foreach (var (r, _, _) in best.Take(MaxItems))
            {
                if (r.GroupName == null)
                {
                    result.Items.Add(new SeenItem { Name = r.ClashName, Clashes = new[] { r } });
                    continue;
                }
                var clashes = inView.Select(x => x.Clash)
                    .Where(c => c.TestGuid == r.TestGuid && c.GroupGuid == r.GroupGuid && Shows(c)).ToList();
                int all = _groupSizes[(r.TestGuid, r.GroupGuid)];
                result.Items.Add(new SeenItem
                {
                    Name = clashes.Count == all ? r.GroupName : $"{r.GroupName} ({clashes.Count} of {all} in view)",
                    IsGroup = true,
                    Clashes = clashes,
                });
            }

            int rivals = best.Count > 0 ? best.Count(x => x.Total <= best[0].Total + 0.1) - 1 : 0;
            result.IsSure = best.Count > 0 && best[0].Score <= SureWithin && rivals <= MaxRivals && hint.Fits(best[0].Clash.TestName);
            result.About = $"{(result.IsSure ? "sure" : "not sure")}, {inView.Count} clashes in view, {passedOver} hidden or cut away"
                + (best.Count > 0 ? $", best score {best[0].Score:0.###} (with trades {best[0].Total:0.###}), {rivals} about as good" : string.Empty)
                + $", trades in name: {(hint.Trades.Count > 0 ? string.Join("+", hint.Trades) : "none")}"
                + $"; {(camera.Perspective ? "perspective" : "orthographic")}, orbit distance {camera.Focal?.ToString("0.#") ?? "none"}"
                + $", hides items: {hidden != null}, sectioned: {clip != null}, colors: {saved.ContainsAppearanceOverrides}";
        }
        catch (Exception ex)
        {
            Logger.Error("Finding the clashes in a viewpoint failed.", ex);
            result.Items.Clear();
            result.About = "could not be read";
        }
        return result;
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
