using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TwEtf.Core;

public class LoadOptions
{
    public bool Force { get; set; }
    public bool Prices { get; set; } = true;
    public bool Basic { get; set; } = true;            // MoneyDJ 基本資料
    public bool ActiveHoldings { get; set; } = true;   // 主動式每日持股
    public bool PassiveHoldings { get; set; }          // 被動式持股（較慢，供成分股反查用）
    public int Parallel { get; set; } = 6;
}

/// <summary>整合各資料來源：清單 → 價格/配息 → 持股，並計算排行指標</summary>
public class DataService
{
    public string Root { get; }
    /// <summary>指定的資料位置無法使用時的說明（已退回預設位置）</summary>
    public string? LocationWarning { get; }
    public HoldingsStore Store { get; }
    readonly HoldingsFetcher fetcher = HoldingsFetcher.Default();

    public List<EtfInfo> Etfs { get; private set; } = new();
    public EtfRegistry Registry { get; }
    /// <summary>本次更新新出現／消失的 ETF</summary>
    public List<EtfRegistry.Entry> NewEtfs { get; private set; } = new();
    public List<EtfRegistry.Entry> GoneEtfs { get; private set; } = new();
    public Dictionary<string, PriceHistory> Prices { get; } = new(StringComparer.OrdinalIgnoreCase);

    public DataService(string? root = null)
    {
        string? warn = null;
        Root = root ?? DataLocation.Resolve(out warn);
        LocationWarning = warn;
        Directory.CreateDirectory(Root);
        Store = new HoldingsStore(Path.Combine(Root, "holdings"));
        Registry = new EtfRegistry(Path.Combine(Root, "etf_registry.json"));
    }

    public static string DefaultRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TwEtfRanking");

    string CacheDir => Path.Combine(Root, "cache");

    /// <summary>最近一個已收盤營業日（不含國定假日判斷；週末往前推）。15:00 前視為前一日</summary>
    public static DateTime LastTradingDay(DateTime now)
    {
        var d = now.Hour < 15 ? now.Date.AddDays(-1) : now.Date;
        while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) d = d.AddDays(-1);
        return d;
    }

    /// <summary>不連網，只讀本機快取（程式啟動時立刻顯示）</summary>
    public async Task<bool> LoadCachedAsync(Action<string> log, CancellationToken ct)
    {
        var f = Path.Combine(CacheDir, "list", "twse_all.json");
        if (!File.Exists(f)) return false;
        await LoadAsync(new LoadOptions { Prices = true, ActiveHoldings = false }, log, (_, _) => { }, ct, offline: true);
        return Etfs.Count > 0;
    }

    public async Task LoadAsync(LoadOptions opt, Action<string> log, Action<int, int> progress, CancellationToken ct, bool offline = false)
    {
        var list = offline ? await OfflineList(log) : await EtfListSource.GetAsync(CacheDir, log, ct, opt.Force);
        if (list.Count == 0) { log("取不到 ETF 清單"); return; }

        var mdjDivs = new Dictionary<string, List<DividendRecord>>(StringComparer.OrdinalIgnoreCase);
        // 0) MoneyDJ 基本資料＋配息紀錄（上櫃規模、經理人、區域、費用率）
        if (opt.Basic)
        {
            int done = 0, okN = 0;
            var semB = new SemaphoreSlim(offline ? 16 : 4);
            await Task.WhenAll(list.Select(async e =>
            {
                await semB.WaitAsync(ct);
                try
                {
                    if (await MoneyDjBasic.FillAsync(e, CacheDir, ct, opt.Force, offline)) Interlocked.Increment(ref okN);
                    var dv = await MoneyDjDividends.GetAsync(e, CacheDir, ct, opt.Force, offline);
                    if (dv != null) lock (mdjDivs) mdjDivs[e.Code] = dv;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { if (!offline) log($"{e.Code} 基本資料失敗：{ex.Message}"); }
                finally { semB.Release(); if (!offline) progress(Interlocked.Increment(ref done), list.Count); }
            }));
            if (!offline) log($"基本資料：{okN}/{list.Count} 檔（MoneyDJ）");
        }

        // 1) 價格與配息
        if (opt.Prices)
        {
            int done = 0, fail = 0;
            var sem = new SemaphoreSlim(offline ? 16 : opt.Parallel);
            var tasks = list.Select(async e =>
            {
                await sem.WaitAsync(ct);
                try
                {
                    PriceHistory? h = null;
                    if (offline)
                    {
                        var file = Path.Combine(CacheDir, "prices", e.Code + ".json");
                        if (File.Exists(file)) h = YahooPrices.Parse(await File.ReadAllTextAsync(file, ct));
                    }
                    else h = await YahooPrices.GetAsync(e, CacheDir, ct, opt.Force);
                    mdjDivs.TryGetValue(e.Code, out var mdv);
                    if (h != null && mdv != null) h.Dividends = MoneyDjDividends.Merge(h.Dividends, mdv, DateTime.Today, e);
                    if (h != null && h.Points.Count > 1)
                    {
                        lock (Prices) Prices[e.Code] = h;
                        var listClose = e.Close;
                        e.Close = null; // 以最新日線為準
                        Metrics.Apply(e, h);
                        if (e.Close == null) e.Close = listClose;
                    }
                    else
                    {
                        Interlocked.Increment(ref fail);
                        if (mdv != null) { e.Dividends = MoneyDjDividends.Merge(Array.Empty<Dividend>(), mdv, DateTime.Today, e); Metrics.ApplyDividends(e); }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Interlocked.Increment(ref fail); if (!offline) log($"{e.Code} 價格失敗：{ex.Message}"); }
                finally
                {
                    sem.Release();
                    progress(Interlocked.Increment(ref done), list.Count);
                }
            });
            await Task.WhenAll(tasks);
            if (!offline) log($"價格/配息：完成 {list.Count - fail} 檔，失敗 {fail} 檔（Yahoo Finance）");
        }

        // 2) 持股：讀本機最新快照
        foreach (var e in list) Metrics.ApplyHoldings(e, Store.Latest(e.Code));

        Etfs = list;
        if (offline) return;

        // ETF 名冊：新上市／消失（清單至少要有 200 檔才比對，避免來源暫時失敗誤判為大量下市）
        if (list.Count >= 200)
        {
            var (added, removed) = Registry.Update(list, DateTime.Today);
            NewEtfs = Registry.RecentlyAdded(DateTime.Today, 30);
            GoneEtfs = Registry.RecentlyRemoved(DateTime.Today, 30);
            foreach (var a in added) log($"★ 新增 ETF：{a.Code} {a.Name}");
            foreach (var r in removed) log($"★ ETF 不在清單（下市或暫停）：{r.Code} {r.Name}");
        }

        // 3) 下載持股
        var targets = list.Where(e => (opt.ActiveHoldings && e.IsActive) || opt.PassiveHoldings).ToList();
        if (targets.Count > 0) await UpdateHoldingsAsync(targets, opt, log, progress, ct);
    }

    async Task<List<EtfInfo>> OfflineList(Action<string> log)
    {
        // 離線：直接用快取檔解析（不發網路請求，CachedAsync 對於存在的檔案設定極長有效期）
        var list = await EtfListSourceOffline.GetAsync(CacheDir);
        log($"已載入本機資料 {list.Count} 檔");
        return list;
    }

    public async Task UpdateHoldingsAsync(List<EtfInfo> targets, LoadOptions opt, Action<string> log, Action<int, int> progress, CancellationToken ct)
    {
        var expect = LastTradingDay(DateTime.Now);
        int done = 0, ok = 0, stale = 0;
        var sem = new SemaphoreSlim(Math.Min(opt.Parallel, 4));
        var tasks = targets.Select(async e =>
        {
            await sem.WaitAsync(ct);
            try
            {
                var latest = Store.Latest(e.Code);
                // 已有最近營業日的資料就不重抓（主動式）；被動式一週內不重抓
                // 已有最近營業日資料就不重抓；還沒更新到的，每小時最多重抓一次
                if (!opt.Force && latest != null && (latest.Date >= expect || DateTime.Now - latest.FetchedAt < TimeSpan.FromHours(1)))
                { Interlocked.Increment(ref ok); return; }
                var (snap, l) = await fetcher.GetAsync(e, ct, e.IsActive ? expect : null);
                if (snap != null)
                {
                    Store.Save(snap);
                    Metrics.ApplyHoldings(e, snap);
                    Interlocked.Increment(ref ok);
                    if (e.IsActive && snap.Date < expect.AddDays(-3)) { Interlocked.Increment(ref stale); log($"{e.Code} 持股日期 {snap.Date:MM/dd} 較舊（{l}）"); }
                }
                else log($"{e.Code} {e.Name} 持股取得失敗（{l}）");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { log($"{e.Code} 持股失敗：{ex.Message}"); }
            finally { sem.Release(); progress(Interlocked.Increment(ref done), targets.Count); }
        });
        await Task.WhenAll(tasks);
        log($"持股：{ok}/{targets.Count} 檔完成" + (stale > 0 ? $"，{stale} 檔日期較舊" : ""));
    }

    /// <summary>單檔持股（明細視窗用，需要時即時下載）</summary>
    public async Task<HoldingsSnapshot?> GetHoldingsAsync(EtfInfo e, CancellationToken ct, bool force = false)
    {
        var latest = Store.Latest(e.Code);
        var expect = LastTradingDay(DateTime.Now);
        if (!force && latest != null && (latest.Date >= expect || DateTime.Now - latest.FetchedAt < TimeSpan.FromHours(e.IsActive ? 2 : 72))) return latest;
        var (snap, _) = await fetcher.GetAsync(e, ct, e.IsActive ? expect : null);
        if (snap != null) { Store.Save(snap); Metrics.ApplyHoldings(e, snap); return snap; }
        return latest;
    }

    /// <summary>主動式 ETF：最新快照 vs 前一份快照</summary>
    public (HoldingsSnapshot? Now, HoldingsSnapshot? Prev, List<HoldingChange> Changes) ActiveChanges(string etf, DateTime? at = null, DateTime? compareTo = null)
    {
        var now = at is DateTime d ? Store.Load(etf, d) : Store.Latest(etf);
        if (now == null) return (null, null, new());
        var prev = compareTo is DateTime c ? Store.Load(etf, c) : Store.Previous(etf, now.Date);
        return (now, prev, HoldingsAnalyzer.Diff(prev, now));
    }

    /// <summary>全部 ETF（主動＋被動）最新一份 vs 前一份的異動明細</summary>
    public List<(EtfInfo Etf, DateTime Date, DateTime PrevDate, HoldingChange C)> AllChanges(IEnumerable<EtfInfo>? subset = null)
    {
        var res = new List<(EtfInfo, DateTime, DateTime, HoldingChange)>();
        foreach (var e in subset ?? Etfs)
        {
            var (n, p, ch) = ActiveChanges(e.Code);
            if (n == null || p == null) continue;
            foreach (var c in ch.Where(c => c.Kind != ChangeKind.不變)) res.Add((e, n.Date, p.Date, c));
        }
        return res;
    }

    public List<ConsensusRow> ActiveConsensus(IEnumerable<EtfInfo>? subset = null)
    {
        var etfs = (subset ?? Etfs.Where(e => e.IsActive)).ToList();
        var latest = new List<HoldingsSnapshot>();
        var changes = new Dictionary<string, List<HoldingChange>>();
        foreach (var e in etfs)
        {
            var (n, p, ch) = ActiveChanges(e.Code);
            if (n == null) continue;
            latest.Add(n);
            if (p != null) changes[e.Code] = ch;
        }
        var aum = etfs.ToDictionary(e => e.Code, e => e.AumYi);
        return HoldingsAnalyzer.Consensus(latest, changes, aum);
    }

    public List<(EtfInfo Etf, DateTime Date, Holding H)> WhoHolds(string query)
    {
        var latest = Etfs.Select(e => Store.Latest(e.Code)).Where(s => s != null).Cast<HoldingsSnapshot>();
        var map = Etfs.ToDictionary(e => e.Code, StringComparer.OrdinalIgnoreCase);
        return HoldingsAnalyzer.WhoHolds(latest, query)
            .Where(x => map.ContainsKey(x.Etf))
            .Select(x => (map[x.Etf], x.Date, x.H)).ToList();
    }
}

/// <summary>離線載入清單（只讀快取）</summary>
static class EtfListSourceOffline
{
    public static async Task<List<EtfInfo>> GetAsync(string cacheDir)
    {
        // 讓 CachedAsync 永遠命中快取：下載函式丟例外即可
        var list = await EtfListSource.GetAsync(cacheDir, _ => { }, CancellationToken.None, force: false, offline: true);
        return list;
    }
}
