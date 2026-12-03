using System;
using System.IO;
using System.Text.Json;
using TwEtf.Core;

namespace TwEtf.App;

public class AppSettings
{
    public int RankIndex { get; set; }
    public string Category { get; set; } = "全部";
    public bool ExcludeLeverage { get; set; } = true;
    public int MinAum { get; set; }
    public int TopN { get; set; }
    public bool AutoAllHoldings { get; set; } = true;
    public bool AutoCheck { get; set; } = true;
    public bool ActiveTwOnly { get; set; }
    public float FontSize { get; set; } = 9.5f;

    static string FilePath => Path.Combine(DataService.DefaultRoot(), "settings.json");

    public static AppSettings Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); } catch { }
        return new();
    }

    public void Save()
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!); File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); } catch { }
    }
}
