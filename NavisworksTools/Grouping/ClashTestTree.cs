using System;
using System.Collections.Generic;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;

namespace NavisworksClashGrouping.Grouping;

/// <summary>
/// Version-neutral access to the Clash Detective test tree. Navisworks 2027 removed
/// DocumentClashTests.Tests and the index-only overloads; TestsData.Value.TestsRoot
/// exists in 2025, 2026 and 2027, and also reaches tests inside folders.
/// </summary>
public static class ClashTestTree
{
    public static GroupItem Root(Document doc) => doc.GetClash().TestsData.Value.TestsRoot;

    /// <summary>Every clash test, including those inside Clash Detective folders.</summary>
    public static List<ClashTest> AllTests(Document doc)
    {
        var list = new List<ClashTest>();
        void Walk(GroupItem g)
        {
            foreach (SavedItem item in g.Children)
            {
                if (item is ClashTest t) list.Add(t);
                else if (item is GroupItem folder) Walk(folder);
            }
        }
        Walk(Root(doc));
        return list;
    }

    /// <summary>The folder (or root) holding the test, and its index there. Matched by GUID.</summary>
    public static (GroupItem Parent, int Index) Locate(Document doc, ClashTest test)
    {
        (GroupItem, int)? Search(GroupItem g)
        {
            for (int i = 0; i < g.Children.Count; i++)
            {
                var item = g.Children[i];
                if (item is ClashTest t)
                {
                    if (t.Guid == test.Guid) return (g, i);
                }
                else if (item is GroupItem folder)
                {
                    var hit = Search(folder);
                    if (hit != null) return hit;
                }
            }
            return null;
        }

        return Search(Root(doc))
               ?? throw new InvalidOperationException($"Could not locate clash test '{test.DisplayName}' in the document.");
    }
}
