using System;
using System.Collections.Generic;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;

namespace NavisworksClashGrouping.Export;

/// <summary>
/// One clash, read once when the exporter opens. Plain values only (no ClashResult),
/// because Clash Detective replaces its result objects whenever a test runs.
/// The two model items stay valid until the models are reloaded.
/// </summary>
public sealed class ClashRecord
{
    public Guid TestGuid { get; set; }
    public string TestName { get; set; }
    public Guid GroupGuid { get; set; }
    public string GroupName { get; set; }   // null for a clash that is not in a group

    public Guid ClashGuid { get; set; }
    public string ClashName { get; set; }
    public string Status { get; set; }
    public string AssignedTo { get; set; }
    public string ApprovedBy { get; set; }
    public string Description { get; set; }
    public double Distance { get; set; }

    public double[] Center { get; set; }    // x, y, z
    public double[] BoxMin { get; set; }    // null when Navisworks gives no box
    public double[] BoxMax { get; set; }

    public List<(string Author, string Body)> Comments { get; } = new();

    public ModelItem Item1 { get; set; }
    public ModelItem Item2 { get; set; }

    public static ClashRecord From(ClashTest test, ClashResultGroup group, ClashResult r)
    {
        var rec = new ClashRecord
        {
            TestGuid = test.Guid,
            TestName = test.DisplayName,
            GroupGuid = group?.Guid ?? Guid.Empty,
            GroupName = group?.DisplayName,
            ClashGuid = r.Guid,
            ClashName = r.DisplayName,
            Status = r.Status.ToString(),
            // Assigning a whole group in Clash Detective sets it on the group, not on each clash.
            AssignedTo = Who(r.AssignedTo) ?? (group == null ? null : Who(group.AssignedTo)) ?? string.Empty,
            ApprovedBy = Who(r.ApprovedBy) ?? string.Empty,
            Description = Blank(r.Description) ?? string.Empty,
            Distance = r.Distance,
            Item1 = r.Item1,
            Item2 = r.Item2,
        };

        try
        {
            var c = r.Center;
            rec.Center = new[] { c.X, c.Y, c.Z };
        }
        catch { rec.Center = new double[3]; }

        try
        {
            var bb = r.BoundingBox;
            if (bb != null && !bb.IsEmpty)
            {
                rec.BoxMin = new[] { bb.Min.X, bb.Min.Y, bb.Min.Z };
                rec.BoxMax = new[] { bb.Max.X, bb.Max.Y, bb.Max.Z };
            }
        }
        catch { /* no box */ }

        try
        {
            foreach (Comment c in r.Comments)
                if (!string.IsNullOrWhiteSpace(c.Body)) rec.Comments.Add((Who(c.Author) ?? string.Empty, c.Body));
        }
        catch { /* no comments */ }

        return rec;
    }

    private static string Blank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>
    /// A person's name from AssignedTo, ApprovedBy or a comment author. Navisworks 2027
    /// made these an Assignee object (DisplayName, Assigned); earlier versions use a
    /// string. Taking object lets one source build against every version.
    /// </summary>
    private static string Who(object value)
    {
        switch (value)
        {
            case null: return null;
            case string s: return Blank(s);
        }
        try
        {
            var type = value.GetType();
            if (type.GetProperty("Assigned")?.GetValue(value) is false) return null;
            return Blank(type.GetProperty("DisplayName")?.GetValue(value) as string ?? value.ToString());
        }
        catch { return null; }
    }
}
