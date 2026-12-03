using System;
using System.Collections.Generic;
using System.Linq;

namespace TwEtf.Core;

/// <summary>由日收盤與配息紀錄計算含息報酬、波動度、回撤、配息指標</summary>
public static class Metrics
{
    /// <summary>含息總報酬指數：除息日把配息加回（等同配息再投入）</summary>
    public static List<(DateTime Date, double Tr)> TotalReturnIndex(PriceHistory h)
    {
        var pts = h.Points.Where(p => p.Close > 0).OrderBy(p => p.Date).ToList();
        var res = new List<(DateTime, double)>(pts.Count);
        if (pts.Count == 0) return res;
        // 配息歸到「除息日當天或之後第一個交易日」
        var divByDate = new Dictionary<DateTime, decimal>();
        foreach (var d in h.Dividends)
        {
            var t = pts.FirstOrDefault(p => p.Date >= d.ExDate.Date);
            if (t == null) continue;
            divByDate[t.Date] = divByDate.GetValueOrDefault(t.Date) + d.Amount;
        }
        double idx = 1;
        res.Add((pts[0].Date, idx));
        for (int i = 1; i < pts.Count; i++)
        {
            divByDate.TryGetValue(pts[i].Date.Date, out var div);
            idx *= (double)(pts[i].Close + div) / (double)pts[i - 1].Close;
            res.Add((pts[i].Date, idx));
        }
        return res;
    }

    /// <summary>取 date 當天或之前最近一筆的指數值</summary>
    static double? ValueAtOrBefore(List<(DateTime Date, double Tr)> s, DateTime date)
    {
        int lo = 0, hi = s.Count - 1, ans = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (s[mid].Date <= date) { ans = mid; lo = mid + 1; } else hi = mid - 1;
        }
        return ans < 0 ? null : s[ans].Tr;
    }

    static decimal? Ret(List<(DateTime Date, double Tr)> s, DateTime from, bool requireFullPeriod = true)
    {
        if (s.Count < 2) return null;
        if (requireFullPeriod && s[0].Date > from.AddDays(7)) return null; // 上市未滿區間
        var a = ValueAtOrBefore(s, from) ?? s[0].Tr;
        var b = s[^1].Tr;
        return a <= 0 ? null : (decimal)Math.Round((b / a - 1) * 100, 2);
    }

    public static void Apply(EtfInfo e, PriceHistory h, bool overwriteReturns = true)
    {
        var s = TotalReturnIndex(h);
        if (s.Count < 2) return;
        var last = s[^1].Date;
        var lastPt = h.Points.OrderBy(p => p.Date).Last();
        e.PriceDate = last;
        e.Close ??= lastPt.Close;
        if (overwriteReturns || e.Ret1M == null)
        {
            e.Ret1W = Ret(s, last.AddDays(-7));
            e.Ret1M = Ret(s, last.AddMonths(-1));
            e.Ret3M = Ret(s, last.AddMonths(-3));
            e.Ret6M = Ret(s, last.AddMonths(-6));
            e.RetYtd = Ret(s, new DateTime(last.Year - 1, 12, 31), requireFullPeriod: false);
            e.Ret1Y = Ret(s, last.AddYears(-1));
            e.Ret3Y = Ret(s, last.AddYears(-3));
            e.Ret5Y = Ret(s, last.AddYears(-5));
            e.RetSinceList = (decimal)Math.Round((s[^1].Tr / s[0].Tr - 1) * 100, 2);
        }
        if (e.Ret3Y is decimal r3) e.Ret3YAnn = (decimal)Math.Round((Math.Pow(1 + (double)r3 / 100, 1.0 / 3) - 1) * 100, 2);

        // 近一年波動度與最大回撤
        var yr = s.Where(p => p.Date > last.AddYears(-1)).ToList();
        if (yr.Count > 60)
        {
            var rets = new List<double>();
            for (int i = 1; i < yr.Count; i++) rets.Add(Math.Log(yr[i].Tr / yr[i - 1].Tr));
            var mean = rets.Average();
            var sd = Math.Sqrt(rets.Sum(x => (x - mean) * (x - mean)) / (rets.Count - 1));
            e.Volatility1Y = (decimal)Math.Round(sd * Math.Sqrt(252) * 100, 2);
            double peak = yr[0].Tr, mdd = 0;
            foreach (var p in yr) { peak = Math.Max(peak, p.Tr); mdd = Math.Min(mdd, p.Tr / peak - 1); }
            e.MaxDrawdown1Y = (decimal)Math.Round(mdd * 100, 2);
        }

        if (h.Dividends.Count > 0 && e.Dividends.Count == 0) e.Dividends = h.Dividends.OrderBy(d => d.ExDate).ToList();
        ApplyDividends(e, last);
    }

    /// <summary>依 e.Dividends 計算近 12 個月配息、殖利率、頻率</summary>
    public static void ApplyDividends(EtfInfo e, DateTime? asOf = null)
    {
        var today = asOf ?? DateTime.Today;
        var divs = e.Dividends.Where(d => d.Amount > 0).OrderBy(d => d.ExDate).ToList();
        if (divs.Count == 0) { e.DivTtm = 0; e.DivCountTtm = 0; e.YieldTtm = 0; e.DivPerYear = 0; return; }
        // 用 「最後一次除息往前 12 個月」，避免剛好跨期少算一次（例如季配差幾天）
        var ttm = divs.Where(d => d.ExDate > today.AddDays(-365) && d.ExDate <= today.AddDays(1)).ToList();
        e.DivTtm = ttm.Sum(d => d.Amount);
        e.DivCountTtm = ttm.Count;
        var lastD = divs[^1];
        e.LastDiv = lastD.Amount;
        e.LastExDate = lastD.ExDate;
        // 推估每年次數：近一年次數與最近配息間隔取大（剛上市或下一次已公告未除息時，近一年次數會少算）
        int freq = ttm.Count;
        if (divs.Count >= 2)
        {
            var gap = (divs[^1].ExDate - divs[^2].ExDate).TotalDays;
            int byGap = gap < 45 ? 12 : gap < 120 ? 4 : gap < 240 ? 2 : 1;
            freq = Math.Max(freq, byGap);
        }
        else if (freq == 0) freq = 1;
        if (divs[^1].ExDate < today.AddDays(-550)) freq = 0; // 一年半以上沒配息
        e.DivPerYear = freq;
        if (e.Close is decimal c && c > 0)
        {
            e.YieldTtm = Math.Round(e.DivTtm.Value / c * 100, 2);
            e.LastDivYield = freq == 0 ? 0 : Math.Round(lastD.Amount * freq / c * 100, 2);
        }
    }

    public static void ApplyHoldings(EtfInfo e, HoldingsSnapshot? s)
    {
        if (s == null || s.Items.Count == 0) return;
        e.HoldingsDate = s.Date;
        e.HoldingsSource = s.Source;
        e.HoldingsCount = s.Items.Count;
        var top = s.Items.OrderByDescending(i => i.Weight ?? 0).ToList();
        e.TopHolding = top[0].Name + (top[0].Weight is decimal w ? $" {w:0.##}%" : "");
        e.Top10Weight = top.Take(10).Sum(i => i.Weight ?? 0);
    }
}
