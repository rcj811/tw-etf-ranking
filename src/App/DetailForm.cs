using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using TwEtf.Core;

namespace TwEtf.App;

/// <summary>單檔 ETF 明細：含息報酬走勢（對照 0050）、配息紀錄、全部持股（含與前次比較）、基本資料</summary>
public class DetailForm : Form
{
    readonly DataService ds;
    readonly EtfInfo e;
    readonly LineChart chart = new() { Dock = DockStyle.Fill };
    readonly DataGridView gridHold = new();
    readonly DataGridView gridDiv = new();
    readonly DataGridView gridInfo = new();
    readonly Label lblHead = new() { Dock = DockStyle.Top, Height = 58, Padding = new Padding(10, 6, 10, 0), Font = new Font("Microsoft JhengHei UI", 11f) };
    readonly Label lblHold = new() { Dock = DockStyle.Top, Height = 26, Padding = new Padding(6, 5, 0, 0) };
    readonly CheckBox chkBench = new() { Text = "對照 0050", AutoSize = true, Checked = true };
    string period = "1Y";
    readonly TaskCompletionSource loaded = new();
    public Task LoadedTask => loaded.Task;
    public int HoldingRows => gridHold.Rows.Count;
    public int DividendRows => gridDiv.Rows.Count;

    readonly float fontSize;
    HoldingsSnapshot? lastSnap;
    bool holdHooked, divHooked;

    public DetailForm(DataService ds, EtfInfo e, float fontSize = FontScaler.Default)
    {
        this.ds = ds; this.e = e; this.fontSize = fontSize;
        Text = $"{e.Code} {e.Name} — 明細";
        Font = new Font("Microsoft JhengHei UI", 9.5f);
        Width = 1400; Height = 860;
        WindowState = FormWindowState.Maximized;
        StartPosition = FormStartPosition.CenterParent;
        BuildUi();
        FontScaler.Init(this, fontSize);
        Shown += async (_, _) => await LoadAsync();
    }

    void BuildUi()
    {
        lblHead.Text = $"{e.Code}　{e.Name}　〔{e.Category}｜{e.ManagerType}｜{e.Market}｜{e.Issuer}{(e.Manager != "" ? "｜經理人 " + e.Manager : "")}〕\n" +
            $"收盤 {e.Close:0.00}　規模 {e.AumYi:#,0.#} 億　受益人數 {e.Holders:#,0}　近12月配息 {e.DivTtm:0.###} 元（{e.DivFrequency}）　殖利率 {e.YieldTtm:0.00}%　總費用率 {e.ExpenseRatio:0.00}%";

        var split = new SplitContainer { Dock = DockStyle.Fill };
        // 左：走勢圖 + 報酬表
        var left = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        foreach (var p in new[] { "1M", "3M", "6M", "YTD", "1Y", "3Y", "5Y", "全部" })
        {
            var b = new RadioButton { Text = p, AutoSize = true, Checked = p == period, Appearance = Appearance.Button, MinimumSize = new Size(46, 0), TextAlign = ContentAlignment.MiddleCenter };
            b.CheckedChanged += (_, _) => { if (b.Checked) { period = p; DrawChart(); } };
            bar.Controls.Add(b);
        }
        bar.Controls.Add(chkBench);
        chkBench.CheckedChanged += (_, _) => DrawChart();
        if (e.Code == "0050") { chkBench.Checked = false; chkBench.Enabled = false; }
        left.Panel1.Controls.Add(chart);
        left.Panel1.Controls.Add(bar);

        GridUtil.Setup(gridInfo);
        gridInfo.Columns.Add("k", "項目"); gridInfo.Columns.Add("v", "數值");
        gridInfo.Columns[0].Width = 160; gridInfo.Columns[1].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        left.Panel2.Controls.Add(gridInfo);
        split.Panel1.Controls.Add(left);

        // 右：持股 / 配息
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var tpHold = new TabPage("全部持股");
        GridUtil.Setup(gridHold);
        var btnWeb = new Button { Text = "開啟來源網頁", AutoSize = true, Dock = DockStyle.Right };
        btnWeb.Click += (_, _) => MainForm.OpenUrl(MoneyDjHoldings.Url(e));
        var holdTop = new Panel { Dock = DockStyle.Top, Height = 30 };
        holdTop.Controls.Add(lblHold); lblHold.Dock = DockStyle.Fill;
        holdTop.Controls.Add(btnWeb);
        tpHold.Controls.Add(gridHold);
        tpHold.Controls.Add(holdTop);
        var tpDiv = new TabPage("配息紀錄");
        GridUtil.Setup(gridDiv);
        tpDiv.Controls.Add(gridDiv);
        tabs.TabPages.Add(tpHold); tabs.TabPages.Add(tpDiv);
        split.Panel2.Controls.Add(tabs);

        Controls.Add(split);
        Controls.Add(lblHead);
        Load += (_, _) => { try { split.SplitterDistance = (int)(Width * 0.55); left.SplitterDistance = (int)(Height * 0.55); } catch { } };
    }

    async Task LoadAsync()
    {
        try
        {
            DrawChart();
            FillInfo();
            FillDividends();
            lblHold.Text = "持股載入中…";
            HoldingsSnapshot? snap = null;
            try { snap = await ds.GetHoldingsAsync(e, CancellationToken.None); }
            catch (Exception ex) { lblHold.Text = "持股下載失敗：" + ex.Message; }
            FillHoldings(snap);
        }
        finally { loaded.TrySetResult(); }
    }

    List<(DateTime X, double Y)> Series(string code, DateTime from)
    {
        if (!ds.Prices.TryGetValue(code, out var h)) return new();
        var tr = Metrics.TotalReturnIndex(h).Where(p => p.Date >= from).ToList();
        if (tr.Count < 2) return new();
        var b = tr[0].Tr;
        return tr.Select(p => (p.Date, (p.Tr / b - 1) * 100)).ToList();
    }

    void DrawChart()
    {
        var last = ds.Prices.TryGetValue(e.Code, out var h) && h.Points.Count > 0 ? h.Points[^1].Date : DateTime.Today;
        var from = period switch
        {
            "1M" => last.AddMonths(-1), "3M" => last.AddMonths(-3), "6M" => last.AddMonths(-6), "YTD" => new DateTime(last.Year - 1, 12, 31),
            "1Y" => last.AddYears(-1), "3Y" => last.AddYears(-3), "5Y" => last.AddYears(-5), _ => DateTime.MinValue
        };
        var list = new List<LineChart.Series> { new($"{e.Code} {e.Name}", Color.FromArgb(200, 40, 40), Series(e.Code, from)) };
        if (chkBench.Checked && e.Code != "0050")
        {
            var s0 = Series("0050", from);
            var mine = list[0].Points;
            if (mine.Count > 1) s0 = s0.Where(p => p.X >= mine[0].X).ToList();
            if (s0.Count > 1) { var b = 1 + s0[0].Y / 100; s0 = s0.Select(p => (p.X, ((1 + p.Y / 100) / b - 1) * 100)).ToList(); }
            list.Add(new("0050 元大台灣50", Color.FromArgb(60, 110, 200), s0));
        }
        chart.Title = $"含息累積報酬（{period}）";
        chart.SetData(list);
    }

    void FillInfo()
    {
        string P(decimal? v) => v is decimal d ? $"{d:+0.00;-0.00;0}%" : "—";
        var rows = new List<(string, string)>
        {
            ("近1週 / 近1月", $"{P(e.Ret1W)} / {P(e.Ret1M)}"),
            ("近3月 / 近6月", $"{P(e.Ret3M)} / {P(e.Ret6M)}"),
            ("今年以來 / 近1年", $"{P(e.RetYtd)} / {P(e.Ret1Y)}"),
            ("近3年（年化）", $"{P(e.Ret3Y)}（{P(e.Ret3YAnn)}）"),
            ("近5年 / 上市以來", $"{P(e.Ret5Y)} / {P(e.RetSinceList)}"),
            ("近1年波動度 / 最大回撤", $"{e.Volatility1Y:0.0}% / {e.MaxDrawdown1Y:0.0}%"),
            ("近12月配息（次數）", $"{e.DivTtm:0.###} 元（{e.DivCountTtm} 次，{e.DivFrequency}）"),
            ("殖利率 / 最近一次年化", $"{e.YieldTtm:0.00}% / {e.LastDivYield:0.00}%"),
            ("最近除息", e.LastExDate is DateTime d ? $"{d:yyyy/MM/dd}　{e.LastDiv:0.###} 元" : "—"),
            ("下次除息（已公告）", e.NextExDate is DateTime nd ? $"{nd:yyyy/MM/dd}　{e.NextDiv:0.###} 元" : "—"),
            ("規模 / 受益人數", $"{e.AumYi:#,0.#} 億 / {e.Holders:#,0} 人"),
            ("經理費 / 總費用率", $"{e.MgmtFee:0.##}% / {e.ExpenseRatio:0.##}%"),
            ("折溢價", e.PremiumPct is decimal pp ? $"{pp:0.00}%" : "—"),
            ("標的指數", e.Index == "" ? (e.IsActive ? "（主動式，無追蹤指數）" : "—") : e.Index),
            ("投資區域 / 標的", $"{e.Region} / {e.AssetClass}"),
            ("上市日期", e.ListDate),
            ("官網", e.Website),
        };
        gridInfo.Rows.Clear();
        foreach (var (k, v) in rows) gridInfo.Rows.Add(k, v);
    }

    void FillDividends()
    {
        DividendRecord? Rec(Dividend d) => e.DividendRecords.FirstOrDefault(r => Math.Abs((r.ExDate - d.ExDate).TotalDays) <= 7 && r.Amount == d.Amount);
        var cols = new List<Col<Dividend>>
        {
            new("ex", "除息日", d => d.ExDate, Width: 100),
            new("amt", "配息(元)", d => d.Amount, "0.####", Width: 80),
            new("pay", "發放日", d => Rec(d)?.PayDate, Width: 100),
            new("px", "除息前收盤", d => PriceBefore(d.ExDate), "0.00", Width: 90),
            new("y", "單次殖利率%", d => PriceBefore(d.ExDate) is decimal p && p > 0 ? (decimal?)Math.Round(d.Amount / p * 100, 2) : null, "0.00", Width: 90),
            new("ar", "年化配息率%", d => Rec(d)?.AnnualRate, "0.00", Width: 90),
            new("st", "狀態", d => d.ExDate > DateTime.Today ? "已公告" : "", Width: 60),
        };
        GridUtil.BuildColumns(gridDiv, cols);
        if (!divHooked) { divHooked = true; GridUtil.MakeSortable(gridDiv, cols, () => e.Dividends, FillDividends); }
        var all = e.Dividends.ToList();
        if (e.NextExDate is DateTime nx && e.NextDiv is decimal nd) all.Add(new Dividend(nx, nd));
        GridUtil.Fill(gridDiv, cols, all.OrderByDescending(d => d.ExDate).ToList(), (row, d) => { if (d.ExDate > DateTime.Today) row.DefaultCellStyle.ForeColor = Color.FromArgb(180, 90, 0); });
    }

    decimal? PriceBefore(DateTime d)
    {
        if (!ds.Prices.TryGetValue(e.Code, out var h)) return null;
        return h.Points.LastOrDefault(p => p.Date < d)?.Close;
    }

    void FillHoldings(HoldingsSnapshot? snap)
    {
        lastSnap = snap;
        if (snap == null) { lblHold.Text = "查無持股資料"; return; }
        var prev = ds.Store.Previous(e.Code, snap.Date);
        var ch = HoldingsAnalyzer.Diff(prev, snap);
        lblHold.Text = $"資料日期 {snap.Date:yyyy/MM/dd}　來源 {snap.Source}　共 {snap.Items.Count} 筆" + (prev != null ? $"　（與 {prev.Date:yyyy/MM/dd} 比較）" : "");
        var cols = new List<Col<HoldingChange>>
        {
            new("rank", "#", c => ch.Where(x => x.Kind != ChangeKind.剔除).OrderByDescending(x => x.NewWeight ?? 0).ToList().IndexOf(c) is int i && i >= 0 ? (int?)(i + 1) : null, Width: 36),
            new("code", "代號", c => c.Code, Width: 80),
            new("name", "名稱", c => c.Name, Width: 200),
            new("w", "權重%", c => c.NewWeight, "0.00", Width: 64),
            new("sh", "股數/口數", c => c.NewShares, "#,0.##", Width: 110),
            new("kind", "異動", c => prev == null || c.Kind == ChangeKind.不變 ? "" : c.Kind.ToString(), Width: 50),
            new("shd", "股數增減", c => prev == null || c.Kind == ChangeKind.不變 ? null : c.ShareDiff, "+#,0;-#,0;0", true, 100),
        };
        GridUtil.BuildColumns(gridHold, cols);
        if (!holdHooked) { holdHooked = true; GridUtil.MakeSortable(gridHold, cols, () => ch, () => FillHoldings(lastSnap), "w", true); }
        var items = ch.OrderBy(c => c.Kind == ChangeKind.剔除 ? 1 : 0).ThenByDescending(c => c.NewWeight ?? 0).ToList();
        GridUtil.Fill(gridHold, cols, items, (row, c) =>
        {
            if (c.Kind is ChangeKind.新增 or ChangeKind.加碼) row.Cells["kind"].Style.ForeColor = GridUtil.Up;
            if (c.Kind is ChangeKind.剔除 or ChangeKind.減碼) row.Cells["kind"].Style.ForeColor = GridUtil.Down;
            if (c.Kind == ChangeKind.剔除) row.DefaultCellStyle.ForeColor = Color.Gray;
        });
    }

    public void SaveShot(string file)
    {
        Application.DoEvents();
        using var bmp = new Bitmap(Width, Height);
        DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
        bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
    }
}
