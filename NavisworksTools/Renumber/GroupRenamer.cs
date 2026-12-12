using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using NavisworksClashGrouping.Grouping;

namespace NavisworksClashGrouping.Renumber;

/// <summary>One group or single clash to rename, identified by its test's GUID and its place in the test.</summary>
public sealed class RenameRequest
{
    public Guid TestGuid { get; set; }
    public string TestName { get; set; }
    public int Index { get; set; }
    public string OldName { get; set; }
    public string NewName { get; set; }
}

public sealed class RenameResult
{
    public int Renamed;
    public List<string> Errors { get; } = new();
}

/// <summary>Writes new names to existing clash groups and single clashes, as a single undo step. Nothing but names changes.</summary>
public static class GroupRenamer
{
    public static RenameResult Apply(Document doc, IReadOnlyList<RenameRequest> requests)
    {
        var result = new RenameResult();
        var clash = doc.GetClash().TestsData;
        using (var tx = doc.BeginTransaction("Renumber clash groups"))
        {
            foreach (var r in requests)
            {
                try
                {
                    // Each edit can replace the test objects, so look the group up fresh every time.
                    // Renaming never changes the order, so its index stays good.
                    var test = ClashTestTree.AllTests(doc).FirstOrDefault(t => t.Guid == r.TestGuid)
                               ?? throw new InvalidOperationException("the test is no longer in Clash Detective");
                    var item = r.Index < test.Children.Count ? test.Children[r.Index] : null;
                    if (item is not (ClashResultGroup or ClashResult) ||
                        !string.Equals(item.DisplayName ?? string.Empty, r.OldName, StringComparison.Ordinal))
                        throw new InvalidOperationException("it changed since the preview");

                    clash.TestsEditDisplayName(item, r.NewName);
                    result.Renamed++;
                }
                catch (Exception ex)
                {
                    Logger.Error($"Renumber Groups: could not rename '{r.OldName}' in '{r.TestName}'.", ex);
                    result.Errors.Add($"{r.TestName}, {r.OldName}: {ex.Message}");
                }
            }
            tx.Commit();
        }
        return result;
    }
}
