using System.Collections.Generic;
using System.Runtime.Serialization;

namespace NavisworksClashGrouping.Grouping;

/// <summary>What a single grouping rule looks at.</summary>
public enum RuleKind
{
    Level,          // Grid level at or below the clash point
    NearestGrid,    // Closest grid intersection (e.g. "C-4")
    Property,       // Any property on Item 1 / Item 2 / both
    ModelPair,      // Source file of Item 1 vs Item 2
    SharedElement,  // Element involved in the most clashes, greedy
    Proximity,      // Spatial clusters within a gap distance
    Zone,           // Fixed 3-D cells of a given size
    Room,           // Revit Room / Space containing the clash point
}

/// <summary>Which clashing item a property-based rule reads.</summary>
public enum ItemSide
{
    Item1,
    Item2,
    Pair,   // "value1 × value2"
    Either, // SharedElement only: consider both items
}

/// <summary>Unit the user typed a distance in.</summary>
public enum LengthUnit
{
    Millimeters,
    Meters,
    Inches,
    Feet,
}

/// <summary>What happens to groups that already exist in the test.</summary>
public enum RegroupMode
{
    /// <summary>Leave existing groups alone; only group clashes sitting at the top level.
    /// New clashes whose group name already exists are merged into that group.</summary>
    UngroupedOnly,

    /// <summary>Explode every existing group and regroup the whole test from scratch.</summary>
    RegroupAll,
}

/// <summary>One level in a nested rule stack. Persisted as JSON.</summary>
[DataContract]
public class RuleDefinition
{
    [DataMember] public RuleKind Kind { get; set; } = RuleKind.Level;

    // Property rule
    [DataMember] public ItemSide Side { get; set; } = ItemSide.Item1;
    [DataMember] public string Category { get; set; } = "Element";
    [DataMember] public string PropertyName { get; set; } = "Category";

    // Proximity / Zone
    [DataMember] public double Distance { get; set; } = 1.0;
    [DataMember] public LengthUnit Unit { get; set; } = LengthUnit.Feet;

    public RuleDefinition Clone() => (RuleDefinition)MemberwiseClone();

    public override string ToString() => Kind switch
    {
        RuleKind.Property => $"{Side}: {Category} › {PropertyName}",
        RuleKind.Proximity => $"Proximity ≤ {Distance} {Unit}",
        RuleKind.Zone => $"Zone {Distance} {Unit}",
        RuleKind.SharedElement => $"Shared element ({Side})",
        _ => Kind.ToString(),
    };
}

/// <summary>A named, reusable stack of rules plus the options that go with it.</summary>
[DataContract]
public class RuleSet
{
    [DataMember] public string Name { get; set; } = "New Rule Set";
    [DataMember] public List<RuleDefinition> Rules { get; set; } = new();

    /// <summary>Groups smaller than this are not created; their clashes stay ungrouped.</summary>
    [DataMember] public int MinGroupSize { get; set; } = 2;

    /// <summary>
    /// Leave clashes from groups below the minimum size loose. Off by default (and for
    /// rule sets saved before this existed): they go into one leftovers group instead.
    /// </summary>
    [DataMember] public bool KeepLeftoversLoose { get; set; }

    /// <summary>Name of the leftovers group; it gets the prefix and number like any other.</summary>
    [DataMember] public string LeftoverName { get; set; } = DefaultLeftoverName;

    public const string DefaultLeftoverName = "Ungrouped";

    [DataMember] public RegroupMode Mode { get; set; } = RegroupMode.UngroupedOnly;

    /// <summary>Clash statuses eligible for grouping (by ClashResultStatus name).</summary>
    [DataMember] public List<string> Statuses { get; set; } = new() { "New", "Active", "Reviewed" };

    [DataMember] public string Prefix { get; set; } = string.Empty;

    /// <summary>Text between the parts of a nested group name, e.g. "L2 | C-4".</summary>
    [DataMember] public string Separator { get; set; } = " | ";

    /// <summary>Put a running number in front of each new group: "001 - L2 | C-4".</summary>
    [DataMember] public bool NumberGroups { get; set; }

    /// <summary>First number used in a test that has no numbered groups yet.</summary>
    [DataMember] public int NumberStart { get; set; } = 1;

    /// <summary>Zero-padded width: 3 gives 001.</summary>
    [DataMember] public int NumberDigits { get; set; } = 3;

    [DataMember] public string NumberSeparator { get; set; } = " - ";

    public RuleSet Clone()
    {
        var c = (RuleSet)MemberwiseClone();
        c.Rules = Rules.ConvertAll(r => r.Clone());
        c.Statuses = new List<string>(Statuses);
        return c;
    }

    public override string ToString() => Name;
}
