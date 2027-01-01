using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisworksClashGrouping.Export;

/// <summary>
/// A saved viewpoint's camera, in plain numbers. Says which points are in its view and how close
/// each is to what the camera looks at. Navisworks' camera looks down its own -Z, with +X to the
/// right and +Y up; the rotation is a quaternion (x, y, z, w).
/// </summary>
public sealed class ViewCamera
{
    public double[] Position { get; set; }
    public double[] Rotation { get; set; }
    public bool Perspective { get; set; }

    /// <summary>Perspective: the vertical angle of view in radians. Otherwise the height of the view.</summary>
    public double HeightField { get; set; }

    /// <summary>Width divided by height.</summary>
    public double Aspect { get; set; }

    /// <summary>Distance to the point the camera orbits around; null when the viewpoint has none.</summary>
    public double? Focal { get; set; }

    /// <summary>The points in view, best first. A score of 0 is the exact point the camera looks at.</summary>
    public List<(int Index, double Score)> InView(IReadOnlyList<double[]> points)
    {
        var seen = new List<(int Index, double Offset, double Depth)>();
        for (int i = 0; i < points.Count; i++)
            if (points[i] != null && TryProject(points[i], out double offset, out double depth))
                seen.Add((i, offset, depth));
        if (seen.Count == 0) return new List<(int, double)>();

        // Without an orbit point, prefer what is nearer: it is less likely to be behind something.
        double typical = seen.Select(s => Math.Abs(s.Depth)).OrderBy(d => d).ElementAt(seen.Count / 2);
        double Far(double depth) => Focal is { } f && f > 0 ? Math.Abs(depth - f) / f
            : typical > 0 ? Math.Abs(depth) / typical : 0;

        return seen.Select(s => (s.Index, Score: s.Offset + 0.5 * Math.Min(Far(s.Depth), 2)))
            .OrderBy(s => s.Score).ToList();
    }

    /// <param name="offset">Distance from the center of the view; 1 is the top or bottom edge.</param>
    /// <param name="depth">Distance in front of the camera.</param>
    private bool TryProject(double[] p, out double offset, out double depth)
    {
        var local = Unrotate(p[0] - Position[0], p[1] - Position[1], p[2] - Position[2]);
        depth = -local.Z;
        offset = 0;
        if (Perspective && depth <= 0) return false;

        double halfHeight = Perspective ? depth * Math.Tan(HeightField / 2) : HeightField / 2;
        if (!(halfHeight > 0)) return false;
        double halfWidth = halfHeight * (Aspect > 0 ? Aspect : 1);
        if (Math.Abs(local.X) > halfWidth || Math.Abs(local.Y) > halfHeight) return false;

        offset = Math.Sqrt(local.X * local.X + local.Y * local.Y) / halfHeight;
        return true;
    }

    /// <summary>Turns a direction in the model into the camera's own axes.</summary>
    private (double X, double Y, double Z) Unrotate(double x, double y, double z)
    {
        double qx = -Rotation[0], qy = -Rotation[1], qz = -Rotation[2], qw = Rotation[3];
        double tx = 2 * (qy * z - qz * y), ty = 2 * (qz * x - qx * z), tz = 2 * (qx * y - qy * x);
        return (x + qw * tx + qy * tz - qz * ty,
                y + qw * ty + qz * tx - qx * tz,
                z + qw * tz + qx * ty - qy * tx);
    }
}
