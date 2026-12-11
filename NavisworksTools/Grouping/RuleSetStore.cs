using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;

namespace NavisworksClashGrouping.Grouping;

/// <summary>
/// Saves rule sets to %AppData%\ValorVDC\NavisworksTools\rulesets.json. The file is
/// plain JSON so a team can share one copy (e.g. put it in a synced folder and
/// point NAVISTOOLS_RULESETS at it).
/// </summary>
public static class RuleSetStore
{
    public static string FilePath
    {
        get
        {
            var overridePath = Environment.GetEnvironmentVariable("NAVISTOOLS_RULESETS");
            if (!string.IsNullOrWhiteSpace(overridePath)) return overridePath;
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ValorVDC", "NavisworksTools", "rulesets.json");
        }
    }

    public static List<RuleSet> Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                using var fs = File.OpenRead(FilePath);
                var list = (List<RuleSet>)new DataContractJsonSerializer(typeof(List<RuleSet>)).ReadObject(fs);
                if (list != null && list.Count > 0)
                {
                    foreach (var s in list) Normalize(s);
                    return list;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"Could not read rule sets from '{FilePath}'. Using defaults.", ex);
        }
        return new List<RuleSet>();
    }

    public static void Save(IEnumerable<RuleSet> sets)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var tmp = FilePath + ".tmp";
        using (var fs = File.Create(tmp))
        using (var w = JsonReaderWriterFactory.CreateJsonWriter(fs, Encoding.UTF8, ownsStream: false, indent: true))
        {
            new DataContractJsonSerializer(typeof(List<RuleSet>)).WriteObject(w, sets.ToList());
        }
        if (File.Exists(FilePath)) File.Delete(FilePath);
        File.Move(tmp, FilePath);
    }

    /// <summary>DataContract deserialisation skips constructors; fill anything missing.</summary>
    private static void Normalize(RuleSet s)
    {
        s.Name ??= "Unnamed";
        s.Rules ??= new List<RuleDefinition>();
        s.Rules.RemoveAll(r => r == null);
        s.Statuses ??= new List<string> { "New", "Active", "Reviewed" };
        s.Prefix ??= string.Empty;
        if (string.IsNullOrEmpty(s.Separator)) s.Separator = " | ";
        if (s.MinGroupSize < 1) s.MinGroupSize = 1;
        if (s.NumberStart < 1) s.NumberStart = 1;
        if (s.NumberDigits < 1) s.NumberDigits = 3;
        s.NumberSeparator ??= " - ";
        if (string.IsNullOrWhiteSpace(s.LeftoverName)) s.LeftoverName = RuleSet.DefaultLeftoverName;
        foreach (var r in s.Rules)
        {
            r.Category ??= string.Empty;
            r.PropertyName ??= string.Empty;
            if (r.Distance <= 0 && (r.Kind == RuleKind.Zone)) r.Distance = 10;
        }
    }

}
