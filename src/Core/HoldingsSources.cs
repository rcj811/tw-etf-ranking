using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TwEtf.Core;

public interface IHoldingsSource
{
    string Name { get; }
    bool Supports(EtfInfo e);
    Task<HoldingsSnapshot?> GetAsync(EtfInfo e, CancellationToken ct);
}

/// <summary>
/// MoneyDJ「全部持股」頁：主動、被動、國內外 ETF 共用一種格式，含股數、資料日期。
/// 主動式 ETF 為每日更新（投信每日揭露後彙整）。
/// </summary>
public class MoneyDjHoldings : IHoldingsSource
{
    public string Name => "MoneyDJ";
    public bool Supports(EtfInfo e) => true;

    // MoneyDJ 的台灣 ETF 一律用 .TW（上櫃也是）
    public static string Url(EtfInfo e) => $"https://www.moneydj.com/ETF/X/Basic/Basic0007B.xdjhtm?etfid={e.Code}.TW";

    public async Task<HoldingsSnapshot?> GetAsync(EtfInfo e, CancellationToken ct)
    {
        var html = await Http.GetStringAsync(Url(e), ct, retries: 1);
        return Parse(html, e.Code);
    }

    static readonly Regex DateRe = new(@"資料日期[：:]\s*(\d{4}/\d{1,2}/\d{1,2})", RegexOptions.Compiled);
    static readonly Regex RowRe = new(@"<tr class=""(?:even|odd)"">(.*?)</tr>", RegexOptions.Compiled | RegexOptions.Singleline);
    static readonly Regex CellRe = new(@"<td[^>]*>(.*?)</td>", RegexOptions.Compiled | RegexOptions.Singleline);
    static readonly Regex NameCodeRe = new(@"^(.*)\(([^()]+)\)\s*$", RegexOptions.Compiled);

    public static HoldingsSnapshot? Parse(string html, string etfCode)
    {
        // 只取「持股明細」那一段表格
        int start = html.IndexOf("全部持股", StringComparison.Ordinal);
        if (start < 0) start = html.IndexOf("持股明細", StringComparison.Ordinal);
        if (start < 0) return null;
        var dm = DateRe.Match(html, start);
        if (!dm.Success) return null;
        var date = DateTime.ParseExact(dm.Groups[1].Value, "yyyy/M/d", CultureInfo.InvariantCulture);
        int tStart = html.IndexOf("<table", dm.Index, StringComparison.Ordinal);
        int tEnd = tStart < 0 ? -1 : html.IndexOf("</table>", tStart, StringComparison.Ordinal);
        if (tStart < 0 || tEnd < 0) return null;
        var table = html.Substring(tStart, tEnd - tStart);
        var snap = new HoldingsSnapshot { EtfCode = etfCode, Date = date, Source = "MoneyDJ", FetchedAt = DateTime.Now };
        foreach (Match r in RowRe.Matches(table))
        {
            var cells = CellRe.Matches(r.Groups[1].Value).Select(c => Clean(c.Groups[1].Value)).ToList();
            if (cells.Count < 2) continue;
            var h = new Holding();
            var nm = NameCodeRe.Match(cells[0]);
            if (nm.Success)
            {
                h.Name = nm.Groups[1].Value.Trim();
                var code = nm.Groups[2].Value.Trim();
                // 台股 2330.TW / 6488.TWO → 2330；國外 AAPL.US 保留 AAPL.US
                h.Code = Regex.IsMatch(code, @"^[0-9A-Z]{4,6}\.TWO?$") ? code.Split('.')[0] : code;
            }
            else h.Name = cells[0];
            h.Weight = Num.Parse(cells[1]);
            if (cells.Count > 2) h.Shares = Num.Parse(cells[2]);
            h.Kind = Classify(h);
            snap.Items.Add(h);
        }
        return snap.Items.Count == 0 ? null : snap;
    }

    static string Classify(Holding h)
    {
        var n = h.Name;
        if (n.Contains("期貨") || Regex.IsMatch(n, @"\d{6}\s*$")) return "期貨";
        if (n.Contains("現金") || n.Contains("保證金") || n.Contains("存款") || n.Contains("附買回")) return "現金";
        if (string.IsNullOrEmpty(h.Code) && Regex.IsMatch(n, @"\d+(\.\d+)?\s+\d{1,2}/\d{1,2}/\d{2,4}")) return "債券";
        return string.IsNullOrEmpty(h.Code) ? "其他" : "股票";
    }

    static string Clean(string s) => WebUtility.HtmlDecode(Regex.Replace(s, "<[^>]+>", "")).Trim();
}

/// <summary>群益投信官網 PCF API（群益發行的 ETF 官方每日持股，作為備援）</summary>
public class CapitalHoldings : IHoldingsSource
{
    public string Name => "群益投信官網";
    // ETF 代號 → 群益內部基金代碼（由官網商品頁取得，未知的會先查官網清單）
    public static readonly Dictionary<string, string> FundIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["00982A"] = "399",
    };
    public bool Supports(EtfInfo e) => e.Issuer.Contains("群益") && FundIds.ContainsKey(e.Code);

    public async Task<HoldingsSnapshot?> GetAsync(EtfInfo e, CancellationToken ct)
    {
        var json = await Http.GetStringAsync("https://www.capitalfund.com.tw/CFWeb/api/etf/buyback", ct,
            postJson: JsonSerializer.Serialize(new { fundId = FundIds[e.Code], date = (string?)null }), retries: 1);
        return Parse(json, e.Code);
    }

    public static HoldingsSnapshot? Parse(string json, string etf)
    {
        using var doc = JsonDocument.Parse(json);
        var data = doc.RootElement.GetProperty("data");
        var pcf = data.GetProperty("pcf");
        // date2 = 持股所屬日（前一營業日淨值日），date1 = 適用交易日
        var ds = pcf.TryGetProperty("date2", out var d2) ? d2.GetString() : pcf.GetProperty("date1").GetString();
        var snap = new HoldingsSnapshot { EtfCode = etf, Date = DateTime.Parse(ds!, CultureInfo.InvariantCulture).Date, Source = "群益投信官網", FetchedAt = DateTime.Now };
        if (data.TryGetProperty("stocks", out var stocks))
            foreach (var s in stocks.EnumerateArray())
            {
                string? G(params string[] k) { foreach (var x in k) if (s.TryGetProperty(x, out var v) && v.ValueKind != JsonValueKind.Null) return v.ToString(); return null; }
                snap.Items.Add(new Holding
                {
                    Code = G("stocNo", "stockNo", "code") ?? "",
                    Name = G("stocName", "stockName", "name") ?? "",
                    Shares = Num.Parse(G("share", "shares", "qty")),
                    Weight = Num.Parse(G("weight", "weights", "ratio")),
                    Kind = "股票",
                });
            }
        return snap.Items.Count == 0 ? null : snap;
    }
}

/// <summary>依序嘗試多個來源，取資料日期最新者</summary>
public class HoldingsFetcher
{
    readonly List<IHoldingsSource> sources;
    public HoldingsFetcher(params IHoldingsSource[] s) { sources = s.ToList(); }
    public static HoldingsFetcher Default() => new(new MoneyDjHoldings(), new CapitalHoldings());

    public async Task<(HoldingsSnapshot? Snap, string Log)> GetAsync(EtfInfo e, CancellationToken ct, DateTime? expectDate = null)
    {
        HoldingsSnapshot? best = null;
        var log = new List<string>();
        foreach (var src in sources.Where(s => s.Supports(e)))
        {
            try
            {
                var s = await src.GetAsync(e, ct);
                log.Add($"{src.Name}:{(s == null ? "無資料" : s.Date.ToString("MM/dd") + " " + s.Items.Count + "筆")}");
                if (s != null && (best == null || s.Date > best.Date)) best = s;
                // 已拿到預期日期（主動式應為最近營業日）就不必再試其他來源
                if (best != null && (expectDate == null || best.Date >= expectDate.Value)) break;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { log.Add($"{src.Name}:失敗({ex.Message})"); }
        }
        return (best, string.Join("；", log));
    }
}
