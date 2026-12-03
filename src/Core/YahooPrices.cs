using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TwEtf.Core;

/// <summary>Yahoo Finance 日線（收盤＋配息），用來計算含息報酬、波動度、配息</summary>
public static class YahooPrices
{
    public static string Symbol(EtfInfo e) => e.Code + (e.Market == "上櫃" ? ".TWO" : ".TW");

    public static string Url(string symbol, string range = "10y") =>
        $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(symbol)}?range={range}&interval=1d&events=div%7Csplit";

    public static async Task<PriceHistory?> GetAsync(EtfInfo e, string cacheDir, CancellationToken ct, bool force = false)
    {
        var file = Path.Combine(cacheDir, "prices", e.Code + ".json");
        // 收盤後才會有新資料：快取 6 小時
        var json = await Http.CachedAsync(file, force ? TimeSpan.Zero : TimeSpan.FromHours(6), async () =>
        {
            try { return await Http.GetStringAsync(Url(Symbol(e)), ct, retries: 1); }
            catch when (!ct.IsCancellationRequested)
            {
                // 上市/上櫃判斷錯時換另一個後綴
                var alt = e.Code + (e.Market == "上櫃" ? ".TW" : ".TWO");
                return await Http.GetStringAsync(Url(alt), ct, retries: 1);
            }
        }, s => s.Contains("\"timestamp\""));
        if (json == null) return null;
        var h = Parse(json);
        if (h != null) h.Code = e.Code;
        return h;
    }

    public static PriceHistory? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var res = doc.RootElement.GetProperty("chart").GetProperty("result");
        if (res.ValueKind != JsonValueKind.Array || res.GetArrayLength() == 0) return null;
        var r = res[0];
        if (!r.TryGetProperty("timestamp", out var ts)) return null;
        int offset = r.TryGetProperty("meta", out var meta) && meta.TryGetProperty("gmtoffset", out var go) ? go.GetInt32() : 28800;
        var q = r.GetProperty("indicators").GetProperty("quote")[0];
        var close = q.GetProperty("close");
        JsonElement? adj = r.GetProperty("indicators").TryGetProperty("adjclose", out var a) ? a[0].GetProperty("adjclose") : null;
        var h = new PriceHistory { FetchedAt = DateTime.Now };
        int n = ts.GetArrayLength();
        DateTime? prev = null;
        for (int i = 0; i < n; i++)
        {
            if (close[i].ValueKind != JsonValueKind.Number) continue;
            var d = DateTimeOffset.FromUnixTimeSeconds(ts[i].GetInt64() + offset).UtcDateTime.Date;
            var c = close[i].GetDecimal();
            if (c <= 0) continue;
            var ac = adj is JsonElement aj && aj[i].ValueKind == JsonValueKind.Number ? aj[i].GetDecimal() : c;
            if (prev == d) h.Points[^1] = new PricePoint(d, Math.Round(c, 4), ac); // 同日重複（盤中最後一筆）
            else h.Points.Add(new PricePoint(d, Math.Round(c, 4), ac));
            prev = d;
        }
        if (r.TryGetProperty("events", out var ev) && ev.TryGetProperty("dividends", out var divs))
            foreach (var p in divs.EnumerateObject())
            {
                var amt = p.Value.GetProperty("amount").GetDecimal();
                var d = DateTimeOffset.FromUnixTimeSeconds(p.Value.GetProperty("date").GetInt64() + offset).UtcDateTime.Date;
                if (amt > 0) h.Dividends.Add(new Dividend(d, Math.Round(amt, 4)));
            }
        h.Dividends = DedupeDividends(h.Dividends);
        return h;
    }

    /// <summary>Yahoo 偶爾同一次配息出現兩筆（日期差 1~3 天、金額相同），只留第一筆</summary>
    public static List<Dividend> DedupeDividends(IEnumerable<Dividend> divs)
    {
        var res = new List<Dividend>();
        foreach (var d in divs.OrderBy(d => d.ExDate))
            if (!res.Any(x => Math.Abs((x.ExDate - d.ExDate).TotalDays) <= 5 && x.Amount == d.Amount)) res.Add(d);
        return res;
    }
}
