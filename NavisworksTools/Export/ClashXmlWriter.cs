using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml;
using Autodesk.Navisworks.Api;
using NavisworksClashGrouping.Grouping;

namespace NavisworksClashGrouping.Export;

/// <summary>
/// Writes ticked clashes to the ValorVDC clash-export XML, for a Revit add-in to build
/// one 3D view per clash or group later. Format (version 1):
/// <code>
/// &lt;ClashExport format="ValorVDC.ClashExport" version="1" units="Feet" ...&gt;
///   &lt;Test name guid&gt;
///     &lt;Group name guid&gt;            (absent for clashes not in a group)
///       &lt;Clash name guid status assignedTo approvedBy distance&gt;
///         &lt;Point x y z/&gt;  &lt;Box minX .. maxZ/&gt;
///         &lt;Description/&gt;  &lt;Comment author/&gt;*
///         &lt;Element side="1|2" revitElementId revitUniqueId ifcGuid navisGuid
///                  category family type name modelFile sourceFile&gt; &lt;Box/&gt; &lt;/Element&gt;
/// </code>
/// Coordinates are in the document's units (the units attribute) and Navisworks'
/// coordinates; the importer converts them. Attributes with no value are left out.
/// Bump <see cref="FormatVersion"/> whenever an importer would have to read it differently.
/// </summary>
public static class ClashXmlWriter
{
    public const string FormatName = "ValorVDC.ClashExport";
    public const int FormatVersion = 1;

    /// <summary>Writes the file and returns how many distinct elements it holds.</summary>
    public static int Write(Document doc, IEnumerable<ClashRecord> clashes, string path)
    {
        var list = clashes.GroupBy(c => c.ClashGuid).Select(g => g.First()).ToList();
        var ctx = new GroupingContext(doc);
        var elements = new HashSet<string>();

        var settings = new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) };
        string tmp = path + ".tmp";
        using (var w = XmlWriter.Create(tmp, settings))
        {
            w.WriteStartDocument();
            w.WriteStartElement("ClashExport");
            w.WriteAttributeString("format", FormatName);
            w.WriteAttributeString("version", FormatVersion.ToString(CultureInfo.InvariantCulture));
            w.WriteAttributeString("exported", DateTime.Now.ToString("s", CultureInfo.InvariantCulture));
            Attr(w, "units", SafeGet(() => doc.Units.ToString()));
            Attr(w, "document", SafeGet(() => doc.FileName));
            Attr(w, "generator", "NavisworksTools " + Assembly.GetExecutingAssembly().GetName().Version);
            Attr(w, "navisworks", BuiltFor);
            w.WriteAttributeString("clashCount", list.Count.ToString(CultureInfo.InvariantCulture));

            foreach (var test in list.GroupBy(c => c.TestGuid))
            {
                var first = test.First();
                w.WriteStartElement("Test");
                Attr(w, "name", first.TestName);
                Attr(w, "guid", first.TestGuid.ToString());

                // Grouped clashes first (in group order), then the loose ones.
                foreach (var group in test.Where(c => c.GroupName != null).GroupBy(c => c.GroupGuid))
                {
                    w.WriteStartElement("Group");
                    Attr(w, "name", group.First().GroupName);
                    Attr(w, "guid", group.Key.ToString());
                    foreach (var c in group) WriteClash(w, ctx, c, elements);
                    w.WriteEndElement();
                }
                foreach (var c in test.Where(c => c.GroupName == null)) WriteClash(w, ctx, c, elements);

                w.WriteEndElement();
            }

            w.WriteEndElement();
            w.WriteEndDocument();
        }

        // Only replace an existing file once the new one is complete.
        if (File.Exists(path)) File.Delete(path);
        File.Move(tmp, path);
        return elements.Count;
    }

    private static void WriteClash(XmlWriter w, GroupingContext ctx, ClashRecord c, HashSet<string> elements)
    {
        w.WriteStartElement("Clash");
        Attr(w, "name", c.ClashName);
        Attr(w, "guid", c.ClashGuid.ToString());
        Attr(w, "status", c.Status);
        Attr(w, "assignedTo", c.AssignedTo);
        Attr(w, "approvedBy", c.ApprovedBy);
        Attr(w, "distance", Num(c.Distance));

        if (c.Center != null)
        {
            w.WriteStartElement("Point");
            Attr(w, "x", Num(c.Center[0]));
            Attr(w, "y", Num(c.Center[1]));
            Attr(w, "z", Num(c.Center[2]));
            w.WriteEndElement();
        }
        WriteBox(w, c.BoxMin, c.BoxMax);

        if (!string.IsNullOrEmpty(c.Description)) w.WriteElementString("Description", c.Description);
        foreach (var (author, body) in c.Comments)
        {
            w.WriteStartElement("Comment");
            Attr(w, "author", author);
            w.WriteString(body);
            w.WriteEndElement();
        }

        WriteElement(w, ctx, c.Item1, 1, elements);
        WriteElement(w, ctx, c.Item2, 2, elements);
        w.WriteEndElement();
    }

    private static void WriteElement(XmlWriter w, GroupingContext ctx, ModelItem item, int side, HashSet<string> elements)
    {
        if (item == null) return;
        try
        {
            // Clash results point at geometry; the Revit IDs live on the element above it.
            var owner = ctx.ElementOwner(item);
            string P(string cat, string prop) => ctx.FindProperty(owner, cat, prop, false);

            string elementId = P("Element ID", "Value") ?? P("Element", "Id");
            string navisGuid = SafeGet(() => owner.InstanceGuid == Guid.Empty ? null : owner.InstanceGuid.ToString());
            string sourceFile = SafeGet(() => item.HasModel ? item.Model.SourceFileName : null);

            w.WriteStartElement("Element");
            Attr(w, "side", side.ToString(CultureInfo.InvariantCulture));
            Attr(w, "revitElementId", elementId);
            Attr(w, "revitUniqueId", P("Element", "UniqueId"));
            Attr(w, "ifcGuid", P("Element", "IfcGUID") ?? P("IFC", "GLOBALID"));
            Attr(w, "navisGuid", navisGuid);
            Attr(w, "category", P("Element", "Category") ?? SafeGet(() => owner.ClassDisplayName));
            Attr(w, "family", P("Element", "Family"));
            Attr(w, "type", P("Element", "Type"));
            Attr(w, "name", SafeGet(() => owner.DisplayName));
            Attr(w, "modelFile", GroupingContext.ModelFileName(item));
            Attr(w, "sourceFile", sourceFile);

            try
            {
                var bb = owner.BoundingBox();
                if (bb != null && !bb.IsEmpty)
                    WriteBox(w, new[] { bb.Min.X, bb.Min.Y, bb.Min.Z }, new[] { bb.Max.X, bb.Max.Y, bb.Max.Z });
            }
            catch { /* no box */ }

            w.WriteEndElement();
            elements.Add(navisGuid ?? $"{GroupingContext.ModelFileName(item)}#{elementId}#{owner.DisplayName}");
        }
        catch (Exception ex)
        {
            Logger.Error($"Reading element {side} of a clash failed.", ex);
        }
    }

    private static void WriteBox(XmlWriter w, double[] min, double[] max)
    {
        if (min == null || max == null) return;
        w.WriteStartElement("Box");
        Attr(w, "minX", Num(min[0])); Attr(w, "minY", Num(min[1])); Attr(w, "minZ", Num(min[2]));
        Attr(w, "maxX", Num(max[0])); Attr(w, "maxY", Num(max[1])); Attr(w, "maxZ", Num(max[2]));
        w.WriteEndElement();
    }

    private static void Attr(XmlWriter w, string name, string value)
    {
        if (!string.IsNullOrEmpty(value)) w.WriteAttributeString(name, value);
    }

    private const string BuiltFor =
#if NAVIS_2027
        "2027";
#elif NAVIS_2026
        "2026";
#elif NAVIS_2025
        "2025";
#elif NAVIS_2024
        "2024";
#else
        null;
#endif

    private static string Num(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    private static string SafeGet(Func<string> f)
    {
        try { return f(); }
        catch { return null; }
    }
}
