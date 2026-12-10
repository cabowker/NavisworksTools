using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using Autodesk.Navisworks.Api.Clash;
using NavisworksClashGrouping.Grouping;

namespace NavisworksClashGrouping.Matrix;

/// <summary>
/// A coordination matrix: a list of trades (each tied to a selection or search set) and
/// the trade pairs to clash, with each pair's test type and tolerance. Saved as JSON so
/// the same matrix can be reused on the next project or shared with the team.
/// </summary>
[DataContract]
public sealed class ClashMatrix
{
    [DataMember] public string Name { get; set; } = "New matrix";
    [DataMember] public List<MatrixTrade> Trades { get; set; } = new();
    [DataMember] public List<MatrixCell> Cells { get; set; } = new();

    /// <summary>Test name; {n} is the test number, {A} and {B} are the trade codes.</summary>
    [DataMember] public string NamePattern { get; set; } = "{n} - {A} vs {B}";
    [DataMember] public int StartNumber { get; set; } = 1;
    [DataMember] public int NumberDigits { get; set; } = 2;

    /// <summary>Clash Detective folder for new tests; empty puts them at the top level.</summary>
    [DataMember] public string FolderName { get; set; } = "Clash Matrix";

    /// <summary>Existing test whose ignore rules and composite setting new tests copy; empty for none.</summary>
    [DataMember] public string RulesFromTest { get; set; } = "";

    [DataMember] public LengthUnit Unit { get; set; } = LengthUnit.Inches;
    [DataMember] public ClashTestType DefaultType { get; set; } = ClashTestType.Hard;
    [DataMember] public double DefaultTolerance { get; set; }
    [DataMember] public bool RunAfterBuild { get; set; }

    /// <summary>Rename existing tests that match a pair to the name pattern. Off: they keep their names.</summary>
    [DataMember] public bool RenameExisting { get; set; }

    public MatrixCell FindCell(string a, string b)
        => Cells.FirstOrDefault(c => (c.A == a && c.B == b) || (c.A == b && c.B == a));

    /// <summary>Ticked pairs in matrix order (row by row, upper half including the diagonal).</summary>
    public IEnumerable<(MatrixTrade A, MatrixTrade B, MatrixCell Cell)> OrderedPairs()
    {
        for (int i = 0; i < Trades.Count; i++)
        for (int j = i; j < Trades.Count; j++)
        {
            var cell = FindCell(Trades[i].Id, Trades[j].Id);
            if (cell != null) yield return (Trades[i], Trades[j], cell);
        }
    }

    public string TestName(int number, MatrixTrade a, MatrixTrade b)
    {
        var n = number.ToString().PadLeft(Math.Max(1, NumberDigits), '0');
        return (NamePattern ?? "{n} - {A} vs {B}")
            .Replace("{n}", n).Replace("{A}", a.Code).Replace("{B}", b.Code).Trim();
    }

    /// <summary>DataContract skips constructors; fill anything a hand-edited file left out.</summary>
    public void Normalize()
    {
        Name = string.IsNullOrWhiteSpace(Name) ? "Unnamed matrix" : Name.Trim();
        Trades ??= new List<MatrixTrade>();
        Cells ??= new List<MatrixCell>();
        Trades.RemoveAll(t => t == null);
        foreach (var t in Trades)
        {
            if (string.IsNullOrWhiteSpace(t.Id)) t.Id = Guid.NewGuid().ToString("N");
            t.Sources ??= new List<TradeSource>();
            if (t.SetPath != null && t.SetPath.Count > 0 && t.Sources.Count == 0)
                t.Sources.Add(new TradeSource { Kind = SourceKind.Set, Path = t.SetPath });
            t.SetPath = null;
            t.Sources.RemoveAll(x => x == null || x.Path == null || x.Path.Count == 0);
            t.Code = string.IsNullOrWhiteSpace(t.Code) ? (t.Sources.FirstOrDefault()?.Path.LastOrDefault() ?? "Trade") : t.Code.Trim();
        }
        var ids = new HashSet<string>(Trades.Select(t => t.Id));
        Cells.RemoveAll(c => c == null || !ids.Contains(c.A) || !ids.Contains(c.B));
        NamePattern = string.IsNullOrWhiteSpace(NamePattern) ? "{n} - {A} vs {B}" : NamePattern;
        FolderName ??= "";
        RulesFromTest ??= "";
        NumberDigits = Math.Max(1, Math.Min(4, NumberDigits));
    }

    public ClashMatrix Clone()
    {
        var m = (ClashMatrix)MemberwiseClone();
        m.Trades = Trades.Select(t => new MatrixTrade
        {
            Id = t.Id,
            Code = t.Code,
            Sources = t.Sources.Select(x => new TradeSource { Kind = x.Kind, Path = x.Path.ToList() }).ToList(),
        }).ToList();
        m.Cells = Cells.Select(c => new MatrixCell { A = c.A, B = c.B, Type = c.Type, Tolerance = c.Tolerance }).ToList();
        return m;
    }
}

public enum SourceKind { File, Set }

/// <summary>One thing a trade clashes with: a whole model file, or a selection/search set.</summary>
[DataContract]
public sealed class TradeSource
{
    [DataMember] public SourceKind Kind { get; set; }

    /// <summary>File: the file's name in the Selection Tree. Set: folders then set name.</summary>
    [DataMember] public List<string> Path { get; set; } = new();

    public string Key => SourceEntry.MakeKey(Kind, Path);
    public string Text => (Kind == SourceKind.File ? "" : "Set: ") + string.Join(" › ", Path ?? new List<string>());
}

[DataContract]
public sealed class MatrixTrade
{
    [DataMember] public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Short name used in test names, e.g. "DUCT".</summary>
    [DataMember] public string Code { get; set; }

    /// <summary>The files and/or sets that make up this trade.</summary>
    [DataMember] public List<TradeSource> Sources { get; set; } = new();

    /// <summary>Older saves held a single set path here; moved into Sources on load.</summary>
    [DataMember(EmitDefaultValue = false)] public List<string> SetPath { get; set; }

    public string SourcesText => Sources == null || Sources.Count == 0
        ? "(nothing picked)"
        : string.Join(", ", Sources.Select(x => x.Text));

    /// <summary>Order-independent identity of the trade's sources, for matching existing tests.</summary>
    public string Key => string.Join("+", (Sources ?? new List<TradeSource>()).Select(x => x.Key).OrderBy(x => x, StringComparer.Ordinal));
}

/// <summary>One ticked pair. A and B are trade Ids; the pair is unordered.</summary>
[DataContract]
public sealed class MatrixCell
{
    [DataMember] public string A { get; set; }
    [DataMember] public string B { get; set; }
    [DataMember] public ClashTestType Type { get; set; } = ClashTestType.Hard;
    [DataMember] public double Tolerance { get; set; }
}
