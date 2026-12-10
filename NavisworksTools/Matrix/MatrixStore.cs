using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;

namespace NavisworksClashGrouping.Matrix;

/// <summary>
/// Saves matrices to %AppData%\ValorVDC\NavisworksTools\matrices.json (or the file named
/// by NAVISTOOLS_MATRICES, so a team can share one copy). Single matrices can also be
/// exported to and imported from their own .json file.
/// </summary>
public static class MatrixStore
{
    public static string FilePath
    {
        get
        {
            var overridePath = Environment.GetEnvironmentVariable("NAVISTOOLS_MATRICES");
            if (!string.IsNullOrWhiteSpace(overridePath)) return overridePath;
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ValorVDC", "NavisworksTools", "matrices.json");
        }
    }

    public static List<ClashMatrix> Load()
    {
        try
        {
            if (File.Exists(FilePath)) return Read(FilePath);
        }
        catch (Exception ex)
        {
            Logger.Error($"Could not read clash matrices from '{FilePath}'.", ex);
        }
        return new List<ClashMatrix>();
    }

    public static void Save(IEnumerable<ClashMatrix> matrices) => Write(FilePath, matrices.ToList());

    /// <summary>Reads a file holding either one matrix or a list of them.</summary>
    public static List<ClashMatrix> Read(string path)
    {
        var text = File.ReadAllText(path).TrimStart();
        var bytes = Encoding.UTF8.GetBytes(text);
        using var ms = new MemoryStream(bytes);
        List<ClashMatrix> list;
        if (text.StartsWith("["))
            list = (List<ClashMatrix>)new DataContractJsonSerializer(typeof(List<ClashMatrix>)).ReadObject(ms);
        else
            list = new List<ClashMatrix> { (ClashMatrix)new DataContractJsonSerializer(typeof(ClashMatrix)).ReadObject(ms) };

        list = list?.Where(m => m != null).ToList() ?? new List<ClashMatrix>();
        foreach (var m in list) m.Normalize();
        return list;
    }

    public static void Write(string path, List<ClashMatrix> matrices)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        using (var fs = File.Create(tmp))
        using (var w = JsonReaderWriterFactory.CreateJsonWriter(fs, Encoding.UTF8, ownsStream: false, indent: true))
        {
            new DataContractJsonSerializer(typeof(List<ClashMatrix>)).WriteObject(w, matrices);
        }
        if (File.Exists(path)) File.Delete(path);
        File.Move(tmp, path);
    }
}
