using System;
using System.Collections.Generic;
using System.Linq;

namespace TwEtf.Core;

/// <summary>一檔 ETF 的基本資料與計算後指標</summary>
public class EtfInfo
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Issuer { get; set; } = "";
    public string Market { get; set; } = "上市";        // 上市 / 上櫃
    public string Category { get; set; } = "";          // 台股 / 國外股票 / 債券 / 槓反 / 期貨 / 多資產 / 主動式
    public string Index { get; set; } = "";             // 標的指數（主動式為空）
    public string ListDate { get; set; } = "";
    public bool ActiveFlag { get; set; }               // 證交所標記為主動式
    public bool IsActive => ActiveFlag || Code.EndsWith("A", StringComparison.OrdinalIgnoreCase);
    public bool HighDividend { get; set; }
    public string ManagerType => IsActive ? "主動" : "被動";

    // MoneyDJ 基本資料
    public string Manager { get; set; } = "";          // 經理人
    public string Region { get; set; } = "";           // 投資區域
    public string AssetClass { get; set; } = "";       // 投資標的（股票型/債券型…）
    public decimal? ExpenseRatio { get; set; }         // 總管理費用 %
    public decimal? MgmtFee { get; set; }              // 經理費 %
    public decimal? PremiumPct { get; set; }           // 折溢價 %
    public int? ConstituentCount { get; set; }         // 成分股數
    public string Website { get; set; } = "";          // 投信官網商品頁

    public decimal? Close { get; set; }
    public decimal? AumYi { get; set; }                 // 資產規模（億元）
    public long? Holders { get; set; }                  // 受益人數
    public decimal? AvgValueMillion { get; set; }       // 日均成交值（百萬元）

    // 報酬率（%，含息總報酬；來源若只有市價報酬會註明）
    public decimal? Ret1W { get; set; }
    public decimal? Ret1M { get; set; }
    public decimal? Ret3M { get; set; }
    public decimal? Ret6M { get; set; }
    public decimal? RetYtd { get; set; }
    public decimal? Ret1Y { get; set; }
    public decimal? Ret3Y { get; set; }                 // 累積
    public decimal? Ret3YAnn { get; set; }              // 年化
    public decimal? Ret5Y { get; set; }
    public decimal? RetSinceList { get; set; }
    public decimal? Volatility1Y { get; set; }          // 年化波動度 %
    public decimal? MaxDrawdown1Y { get; set; }         // 最大回撤 %（負值）

    // 配息
    public decimal? DivTtm { get; set; }                // 近 12 個月配息合計（元）
    public decimal? YieldTtm { get; set; }              // 近 12 個月殖利率 %
    public int? DivCountTtm { get; set; }               // 近 12 個月配息次數
    public int? DivPerYear { get; set; }                // 推估每年配息次數（依近一年次數與配息間隔）
    public string DivFrequency => (DivCountTtm == 0 && DivPerYear is null or 0) ? (DivCountTtm == null ? "" : "未配息") : DivPerYear switch { null => "", >= 10 => "月配", >= 3 => "季配", 2 => "半年配", _ => "年配" };
    public decimal? LastDiv { get; set; }
    public DateTime? LastExDate { get; set; }
    public decimal? LastDivYield { get; set; }          // 最近一次配息年化殖利率 %（=單次*次數/價格）
    public List<Dividend> Dividends { get; set; } = new();
    public DateTime? NextExDate { get; set; }          // 已公告、尚未除息
    public decimal? NextDiv { get; set; }
    public List<DividendRecord> DividendRecords { get; set; } = new();   // MoneyDJ 配息紀錄（含發放日、年化配息率）

    // 持股
    public DateTime? HoldingsDate { get; set; }
    public string HoldingsSource { get; set; } = "";
    public int? HoldingsCount { get; set; }
    public string TopHolding { get; set; } = "";
    public decimal? Top10Weight { get; set; }

    public DateTime? PriceDate { get; set; }
    public override string ToString() => $"{Code} {Name}";
}

public record Dividend(DateTime ExDate, decimal Amount);

/// <summary>MoneyDJ 配息紀錄：除息交易日、發放日、金額、年化配息率</summary>
public record DividendRecord(DateTime ExDate, DateTime? PayDate, decimal Amount, decimal? AnnualRate);

/// <summary>日收盤（含還原收盤）</summary>
public record PricePoint(DateTime Date, decimal Close, decimal AdjClose);

public class PriceHistory
{
    public string Code { get; set; } = "";
    public List<PricePoint> Points { get; set; } = new();
    public List<Dividend> Dividends { get; set; } = new();
    public DateTime? NextExDate { get; set; }          // 已公告、尚未除息
    public decimal? NextDiv { get; set; }
    public List<DividendRecord> DividendRecords { get; set; } = new();   // MoneyDJ 配息紀錄（含發放日、年化配息率）
    public DateTime FetchedAt { get; set; }
}

public class Holding
{
    public string Code { get; set; } = "";        // 股票代號（國外為 ticker，債券可為空）
    public string Name { get; set; } = "";
    public decimal? Weight { get; set; }          // %
    public decimal? Shares { get; set; }          // 股數（張數會換算為股）
    public string Kind { get; set; } = "";        // 股票 / 債券 / 期貨 / 現金…
    public string Key => string.IsNullOrWhiteSpace(Code) ? Name.Trim() : Code.Trim().ToUpperInvariant();
}

public class HoldingsSnapshot
{
    public string EtfCode { get; set; } = "";
    public DateTime Date { get; set; }
    public string Source { get; set; } = "";
    public List<Holding> Items { get; set; } = new();
    public DateTime FetchedAt { get; set; }
}

public enum ChangeKind { 新增, 剔除, 加碼, 減碼, 不變 }

public class HoldingChange
{
    public string Key { get; set; } = "";
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public ChangeKind Kind { get; set; }
    public decimal? OldShares { get; set; }
    public decimal? NewShares { get; set; }
    public decimal? OldWeight { get; set; }
    public decimal? NewWeight { get; set; }
    public decimal? ShareDiff => (NewShares ?? 0) - (OldShares ?? 0);
    public decimal? ShareDiffPct => OldShares is decimal o && o != 0 && NewShares is decimal n ? Math.Round((n - o) / o * 100, 2) : null;
    public decimal? WeightDiff => NewWeight is null && OldWeight is null ? null : (NewWeight ?? 0) - (OldWeight ?? 0);
    /// <summary>扣除整檔申購/贖回同比例變化後的股數增減 %</summary>
    public decimal? AdjPct { get; set; }
}

/// <summary>主動式 ETF 共識股：一檔股票被多少主動式 ETF 持有、今日動向</summary>
public class ConsensusRow
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int EtfCount { get; set; }
    public decimal WeightSum { get; set; }
    public decimal WeightAvg => EtfCount == 0 ? 0 : Math.Round(WeightSum / EtfCount, 2);
    public decimal WeightMax { get; set; }
    public decimal? MarketValueYi { get; set; }   // 依各 ETF 規模×權重估算的合計持有金額（億）
    public int NewCount { get; set; }
    public int AddCount { get; set; }
    public int CutCount { get; set; }
    public int RemovedCount { get; set; }
    public List<string> Etfs { get; set; } = new();
    public string EtfList => string.Join("、", Etfs);
}

public static class Num
{
    public static decimal? Parse(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim().Replace(",", "").Replace("%", "").Replace("元", "").Replace("億", "").Replace("+", "");
        if (s is "-" or "--" or "－" or "N/A" or "NA" or "") return null;
        return decimal.TryParse(s, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
    }
}
