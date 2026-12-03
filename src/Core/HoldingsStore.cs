using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace TwEtf.Core;

/// <summary>
/// 持股快照的本機儲存：holdings/{ETF}/{yyyyMMdd}.json，每個資料日期一份。
/// 主動式 ETF 每天累積一份，才能比對前後日的增減持。
/// </summary>
public class HoldingsStore
{
    readonly string root;
    static readonly JsonSerializerOptions Opt = new() { WriteIndented = false };

    public HoldingsStore(string root) { this.root = root; Directory.CreateDirectory(root); }

    string Dir(string etf) => Path.Combine(root, etf.ToUpperInvariant());

    public void Save(HoldingsSnapshot s)
    {
        if (s.Items.Count == 0) return;
        var d = Dir(s.EtfCode);
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, s.Date.ToString("yyyyMMdd") + ".json"), JsonSerializer.Serialize(s, Opt), Encoding.UTF8);
    }

    public List<DateTime> Dates(string etf)
    {
        var d = Dir(etf);
        if (!Directory.Exists(d)) return new();
        return Directory.GetFiles(d, "*.json")
            .Select(f => DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ? dt : (DateTime?)null)
            .Where(x => x != null).Select(x => x!.Value).OrderByDescending(x => x).ToList();
    }

    public HoldingsSnapshot? Load(string etf, DateTime date)
    {
        var f = Path.Combine(Dir(etf), date.ToString("yyyyMMdd") + ".json");
        if (!File.Exists(f)) return null;
        try { return JsonSerializer.Deserialize<HoldingsSnapshot>(File.ReadAllText(f), Opt); } catch { return null; }
    }

    public HoldingsSnapshot? Latest(string etf)
    {
        foreach (var d in Dates(etf)) { var s = Load(etf, d); if (s != null) return s; }
        return null;
    }

    /// <summary>早於 date 的最近一份快照（用來比對）</summary>
    public HoldingsSnapshot? Previous(string etf, DateTime date)
    {
        foreach (var d in Dates(etf).Where(d => d < date)) { var s = Load(etf, d); if (s != null) return s; }
        return null;
    }

    public IEnumerable<string> Etfs() => Directory.Exists(root)
        ? Directory.GetDirectories(root).Select(Path.GetFileName).Where(n => !string.IsNullOrEmpty(n))!.Cast<string>()
        : Enumerable.Empty<string>();
}

public static class HoldingsAnalyzer
{
    /// <summary>比較兩份快照；股數優先，沒有股數時用權重判斷（權重變動受股價影響，門檻 0.05%）</summary>
    /// <summary>
    /// 申贖因子：兩份快照共同持股「新股數/舊股數」的中位數。
    /// ETF 被申購或贖回時所有持股會同比例增減，用這個比例當基準，才看得出真正的加減碼。
    /// </summary>
    public static decimal FlowFactor(HoldingsSnapshot? oldS, HoldingsSnapshot newS)
    {
        if (oldS == null) return 1;
        var oldMap = oldS.Items.GroupBy(i => i.Key).ToDictionary(g => g.Key, g => Merge(g));
        var ratios = newS.Items.GroupBy(i => i.Key).Select(Merge)
            .Where(n => n.Shares is decimal ns && ns > 0 && oldMap.TryGetValue(n.Key, out var o) && o.Shares is decimal os && os > 0)
            .Select(n => n.Shares!.Value / oldMap[n.Key].Shares!.Value).OrderBy(x => x).ToList();
        if (ratios.Count < 3) return 1;
        var m = ratios.Count % 2 == 1 ? ratios[ratios.Count / 2] : (ratios[ratios.Count / 2 - 1] + ratios[ratios.Count / 2]) / 2;
        return Math.Round(m, 6);
    }

    /// <summary>扣除申贖後超過此 % 才算加碼/減碼</summary>
    public const decimal AdjThreshold = 1m;

    public static List<HoldingChange> Diff(HoldingsSnapshot? oldS, HoldingsSnapshot newS)
    {
        var flow = FlowFactor(oldS, newS);
        var oldMap = (oldS?.Items ?? new()).GroupBy(i => i.Key).ToDictionary(g => g.Key, g => Merge(g));
        var newMap = newS.Items.GroupBy(i => i.Key).ToDictionary(g => g.Key, g => Merge(g));
        var res = new List<HoldingChange>();
        foreach (var (k, n) in newMap)
        {
            var c = new HoldingChange { Key = k, Code = n.Code, Name = n.Name, NewShares = n.Shares, NewWeight = n.Weight };
            if (oldS == null) c.Kind = ChangeKind.不變;
            else if (!oldMap.TryGetValue(k, out var o)) c.Kind = ChangeKind.新增;
            else
            {
                c.OldShares = o.Shares; c.OldWeight = o.Weight;
                if (n.Shares is decimal ns && o.Shares is decimal os && os > 0)
                {
                    c.AdjPct = Math.Round((ns / (os * flow) - 1) * 100, 2);
                    c.Kind = c.AdjPct > AdjThreshold ? ChangeKind.加碼 : c.AdjPct < -AdjThreshold ? ChangeKind.減碼 : ChangeKind.不變;
                }
                else if (n.Weight is decimal nw && o.Weight is decimal ow)
                    c.Kind = nw - ow > 0.05m ? ChangeKind.加碼 : ow - nw > 0.05m ? ChangeKind.減碼 : ChangeKind.不變;
                else c.Kind = ChangeKind.不變;
            }
            res.Add(c);
        }
        if (oldS != null)
            foreach (var (k, o) in oldMap.Where(kv => !newMap.ContainsKey(kv.Key)))
                res.Add(new HoldingChange { Key = k, Code = o.Code, Name = o.Name, Kind = ChangeKind.剔除, OldShares = o.Shares, OldWeight = o.Weight, NewShares = 0, NewWeight = 0 });
        return res.OrderBy(c => c.Kind == ChangeKind.不變 ? 1 : 0).ThenByDescending(c => c.NewWeight ?? 0).ThenByDescending(c => c.OldWeight ?? 0).ToList();
    }

    static Holding Merge(IEnumerable<Holding> g)
    {
        var l = g.ToList();
        if (l.Count == 1) return l[0];
        return new Holding
        {
            Code = l[0].Code, Name = l[0].Name, Kind = l[0].Kind,
            Weight = l.Any(x => x.Weight != null) ? l.Sum(x => x.Weight ?? 0) : null,
            Shares = l.Any(x => x.Shares != null) ? l.Sum(x => x.Shares ?? 0) : null,
        };
    }

    /// <summary>
    /// 共識股：統計多檔 ETF 最新持股。changes 為各 ETF 與前一份快照的比較（可為 null）。
    /// aum 為各 ETF 規模（億）以估算持有金額。
    /// </summary>
    public static List<ConsensusRow> Consensus(IEnumerable<HoldingsSnapshot> latest,
        IDictionary<string, List<HoldingChange>>? changes, IDictionary<string, decimal?>? aum, bool stocksOnly = true)
    {
        var rows = new Dictionary<string, ConsensusRow>();
        foreach (var s in latest)
        {
            foreach (var h in s.Items.GroupBy(i => i.Key).Select(Merge))
            {
                if (stocksOnly && !LooksLikeStock(h)) continue;
                if (!rows.TryGetValue(h.Key, out var r)) rows[h.Key] = r = new ConsensusRow { Code = h.Code, Name = h.Name };
                r.EtfCount++;
                var w = h.Weight ?? 0;
                r.WeightSum += w;
                r.WeightMax = Math.Max(r.WeightMax, w);
                r.Etfs.Add($"{s.EtfCode}({w:0.##}%)");
                if (aum != null && aum.TryGetValue(s.EtfCode, out var a) && a is decimal av)
                    r.MarketValueYi = (r.MarketValueYi ?? 0) + Math.Round(av * w / 100, 2);
            }
            if (changes != null && changes.TryGetValue(s.EtfCode, out var ch))
                foreach (var c in ch)
                {
                    if (!rows.TryGetValue(c.Key, out var r))
                    {
                        if (c.Kind != ChangeKind.剔除) continue;
                        if (stocksOnly && !LooksLikeStock(new Holding { Code = c.Code, Name = c.Name })) continue;
                        rows[c.Key] = r = new ConsensusRow { Code = c.Code, Name = c.Name };
                    }
                    switch (c.Kind)
                    {
                        case ChangeKind.新增: r.NewCount++; break;
                        case ChangeKind.加碼: r.AddCount++; break;
                        case ChangeKind.減碼: r.CutCount++; break;
                        case ChangeKind.剔除: r.RemovedCount++; break;
                    }
                }
        }
        foreach (var r in rows.Values) r.Etfs = r.Etfs.OrderByDescending(x => x).ToList();
        return rows.Values.OrderByDescending(r => r.EtfCount).ThenByDescending(r => r.WeightSum).ToList();
    }

    /// <summary>判斷是否為股票（排除現金、期貨、保證金、債券、附買回）</summary>
    public static bool LooksLikeStock(Holding h)
    {
        if (!string.IsNullOrEmpty(h.Kind) && h.Kind != "股票") return false;
        var n = h.Name ?? "";
        string[] bad = { "現金", "保證金", "期貨", "應收", "應付", "附買回", "存款", "申贖", "CASH", "Cash", "其他" };
        if (bad.Any(n.Contains)) return false;
        return !string.IsNullOrWhiteSpace(h.Code);
    }

    /// <summary>反查：某檔股票被哪些 ETF 持有</summary>
    public static List<(string Etf, DateTime Date, Holding H)> WhoHolds(IEnumerable<HoldingsSnapshot> latest, string query)
    {
        query = query.Trim().ToUpperInvariant();
        var res = new List<(string, DateTime, Holding)>();
        foreach (var s in latest)
            foreach (var h in s.Items)
                if (h.Key == query || (h.Code ?? "").Trim().ToUpperInvariant() == query || (query.Length >= 2 && (h.Name ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)))
                    res.Add((s.EtfCode, s.Date, h));
        return res.OrderByDescending(x => x.Item3.Weight ?? 0).ToList();
    }
}
