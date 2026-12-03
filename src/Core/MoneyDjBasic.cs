using System;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TwEtf.Core;

/// <summary>MoneyDJ ETF 基本資料頁：規模、經理人、投資區域、費用率、折溢價（上櫃 ETF 的規模也從這裡來）</summary>
public static class MoneyDjBasic
{
    public static string Url(string code) => $"https://www.moneydj.com/ETF/X/Basic/Basic0004.xdjhtm?etfid={code}.TW";

    public static async Task<bool> FillAsync(EtfInfo e, string cacheDir, CancellationToken ct, bool force = false, bool offline = false)
    {
        var file = Path.Combine(cacheDir, "basic", e.Code + ".txt");
        var age = offline ? TimeSpan.MaxValue : force ? TimeSpan.Zero : TimeSpan.FromHours(20);
        if (offline && !File.Exists(file)) return false;
        var text = await Http.CachedAsync(file, age, async () => Extract(await Http.GetStringAsync(Url(e.Code), ct, retries: 1)), s => s.Contains("ETF名稱"));
        if (text == null) return false;
        Apply(e, text);
        return true;
    }

    /// <summary>只保留基本資料那段純文字（快取小、解析穩）</summary>
    public static string Extract(string html)
    {
        var t = Regex.Replace(html, "<script.*?</script>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        t = WebUtility.HtmlDecode(Regex.Replace(t, "<[^>]+>", " "));
        t = Regex.Replace(t, @"\s+", " ");
        int i = t.IndexOf("ETF名稱", StringComparison.Ordinal);
        return i < 0 ? "" : t.Substring(i, Math.Min(2000, t.Length - i));
    }

    static string? F(string t, string pattern)
    {
        var m = Regex.Match(t, pattern);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    public static void Apply(EtfInfo e, string t)
    {
        if (string.IsNullOrEmpty(e.Issuer)) e.Issuer = (F(t, @"發行公司 (\S+?)(?:投信)? ") ?? "").Replace("投信", "");
        var aum = F(t, @"ETF規模 ([\d,\.]+)\(百萬台幣\)");
        if (aum != null && Num.Parse(aum) is decimal m && (e.AumYi == null || e.Market == "上櫃")) e.AumYi = Math.Round(m / 100, 2);
        e.Manager = F(t, @"經理人 (.+?) 投資區域") ?? e.Manager;
        e.Region = F(t, @"投資區域 (\S+)") ?? e.Region;
        e.AssetClass = F(t, @"投資標的 (\S+)") ?? e.AssetClass;
        e.MgmtFee = Num.Parse(F(t, @"經理費\(%\) ([\d\.]+)"));
        e.ExpenseRatio = Num.Parse(F(t, @"總管理費用\(%\) ([\d\.]+)"));
        e.PremiumPct = Num.Parse(F(t, @"折溢價\(%\) (-?[\d\.]+)"));
        if (int.TryParse(F(t, @"成分股數 (\d+)"), out var n)) e.ConstituentCount = n;
        e.Website = F(t, @"官方網站連結 (https?://\S+)") ?? e.Website;
        if (string.IsNullOrEmpty(e.ListDate)) e.ListDate = F(t, @"上市日期 (\d{4}/\d{2}/\d{2})") ?? "";
        // 用投資區域修正台股/國外分類
        if (e.Category is "台股" or "國外股票" && !string.IsNullOrEmpty(e.Region))
            e.Category = e.Region == "台灣" ? "台股" : "國外股票";
    }
}
