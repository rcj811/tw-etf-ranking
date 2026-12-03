using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using TwEtf.Core;

namespace TwEtf.App;

/// <summary>ETF 持股異動頁（主動式、被動式共用）：左邊 ETF 清單，右邊選定 ETF 的持股與前一份比較</summary>
public class HoldingsChangePanel : SplitContainer
{
    readonly DataService ds;
    readonly bool active;
    readonly Action<EtfInfo> openDetail;
    public readonly DataGridView GridList = new();
    public readonly DataGridView GridChg = new();
    readonly Label lblInfo = new() { AutoSize = false, Dock = DockStyle.Top, Height = 50, Padding = new Padding(6, 4, 6, 0) };
    readonly ComboBox cboCat = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    readonly CheckBox chkOnlyChanged = new() { Text = "只列有異動的 ETF", AutoSize = true };
    readonly TextBox txtSearch = new() { Width = 120, PlaceholderText = "代號/名稱" };
    readonly ComboBox cboDate = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    readonly ComboBox cboCompare = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    readonly CheckBox chkOnlyChg = new() { Text = "只看異動", AutoSize = true };
    readonly Button btnOpen = new() { Text = "來源網頁", AutoSize = true };
    readonly Label lblListInfo = new() { AutoSize = true, Padding = new Padding(0, 7, 0, 0), ForeColor = Color.DimGray };
    readonly List<Col<EtfInfo>> listCols;
    readonly List<Col<HoldingChange>> chgCols;
    readonly Dictionary<string, (int New, int Rm, int Add, int Cut)> summary = new();
    List<EtfInfo> listItems = new();
    public EtfInfo? Current { get; private set; }
    List<HoldingChange> changes = new();
    bool filling;

    public Button? ExtraButton { get; }

    public HoldingsChangePanel(DataService ds, bool active, Action<EtfInfo> openDetail, Button? extraButton = null)
    {
        this.ds = ds; this.active = active; this.openDetail = openDetail;
        ExtraButton = extraButton;
        Dock = DockStyle.Fill;
        FixedPanel = FixedPanel.Panel1;

        // ---- 左：ETF 清單 ----
        GridUtil.Setup(GridList);
        listCols = new()
        {
            new("code", "代號", e => e.Code, Width: 64),
            new("name", "名稱", e => e.Name, Width: 150),
            new("cat", "分類", e => e.Category, Width: 70),
            new("aum", "規模(億)", e => e.AumYi, "#,0", Width: 70),
            new("r1m", "近1月%", e => e.Ret1M, "0.0", true, 60),
            new("hdate", "持股日", e => e.HoldingsDate, "MM/dd", Width: 54),
            new("chgn", "異動檔數", e => summary.TryGetValue(e.Code, out var c) ? c.New + c.Rm + c.Add + c.Cut : null, Width: 64),
            new("chg", "最近異動", e => Summary(e), Width: 110),
            new("mgr", active ? "經理人" : "標的指數", e => active ? e.Manager : e.Index, Width: active ? 64 : 160),
        };
        GridUtil.BuildColumns(GridList, listCols);
        GridUtil.MakeSortable(GridList, listCols, () => listItems, RefreshList, "aum", true);
        GridList.SelectionChanged += (_, _) => { if (!filling && GridList.CurrentRow?.Tag is EtfInfo e && e != Current) Show(e); };
        GridList.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && GridList.Rows[e.RowIndex].Tag is EtfInfo x) openDetail(x); };
        foreach (var c in new[] { "全部", "台股", "國外股票", "債券", "槓桿", "反向", "原物料/期貨", "多資產", "貨幣", "REITs" }) cboCat.Items.Add(c);
        cboCat.SelectedIndex = active ? 0 : 1;
        cboCat.SelectedIndexChanged += (_, _) => RefreshList();
        chkOnlyChanged.CheckedChanged += (_, _) => RefreshList();
        txtSearch.TextChanged += (_, _) => RefreshList();
        var leftBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        leftBar.Controls.AddRange(new Control[] { L("分類"), cboCat, txtSearch, chkOnlyChanged });
        if (extraButton != null) leftBar.Controls.Add(extraButton);
        leftBar.Controls.Add(lblListInfo);
        Panel1.Controls.Add(GridList);
        Panel1.Controls.Add(leftBar);

        // ---- 右：持股與異動 ----
        GridUtil.Setup(GridChg);
        chgCols = new()
        {
            new("kind", "異動", c => c.Kind == ChangeKind.不變 ? "" : c.Kind.ToString(), Width: 52),
            new("code", "代號", c => c.Code, Width: 80),
            new("name", "名稱", c => c.Name, Width: 170),
            new("w", "權重%", c => c.NewWeight, "0.00", Width: 64),
            new("wd", "權重變化", c => c.OldWeight == null && c.Kind != ChangeKind.新增 ? null : c.WeightDiff, "+0.00;-0.00;0", true, 70),
            new("sh", "股數", c => c.NewShares, "#,0.##", Width: 100),
            new("shd", "股數增減", c => c.OldShares == null && c.Kind != ChangeKind.新增 ? null : c.ShareDiff, "+#,0;-#,0;0", true, 100),
            new("shp", "增減%", c => c.ShareDiffPct, "+0.0;-0.0;0", true, 60),
            new("adj", "扣除申贖後%", c => c.AdjPct, "+0.0;-0.0;0", true, 90),
            new("lots", "增減張數", c => c.OldShares == null && c.Kind != ChangeKind.新增 ? null : c.ShareDiff / 1000, "+#,0.#;-#,0.#;0", true, 70),
            new("ow", "前次權重%", c => c.OldWeight, "0.00", Width: 74),
            new("osh", "前次股數", c => c.OldShares, "#,0.##", Width: 100),
        };
        GridUtil.BuildColumns(GridChg, chgCols);
        GridUtil.MakeSortable(GridChg, chgCols, () => changes, FillChanges);
        var rightBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        rightBar.Controls.AddRange(new Control[] { L("持股日期"), cboDate, L("比較對象"), cboCompare, chkOnlyChg, btnOpen });
        cboDate.SelectedIndexChanged += (_, _) => { if (!filling) RefreshChanges(); };
        cboCompare.SelectedIndexChanged += (_, _) => { if (!filling) RefreshChanges(); };
        chkOnlyChg.CheckedChanged += (_, _) => FillChanges();
        btnOpen.Click += (_, _) => { if (Current != null) MainForm.OpenUrl(MoneyDjHoldings.Url(Current)); };
        var note = new Label
        {
            Dock = DockStyle.Bottom, Height = 44, ForeColor = Color.DimGray, Padding = new Padding(6, 2, 0, 0),
            Text = (active
                ? "主動式 ETF 每營業日揭露實際持股，異動代表經理人的買賣決策。"
                : "被動式 ETF 持股跟著指數走，異動多發生在指數定期審核（換股）日，平常只會因申購贖回而同比例增減。") +
                   "\n「扣除申贖後%」已排除整檔 ETF 規模增減（申購/贖回）造成的同比例變化，超過 ±1% 才算加碼/減碼。紅＝買進方向，綠＝賣出方向。"
        };
        Panel2.Controls.Add(GridChg);
        Panel2.Controls.Add(lblInfo);
        Panel2.Controls.Add(rightBar);
        Panel2.Controls.Add(note);
        HandleCreated += (_, _) => { try { SplitterDistance = 640; } catch { } };
    }

    static Control L(string t) => new Label { Text = t, AutoSize = true, Padding = new Padding(0, 7, 0, 0) };

    string Summary(EtfInfo e)
    {
        if (!summary.TryGetValue(e.Code, out var c)) return "";
        if (c.New + c.Rm + c.Add + c.Cut == 0) return "無變動";
        var parts = new List<string>();
        if (c.New > 0) parts.Add($"新{c.New}");
        if (c.Rm > 0) parts.Add($"剔{c.Rm}");
        if (c.Add > 0) parts.Add($"加{c.Add}");
        if (c.Cut > 0) parts.Add($"減{c.Cut}");
        return string.Join(" ", parts);
    }

    public IEnumerable<EtfInfo> Candidates() => ds.Etfs.Where(e => e.IsActive == active);

    public void RefreshList()
    {
        summary.Clear();
        var cat = cboCat.SelectedItem as string ?? "全部";
        var q = txtSearch.Text.Trim();
        var all = Candidates().ToList();
        var list = all.Where(e => cat == "全部" || e.Category == cat)
            .Where(e => q == "" || e.Code.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Name.Contains(q))
            .ToList();
        // 被動式只列有下載過持股的
        if (!active) list = list.Where(e => e.HoldingsDate != null).ToList();
        foreach (var e in list)
        {
            var (n, p, ch) = ds.ActiveChanges(e.Code);
            if (n == null || p == null) continue;
            summary[e.Code] = (ch.Count(x => x.Kind == ChangeKind.新增), ch.Count(x => x.Kind == ChangeKind.剔除), ch.Count(x => x.Kind == ChangeKind.加碼), ch.Count(x => x.Kind == ChangeKind.減碼));
        }
        if (chkOnlyChanged.Checked) list = list.Where(e => summary.TryGetValue(e.Code, out var c) && c.New + c.Rm + c.Add + c.Cut > 0).ToList();
        listItems = list;
        int withHold = all.Count(e => e.HoldingsDate != null);
        lblListInfo.Text = active ? $"共 {list.Count} 檔" :
            $"已下載持股 {withHold}/{all.Count} 檔" + (withHold < all.Count / 2 ? "（按左邊按鈕下載）" : "");
        var keep = Current;
        filling = true;
        GridUtil.Fill(GridList, listCols, list, (row, e) =>
        {
            if (summary.TryGetValue(e.Code, out var c) && c.New + c.Rm + c.Add + c.Cut > 0)
                row.Cells["chg"].Style.ForeColor = c.New + c.Add >= c.Rm + c.Cut ? GridUtil.Up : GridUtil.Down;
        });
        filling = false;
        var k = keep == null ? null : list.FirstOrDefault(x => x.Code == keep.Code);
        if (k != null) Show(k);
        else if (GridList.Rows.Count > 0) Show((EtfInfo)GridList.Rows[0].Tag!);
        else { Current = null; changes = new(); lblInfo.Text = active ? "" : "尚無被動式 ETF 持股資料：請按左上「下載被動式持股」，之後每天更新就會累積比較用的快照。"; FillChanges(); }
    }

    public void Show(EtfInfo e)
    {
        Current = e;
        filling = true;
        cboDate.Items.Clear(); cboCompare.Items.Clear();
        foreach (var d in ds.Store.Dates(e.Code)) { cboDate.Items.Add(d.ToString("yyyy/MM/dd")); cboCompare.Items.Add(d.ToString("yyyy/MM/dd")); }
        cboCompare.Items.Insert(0, "前一份");
        if (cboDate.Items.Count > 0) cboDate.SelectedIndex = 0;
        cboCompare.SelectedIndex = 0;
        filling = false;
        RefreshChanges();
    }

    void RefreshChanges()
    {
        var e = Current;
        if (e == null) return;
        DateTime? at = cboDate.SelectedItem is string s ? DateTime.Parse(s) : null;
        DateTime? cmp = cboCompare.SelectedIndex > 0 && cboCompare.SelectedItem is string c ? DateTime.Parse(c) : null;
        var (now, prev, ch) = ds.ActiveChanges(e.Code, at, cmp);
        changes = ch;
        var sb = new StringBuilder();
        sb.Append($"{e.Code} {e.Name}　");
        sb.Append(active ? $"經理人：{(e.Manager == "" ? "—" : e.Manager)}　" : (e.Index == "" ? "" : $"指數：{e.Index}　"));
        sb.Append($"規模 {e.AumYi:#,0.#} 億　");
        if (now == null) sb.Append("尚無持股資料（按「更新資料」下載）");
        else
        {
            sb.Append($"持股日 {now.Date:yyyy/MM/dd}（{now.Source}，{now.Items.Count} 筆）");
            sb.Append(prev == null ? "　※ 本機只有一份快照，下個營業日再更新就能比較異動" : $"　vs {prev.Date:yyyy/MM/dd}");
            if (prev != null)
            {
                var flow = HoldingsAnalyzer.FlowFactor(prev, now);
                sb.Append($"\n新增 {ch.Count(x => x.Kind == ChangeKind.新增)}　剔除 {ch.Count(x => x.Kind == ChangeKind.剔除)}　加碼 {ch.Count(x => x.Kind == ChangeKind.加碼)}　減碼 {ch.Count(x => x.Kind == ChangeKind.減碼)}");
                if (flow != 1) sb.Append($"　（整檔申贖使持股同比例 {(flow - 1) * 100:+0.0;-0.0}%）");
            }
        }
        lblInfo.Text = sb.ToString();
        FillChanges();
    }

    void FillChanges()
    {
        var items = chkOnlyChg.Checked ? changes.Where(c => c.Kind != ChangeKind.不變) : changes;
        GridUtil.Fill(GridChg, chgCols, items.ToList(), (row, c) =>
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
}
