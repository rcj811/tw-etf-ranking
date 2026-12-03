using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TwEtf.Core;

/// <summary>
/// MoneyDJ 配息紀錄（近兩年，含已公告未除息）。與 Yahoo 配息互相補足：
/// Yahoo 歷史長但偶有重複/遺漏；MoneyDJ 為投信公告資料，並可得知下次配息。
/// 表格欄位：除息日｜登記日｜(空)｜發放日｜幣別｜配息總額｜年化配息率；
/// 實際股價下跌的交易日與 Yahoo 一致的是「登記日」欄（MoneyDJ 的除息日欄是最後買進日）。
/// </summary>
public static class MoneyDjDividends
{
    public static string Url(string code) => $"https://www.moneydj.com/ETF/X/Basic/Basic0005.xdjhtm?etfid={code}.TW";

    public static async Task<List<DividendRecord>?> GetAsync(EtfInfo e, string cacheDir, CancellationToken ct, bool force = false, bool offline = false)
    {
        var file = Path.Combine(cacheDir, "divs", e.Code + ".txt");
        if (offline && !File.Exists(file)) return null;
        var age = offline ? TimeSpan.MaxValue : force ? TimeSpan.Zero : TimeSpan.FromHours(20);
        var txt = await Http.CachedAsync(file, age, async () => Extract(await Http.GetStringAsync(Url(e.Code), ct, retries: 1)), s => s.StartsWith("OK"));
        return txt == null ? null : Parse(txt);
    }

    static readonly Regex Row = new(@"<tr[^>]*>(.*?)</tr>", RegexOptions.Singleline | RegexOptions.Compiled);
    static readonly Regex Cell = new(@"<td[^>]*>(.*?)</td>", RegexOptions.Singleline | RegexOptions.Compiled);
    static readonly Regex DateRe = new(@"^\d{4}/\d{1,2}/\d{1,2}$", RegexOptions.Compiled);

    /// <summary>把 HTML 轉成精簡文字：每列一行，欄位以 | 分隔（第一行為 OK 標記）</summary>
    public static string Extract(string html)
    {
        int i = html.IndexOf("除息日", StringComparison.Ordinal);
        var lines = new List<string> { "OK" };
        if (i < 0) return string.Join("\n", lines);
        int end = html.IndexOf("</table>", i, StringComparison.Ordinal);
        var part = end > i ? html.Substring(i, end - i) : html.Substring(i);
        foreach (Match r in Row.Matches(part))
        {
            var cells = Cell.Matches(r.Groups[1].Value).Select(c => WebUtility.HtmlDecode(Regex.Replace(c.Groups[1].Value, "<[^>]+>", "")).Trim()).ToList();
            if (cells.Count >= 5 && DateRe.IsMatch(cells[0])) lines.Add(string.Join("|", cells));
        }
        return string.Join("\n", lines);
    }

    public static List<DividendRecord> Parse(string txt)
    {
        var res = new List<DividendRecord>();
        foreach (var line in txt.Split('\n').Skip(1))
        {
            var c = line.Split('|').Select(x => x.Trim()).ToList();
            var dates = c.Where(x => DateRe.IsMatch(x)).Select(x => DateTime.ParseExact(x, "yyyy/M/d", CultureInfo.InvariantCulture)).ToList();
            if (dates.Count == 0) continue;
            // 數字欄位：配息總額、年化配息率（排除幣別等文字）
            var nums = c.Where(x => !DateRe.IsMatch(x)).Select(Num.Parse).Where(x => x != null).Select(x => x!.Value).ToList();
            if (nums.Count == 0) continue;
            var ex = dates.Count >= 2 ? dates[1] : dates[0];         // 登記日欄 = 股價除息的交易日
            DateTime? pay = dates.Count >= 3 ? dates[2] : null;
            res.Add(new DividendRecord(ex, pay, nums[0], nums.Count > 1 ? nums[1] : null));
        }
        return res.OrderBy(r => r.ExDate).ToList();
    }

    /// <summary>把 MoneyDJ 紀錄併入 Yahoo 配息：Yahoo 沒有的補上；未來的設為下次配息</summary>
    public static List<Dividend> Merge(IEnumerable<Dividend> yahoo, List<DividendRecord> mdj, DateTime today, EtfInfo e)
    {
        var list = YahooPrices.DedupeDividends(yahoo);
        foreach (var r in mdj.Where(r => r.ExDate <= today))
            if (!list.Any(d => Math.Abs((d.ExDate - r.ExDate).TotalDays) <= 7 && Math.Abs(d.Amount - r.Amount) < 0.0005m))
                list.Add(new Dividend(r.ExDate, r.Amount));
        var next = mdj.Where(r => r.ExDate > today).OrderBy(r => r.ExDate).FirstOrDefault();
        e.NextExDate = next?.ExDate; e.NextDiv = next?.Amount;
        e.DividendRecords = mdj;
        return list.OrderBy(d => d.ExDate).ToList();
    }
}
