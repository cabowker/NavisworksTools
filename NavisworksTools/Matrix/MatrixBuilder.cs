using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using NavisworksClashGrouping.Grouping;

namespace NavisworksClashGrouping.Matrix;

public enum PlanAction { Create, Update, Unchanged, Blocked }

/// <summary>What building the matrix will do for one ticked pair.</summary>
public sealed class PlanItem
{
    public PlanAction Action { get; set; }
    public string Name { get; set; }
    public string Note { get; set; }
    public MatrixTrade A { get; set; }
    public MatrixTrade B { get; set; }
    public MatrixCell Cell { get; set; }
    public List<SourceEntry> SourcesA { get; set; }
    public List<SourceEntry> SourcesB { get; set; }
    public ClashTest Existing { get; set; }

    public string ActionLabel => Action switch
    {
        PlanAction.Create => "New",
        PlanAction.Update => "Update",
        PlanAction.Unchanged => "OK",
        _ => "Skip",
    };
}

/// <summary>A model file (as listed in the Selection Tree) or a selection/search set.</summary>
public sealed class SourceEntry
{
    public SourceKind Kind { get; set; }
    public List<string> Path { get; set; }
    public ModelItem Root { get; set; }      // File
    public SavedItem Set { get; set; }       // Set
    public bool IsSearch { get; set; }

    public string Name => Path.Last();
    public string PathText => string.Join(" › ", Path);
    public string KindLabel => Kind == SourceKind.File ? "File" : IsSearch ? "Search" : "Set";
    public string Key => MakeKey(Kind, Path);
    public override string ToString() => PathText;

    public static string MakeKey(SourceKind kind, IEnumerable<string> path)
        => (kind == SourceKind.File ? "F:" : "S:") + string.Join("\u001F", path ?? Enumerable.Empty<string>()).ToUpperInvariant();
}

/// <summary>
/// Turns a <see cref="ClashMatrix"/> into Clash Detective tests. A trade is one or more model
/// files and/or sets. When a trade is only sets, the test links to the sets themselves, so it
/// follows them when they change; files are selected as the file's top item in the tree.
/// An existing test counts as the same test when its two sides hold the same files/sets as
/// the pair (either way round) or, failing that, has the same name; it is then updated rather
/// than duplicated. Tests for unticked pairs are never touched.
/// </summary>
public static class MatrixBuilder
{
    /// <summary>Model files first (tree order), then sets (Sets window order).</summary>
    public static List<SourceEntry> ReadSources(Document doc)
    {
        var list = new List<SourceEntry>();
        try
        {
            var seen = new HashSet<string>();
            foreach (Model m in doc.Models)
            {
                var root = m.RootItem;
                if (root == null) continue;
                var name = string.IsNullOrWhiteSpace(root.DisplayName)
                    ? System.IO.Path.GetFileName(m.FileName ?? m.SourceFileName ?? "Model")
                    : root.DisplayName;
                if (!seen.Add(name.ToUpperInvariant())) continue; // same name twice can't be told apart
                list.Add(new SourceEntry { Kind = SourceKind.File, Path = new List<string> { name }, Root = root });
            }
        }
        catch (Exception ex) { Logger.Error("Could not read model files.", ex); }

        void Walk(GroupItem g, List<string> path)
        {
            foreach (SavedItem item in g.Children)
            {
                if (item is SelectionSet s)
                    list.Add(new SourceEntry
                    {
                        Kind = SourceKind.Set, Set = s, IsSearch = s.HasSearch,
                        Path = path.Concat(new[] { s.DisplayName }).ToList(),
                    });
                else if (item is GroupItem folder)
                    Walk(folder, path.Concat(new[] { folder.DisplayName }).ToList());
            }
        }
        try { Walk(doc.SelectionSets.RootItem, new List<string>()); }
        catch (Exception ex) { Logger.Error("Could not read selection sets.", ex); }
        return list;
    }

    private sealed class Lookup
    {
        public Dictionary<string, SourceEntry> ByKey;
        public Dictionary<Guid, string> SetKeyByGuid;
        public Dictionary<ModelItem, string> FileKeyByRoot;
    }

    private static Lookup MakeLookup(List<SourceEntry> sources) => new()
    {
        ByKey = sources.GroupBy(s => s.Key).ToDictionary(g => g.Key, g => g.First()),
        SetKeyByGuid = sources.Where(s => s.Kind == SourceKind.Set).GroupBy(s => s.Set.Guid).ToDictionary(g => g.Key, g => g.First().Key),
        FileKeyByRoot = sources.Where(s => s.Kind == SourceKind.File).GroupBy(s => s.Root).ToDictionary(g => g.Key, g => g.First().Key),
    };

    public static List<PlanItem> Plan(Document doc, ClashMatrix matrix)
    {
        var look = MakeLookup(ReadSources(doc));

        var tests = ClashTestTree.AllTests(doc);
        var byName = tests.GroupBy(t => t.DisplayName ?? "", StringComparer.OrdinalIgnoreCase)
                          .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var byPair = new Dictionary<string, ClashTest>();
        foreach (var t in tests)
        {
            var a = SideKey(doc, t.SelectionA, look);
            var b = SideKey(doc, t.SelectionB, look);
            if (a != null && b != null && !byPair.ContainsKey(PairKey(a, b))) byPair[PairKey(a, b)] = t;
        }

        var plan = new List<PlanItem>();
        var claimed = new HashSet<Guid>();
        int number = matrix.StartNumber;
        foreach (var (ta, tb, cell) in matrix.OrderedPairs())
        {
            var item = new PlanItem { A = ta, B = tb, Cell = cell, Name = matrix.TestName(number++, ta, tb) };
            plan.Add(item);

            var missing = new List<string>();
            item.SourcesA = Resolve(ta, look, missing);
            item.SourcesB = Resolve(tb, look, missing);
            if (ta.Sources.Count == 0 || tb.Sources.Count == 0)
            {
                item.Action = PlanAction.Blocked;
                item.Note = "A trade has nothing picked";
                continue;
            }
            if (missing.Count > 0)
            {
                item.Action = PlanAction.Blocked;
                item.Note = "Not in this model: " + string.Join(", ", missing.Distinct());
                continue;
            }

            bool byPairMatch = byPair.TryGetValue(PairKey(ta.Key, tb.Key), out var existing) && !claimed.Contains(existing.Guid);
            if (!byPairMatch && (!byName.TryGetValue(item.Name, out existing) || claimed.Contains(existing.Guid)))
                existing = null;

            if (existing == null)
            {
                item.Action = PlanAction.Create;
                item.Note = Describe(cell, matrix.Unit);
                continue;
            }

            claimed.Add(existing.Guid);
            item.Existing = existing;
            if (!matrix.RenameExisting) item.Name = existing.DisplayName;
            var changes = Differences(doc, existing, item, matrix, look);
            item.Action = changes.Count == 0 ? PlanAction.Unchanged : PlanAction.Update;
            item.Note = changes.Count == 0 ? "Already matches" : string.Join("; ", changes);
        }
        return plan;
    }

    private static List<SourceEntry> Resolve(MatrixTrade t, Lookup look, List<string> missing)
    {
        var list = new List<SourceEntry>();
        foreach (var s in t.Sources)
        {
            if (look.ByKey.TryGetValue(s.Key, out var e)) list.Add(e);
            else missing.Add(s.Text);
        }
        return list;
    }

    public sealed class BuildResult
    {
        public int Created, Updated, Unchanged, Skipped, Ran;
        public List<string> Errors { get; } = new();
        public List<string> Notes { get; } = new();
    }

    public static BuildResult Apply(Document doc, ClashMatrix matrix, List<PlanItem> plan, Action<string> progress = null)
    {
        var result = new BuildResult();
        var clash = doc.GetClash().TestsData;
        var template = string.IsNullOrWhiteSpace(matrix.RulesFromTest)
            ? null
            : ClashTestTree.AllTests(doc).FirstOrDefault(t => string.Equals(t.DisplayName, matrix.RulesFromTest, StringComparison.OrdinalIgnoreCase));
        var touched = new List<string>();

        using (var tx = doc.BeginTransaction("Build clash matrix"))
        {
            GroupItem folder = null;
            foreach (var item in plan)
            {
                switch (item.Action)
                {
                    case PlanAction.Unchanged: result.Unchanged++; continue;
                    case PlanAction.Blocked: result.Skipped++; continue;
                }

                try
                {
                    progress?.Invoke(item.Name);
                    if (item.Action == PlanAction.Create)
                    {
                        folder ??= EnsureFolder(doc, matrix.FolderName, result.Notes);
                        var t = new ClashTest { DisplayName = item.Name };
                        Configure(doc, t, item, matrix, template);
                        clash.TestsAddCopy(folder, t);
                        result.Created++;
                    }
                    else
                    {
                        // Look the test up again: earlier edits can leave older references stale.
                        var guid = item.Existing.Guid;
                        var live = FindTest(doc, guid) ?? throw new InvalidOperationException("The test is no longer in Clash Detective.");
                        var copy = (ClashTest)live.CreateCopy();
                        Configure(doc, copy, item, matrix, template);
                        clash.TestsEditTestFromCopy(live, copy);
                        live = FindTest(doc, guid);
                        if (live != null && !string.Equals(live.DisplayName, item.Name, StringComparison.Ordinal))
                            clash.TestsEditDisplayName(live, item.Name);
                        result.Updated++;
                    }
                    touched.Add(item.Name);
                }
                catch (Exception ex)
                {
                    Logger.Error($"Clash matrix: could not build '{item.Name}'.", ex);
                    result.Errors.Add($"{item.Name}: {ex.Message}");
                }
            }
            tx.Commit();
        }

        if (matrix.RunAfterBuild && touched.Count > 0)
        {
            // Objects from before the edit are stale; look the tests up again by name.
            var live = ClashTestTree.AllTests(doc);
            foreach (var name in touched)
            {
                var t = live.FirstOrDefault(x => x.DisplayName == name);
                if (t == null) continue;
                try
                {
                    progress?.Invoke("Running " + name);
                    clash.TestsRunTest(t);
                    result.Ran++;
                }
                catch (Exception ex)
                {
                    Logger.Error($"Clash matrix: could not run '{name}'.", ex);
                    result.Errors.Add($"Run {name}: {ex.Message}");
                }
            }
        }
        return result;
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    private static void Configure(Document doc, ClashTest t, PlanItem item, ClashMatrix matrix, ClashTest template)
    {
        t.TestType = item.Cell.Type;
        t.Tolerance = ToModel(doc, item.Cell.Tolerance, matrix.Unit);
        Link(doc, t.SelectionA, item.SourcesA);
        Link(doc, t.SelectionB, item.SourcesB);

        if (template != null && template.Guid != t.Guid)
        {
            try
            {
                t.IgnoreRules.CopyFrom(template.IgnoreRules);
                t.MergeComposites = template.MergeComposites;
            }
            catch (Exception ex)
            {
                Logger.Error($"Clash matrix: could not copy rules from '{template.DisplayName}'.", ex);
            }
        }
    }

    /// <summary>
    /// Sets only: link the sets themselves (live). Any file in the mix: select the files' top
    /// items plus the sets' current items.
    /// </summary>
    private static void Link(Document doc, ClashSelection side, List<SourceEntry> sources)
    {
        if (sources.All(s => s.Kind == SourceKind.Set))
        {
            var links = new SelectionSourceCollection();
            foreach (var s in sources) links.Add(doc.SelectionSets.CreateSelectionSource(s.Set));
            side.Selection.CopyFrom(links);
            return;
        }

        var items = new ModelItemCollection();
        foreach (var s in sources)
        {
            if (s.Kind == SourceKind.File) items.Add(s.Root);
            else if (s.Set is SelectionSet set) items.AddRange(set.GetSelectedItems(doc));
        }
        side.Selection.CopyFrom(items);
    }

    private static List<string> Differences(Document doc, ClashTest t, PlanItem item, ClashMatrix matrix, Lookup look)
    {
        var list = new List<string>();
        if (!string.Equals(t.DisplayName, item.Name, StringComparison.Ordinal)) list.Add($"rename from \"{t.DisplayName}\"");
        if (t.TestType != item.Cell.Type) list.Add($"type {Short(t.TestType)} → {Short(item.Cell.Type)}");

        var tol = FromModel(doc, t.Tolerance, matrix.Unit);
        if (Math.Abs(tol - item.Cell.Tolerance) > 1e-6)
            list.Add($"tolerance {Fmt(tol)} → {Fmt(item.Cell.Tolerance)} {UnitSymbol(matrix.Unit)}");

        var a = SideKey(doc, t.SelectionA, look);
        var b = SideKey(doc, t.SelectionB, look);
        if (PairKey(a ?? "?", b ?? "?") != PairKey(item.A.Key, item.B.Key))
            list.Add("change Selection A / B");
        return list;
    }

    /// <summary>
    /// What a test side holds, as an order-independent key matching <see cref="MatrixTrade.Key"/>:
    /// linked sets, or explicitly selected whole files. Null for anything else (e.g. loose items).
    /// </summary>
    private static string SideKey(Document doc, ClashSelection side, Lookup look)
    {
        try
        {
            var sel = side?.Selection;
            if (sel == null) return null;
            var keys = new List<string>();
            if (sel.HasSelectionSources)
            {
                foreach (SelectionSource src in sel.SelectionSources)
                {
                    var item = doc.SelectionSets.ResolveSelectionSource(src);
                    if (item == null || !look.SetKeyByGuid.TryGetValue(item.Guid, out var k)) return null;
                    keys.Add(k);
                }
            }
            else if (sel.HasExplicitSelection)
            {
                foreach (ModelItem mi in sel.ExplicitSelection)
                {
                    if (!look.FileKeyByRoot.TryGetValue(mi, out var k)) return null;
                    keys.Add(k);
                }
            }
            if (keys.Count == 0) return null;
            return string.Join("+", keys.Distinct().OrderBy(x => x, StringComparer.Ordinal));
        }
        catch
        {
            return null;
        }
    }

    private static ClashTest FindTest(Document doc, Guid guid)
        => ClashTestTree.AllTests(doc).FirstOrDefault(t => t.Guid == guid);

    /// <summary>
    /// The Clash Detective folder for new tests, created if needed. Navisworks decides natively
    /// which folder types the test list accepts, so both folder types are tried; if neither is
    /// accepted the tests go at the top level rather than failing.
    /// </summary>
    private static GroupItem EnsureFolder(Document doc, string name, List<string> notes)
    {
        var root = ClashTestTree.Root(doc);
        if (string.IsNullOrWhiteSpace(name)) return root;
        name = name.Trim();

        GroupItem Find() => ClashTestTree.Root(doc).Children.OfType<GroupItem>()
            .FirstOrDefault(g => g is not ClashTest && string.Equals(g.DisplayName, name, StringComparison.OrdinalIgnoreCase));

        var found = Find();
        if (found != null) return found;

        var clash = doc.GetClash().TestsData;
        foreach (var make in new Func<GroupItem>[]
                 {
                     () => new ClashTestFolder { DisplayName = name },
                     () => new FolderItem { DisplayName = name },
                 })
        {
            try
            {
                clash.TestsAddCopy(root, make());
                found = Find();
                if (found != null) return found;
            }
            catch (Exception ex)
            {
                Logger.Info($"Clash matrix: folder type refused ({ex.Message}); trying the next.");
            }
        }

        notes.Add($"Navisworks would not create the folder \"{name}\", so the tests are at the top level.");
        Logger.Info($"Clash matrix: could not create folder '{name}'; using the top level.");
        return ClashTestTree.Root(doc);
    }

    private static string PairKey(string a, string b) => string.CompareOrdinal(a, b) <= 0 ? a + "|" + b : b + "|" + a;

    private static Units ToNavis(LengthUnit u) => u switch
    {
        LengthUnit.Millimeters => Units.Millimeters,
        LengthUnit.Meters => Units.Meters,
        LengthUnit.Inches => Units.Inches,
        _ => Units.Feet,
    };

    public static double ToModel(Document doc, double value, LengthUnit unit)
        => value * UnitConversion.ScaleFactor(ToNavis(unit), doc.Units);

    public static double FromModel(Document doc, double value, LengthUnit unit)
        => value * UnitConversion.ScaleFactor(doc.Units, ToNavis(unit));

    public static string Short(ClashTestType t) => t switch
    {
        ClashTestType.Hard => "Hard",
        ClashTestType.HardConservative => "Hard (cons.)",
        ClashTestType.Clearance => "Clearance",
        ClashTestType.Duplicate => "Duplicate",
        _ => t.ToString(),
    };

    public static string Describe(MatrixCell c, LengthUnit unit) => $"{Short(c.Type)}, {Fmt(c.Tolerance)} {UnitSymbol(unit)}";

    public static string Fmt(double v) => Math.Round(v, 4).ToString("0.####");

    public static string UnitSymbol(LengthUnit u) => u switch
    {
        LengthUnit.Millimeters => "mm",
        LengthUnit.Meters => "m",
        LengthUnit.Inches => "in",
        _ => "ft",
    };
}
