using System;
using System.IO;
using System.Linq;

namespace TwEtf.Core;

/// <summary>
/// 資料庫（持股快照、快取、ETF 名冊）存放位置。
/// 指定的位置記在 %LOCALAPPDATA%\TwEtfRanking\data_location.txt；沒有指定就用預設位置。
/// 可以放在 D 槽、隨身碟或網路磁碟（例如公司伺服器分享資料夾）。
/// </summary>
public static class DataLocation
{
    public static string DefaultPath => DataService.DefaultRoot();
    static string PointerFile => Path.Combine(DataService.DefaultRoot(), "data_location.txt");

    /// <summary>目前使用的資料位置（指定的資料夾無法使用時退回預設，並在 Warning 說明）</summary>
    public static string Resolve(out string? warning)
    {
        warning = null;
        try
        {
            if (File.Exists(PointerFile))
            {
                var p = File.ReadAllText(PointerFile).Trim();
                if (p != "")
                {
                    if (Directory.Exists(p) && CanWrite(p)) return p;
                    warning = $"指定的資料位置「{p}」目前無法使用（磁碟未連線或沒有寫入權限），暫時改用預設位置。";
                }
            }
        }
        catch (Exception ex) { warning = "讀取資料位置設定失敗：" + ex.Message; }
        return DefaultPath;
    }

    public static bool IsCustom => File.Exists(PointerFile) && File.ReadAllText(PointerFile).Trim() != "";

    /// <summary>設定新位置（null 或空字串＝還原預設）</summary>
    public static void Set(string? path)
    {
        Directory.CreateDirectory(DataService.DefaultRoot());
        if (string.IsNullOrWhiteSpace(path) || SamePath(path, DefaultPath)) { if (File.Exists(PointerFile)) File.Delete(PointerFile); return; }
        File.WriteAllText(PointerFile, Path.GetFullPath(path));
    }

    public static bool CanWrite(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var f = Path.Combine(dir, ".write_test_" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(f, "x");
            File.Delete(f);
            return true;
        }
        catch { return false; }
    }

    /// <summary>資料夾內是否已有本程式的資料</summary>
    public static bool HasData(string dir) =>
        Directory.Exists(Path.Combine(dir, "holdings")) || File.Exists(Path.Combine(dir, "etf_registry.json"));

    /// <summary>把資料（holdings、cache、名冊）複製到新位置；已存在且較新的檔案不覆蓋。回傳複製檔數</summary>
    public static int Copy(string from, string to, Action<int>? progress = null)
    {
        if (SamePath(from, to)) return 0;
        int n = 0;
        foreach (var sub in new[] { "holdings", "cache" })
        {
            var src = Path.Combine(from, sub);
            if (!Directory.Exists(src)) continue;
            foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
            {
                var dst = Path.Combine(to, sub, Path.GetRelativePath(src, f));
                if (File.Exists(dst) && File.GetLastWriteTimeUtc(dst) >= File.GetLastWriteTimeUtc(f)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(f, dst, true);
                if (++n % 200 == 0) progress?.Invoke(n);
            }
        }
        var reg = Path.Combine(from, "etf_registry.json");
        if (File.Exists(reg) && !File.Exists(Path.Combine(to, "etf_registry.json"))) { File.Copy(reg, Path.Combine(to, "etf_registry.json")); n++; }
        return n;
    }

    /// <summary>資料夾大小（MB）與持股快照檔數</summary>
    public static (double Mb, int Snapshots) Stats(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return (0, 0);
            var files = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).ToList();
            var h = Path.Combine(dir, "holdings");
            return (Math.Round(files.Sum(f => f.Length) / 1048576.0, 1), Directory.Exists(h) ? Directory.EnumerateFiles(h, "*.json", SearchOption.AllDirectories).Count() : 0);
        }
        catch { return (0, 0); }
    }

    public static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
