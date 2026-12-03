using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using TwEtf.Core;

namespace TwEtf.App;

public class MainForm : Form
{
    readonly bool smoke;
    public int ExitCode { get; private set; }
    readonly AppSettings settings = AppSettings.Load();
    readonly DataService ds;
    CancellationTokenSource? cts;
    bool busy;

    // ---- 上方工具列 ----
    readonly Button btnUpdate = new() { Text = "更新資料", AutoSize = true };
    readonly CheckBox chkForce = new() { Text = "強制重新下載", AutoSize = true };
    readonly CheckBox chkPassive = new() { Text = "含被動式持股（成分股反查用，較慢）", AutoSize = true };
    readonly Button btnStop = new() { Text = "停止", AutoSize = true, Enabled = false };
    readonly Button btnHelp = new() { Text = "說明 / 資料來源", AutoSize = true };
    readonly Button btnFontDown = new() { Text = "A－", AutoSize = true };
    readonly Button btnFontUp = new() { Text = "A＋", AutoSize = true };
    readonly Button btnFontReset = new() { Text = "預設", AutoSize = true };
    readonly Label lblFont = new() { AutoSize = true, Padding = new Padding(0, 7, 0, 0) };
    float fontSize = FontScaler.Default;
    readonly TabControl tabs = new() { Dock = DockStyle.Fill };

    // ---- 排行榜 ----
    readonly ComboBox cboRank = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
    readonly ComboBox cboCat = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    readonly ComboBox cboMarket = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 70 };
    readonly ComboBox cboMgr = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 70 };
    readonly CheckBox chkHighDiv = new() { Text = "只看高股息", AutoSize = true };
    readonly CheckBox chkNoLev = new() { Text = "排除槓桿/反向", AutoSize = true };
    readonly NumericUpDown numMinAum = new() { Minimum = 0, Maximum = 100000, Width = 70, Increment = 10 };
    readonly NumericUpDown numTop = new() { Minimum = 0, Maximum = 1000, Width = 60 };
    readonly TextBox txtSearch = new() { Width = 160, PlaceholderText = "代號/名稱/投信/經理人" };
    readonly Button btnExport = new() { Text = "匯出 CSV", AutoSize = true };
    readonly DataGridView grid = new();
    List<Col<EtfInfo>> cols = new();
    string sortKey = "r1y"; bool sortDesc = true;
    List<EtfInfo> shown = new();
    Dictionary<EtfInfo, int> rankOf = new();

    // ---- 主動式持股 ----
    readonly DataGridView gridAct = new();
    readonly DataGridView gridChg = new();
    readonly Label lblAct = new() { AutoSize = false, Dock = DockStyle.Top, Height = 46, Padding = new Padding(6, 4, 6, 0), Font = new Font("Microsoft JhengHei UI", 10f) };
    readonly ComboBox cboDate = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    readonly ComboBox cboCompare = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    readonly CheckBox chkOnlyChg = new() { Text = "只看異動", AutoSize = true };
    readonly CheckBox chkActTw = new() { Text = "只列投資台股", AutoSize = true };
    readonly Button btnActOpen = new() { Text = "官網持股頁", AutoSize = true };
    List<Col<EtfInfo>> actCols = new();
    List<Col<HoldingChange>> chgCols = new();
    EtfInfo? curActive;
    List<HoldingChange> curChanges = new();

    // ---- 共識股 ----
    readonly DataGridView gridCons = new();
    readonly CheckBox chkConsTw = new() { Text = "只算投資台股的主動式 ETF", AutoSize = true, Checked = true };
    readonly ComboBox cboConsSort = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
    readonly Label lblCons = new() { AutoSize = true, Padding = new Padding(0, 7, 0, 0) };
    List<Col<ConsensusRow>> consCols = new();
    List<ConsensusRow> consRows = new();

    // ---- 成分股反查 ----
    readonly TextBox txtWho = new() { Width = 160, PlaceholderText = "股票代號或名稱，例 2330" };
    readonly Button btnWho = new() { Text = "查詢", AutoSize = true };
    readonly Button btnWhoDl = new() { Text = "下載全部 ETF 持股", AutoSize = true };
    readonly Label lblWho = new() { AutoSize = true, Padding = new Padding(0, 7, 0, 0) };
    readonly DataGridView gridWho = new();
    List<Col<(EtfInfo Etf, DateTime Date, Holding H)>> whoCols = new();
    List<(EtfInfo Etf, DateTime Date, Holding H)> whoRows = new();

    // ---- 狀態列 ----
    readonly ToolStripStatusLabel lblStatus = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly ToolStripProgressBar progress = new() { Width = 220, Visible = false };
    readonly ToolStripStatusLabel lblCount = new();
    readonly TextBox txtLog = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9.5f) };

    public MainForm(bool smokeTest, string? root)
    {
        smoke = smokeTest;
        ds = new DataService(root);
        Text = "台股 ETF 排行榜 v1.0 — 績效・報酬率・配息・成分股・資金規模（含主動式 ETF 每日持股追蹤）";
        Font = new Font("Microsoft JhengHei UI", 9.5f);
        Width = 1500; Height = 900;
        WindowState = FormWindowState.Maximized;
        StartPosition = FormStartPosition.CenterScreen;
        BuildUi();
        foreach (var g in new[] { grid, gridAct, gridChg, gridCons, gridWho }) HookCtrlWheel(g);
        SetFontSize(settings.FontSize <= 0 ? FontScaler.Default : settings.FontSize);
        Shown += async (_, _) => { if (smoke) await SmokeTest(); else await StartupAsync(); };
        FormClosing += (_, _) => { cts?.Cancel(); SaveSettings(); };
    }

    // ===================== UI =====================
    static Control L(string t) => new Label { Text = t, AutoSize = true, Padding = new Padding(0, 7, 0, 0) };
    static Control Sep() => new Label { Text = "｜", AutoSize = true, Padding = new Padding(0, 7, 0, 0), ForeColor = Color.Gray };

    void BuildUi()
    {
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4), WrapContents = true };
        chkPassive.Checked = settings.PassiveHoldings;
        top.Controls.AddRange(new Control[] { btnUpdate, btnStop, chkForce, chkPassive, Sep(), L("字體"), btnFontDown, lblFont, btnFontUp, btnFontReset, Sep(), btnHelp });
        btnFontDown.Click += (_, _) => SetFontSize(fontSize - 1);
        btnFontUp.Click += (_, _) => SetFontSize(fontSize + 1);
        btnFontReset.Click += (_, _) => SetFontSize(FontScaler.Default);
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (!e.Control) return;
            if (e.KeyCode is Keys.Oemplus or Keys.Add) { SetFontSize(fontSize + 1); e.Handled = true; }
            else if (e.KeyCode is Keys.OemMinus or Keys.Subtract) { SetFontSize(fontSize - 1); e.Handled = true; }
            else if (e.KeyCode is Keys.D0 or Keys.NumPad0) { SetFontSize(FontScaler.Default); e.Handled = true; }
        };

        var status = new StatusStrip();
        status.Items.AddRange(new ToolStripItem[] { lblStatus, progress, lblCount });

        tabs.TabPages.Add(BuildRankTab());
        tabs.TabPages.Add(BuildActiveTab());
        tabs.TabPages.Add(BuildConsensusTab());
        tabs.TabPages.Add(BuildWhoTab());
        var logPage = new TabPage("下載紀錄");
        logPage.Controls.Add(txtLog);
        tabs.TabPages.Add(logPage);
        tabs.SelectedIndexChanged += (_, _) => OnTabChanged();

        Controls.Add(tabs);
        Controls.Add(top);
        Controls.Add(status);

        btnUpdate.Click += async (_, _) => await UpdateAsync(chkForce.Checked, chkPassive.Checked);
        btnStop.Click += (_, _) => cts?.Cancel();
        btnHelp.Click += (_, _) => ShowHelp();
    }

    TabPage BuildRankTab()
    {
        var page = new TabPage("ETF 排行榜");
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4), WrapContents = true };
        foreach (var r in EtfColumns.Rankings) cboRank.Items.Add(r.Title);
        cboRank.Items.Add("（自訂：點欄位標題排序）");
        foreach (var c in new[] { "全部", "台股", "國外股票", "主動式", "債券", "槓桿", "反向", "原物料/期貨", "多資產", "貨幣", "REITs" }) cboCat.Items.Add(c);
        foreach (var c in new[] { "全部", "上市", "上櫃" }) cboMarket.Items.Add(c);
        foreach (var c in new[] { "全部", "主動", "被動" }) cboMgr.Items.Add(c);
        cboRank.SelectedIndex = Math.Clamp(settings.RankIndex, 0, cboRank.Items.Count - 1);
        cboCat.SelectedItem = cboCat.Items.Contains(settings.Category) ? settings.Category : "全部";
        cboMarket.SelectedIndex = 0; cboMgr.SelectedIndex = 0;
        chkNoLev.Checked = settings.ExcludeLeverage;
        numMinAum.Value = Math.Clamp(settings.MinAum, 0, 100000);
        numTop.Value = Math.Clamp(settings.TopN, 0, 1000);
        bar.Controls.AddRange(new Control[] { L("排行依據"), cboRank, Sep(), L("分類"), cboCat, L("市場"), cboMarket, L("主/被動"), cboMgr,
            chkHighDiv, chkNoLev, L("規模 ≥"), numMinAum, L("億"), Sep(), L("前"), numTop, L("名(0=全部)"), Sep(), L("搜尋"), txtSearch, btnExport });

        GridUtil.Setup(grid);
        cols = EtfColumns.All(e => rankOf.TryGetValue(e, out var r) ? r : 0);
        GridUtil.BuildColumns(grid, cols);
        grid.Columns["code"]!.Frozen = true; grid.Columns["name"]!.Frozen = true; grid.Columns["rank"]!.Frozen = true;
        grid.ColumnHeaderMouseClick += (_, e) =>
        {
            var key = cols[e.ColumnIndex].Key;
            if (key == "rank") return;
            if (sortKey == key) sortDesc = !sortDesc;
            else
            {
                sortKey = key;
                var sample = ds.Etfs.Select(cols[e.ColumnIndex].Get).FirstOrDefault(v => v != null);
                sortDesc = !cols[e.ColumnIndex].AscDefault && sample is not string;
            }
            cboRank.SelectedIndex = cboRank.Items.Count - 1;
            ApplyFilter();
        };
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && grid.Rows[e.RowIndex].Tag is EtfInfo x) OpenDetail(x); };
        grid.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter && grid.CurrentRow?.Tag is EtfInfo x) { OpenDetail(x); e.Handled = true; } };

        cboRank.SelectedIndexChanged += (_, _) =>
        {
            if (cboRank.SelectedIndex < EtfColumns.Rankings.Length)
            {
                var r = EtfColumns.Rankings[cboRank.SelectedIndex];
                sortKey = r.Key; sortDesc = r.Desc;
                ApplyFilter();
            }
        };
        foreach (var c in new Control[] { cboCat, cboMarket, cboMgr })
            ((ComboBox)c).SelectedIndexChanged += (_, _) => ApplyFilter();
        chkHighDiv.CheckedChanged += (_, _) => ApplyFilter();
        chkNoLev.CheckedChanged += (_, _) => ApplyFilter();
        numMinAum.ValueChanged += (_, _) => ApplyFilter();
        numTop.ValueChanged += (_, _) => ApplyFilter();
        txtSearch.TextChanged += (_, _) => ApplyFilter();
        btnExport.Click += (_, _) => GridUtil.ExportCsv(this, $"ETF排行_{DateTime.Today:yyyyMMdd}.csv", cols, shown);

        var tip = new Label { Dock = DockStyle.Bottom, Height = 22, ForeColor = Color.DimGray, Padding = new Padding(6, 3, 0, 0),
            Text = "報酬率為「含息總報酬」（配息再投入），依 Yahoo 日收盤與除息紀錄計算；殖利率＝近 12 個月配息 ÷ 收盤價。雙擊列可看走勢圖、配息、全部持股。　點欄位標題排序，前 10 名依名次上色（金/銀/銅/黃）；字體可用 A－/A＋ 或 Ctrl＋滾輪調整。" };
        page.Controls.Add(grid);
        page.Controls.Add(tip);
        page.Controls.Add(bar);
        if (cboRank.SelectedIndex < EtfColumns.Rankings.Length) { sortKey = EtfColumns.Rankings[cboRank.SelectedIndex].Key; sortDesc = EtfColumns.Rankings[cboRank.SelectedIndex].Desc; }
        return page;
    }

    TabPage BuildActiveTab()
    {
        var page = new TabPage("主動式 ETF 持股異動");
        var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
        GridUtil.Setup(gridAct);
        actCols = new()
        {
            new("code", "代號", e => e.Code, Width: 64),
            new("name", "名稱", e => e.Name, Width: 150),
            new("aum", "規模(億)", e => e.AumYi, "#,0", Width: 70),
            new("r1m", "近1月%", e => e.Ret1M, "0.0", true, 60),
            new("hdate", "持股日", e => e.HoldingsDate, "MM/dd", Width: 54),
            new("chg", "今日異動", e => ChangeSummary(e), Width: 110),
            new("mgr", "經理人", e => e.Manager, Width: 64),
        };
        GridUtil.BuildColumns(gridAct, actCols);
        GridUtil.MakeSortable(gridAct, actCols, () => gridAct.Rows.Cast<DataGridViewRow>().Select(r => (EtfInfo)r.Tag!), FillActiveList, "aum", true);
        gridAct.SelectionChanged += (_, _) => { if (gridAct.CurrentRow?.Tag is EtfInfo e && e != curActive) ShowActive(e); };
        gridAct.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && gridAct.Rows[e.RowIndex].Tag is EtfInfo x) OpenDetail(x); };
        chkActTw.Checked = settings.ActiveTwOnly;
        chkActTw.CheckedChanged += (_, _) => FillActiveList();
        var leftBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        leftBar.Controls.Add(chkActTw);
        split.Panel1.Controls.Add(gridAct);
        split.Panel1.Controls.Add(leftBar);

        GridUtil.Setup(gridChg);
        chgCols = new()
        {
            new("kind", "異動", c => c.Kind == ChangeKind.不變 ? "" : c.Kind.ToString(), Width: 52),
            new("code", "代號", c => c.Code, Width: 80),
            new("name", "名稱", c => c.Name, Width: 170),
            new("w", "權重%", c => c.NewWeight, "0.00", Width: 64),
            new("wd", "權重變化", c => c.Kind == ChangeKind.不變 && c.OldWeight == null ? null : c.WeightDiff, "+0.00;-0.00;0", true, 70),
            new("sh", "股數", c => c.NewShares, "#,0", Width: 100),
            new("shd", "股數增減", c => c.OldShares == null && c.Kind != ChangeKind.新增 ? null : c.ShareDiff, "+#,0;-#,0;0", true, 100),
            new("shp", "增減%", c => c.ShareDiffPct, "+0.0;-0.0;0", true, 60),
            new("lots", "增減張數", c => c.OldShares == null && c.Kind != ChangeKind.新增 ? null : c.ShareDiff / 1000, "+#,0.#;-#,0.#;0", true, 70),
            new("ow", "前次權重%", c => c.OldWeight, "0.00", Width: 74),
            new("osh", "前次股數", c => c.OldShares, "#,0", Width: 100),
        };
        GridUtil.BuildColumns(gridChg, chgCols);
        GridUtil.MakeSortable(gridChg, chgCols, () => curChanges, FillChanges);
        var rightBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        rightBar.Controls.AddRange(new Control[] { L("持股日期"), cboDate, L("比較對象"), cboCompare, chkOnlyChg, btnActOpen });
        cboDate.SelectedIndexChanged += (_, _) => { if (!fillingDates) RefreshChanges(); };
        cboCompare.SelectedIndexChanged += (_, _) => { if (!fillingDates) RefreshChanges(); };
        chkOnlyChg.CheckedChanged += (_, _) => FillChanges();
        btnActOpen.Click += (_, _) => { if (curActive != null) OpenUrl(string.IsNullOrEmpty(curActive.Website) ? MoneyDjHoldings.Url(curActive) : curActive.Website); };
        var note = new Label { Dock = DockStyle.Bottom, Height = 40, ForeColor = Color.DimGray, Padding = new Padding(6, 2, 0, 0),
            Text = "主動式 ETF 依規定每營業日於投信網站揭露實際持股。本程式每天下載一份存在本機，與前一份比較得出新增／剔除／加碼／減碼。\n" +
                   "「加碼/減碼」以股數判斷（權重會受股價漲跌影響）。紅色＝買進方向，綠色＝賣出方向。持股日期為投信揭露的資料日（通常是前一營業日收盤）。" };
        split.Panel2.Controls.Add(gridChg);
        split.Panel2.Controls.Add(lblAct);
        split.Panel2.Controls.Add(rightBar);
        split.Panel2.Controls.Add(note);
        page.Controls.Add(split);
        Load += (_, _) => { try { split.SplitterDistance = 600; } catch { } };
        return page;
    }

    TabPage BuildConsensusTab()
    {
        var page = new TabPage("主動式共識股");
        GridUtil.Setup(gridCons);
        consCols = new()
        {
            new("rank", "名次", r => consRows.IndexOf(r) + 1, Width: 46),
            new("code", "代號", r => r.Code, Width: 76),
            new("name", "名稱", r => r.Name, Width: 120),
            new("cnt", "持有檔數", r => r.EtfCount, Width: 66),
            new("sum", "權重合計%", r => r.WeightSum, "0.00", Width: 78),
            new("avg", "平均權重%", r => r.WeightAvg, "0.00", Width: 78),
            new("max", "最高權重%", r => r.WeightMax, "0.00", Width: 78),
            new("mv", "估計持有金額(億)", r => r.MarketValueYi, "#,0.0", Width: 110),
            new("new", "今日新增", r => r.NewCount, Width: 64),
            new("add", "加碼檔數", r => r.AddCount, Width: 64),
            new("cut", "減碼檔數", r => r.CutCount, Width: 64),
            new("rm", "剔除檔數", r => r.RemovedCount, Width: 64),
            new("net", "淨買進檔數", r => r.NewCount + r.AddCount - r.CutCount - r.RemovedCount, "+0;-0;0", true, 76),
            new("list", "持有的主動式 ETF（權重）", r => r.EtfList, Width: 900),
        };
        GridUtil.BuildColumns(gridCons, consCols);
        foreach (var s in new[] { "持有檔數", "估計持有金額", "權重合計", "今日淨買進檔數", "今日淨賣出檔數" }) cboConsSort.Items.Add(s);
        cboConsSort.SelectedIndex = 0;
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        var btnExp = new Button { Text = "匯出 CSV", AutoSize = true };
        bar.Controls.AddRange(new Control[] { chkConsTw, L("排序"), cboConsSort, btnExp, lblCons });
        chkConsTw.CheckedChanged += (_, _) => FillConsensus();
        cboConsSort.SelectedIndexChanged += (_, _) =>
        {
            var st = GridUtil.State(gridCons);
            (st.Key, st.Desc) = cboConsSort.SelectedIndex switch { 1 => ("mv", true), 2 => ("sum", true), 3 => ("net", true), 4 => ("net", false), _ => ("cnt", true) };
            FillConsensus();
        };
        GridUtil.MakeSortable(gridCons, consCols, () => consRows, FillConsensus, "cnt", true);
        btnExp.Click += (_, _) => GridUtil.ExportCsv(this, $"主動式共識股_{DateTime.Today:yyyyMMdd}.csv", consCols, consRows);
        gridCons.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && gridCons.Rows[e.RowIndex].Tag is ConsensusRow r) { txtWho.Text = r.Code; tabs.SelectedIndex = 3; RunWho(); }
        };
        var note = new Label { Dock = DockStyle.Bottom, Height = 22, ForeColor = Color.DimGray, Padding = new Padding(6, 3, 0, 0),
            Text = "統計所有主動式 ETF 最新持股：被越多檔、越高權重持有的股票越前面。估計持有金額＝各 ETF 規模 × 權重。雙擊可反查所有持有該股的 ETF。" };
        page.Controls.Add(gridCons);
        page.Controls.Add(note);
        page.Controls.Add(bar);
        return page;
    }

    TabPage BuildWhoTab()
    {
        var page = new TabPage("成分股反查");
        GridUtil.Setup(gridWho);
        whoCols = new()
        {
            new("code", "ETF代號", x => x.Etf.Code, Width: 70),
            new("name", "ETF名稱", x => x.Etf.Name, Width: 170),
            new("cat", "分類", x => x.Etf.Category, Width: 74),
            new("mgr", "主/被動", x => x.Etf.ManagerType, Width: 52),
            new("w", "權重%", x => x.H.Weight, "0.00", Width: 64),
            new("sh", "持有股數", x => x.H.Shares, "#,0", Width: 110),
            new("aum", "ETF規模(億)", x => x.Etf.AumYi, "#,0", Width: 84),
            new("mv", "估計持有金額(億)", x => x.Etf.AumYi is decimal a && x.H.Weight is decimal w ? (decimal?)Math.Round(a * w / 100, 2) : null, "#,0.00", Width: 110),
            new("date", "持股日期", x => x.Date, Width: 84),
            new("stock", "成分股", x => $"{x.H.Code} {x.H.Name}", Width: 160),
        };
        GridUtil.BuildColumns(gridWho, whoCols);
        GridUtil.MakeSortable(gridWho, whoCols, () => whoRows, RunWho, "w", true);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        bar.Controls.AddRange(new Control[] { L("股票"), txtWho, btnWho, Sep(), btnWhoDl, lblWho });
        btnWho.Click += (_, _) => RunWho();
        txtWho.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { RunWho(); e.SuppressKeyPress = true; } };
        btnWhoDl.Click += async (_, _) => { chkPassive.Checked = true; await UpdateAsync(false, true); RunWho(); };
        gridWho.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && gridWho.Rows[e.RowIndex].Tag is ValueTuple<EtfInfo, DateTime, Holding> x) OpenDetail(x.Item1); };
        page.Controls.Add(gridWho);
        page.Controls.Add(bar);
        return page;
    }

    // ===================== 資料載入 =====================
    async Task StartupAsync()
    {
        SetStatus("讀取本機資料…");
        try
        {
            if (await ds.LoadCachedAsync(Log, CancellationToken.None)) { RefreshAll(); SetStatus($"已顯示本機資料（{ds.Etfs.Count} 檔），背景更新中…"); }
        }
        catch (Exception ex) { Log("讀取本機資料失敗：" + ex.Message); }
        await UpdateAsync(false, chkPassive.Checked);
    }

    async Task UpdateAsync(bool force, bool passive)
    {
        if (busy) return;
        busy = true;
        cts = new CancellationTokenSource();
        btnUpdate.Enabled = false; btnStop.Enabled = true; btnWhoDl.Enabled = false;
        progress.Visible = true;
        var started = DateTime.Now;
        try
        {
            SetStatus("下載 ETF 清單、基本資料、價格與配息、主動式持股…");
            int phase = 0; int lastTotal = -1;
            await ds.LoadAsync(new LoadOptions { Force = force, PassiveHoldings = passive }, Log,
                (d, t) => OnUi(() =>
                {
                    if (!busy) return;
                    if (t != lastTotal || d == 1) { if (d <= 1) phase++; lastTotal = t; }
                    progress.Maximum = Math.Max(1, t); progress.Value = Math.Min(d, t);
                    lblStatus.Text = $"下載中（第 {phase} 階段）{d}/{t}";
                }), cts.Token);
            RefreshAll();
            SetStatus($"更新完成：{ds.Etfs.Count} 檔 ETF，耗時 {(DateTime.Now - started).TotalSeconds:0} 秒。");
        }
        catch (OperationCanceledException) { SetStatus("已停止。"); RefreshAll(); }
        catch (Exception ex) { SetStatus("更新失敗：" + ex.Message); Log(ex.ToString()); }
        finally
        {
            busy = false; btnUpdate.Enabled = true; btnStop.Enabled = false; btnWhoDl.Enabled = true; progress.Visible = false;
        }
    }

    void RefreshAll()
    {
        ApplyFilter();
        FillActiveList();
        FillConsensus();
        if (!string.IsNullOrWhiteSpace(txtWho.Text)) RunWho();
    }

    void OnTabChanged()
    {
        if (tabs.SelectedIndex == 1 && curActive == null && gridAct.Rows.Count > 0) gridAct.Rows[0].Selected = true;
    }

    // ===================== 排行榜 =====================
    void ApplyFilter()
    {
        IEnumerable<EtfInfo> q = ds.Etfs;
        var cat = cboCat.SelectedItem as string ?? "全部";
        if (cat == "主動式") q = q.Where(e => e.IsActive);
        else if (cat != "全部") q = q.Where(e => e.Category == cat);
        if (cboMarket.SelectedIndex > 0) q = q.Where(e => e.Market == (string)cboMarket.SelectedItem!);
        if (cboMgr.SelectedIndex == 1) q = q.Where(e => e.IsActive);
        if (cboMgr.SelectedIndex == 2) q = q.Where(e => !e.IsActive);
        if (chkHighDiv.Checked) q = q.Where(e => e.HighDividend);
        if (chkNoLev.Checked) q = q.Where(e => e.Category is not ("槓桿" or "反向"));
        if (numMinAum.Value > 0) q = q.Where(e => e.AumYi >= numMinAum.Value);
        var s = txtSearch.Text.Trim();
        if (s != "") q = q.Where(e => e.Code.Contains(s, StringComparison.OrdinalIgnoreCase) || e.Name.Contains(s) || e.Issuer.Contains(s) || e.Manager.Contains(s) || e.Index.Contains(s, StringComparison.OrdinalIgnoreCase));
        var col = cols.First(c => c.Key == sortKey);
        var list = GridUtil.Sort(q.ToList(), col, sortDesc).ToList();
        rankOf = new Dictionary<EtfInfo, int>();
        int rank = 0;
        foreach (var e in list) rankOf[e] = col.Get(e) == null ? 0 : ++rank;
        if (numTop.Value > 0) list = list.Take((int)numTop.Value).ToList();
        shown = list;
        var expect = DataService.LastTradingDay(DateTime.Now);
        var gst = GridUtil.State(grid);
        gst.External = true; gst.Key = sortKey; gst.Desc = sortDesc;
        GridUtil.Fill(grid, cols, shown, (row, e) =>
        {
            if (e.IsActive) row.Cells["mgr"].Style.ForeColor = Color.FromArgb(150, 60, 0);
            if (e.IsActive && e.HoldingsDate is DateTime hd && hd < expect.AddDays(-3)) row.Cells["hdate"].Style.BackColor = Color.FromArgb(255, 228, 196);
        });
        if (grid.Columns[sortKey] is DataGridViewColumn sc) sc.DefaultCellStyle.BackColor = Color.FromArgb(255, 252, 230);
        foreach (DataGridViewColumn c in grid.Columns) if (c.Name != sortKey) c.DefaultCellStyle.BackColor = Color.Empty;
        lblCount.Text = $"排行榜 {shown.Count} / 全部 {ds.Etfs.Count} 檔";
    }

    // ===================== 主動式持股 =====================
    readonly Dictionary<string, (int New, int Rm, int Add, int Cut)> changeCache = new();

    string ChangeSummary(EtfInfo e)
    {
        if (!changeCache.TryGetValue(e.Code, out var c)) return "";
        if (c.New + c.Rm + c.Add + c.Cut == 0) return "無變動";
        var parts = new List<string>();
        if (c.New > 0) parts.Add($"新{c.New}");
        if (c.Rm > 0) parts.Add($"剔{c.Rm}");
        if (c.Add > 0) parts.Add($"加{c.Add}");
        if (c.Cut > 0) parts.Add($"減{c.Cut}");
        return string.Join(" ", parts);
    }

    void FillActiveList()
    {
        changeCache.Clear();
        var act = ds.Etfs.Where(e => e.IsActive && (!chkActTw.Checked || e.Region is "台灣" or "")).ToList();
        foreach (var e in act)
        {
            var (n, p, ch) = ds.ActiveChanges(e.Code);
            if (n == null || p == null) continue;
            changeCache[e.Code] = (ch.Count(x => x.Kind == ChangeKind.新增), ch.Count(x => x.Kind == ChangeKind.剔除), ch.Count(x => x.Kind == ChangeKind.加碼), ch.Count(x => x.Kind == ChangeKind.減碼));
        }
        act = act.OrderByDescending(e => e.AumYi ?? 0).ToList();
        var keep = curActive;
        GridUtil.Fill(gridAct, actCols, act, (row, e) =>
        {
            if (changeCache.TryGetValue(e.Code, out var c) && c.New + c.Rm + c.Add + c.Cut > 0) row.Cells["chg"].Style.ForeColor = c.New + c.Add >= c.Rm + c.Cut ? GridUtil.Up : GridUtil.Down;
        });
        if (keep != null) { var k = act.FirstOrDefault(x => x.Code == keep.Code); if (k != null) ShowActive(k); }
        else if (act.Count > 0) ShowActive(act[0]);
    }

    bool fillingDates;

    void ShowActive(EtfInfo e)
    {
        curActive = e;
        fillingDates = true;
        cboDate.Items.Clear(); cboCompare.Items.Clear();
        var dates = ds.Store.Dates(e.Code);
        foreach (var d in dates) { cboDate.Items.Add(d.ToString("yyyy/MM/dd")); cboCompare.Items.Add(d.ToString("yyyy/MM/dd")); }
        cboCompare.Items.Insert(0, "前一份");
        if (cboDate.Items.Count > 0) cboDate.SelectedIndex = 0;
        cboCompare.SelectedIndex = 0;
        fillingDates = false;
        RefreshChanges();
    }

    void RefreshChanges()
    {
        var e = curActive;
        if (e == null) return;
        DateTime? at = cboDate.SelectedItem is string s ? DateTime.Parse(s) : null;
        DateTime? cmp = cboCompare.SelectedIndex > 0 && cboCompare.SelectedItem is string c ? DateTime.Parse(c) : null;
        var (now, prev, ch) = ds.ActiveChanges(e.Code, at, cmp);
        curChanges = ch;
        var sb = new StringBuilder();
        sb.Append($"{e.Code} {e.Name}　經理人：{(e.Manager == "" ? "—" : e.Manager)}　規模 {e.AumYi:#,0} 億　");
        if (now == null) sb.Append("尚無持股資料（按「更新資料」下載）");
        else
        {
            sb.Append($"持股日 {now.Date:yyyy/MM/dd}（{now.Source}，{now.Items.Count} 筆）");
            sb.Append(prev == null ? "　※ 本機只有一份快照，明天再更新就能比較異動" : $"　vs {prev.Date:yyyy/MM/dd}");
            if (prev != null)
                sb.Append($"\n新增 {ch.Count(x => x.Kind == ChangeKind.新增)}　剔除 {ch.Count(x => x.Kind == ChangeKind.剔除)}　加碼 {ch.Count(x => x.Kind == ChangeKind.加碼)}　減碼 {ch.Count(x => x.Kind == ChangeKind.減碼)}");
        }
        lblAct.Text = sb.ToString();
        FillChanges();
    }

    void FillChanges()
    {
        var items = chkOnlyChg.Checked ? curChanges.Where(c => c.Kind != ChangeKind.不變) : curChanges;
        GridUtil.Fill(gridChg, chgCols, items.ToList(), (row, c) =>
        {
            var color = c.Kind switch
            {
                ChangeKind.新增 => Color.FromArgb(255, 225, 225),
                ChangeKind.加碼 => Color.FromArgb(255, 242, 242),
                ChangeKind.剔除 => Color.FromArgb(215, 245, 215),
                ChangeKind.減碼 => Color.FromArgb(238, 250, 238),
                _ => Color.Empty
            };
            if (color != Color.Empty) row.DefaultCellStyle.BackColor = color;
            if (c.Kind is ChangeKind.新增 or ChangeKind.加碼) row.Cells["kind"].Style.ForeColor = GridUtil.Up;
            if (c.Kind is ChangeKind.剔除 or ChangeKind.減碼) row.Cells["kind"].Style.ForeColor = GridUtil.Down;
        });
    }

    // ===================== 共識股 =====================
    void FillConsensus()
    {
        var subset = ds.Etfs.Where(e => e.IsActive && (!chkConsTw.Checked || e.Region is "台灣" or "")).ToList();
        var rows = ds.ActiveConsensus(subset);
        var st = GridUtil.State(gridCons);
        st.External = true;   // 自行排序，名次欄才會正確
        var sc = consCols.FirstOrDefault(c => c.Key == st.Key);
        if (sc != null) rows = GridUtil.Sort(rows, sc, st.Desc).ToList();
        consRows = rows;
        var withData = subset.Count(e => ds.Store.Latest(e.Code) != null);
        lblCons.Text = $"　統計 {withData} 檔主動式 ETF、{rows.Count} 檔股票";
        GridUtil.Fill(gridCons, consCols, consRows, (row, r) =>
        {
            if (r.NewCount > 0) row.Cells["new"].Style.ForeColor = GridUtil.Up;
            if (r.AddCount > 0) row.Cells["add"].Style.ForeColor = GridUtil.Up;
            if (r.CutCount > 0) row.Cells["cut"].Style.ForeColor = GridUtil.Down;
            if (r.RemovedCount > 0) row.Cells["rm"].Style.ForeColor = GridUtil.Down;
        });
    }

    // ===================== 反查 =====================
    void RunWho()
    {
        var q = txtWho.Text.Trim();
        if (q == "") return;
        var res = ds.WhoHolds(q);
        whoRows = res;
        int total = ds.Etfs.Count(e => ds.Store.Latest(e.Code) != null);
        lblWho.Text = $"　{res.Count} 檔 ETF 持有（已下載持股的 ETF：{total}/{ds.Etfs.Count} 檔；被動式需勾「含被動式持股」或按下載）";
        GridUtil.Fill(gridWho, whoCols, res);
    }

    // ===================== 其他 =====================
    void OpenDetail(EtfInfo e)
    {
        var f = new DetailForm(ds, e, fontSize);
        f.Show(this);
    }

    public static void OpenUrl(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    void SetStatus(string s) { lblStatus.Text = s; Log(s); }

    /// <summary>調整整個視窗字體（A－/A＋、Ctrl＋滾輪、Ctrl＋加減號、Ctrl+0 還原）</summary>
    public void SetFontSize(float size)
    {
        size = Math.Clamp(size, FontScaler.Min, FontScaler.Max);
        FontScaler.Apply(this, fontSize, size);
        fontSize = size;
        settings.FontSize = size;
        lblFont.Text = size.ToString("0.#");
        btnFontDown.Enabled = size > FontScaler.Min;
        btnFontUp.Enabled = size < FontScaler.Max;
        if (ds.Etfs.Count > 0) RefreshAll(); // 重新填表，粗體與前 10 名樣式跟著新字體
    }

    public float CurrentFontSize => fontSize;

    void HookCtrlWheel(DataGridView g)
    {
        g.MouseWheel += (_, e) =>
        {
            if ((ModifierKeys & Keys.Control) == 0) return;
            SetFontSize(fontSize + (e.Delta > 0 ? 1 : -1));
            if (e is HandledMouseEventArgs h) h.Handled = true;
        };
    }

    void OnUi(Action a) { if (InvokeRequired) BeginInvoke(a); else a(); }

    void Log(string s)
    {
        if (InvokeRequired) { BeginInvoke(new Action(() => Log(s))); return; }
        txtLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {s}\r\n");
        if (smoke) smokeLog.AppendLine(s);
    }

    void SaveSettings()
    {
        settings.RankIndex = cboRank.SelectedIndex;
        settings.Category = cboCat.SelectedItem as string ?? "全部";
        settings.ExcludeLeverage = chkNoLev.Checked;
        settings.MinAum = (int)numMinAum.Value;
        settings.TopN = (int)numTop.Value;
        settings.PassiveHoldings = chkPassive.Checked;
        settings.ActiveTwOnly = chkActTw.Checked;
        settings.Save();
    }

    void ShowHelp()
    {
        MessageBox.Show(this,
@"【資料來源】
• ETF 清單、規模、受益人數、發行投信：證交所 e添富（上市）＋ 櫃買中心（上櫃，多為債券 ETF）
• 經理人、投資區域、費用率、上櫃 ETF 規模：MoneyDJ ETF 基本資料
• 價格與除息紀錄：Yahoo Finance 日線 → 自行計算含息報酬、波動度、最大回撤、殖利率
• 成分股：MoneyDJ「全部持股」（主動、被動共用，含股數與資料日期）；
  群益的主動式 ETF 另有投信官網 API 作為備援

【主動式 ETF 成分股怎麼處理】
主動式 ETF 依法每營業日在投信官網揭露當日完整持股，沒有指數可以推算，
所以本程式每天下載最新持股並存成本機快照（%LOCALAPPDATA%\TwEtfRanking\holdings），
再與前一份比較產生「新增／剔除／加碼／減碼」，並統計多檔主動式 ETF 的「共識股」。
注意：要每天（或隔幾天）開一次程式更新，才能累積比較用的歷史快照。
持股日期若比最近營業日舊超過 3 天，排行榜的「持股日期」會標橘色提醒。

【排行說明】
• 報酬率皆為含息總報酬（配息再投入）。上市未滿該期間者不列出。
• 殖利率＝近 12 個月配息合計 ÷ 收盤價；單次年化＝最近一次配息 × 每年次數 ÷ 收盤價。
• 每個表格都可點欄位標題排序（再點一次反向），排序後前 10 名依名次上色：第1名金、第2名銀、第3名銅、4~10 名淡黃，排序欄加粗。
• 字體大小：上方 A－ / A＋（或 Ctrl＋滾輪、Ctrl＋加減號，Ctrl＋0 還原），會記住設定。
• 雙擊 ETF 開啟明細（走勢圖、配息紀錄、全部持股）。

本程式資料僅供參考，不構成投資建議。", "說明 / 資料來源", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    // ===================== 自動測試（CI 用） =====================
    readonly StringBuilder smokeLog = new();

    async Task SmokeTest()
    {
        var outDir = Path.Combine(DataService.DefaultRoot(), "screenshots");
        Directory.CreateDirectory(outDir);
        var logFile = Path.Combine(DataService.DefaultRoot(), "smoketest.log");
        bool ok = true;
        void Ck(bool c, string what) { smokeLog.AppendLine((c ? "[OK]   " : "[FAIL] ") + what); if (!c) ok = false; }
        void Shot(string name)
        {
            Application.DoEvents();
            using var bmp = new Bitmap(Width, Height);
            DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
            bmp.Save(Path.Combine(outDir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        try
        {
            Ck(WindowState == FormWindowState.Maximized, "視窗最大化");
            await ds.LoadCachedAsync(Log, CancellationToken.None);
            await UpdateAsync(false, false);
            Ck(ds.Etfs.Count > 250, $"載入 ETF {ds.Etfs.Count} 檔");
            Ck(grid.Rows.Count > 250, $"排行榜列數 {grid.Rows.Count}");
            Ck(grid.Rows.Count > 0 && grid.Rows[0].Cells["r1y"].Value is string v && v != "", "預設依近1年報酬排行，第一名有數值");
            Shot("1_rank_1y");
            Ck(grid.Rows[0].DefaultCellStyle.BackColor == GridUtil.TopColors[0] && grid.Rows[2].DefaultCellStyle.BackColor == GridUtil.TopColors[2], "排行前 3 名金銀銅色");
            Ck(grid.SelectedRows.Count == 0, "第 1 名沒有被選取色蓋住");
            grid.FirstDisplayedScrollingRowIndex = 100;
            var r1yIdx = grid.Columns["aum"]!.Index;
            typeof(DataGridView).GetMethod("OnColumnHeaderMouseClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(grid, new object[] { new DataGridViewCellMouseEventArgs(r1yIdx, -1, 0, 0, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0)) });
            Ck((grid.Rows[0].Tag as EtfInfo)?.Code == "0050", "點「規模」標題 → 0050 第一");
            Ck(grid.FirstDisplayedScrollingRowIndex == 0, "換排序後捲回最上面");
            SetFontSize(13);
            Ck(Math.Abs(grid.Font.Size - 13) < 0.01 && grid.Rows[0].Height >= 30 && Math.Abs(grid.ColumnHeadersDefaultCellStyle.Font.Size - 13) < 0.01, $"字體放大到 13：列高 {grid.Rows[0].Height}");
            Shot("1b_font_13");
            SetFontSize(FontScaler.Default);
            Ck(Math.Abs(grid.Font.Size - FontScaler.Default) < 0.01 && grid.Rows[0].Height == 24, "字體還原");
            cboRank.SelectedIndex = Array.FindIndex(EtfColumns.Rankings, r => r.Key == "yield");
            cboCat.SelectedItem = "台股";
            Ck(grid.Rows.Count > 20, "台股 ETF 殖利率排行");
            Shot("2_rank_yield_tw");
            cboCat.SelectedItem = "全部";
            cboRank.SelectedIndex = Array.FindIndex(EtfColumns.Rankings, r => r.Key == "aum");
            Ck(grid.Rows.Count > 0 && (grid.Rows[0].Tag as EtfInfo)?.Code == "0050", $"規模第一名為 0050：{(grid.Rows.Count > 0 ? (grid.Rows[0].Tag as EtfInfo)?.Code : "")}");
            Shot("3_rank_aum");
            cboCat.SelectedItem = "主動式";
            Ck(grid.Rows.Count >= 25, $"主動式 {grid.Rows.Count} 檔");
            Shot("4_rank_active");
            cboCat.SelectedItem = "債券";
            Shot("5_rank_bond");
            cboCat.SelectedItem = "全部";

            tabs.SelectedIndex = 1; Application.DoEvents();
            Ck(gridAct.Rows.Count >= 20, $"主動式清單 {gridAct.Rows.Count} 檔");
            var big = ds.Etfs.FirstOrDefault(e => e.Code == "00981A");
            if (big != null) ShowActive(big);
            Ck(gridChg.Rows.Count > 10, $"00981A 持股 {gridChg.Rows.Count} 筆");
            Shot("6_active_holdings");

            tabs.SelectedIndex = 2; Application.DoEvents();
            Ck(gridCons.Rows.Count > 30, $"共識股 {gridCons.Rows.Count} 檔");
            Ck(gridCons.Rows[0].DefaultCellStyle.BackColor == GridUtil.TopColors[0] && gridCons.Rows[9].DefaultCellStyle.BackColor == GridUtil.TopColors[9]
               && gridCons.Rows[10].DefaultCellStyle.BackColor.IsEmpty, "共識股前 10 名有顏色、第 11 名沒有");
            // 點「估計持有金額」標題排序
            var mvIdx = gridCons.Columns["mv"]!.Index;
            typeof(DataGridView).GetMethod("OnColumnHeaderMouseClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(gridCons, new object[] { new DataGridViewCellMouseEventArgs(mvIdx, -1, 0, 0, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0)) });
            var mv = gridCons.Rows.Cast<DataGridViewRow>().Take(5).Select(r => ((ConsensusRow)r.Tag!).MarketValueYi ?? 0).ToList();
            Ck(mv.SequenceEqual(mv.OrderByDescending(x => x)) && (string)gridCons.Rows[0].Cells["rank"].Value! == "1", $"點欄位標題依估計金額排序：{string.Join(",", mv)}");
            Shot("7_consensus");

            tabs.SelectedIndex = 3; txtWho.Text = "2330"; RunWho(); Application.DoEvents();
            Ck(gridWho.Rows.Count >= 10, $"反查 2330：{gridWho.Rows.Count} 檔");
            Shot("8_who_2330");
            tabs.SelectedIndex = 0;

            var e50 = ds.Etfs.First(e => e.Code == "0050");
            var df = new DetailForm(ds, e50, fontSize);
            df.Show(this);
            await df.LoadedTask;
            Application.DoEvents();
            Ck(df.HoldingRows > 40, $"0050 明細持股 {df.HoldingRows} 筆");
            Ck(df.DividendRows > 5, $"0050 配息紀錄 {df.DividendRows} 筆");
            df.SaveShot(Path.Combine(outDir, "9_detail_0050.png"));
            df.Close();
            if (big != null)
            {
                var d2 = new DetailForm(ds, big, fontSize); d2.Show(this); await d2.LoadedTask; Application.DoEvents();
                d2.SaveShot(Path.Combine(outDir, "10_detail_00981A.png")); d2.Close();
            }
        }
        catch (Exception ex) { Ck(false, "例外：" + ex); }
        smokeLog.AppendLine(ok ? "SMOKE OK" : "SMOKE FAIL");
        File.WriteAllText(logFile, smokeLog.ToString(), Encoding.UTF8);
        ExitCode = ok ? 0 : 1;
        Close();
    }
}
