using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TwEtf.Core;

/// <summary>
/// ETF 清單：證交所 e添富「投資篩選器」(上市 ETF：規模、受益人數、收盤、發行人)
/// ＋ 櫃買中心每日收盤（上櫃 ETF，多為債券 ETF）。分類以 e添富篩選條件逐類查詢標記。
/// </summary>
public static class EtfListSource
{
    const string ProductsUrl = "https://www.twse.com.tw/zh/ETFortune/ajaxProductsResult";
    const string Referer = "https://www.twse.com.tw/zh/ETFortune/products";
    const string TpexQuotes = "https://www.tpex.org.tw/openapi/v1/tpex_mainboard_daily_close_quotes";
    public const string HighDividendTag = "ff808081899b8efc0189aa050440001c";

    // 分類查詢：表單欄位 → 顯示分類（後面的覆蓋前面的）
    static readonly (string Form, string Cat)[] CategoryQueries =
    {
        ("assetType=Bond", "債券"),
        ("assetType=MultiAsset", "多資產"),
        ("assetType=RawMaterial", "原物料/期貨"),
        ("assetType=FX", "貨幣"),
        ("assetType=REITs", "REITs"),
        ("rewardType=L", "槓桿"),
        ("rewardType=I", "反向"),
        ("managerType=Active", "ACTIVE"),
    };

    public static async Task<List<EtfInfo>> GetAsync(string cacheDir, Action<string> log, CancellationToken ct, bool force = false, bool offline = false)
    {
        var age = offline ? TimeSpan.MaxValue : force ? TimeSpan.Zero : TimeSpan.FromHours(6);
        var dayAge = offline ? TimeSpan.MaxValue : force ? TimeSpan.Zero : TimeSpan.FromDays(1);
        if (offline) ct = new CancellationToken(true);
        var all = await Http.CachedAsync(Path.Combine(cacheDir, "list", "twse_all.json"), age,
            () => Http.GetStringAsync(ProductsUrl, ct, postForm: "", referer: Referer), s => s.Contains("\"success\""));
        var list = all == null ? new List<EtfInfo>() : ParseProducts(all);
        log($"上市 ETF：{list.Count} 檔（證交所 e添富）");
        var byCode = list.ToDictionary(e => e.Code, StringComparer.OrdinalIgnoreCase);

        foreach (var (form, cat) in CategoryQueries)
        {
            try
            {
                var name = Regex.Replace(form, "[^A-Za-z]", "_");
                var s = await Http.CachedAsync(Path.Combine(cacheDir, "list", $"twse_{name}.json"), dayAge,
                    () => Http.GetStringAsync(ProductsUrl, ct, postForm: form, referer: Referer), x => x.Contains("\"success\""));
                if (s == null) continue;
                var sub = ParseProducts(s);
                if (sub.Count >= list.Count && list.Count > 0) { log($"分類 {cat} 查詢未生效（回傳全部），略過"); continue; }
                foreach (var e in sub)
                    if (byCode.TryGetValue(e.Code, out var x))
                    {
                        if (cat == "ACTIVE") x.ActiveFlag = true;   // 主動/被動是另一個維度，不覆蓋資產分類
                        else x.Category = cat;
                    }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { log($"分類 {cat} 查詢失敗：{ex.Message}"); }
        }
        try
        {
            var s = await Http.CachedAsync(Path.Combine(cacheDir, "list", "twse_highdiv.json"), dayAge,
                () => Http.GetStringAsync(ProductsUrl, ct, postForm: "hashtag=" + HighDividendTag, referer: Referer), x => x.Contains("\"success\""));
            if (s != null)
            {
                var sub = ParseProducts(s);
                if (sub.Count < list.Count)
                    foreach (var e in sub) if (byCode.TryGetValue(e.Code, out var x)) x.HighDividend = true;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        foreach (var e in list.Where(e => string.IsNullOrEmpty(e.Category)))
            e.Category = GuessStockRegion(e);

        // 上櫃 ETF
        try
        {
            var tp = await Http.CachedAsync(Path.Combine(cacheDir, "list", "tpex_quotes.json"), age,
                () => Http.GetStringAsync(TpexQuotes, ct), x => x.TrimStart().StartsWith("["));
            if (tp != null)
            {
                int n = 0;
                foreach (var e in ParseTpex(tp))
                    if (!byCode.ContainsKey(e.Code)) { list.Add(e); byCode[e.Code] = e; n++; }
                log($"上櫃 ETF：{n} 檔（櫃買中心）");
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { log("櫃買 ETF 清單失敗：" + ex.Message); }
        return list;
    }

    public static List<EtfInfo> ParseProducts(string json)
    {
        var res = new List<EtfInfo>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return res;
        foreach (var x in data.EnumerateArray())
        {
            string? S(string k) => x.TryGetProperty(k, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : null;
            var code = S("stockNo")?.Trim();
            if (string.IsNullOrEmpty(code)) continue;
            res.Add(new EtfInfo
            {
                Code = code,
                Name = S("stockName")?.Trim() ?? "",
                ListDate = S("listingDate") ?? "",
                Index = S("indexName") ?? "",
                AumYi = Num.Parse(S("totalAv")),
                Close = Num.Parse(S("close1")),
                Holders = Num.Parse(S("holders")) is decimal h ? (long)h : null,
                AvgValueMillion = Num.Parse(S("valueYTD")),
                Issuer = ShortIssuer(S("issuer") ?? ""),
                Market = "上市",
            });
        }
        return res;
    }

    static readonly Regex TpexEtfCode = new(@"^00\d{2,4}[A-Z]?$", RegexOptions.Compiled);

    public static List<EtfInfo> ParseTpex(string json)
    {
        var res = new List<EtfInfo>();
        using var doc = JsonDocument.Parse(json);
        foreach (var x in doc.RootElement.EnumerateArray())
        {
            string? S(params string[] ks) { foreach (var k in ks) if (x.TryGetProperty(k, out var v) && v.ValueKind != JsonValueKind.Null) return v.ToString(); return null; }
            var code = S("SecuritiesCompanyCode", "Code")?.Trim() ?? "";
            if (!TpexEtfCode.IsMatch(code)) continue;
            var name = S("CompanyName", "Name")?.Trim() ?? "";
            var e = new EtfInfo { Code = code, Name = name, Market = "上櫃", Close = Num.Parse(S("Close", "ClosingPrice")), Issuer = IssuerFromName(name) };
            e.ActiveFlag = code.EndsWith("A");
            e.Category = code.EndsWith("B") ? "債券" : code.EndsWith("L") ? "槓桿" : code.EndsWith("R") ? "反向" : GuessStockRegion(e);
            res.Add(e);
        }
        return res;
    }

    static readonly string[] ForeignWords = { "美國", "美股", "全球", "日本", "日經", "中國", "陸股", "滬深", "上証", "恒生", "香港", "印度", "越南", "韓國", "歐洲", "德國", "東協", "亞洲", "新興",
        "S&P", "標普", "NASDAQ", "那斯達克", "費城", "道瓊", "MSCI全球", "國際", "海外", "TOPIX", "NYSE", "FANG", "Nasdaq" };

    public static string GuessStockRegion(EtfInfo e)
    {
        var s = e.Name + " " + e.Index;
        if (e.Code.EndsWith("B")) return "債券";
        if (e.Code.EndsWith("L")) return "槓桿";
        if (e.Code.EndsWith("R")) return "反向";
        if (e.Code.EndsWith("U")) return "原物料/期貨";
        return ForeignWords.Any(w => s.Contains(w, StringComparison.OrdinalIgnoreCase)) ? "國外股票" : "台股";
    }

    public static string ShortIssuer(string full)
    {
        var s = full.Replace("證券投資信託股份有限公司", "").Replace("證券投資信託事業股份有限公司", "").Replace("股份有限公司", "").Replace("證券投資信託", "").Trim();
        return s;
    }

    static readonly string[] Issuers = { "元大", "富邦", "國泰", "群益", "復華", "中信", "統一", "野村", "永豐", "凱基", "兆豐", "第一金", "台新", "新光", "大華銀", "街口", "華南永昌", "摩根", "貝萊德", "安聯", "聯博", "富蘭克林", "富達", "路博邁", "施羅德", "柏瑞", "瀚亞", "日盛", "合庫", "玉山", "宏利", "鋒裕", "保德信", "景順" };
    public static string IssuerFromName(string name) => Issuers.FirstOrDefault(i => name.Contains(i)) ?? "";
}
