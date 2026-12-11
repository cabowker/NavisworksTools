using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Data;

namespace NavisworksClashGrouping.Grouping;

/// <summary>
/// Remembers the grouping setup used on each clash test, stored inside the model file
/// (the NWF/NWD's built-in database), so it travels with the model to anyone who opens it
/// with the plugin. Keyed by the test's GUID, which survives renames. Nothing is written
/// until the user groups a test; saving the NWF saves the memory.
/// </summary>
public static class GroupingMemory
{
    private const string Table = "valorvdc_clash_grouping";

    /// <summary>
    /// Key of the model-wide default: the rules last grouped with in this model. Run All Clashes
    /// uses it for tests that have nothing remembered of their own.
    /// </summary>
    public static readonly Guid DefaultKey = Guid.Empty;
    public const string DefaultName = "(default for tests with nothing remembered)";

    /// <summary>Every remembered setup in the document, by test GUID. Never throws.</summary>
    public static Dictionary<Guid, RuleSet> Load(Document doc)
    {
        var map = new Dictionary<Guid, RuleSet>();
        if (doc == null || doc.IsClear) return map;
        try
        {
            NavisworksConnection con = doc.Database.Value;
            using (var check = new NavisworksCommand(
                       $"SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='{Table}'", con))
            {
                if (Convert.ToInt32(check.ExecuteScalar()) == 0) return map;
            }

            using var cmd = new NavisworksCommand($"SELECT test_guid, rule_set FROM {Table}", con);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (!Guid.TryParse(reader.GetValue(0)?.ToString(), out var guid)) continue;
                var set = FromJson(reader.GetValue(1)?.ToString());
                if (set != null) map[guid] = set;
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Could not read remembered grouping from the model.", ex);
        }
        return map;
    }

    /// <summary>Stores the setup for a test. Always saved as "add to existing groups", so a later
    /// automatic regroup only groups new clashes and never breaks up groups people have worked on.</summary>
    public static void Remember(Document doc, Guid testGuid, string testName, RuleSet set)
    {
        var copy = FromJson(ToJson(set)) ?? set;
        copy.Mode = RegroupMode.UngroupedOnly;

        using var tx = doc.Database.BeginTransaction(DatabaseChangedAction.Edited);
        try
        {
            Execute(tx, $"CREATE TABLE IF NOT EXISTS {Table} (test_guid TEXT PRIMARY KEY, test_name TEXT, rule_set TEXT, updated TEXT)");
            using (var cmd = tx.Connection.CreateCommand())
            {
                cmd.CommandText = $"INSERT OR REPLACE INTO {Table} (test_guid, test_name, rule_set, updated) VALUES (@g, @n, @r, @u)";
                cmd.Parameters.Add(new NavisworksParameter("@g", testGuid.ToString()));
                cmd.Parameters.Add(new NavisworksParameter("@n", testName ?? ""));
                cmd.Parameters.Add(new NavisworksParameter("@r", ToJson(copy)));
                cmd.Parameters.Add(new NavisworksParameter("@u", DateTime.Now.ToString("s")));
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
        catch
        {
            try { tx.Rollback(); } catch { /* already gone */ }
            throw;
        }
    }

    public static void Forget(Document doc, Guid testGuid)
    {
        using var tx = doc.Database.BeginTransaction(DatabaseChangedAction.Edited);
        try
        {
            Execute(tx, $"CREATE TABLE IF NOT EXISTS {Table} (test_guid TEXT PRIMARY KEY, test_name TEXT, rule_set TEXT, updated TEXT)");
            using (var cmd = tx.Connection.CreateCommand())
            {
                cmd.CommandText = $"DELETE FROM {Table} WHERE test_guid = @g";
                cmd.Parameters.Add(new NavisworksParameter("@g", testGuid.ToString()));
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
        catch
        {
            try { tx.Rollback(); } catch { /* already gone */ }
            throw;
        }
    }

    /// <summary>"Level › Grid › Proximity" — a short description of a setup for the UI.</summary>
    public static string Describe(RuleSet set)
    {
        if (set?.Rules == null || set.Rules.Count == 0) return "no rules";
        var parts = new List<string>();
        foreach (var r in set.Rules)
        {
            parts.Add(r.Kind switch
            {
                RuleKind.Level => "Level",
                RuleKind.NearestGrid => "Grid",
                RuleKind.Property => r.PropertyName,
                RuleKind.ModelPair => "Model pair",
                RuleKind.SharedElement => "Shared element",
                RuleKind.Proximity => "Proximity",
                RuleKind.Zone => "Zone",
                RuleKind.Room => "Room",
                _ => r.Kind.ToString(),
            });
        }
        return string.Join(" › ", parts);
    }

    private static void Execute(NavisworksTransaction tx, string sql)
    {
        using var cmd = tx.Connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static string ToJson(RuleSet set)
    {
        using var ms = new MemoryStream();
        new DataContractJsonSerializer(typeof(RuleSet)).WriteObject(ms, set);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static RuleSet FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(json));
            var set = (RuleSet)new DataContractJsonSerializer(typeof(RuleSet)).ReadObject(ms);
            if (set == null) return null;
            set.Rules ??= new List<RuleDefinition>();
            set.Rules.RemoveAll(r => r == null);
            set.Statuses ??= new List<string> { "New", "Active", "Reviewed" };
            set.Separator ??= " | ";
            set.Prefix ??= "";
            return set;
        }
        catch (Exception ex)
        {
            Logger.Error("A remembered grouping setup could not be read; ignoring it.", ex);
            return null;
        }
    }
}
