using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TwEtf.Core;

namespace TwEtf.Cli;

/// <summary>
/// 自我測試：
///   --offline  只測計算邏輯（報酬率、配息、持股比對、共識股、解析器）
///   --fresh    連真實資料來源完整跑一次，檢查欄位合理性
/// </summary>
static class Program
{
    static int failures;

    static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "  [OK]   " : "  [FAIL] ") + what);
        if (!ok) failures++;
    }

    static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        OfflineTests();
        if (args.Contains("--fresh")) await FreshTest(args.Contains("--passive"));
        Console.WriteLine(failures == 0 ? "\n全部通過" : $"\n失敗 {failures} 項");
        return failures == 0 ? 0 : 1;
    }

    // ================= 離線邏輯測試 =================
    static void OfflineTests()
    {
        Console.WriteLine("== 報酬率計算 ==");
        var h = new PriceHistory { Code = "T" };
        var d0 = new DateTime(2024, 1, 2);
        // 價格每天 +0.1%，持續約 3 年；每季配息 0.5 元（除息日價格下跌 0.5）
        decimal p = 100;
        for (int i = 0; i < 1100; i++)
        {
            var d = d0.AddDays(i);
            if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            p *= 1.001m;
            if (d.Day >= 15 && d.Month % 3 == 0 && !h.Dividends.Any(x => x.ExDate.Month == d.Month && x.ExDate.Year == d.Year)) { p -= 0.5m; h.Dividends.Add(new Dividend(d, 0.5m)); }
            h.Points.Add(new PricePoint(d, Math.Round(p, 4), p));
        }
        var e = new EtfInfo { Code = "T" };
        Metrics.Apply(e, h);
        Check(e.Ret1Y is > 25 and < 32, $"一年含息報酬 ≈ 每日0.1%複利(約28.6%)：{e.Ret1Y}");
        Check(e.Ret3Y != null && e.Ret3YAnn is > 25 and < 32, $"三年年化 ≈ 一年報酬：{e.Ret3YAnn}");
        Check(e.Ret5Y == null, "上市未滿五年，五年報酬為空");
        Check(e.DivCountTtm == 4 && e.DivFrequency == "季配", $"近一年配息 4 次、季配：{e.DivCountTtm} {e.DivFrequency}");
        Check(e.DivTtm == 2.0m, $"近一年配息合計 2 元：{e.DivTtm}");
        Check(e.YieldTtm is > 0 && Math.Abs(e.YieldTtm.Value - Math.Round(2m / e.Close!.Value * 100, 2)) < 0.01m, $"殖利率 = 2/收盤：{e.YieldTtm}");
        var q3 = new EtfInfo { Close = 20, Dividends = { new Dividend(new DateTime(2026, 3, 17), 0.41m), new Dividend(new DateTime(2026, 6, 16), 0.63m), new Dividend(new DateTime(2026, 9, 16), 0.63m) } };
        Metrics.ApplyDividends(q3, new DateTime(2026, 12, 3));
        Check(q3.DivFrequency == "季配" && q3.DivCountTtm == 3, $"上市未滿一年、近一年 3 次但間隔 3 個月 → 季配：{q3.DivFrequency}");
        Check(e.Volatility1Y is >= 0 and < 5, $"平穩上漲波動度很低：{e.Volatility1Y}");
        Check(e.MaxDrawdown1Y is <= 0 and > -1, $"最大回撤接近 0（只有除息小跌但含息不算）：{e.MaxDrawdown1Y}");

        // 除息日落在假日 → 歸到下一交易日
        var h2 = new PriceHistory();
        h2.Points.Add(new PricePoint(new DateTime(2025, 1, 3), 10, 10));   // 週五
        h2.Points.Add(new PricePoint(new DateTime(2025, 1, 6), 9, 9));     // 週一
        h2.Dividends.Add(new Dividend(new DateTime(2025, 1, 4), 1));       // 週六
        var tr = Metrics.TotalReturnIndex(h2);
        Check(Math.Abs(tr[^1].Tr - 1.0) < 1e-9, $"除息日在假日：含息指數不變 {tr[^1].Tr}");

        Console.WriteLine("== 持股比對 ==");
        var a = new HoldingsSnapshot { EtfCode = "00981A", Date = new DateTime(2026, 12, 1), Items = {
            new Holding { Code = "2330", Name = "台積電", Weight = 10, Shares = 1000, Kind = "股票" },
            new Holding { Code = "2454", Name = "聯發科", Weight = 5, Shares = 500, Kind = "股票" },
            new Holding { Code = "3017", Name = "奇鋐", Weight = 3, Shares = 300, Kind = "股票" },
            new Holding { Code = "", Name = "現金", Weight = 2, Kind = "現金" } } };
        var b = new HoldingsSnapshot { EtfCode = "00981A", Date = new DateTime(2026, 12, 2), Items = {
            new Holding { Code = "2330", Name = "台積電", Weight = 11, Shares = 1200, Kind = "股票" },
            new Holding { Code = "2454", Name = "聯發科", Weight = 4, Shares = 400, Kind = "股票" },
            new Holding { Code = "2317", Name = "鴻海", Weight = 2, Shares = 2000, Kind = "股票" },
            new Holding { Code = "", Name = "現金", Weight = 2, Kind = "現金" } } };
        var diff = HoldingsAnalyzer.Diff(a, b);
        ChangeKind K(string key) => diff.First(x => x.Key == key).Kind;
        Check(K("2330") == ChangeKind.加碼, "台積電股數增加 → 加碼");
        Check(K("2454") == ChangeKind.減碼, "聯發科股數減少 → 減碼");
        Check(K("2317") == ChangeKind.新增, "鴻海 → 新增");
        Check(K("3017") == ChangeKind.剔除, "奇鋐 → 剔除");
        Check(K("現金") == ChangeKind.不變, "現金不變");
        Check(diff.First(x => x.Key == "2330").ShareDiff == 200 && diff.First(x => x.Key == "2330").ShareDiffPct == 20, "台積電 +200 股 (+20%)");
        Check(diff.Take(4).All(x => x.Kind != ChangeKind.不變), "有變動的排在前面");

        Console.WriteLine("== 扣除申贖 ==");
        HoldingsSnapshot S(DateTime d, params (string c, decimal sh)[] xs) => new() { EtfCode = "P", Date = d, Items = xs.Select(x => new Holding { Code = x.c, Name = x.c, Shares = x.sh, Weight = 1, Kind = "股票" }).ToList() };
        var p1 = S(new DateTime(2026, 12, 1), ("A", 1000), ("B", 2000), ("C", 3000), ("D", 4000));
        var p2 = S(new DateTime(2026, 12, 2), ("A", 1100), ("B", 2200), ("C", 3300), ("D", 4800));
        Check(HoldingsAnalyzer.FlowFactor(p1, p2) == 1.1m, $"申購使持股同比例 +10%：因子 {HoldingsAnalyzer.FlowFactor(p1, p2)}");
        var pd = HoldingsAnalyzer.Diff(p1, p2);
        Check(pd.Where(x => x.Key != "D").All(x => x.Kind == ChangeKind.不變), "同比例增加 → 不算加碼");
        Check(pd.First(x => x.Key == "D").Kind == ChangeKind.加碼 && pd.First(x => x.Key == "D").AdjPct == 9.09m, $"D 多買 → 扣除申贖後 +9.09% 加碼：{pd.First(x => x.Key == "D").AdjPct}");
        var p3 = S(new DateTime(2026, 12, 3), ("A", 990), ("B", 1980), ("C", 2970), ("D", 3960));
        Check(HoldingsAnalyzer.Diff(p1, p3).All(x => x.Kind == ChangeKind.不變), "贖回 1% 同比例減少 → 全部不變");

        Console.WriteLine("== ETF 名冊 ==");
        var regFile = Path.Combine(Path.GetTempPath(), "reg-" + Guid.NewGuid().ToString("N") + ".json");
        var reg = new EtfRegistry(regFile);
        var l1 = new[] { new EtfInfo { Code = "0050", Name = "台灣50" }, new EtfInfo { Code = "0056", Name = "高股息" } };
        var r1 = reg.Update(l1, new DateTime(2026, 12, 1));
        Check(r1.Added.Count == 0 && r1.Removed.Count == 0, "第一次建立名冊：不算新增");
        var r2 = new EtfRegistry(regFile).Update(new[] { l1[0], new EtfInfo { Code = "00999A", Name = "新主動" } }, new DateTime(2026, 12, 2));
        Check(r2.Added.Count == 1 && r2.Added[0].Code == "00999A" && r2.Removed.Count == 1 && r2.Removed[0].Code == "0056", "隔天：新增 00999A、0056 消失（名冊存檔後重新讀取）");
        var reg3 = new EtfRegistry(regFile);
        Check(reg3.RecentlyAdded(new DateTime(2026, 12, 3), 30).Count == 1 && reg3.RecentlyRemoved(new DateTime(2026, 12, 3), 30).Count == 1, "近 30 天新增/消失清單");

        Console.WriteLine("== 資料位置 ==");
        var srcDir = Path.Combine(Path.GetTempPath(), "loc-src-" + Guid.NewGuid().ToString("N"));
        var dstDir = Path.Combine(Path.GetTempPath(), "loc-dst-" + Guid.NewGuid().ToString("N"));
        var st1 = new HoldingsStore(Path.Combine(srcDir, "holdings")); st1.Save(a); st1.Save(b);
        Directory.CreateDirectory(Path.Combine(srcDir, "cache", "prices")); File.WriteAllText(Path.Combine(srcDir, "cache", "prices", "0050.json"), "{}");
        File.WriteAllText(Path.Combine(srcDir, "etf_registry.json"), "[]");
        Check(!DataLocation.HasData(dstDir) && DataLocation.HasData(srcDir), "判斷資料夾是否已有資料");
        var copied = DataLocation.Copy(srcDir, dstDir);
        Check(copied == 4 && new HoldingsStore(Path.Combine(dstDir, "holdings")).Latest("00981A")?.Date == b.Date, $"複製資料到新位置：{copied} 個檔案，持股快照可讀");
        Check(DataLocation.Copy(srcDir, dstDir) == 0, "再複製一次：已存在且較新的不重複複製");
        Check(DataLocation.CanWrite(dstDir), "新位置可寫入");
        var before = DataLocation.IsCustom ? DataLocation.Resolve(out _) : null;
        DataLocation.Set(dstDir);
        Check(DataLocation.SamePath(DataLocation.Resolve(out var w1), dstDir) && w1 == null && new DataService().Root == DataLocation.Resolve(out _), "指定位置後，程式改用新位置");
        Directory.Delete(dstDir, true);
        Check(DataLocation.SamePath(DataLocation.Resolve(out var w2), DataLocation.DefaultPath) && w2 != null, $"指定位置不見了（例如隨身碟拔掉）→ 退回預設並提示：{w2}");
        DataLocation.Set(before);
        Check(!DataLocation.IsCustom || before != null, "還原預設位置");
        Directory.Delete(srcDir, true);

        Console.WriteLine("== 共識股 ==");
        var c = new HoldingsSnapshot { EtfCode = "00980A", Date = new DateTime(2026, 12, 2), Items = {
            new Holding { Code = "2330", Name = "台積電", Weight = 9, Shares = 100, Kind = "股票" },
            new Holding { Code = "2317", Name = "鴻海", Weight = 3, Shares = 100, Kind = "股票" } } };
        var cons = HoldingsAnalyzer.Consensus(new[] { b, c },
            new Dictionary<string, List<HoldingChange>> { ["00981A"] = diff },
            new Dictionary<string, decimal?> { ["00981A"] = 1000, ["00980A"] = 100 });
        var tsmc = cons.First(r => r.Code == "2330");
        Check(cons[0].Code is "2330" or "2317" && tsmc.EtfCount == 2 && tsmc.WeightSum == 20, $"台積電被 2 檔持有、權重合計 20：{tsmc.EtfCount} {tsmc.WeightSum}");
        Check(tsmc.MarketValueYi == 110 + 9, $"估算持有金額 1000×11%+100×9% = 119 億：{tsmc.MarketValueYi}");
        Check(tsmc.AddCount == 1, "台積電今日加碼 1 檔");
        Check(cons.First(r => r.Code == "2317").NewCount == 1, "鴻海今日新增 1 檔");
        Check(cons.Any(r => r.Code == "3017" && r.RemovedCount == 1 && r.EtfCount == 0), "奇鋐被剔除仍列出（持有 0 檔、剔除 1）");
        Check(!cons.Any(r => r.Name == "現金"), "現金不列入共識股");
        var who = HoldingsAnalyzer.WhoHolds(new[] { b, c }, "2317");
        Check(who.Count == 2 && who[0].Etf == "00980A", "反查鴻海：2 檔，權重高的在前");

        Console.WriteLine("== 解析器 ==");
        var mdj = @"<div class=""eTitle""> 主動統一台股增長(00981A.TW)-全部持股 <div id=""x"" align=""right"">資料日期：2026/12/02</div></div>
<table class=""datalist""><thead><tr><th>個股名稱</th><th>投資比例(%)</th><th>持有股數 / 口數</th></tr></thead><tbody>
<tr class=""even""><td class=""col05""><a href='/x'>台積電(2330.TW)</a></td><td class=""col06"">16.32</td><td class=""col07"">20,216,000</td></tr>
<tr class=""odd""><td class=""col05""><a href='/x'>旺矽(6223.TWO)</a></td><td class=""col06"">2.10</td><td class=""col07"">1,000</td></tr>
<tr class=""even""><td class=""col05""><a href='/x'>Apple(AAPL.US)</a></td><td class=""col06"">1.5</td><td class=""col07"">300.00</td></tr>
<tr class=""odd""><td class=""col05"">CMX黃金100盎司期貨 202702</td><td class=""col06"">99.73</td><td class=""col07"">1,195</td></tr>
</tbody></table>";
        var snap = MoneyDjHoldings.Parse(mdj, "00981A");
        Check(snap != null && snap.Date == new DateTime(2026, 12, 2) && snap.Items.Count == 4, "MoneyDJ：日期與筆數");
        Check(snap!.Items[0].Code == "2330" && snap.Items[0].Name == "台積電" && snap.Items[0].Weight == 16.32m && snap.Items[0].Shares == 20216000, "MoneyDJ：台積電欄位");
        Check(snap.Items[1].Code == "6223", "上櫃股票代號去掉 .TWO");
        Check(snap.Items[2].Code == "AAPL.US", "國外股票保留市場");
        Check(snap.Items[3].Kind == "期貨" && !HoldingsAnalyzer.LooksLikeStock(snap.Items[3]), "期貨不算股票");

        var prod = @"{""status"":""success"",""data"":[{""stockNo"":""00400A"",""stockName"":""主動國泰動能高息"",""listingDate"":""2026.04.09"",""indexName"":null,""totalAv"":""300"",""close1"":""11.71"",""holders"":""149,570"",""valueYTD"":""790.908"",""volumeYTD"":""58,634,440"",""issuer"":""國泰證券投資信託股份有限公司""}]}";
        var pl = EtfListSource.ParseProducts(prod);
        Check(pl.Count == 1 && pl[0].AumYi == 300 && pl[0].Holders == 149570 && pl[0].Issuer == "國泰" && pl[0].IsActive, "e添富清單解析");

        var yjson = @"{""chart"":{""result"":[{""meta"":{""gmtoffset"":28800},""timestamp"":[1733097600,1733184000],""events"":{""dividends"":{""1733184000"":{""amount"":0.5,""date"":1733184000}}},""indicators"":{""quote"":[{""close"":[10.0,10.2]}],""adjclose"":[{""adjclose"":[9.5,10.2]}]}}]}}";
        var yh = YahooPrices.Parse(yjson)!;
        Check(yh.Points.Count == 2 && yh.Dividends.Count == 1 && yh.Dividends[0].Amount == 0.5m && yh.Points[0].Date == yh.Dividends[0].ExDate.AddDays(-1), "Yahoo 日線與配息解析（台北時區）");

        var mdjHtml = @"<table><tr><th>除息日</th><th>登記日</th><th></th><th>發放日</th><th>幣別</th><th>配息總額</th><th>年化配息率(%)</th></tr>
<tr><td>2026/12/15</td><td>2026/12/16</td><td>&nbsp;</td><td>2027/01/11</td><td>台幣</td><td>0.470000</td><td>8.00</td></tr>
<tr><td>2026/09/15</td><td>2026/09/16</td><td>&nbsp;</td><td>2026/10/13</td><td>台幣</td><td>0.630000</td><td>8.79</td></tr>
<tr><td>2026/06/15</td><td>2026/06/16</td><td>&nbsp;</td><td>2026/07/09</td><td>台幣</td><td>0.630000</td><td>8.05</td></tr></table>";
        var recs = MoneyDjDividends.Parse(MoneyDjDividends.Extract("<div>x</div>" + mdjHtml));
        Check(recs.Count == 3 && recs[0].ExDate == new DateTime(2026, 6, 16) && recs[2].Amount == 0.47m && recs[2].PayDate == new DateTime(2027, 1, 11) && recs[2].AnnualRate == 8m, "MoneyDJ 配息紀錄解析（以登記日欄為除息交易日）");
        var ee = new EtfInfo { Code = "X" };
        var merged = MoneyDjDividends.Merge(new[] { new Dividend(new DateTime(2026, 9, 16), 0.63m), new Dividend(new DateTime(2026, 9, 17), 0.63m) }, recs, new DateTime(2026, 12, 3), ee);
        Check(merged.Count == 2 && merged.Any(d => d.ExDate == new DateTime(2026, 6, 16)), $"合併：Yahoo 重複去除、補上 Yahoo 缺的 6/16：{merged.Count}");
        Check(ee.NextExDate == new DateTime(2026, 12, 16) && ee.NextDiv == 0.47m, "已公告未除息 → 下次配息");

        var store = new HoldingsStore(Path.Combine(Path.GetTempPath(), "etf-test-" + Guid.NewGuid().ToString("N")));
        store.Save(a); store.Save(b);
        Check(store.Latest("00981A")!.Date == b.Date && store.Previous("00981A", b.Date)!.Date == a.Date, "快照儲存與前一日查詢");
        Check(DataService.LastTradingDay(new DateTime(2026, 12, 7, 10, 0, 0)) == new DateTime(2026, 12, 4), "週一早上 → 上週五");
    }

    // ================= 真實資料測試 =================
    static async Task FreshTest(bool passive)
    {
        Console.WriteLine("\n== 真實資料 ==");
        var root = Path.Combine(Path.GetTempPath(), "etf-fresh");
        var ds = new DataService(root);
        var cts = new CancellationTokenSource(TimeSpan.FromMinutes(40));
        int lastPct = -1;
        await ds.LoadAsync(new LoadOptions { Force = false, PassiveHoldings = passive }, s => Console.WriteLine("    " + s),
            (d, t) => { var pct = d * 10 / Math.Max(1, t); if (pct != lastPct) { lastPct = pct; Console.WriteLine($"    進度 {d}/{t}"); } }, cts.Token);
        var all = ds.Etfs;
        Check(all.Count > 250, $"ETF 總數 > 250：{all.Count}");
        Check(all.Count(e => e.Market == "上櫃") > 30, $"上櫃 ETF > 30：{all.Count(e => e.Market == "上櫃")}");
        foreach (var g in all.GroupBy(e => e.Category).OrderByDescending(g => g.Count()))
            Console.WriteLine($"    分類 {g.Key}: {g.Count()} 檔  例 {string.Join(",", g.Take(4).Select(x => x.Code))}");
        Check(all.Count(e => e.IsActive) >= 25, $"主動式 >= 25 檔：{all.Count(e => e.IsActive)}");
        Check(all.Count(e => e.IsActive && e.Category == "台股") >= 15, $"主動式也有資產分類（台股主動式）：{all.Count(e => e.IsActive && e.Category == "台股")}");
        Check(!all.Any(e => e.Category == "主動式"), "分類欄不再被「主動式」覆蓋");
        Check(all.Count(e => e.Category == "債券") >= 50, $"債券 >= 50 檔");
        Check(all.Count(e => e.HighDividend) >= 10, $"高股息標記 >= 10：{all.Count(e => e.HighDividend)}");

        var e50 = all.First(e => e.Code == "0050");
        Show(e50);
        Check(e50.AumYi > 1000 && e50.Holders > 100000, "0050 規模、受益人數合理");
        Check(e50.Ret1Y != null && e50.Ret3Y != null && e50.Ret5Y != null, "0050 有 1/3/5 年報酬");
        Check(e50.DivCountTtm >= 2, $"0050 近一年配息 >= 2 次：{e50.DivCountTtm}");
        var e56 = all.First(e => e.Code == "0056"); Show(e56);
        Check(e56.YieldTtm is > 2 and < 20, $"0056 殖利率合理：{e56.YieldTtm}");
        var bond = all.FirstOrDefault(e => e.Code == "00679B");
        if (bond != null) { Show(bond); Check(bond.Ret1Y != null && bond.DivCountTtm >= 3, "00679B（上櫃債券）有報酬與配息"); }
        else Check(false, "找不到 00679B");

        var e917 = all.FirstOrDefault(e => e.Code == "00917");
        if (e917 != null) { Show(e917); Check(e917.DivCountTtm <= 2, $"00917 Yahoo 重複配息已去除：近一年 {e917.DivCountTtm} 次"); }
        var e981 = all.First(e => e.Code == "00981A"); Show(e981);
        Console.WriteLine($"    00981A 下次配息：{e981.NextExDate:yyyy/MM/dd} {e981.NextDiv}");
        Check(all.Count(e => e.NextExDate != null) >= 10, $"有已公告下次配息的 ETF：{all.Count(e => e.NextExDate != null)} 檔");
        foreach (var x in all.Where(e => e.Ret1M == null)) Console.WriteLine($"    ** 無價格：{x.Code} {x.Name} {x.Market} 上市{x.ListDate}");
        var withPrice = all.Count(e => e.Ret1M != null);
        Check(withPrice > all.Count * 0.9, $"九成以上有報酬率：{withPrice}/{all.Count}");

        Console.WriteLine("\n== 主動式持股 ==");
        var act = all.Where(e => e.IsActive).ToList();
        var withH = act.Where(e => e.HoldingsDate != null).ToList();
        Check(withH.Count >= act.Count * 0.85, $"主動式有持股 {withH.Count}/{act.Count}");
        var expect = DataService.LastTradingDay(DateTime.Now);
        var fresh = withH.Count(e => e.HoldingsDate >= expect.AddDays(-4));
        Check(fresh >= withH.Count * 0.8, $"持股日期為近期（>= {expect.AddDays(-4):MM/dd}）：{fresh}/{withH.Count}");
        foreach (var e in act.OrderByDescending(e => e.AumYi).Take(40))
            Console.WriteLine($"    {e.Code} {e.Name,-14} 規模{e.AumYi,7}億 持股{e.HoldingsCount,4}檔 日期{e.HoldingsDate:yyyy/MM/dd} 最大:{e.TopHolding} 來源:{e.HoldingsSource}");
        foreach (var e in act.Where(e => e.HoldingsDate == null)) Console.WriteLine($"    ** 無持股：{e.Code} {e.Name} {e.Issuer}");

        var cons = ds.ActiveConsensus();
        Console.WriteLine("    共識股前 10：");
        foreach (var r in cons.Take(10)) Console.WriteLine($"      {r.Code} {r.Name} {r.EtfCount}檔 合計{r.WeightSum:0.##}% 估{r.MarketValueYi}億");
        Check(cons.Count > 50 && cons[0].EtfCount >= 10, "共識股有資料，最多被 10 檔以上持有");
        var who = ds.WhoHolds("2330");
        Check(who.Count >= 10, $"反查台積電：{who.Count} 檔");

        if (passive)
        {
            var pas = all.Where(e => !e.IsActive).ToList();
            var ph = pas.Count(e => e.HoldingsDate != null);
            Check(ph >= pas.Count * 0.8, $"被動式持股 {ph}/{pas.Count}");
            var fresh2 = pas.Count(e => e.HoldingsDate >= expect.AddDays(-7));
            Check(fresh2 >= ph * 0.7, $"被動式持股日期為近期：{fresh2}/{ph}");
            foreach (var g in pas.Where(e => e.HoldingsDate != null).GroupBy(e => e.HoldingsDate!.Value.Date).OrderByDescending(g => g.Count()).Take(6))
                Console.WriteLine($"    被動式持股日期 {g.Key:yyyy/MM/dd}: {g.Count()} 檔");
        }

        Console.WriteLine("\n== 排行範例 ==");
        void Top(string title, Func<EtfInfo, decimal?> f, int n = 5)
        {
            Console.WriteLine("  " + title);
            foreach (var x in all.Where(e => f(e) != null).OrderByDescending(f).Take(n)) Console.WriteLine($"    {x.Code} {x.Name} {f(x)}");
        }
        Top("規模（億）", e => e.AumYi);
        Top("近一年含息報酬 %", e => e.Ret1Y);
        Top("年初至今 %", e => e.RetYtd);
        Top("近一年殖利率 %（排除槓反）", e => e.Category is "槓桿" or "反向" ? null : e.YieldTtm);
        Top("受益人數", e => e.Holders);
    }

    static void Show(EtfInfo e) => Console.WriteLine($"    {e.Code} {e.Name} [{e.Category}/{e.Market}/{e.Issuer}] 收{e.Close} 規模{e.AumYi}億 人數{e.Holders} 1M{e.Ret1M} YTD{e.RetYtd} 1Y{e.Ret1Y} 3Y{e.Ret3Y}(年化{e.Ret3YAnn}) 5Y{e.Ret5Y} 波動{e.Volatility1Y} MDD{e.MaxDrawdown1Y} 配息TTM{e.DivTtm}({e.DivCountTtm}次 {e.DivFrequency}) 殖利率{e.YieldTtm}% 最近{e.LastExDate:yyyy/MM/dd}:{e.LastDiv}");
}
