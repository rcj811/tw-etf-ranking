using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using TwEtf.Core;

namespace TwEtf.App;

/// <summary>表格欄位定義：標題、取值、格式；百分比欄位紅漲綠跌</summary>
public record Col<T>(string Key, string Header, Func<T, object?> Get, string Format = "", bool Signed = false, int Width = 70, bool AscDefault = false)
{
    public string Text(T x)
    {
        var v = Get(x);
        return v switch
        {
            null => "",
            decimal d => d.ToString(Format == "" ? "0.##" : Format, CultureInfo.InvariantCulture),
            long l => l.ToString(Format == "" ? "#,0" : Format),
            int i => i.ToString(Format == "" ? "#,0" : Format),
            DateTime t => t.ToString(Format == "" ? "yyyy/MM/dd" : Format),
            _ => v.ToString() ?? ""
        };
    }
}

public static class GridUtil
{
    public static readonly Color Up = Color.FromArgb(200, 0, 0);
    public static readonly Color Down = Color.FromArgb(0, 128, 0);

    public static void Setup(DataGridView g)
    {
        g.Dock = DockStyle.Fill;
        g.ReadOnly = true;
        g.AllowUserToAddRows = false;
        g.AllowUserToDeleteRows = false;
        g.AllowUserToResizeRows = false;
        g.RowHeadersVisible = false;
        g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        g.MultiSelect = false;
        g.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
        g.RowTemplate.Height = 24;
        g.BackgroundColor = SystemColors.Window;
        g.BorderStyle = BorderStyle.None;
        g.EnableHeadersVisualStyles = false;
        g.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(235, 240, 248);
        g.ColumnHeadersDefaultCellStyle.Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold);
        g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        g.ColumnHeadersHeight = 40;
        g.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
        g.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 250, 253);
        g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(204, 228, 255);
        g.DefaultCellStyle.SelectionForeColor = Color.Black;
        typeof(DataGridView).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.SetValue(g, true);
    }

    // ---------- 排序狀態與前 10 名顏色 ----------
    public class SortState { public string? Key; public bool Desc = true; public bool External; public string? LastSig; }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataGridView, SortState> States = new();
    public static SortState State(DataGridView g) => States.GetValue(g, _ => new SortState());

    /// <summary>前 10 名底色：金、銀、銅，4~10 名淡黃</summary>
    public static readonly Color[] TopColors =
    {
        Color.FromArgb(255, 214, 92), Color.FromArgb(214, 220, 232), Color.FromArgb(238, 196, 150),
        Color.FromArgb(255, 243, 196), Color.FromArgb(255, 243, 196), Color.FromArgb(255, 243, 196), Color.FromArgb(255, 243, 196),
        Color.FromArgb(255, 243, 196), Color.FromArgb(255, 243, 196), Color.FromArgb(255, 243, 196),
    };

    /// <summary>點欄位標題排序（再點一次反向），refill 會重新呼叫 Fill</summary>
    public static void MakeSortable<T>(DataGridView g, IList<Col<T>> cols, Func<IEnumerable<T>> source, Action refill, string? defaultKey = null, bool defaultDesc = true)
    {
        var st = State(g);
        st.Key = defaultKey; st.Desc = defaultDesc;
        g.ColumnHeaderMouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || e.ColumnIndex < 0 || e.ColumnIndex >= cols.Count) return;
            var c = cols[e.ColumnIndex];
            if (c.Key is "rank" or "#") return;
            if (st.Key == c.Key) st.Desc = !st.Desc;
            else
            {
                st.Key = c.Key;
                var sample = source().Select(c.Get).FirstOrDefault(v => v != null && !(v is string s0 && s0 == ""));
                st.Desc = !c.AscDefault && sample is not string;
            }
            refill();
        };
    }

    public static void BuildColumns<T>(DataGridView g, IEnumerable<Col<T>> cols)
    {
        g.Columns.Clear();
        foreach (var c in cols)
        {
            var col = new DataGridViewTextBoxColumn
            {
                Name = c.Key, HeaderText = c.Header, Width = (int)Math.Round(c.Width * g.Font.Size / FontScaler.Default),
                SortMode = DataGridViewColumnSortMode.Programmatic,
            };
            g.Columns.Add(col);
        }
    }

    /// <summary>把資料填入表格（每列 Tag = 原物件）</summary>
    public static void Fill<T>(DataGridView g, IList<Col<T>> cols, IEnumerable<T> itemsIn, Action<DataGridViewRow, T>? style = null)
    {
        var items = itemsIn as IList<T> ?? itemsIn.ToList();
        var st = State(g);
        var sortCol = st.Key == null ? null : cols.FirstOrDefault(c => c.Key == st.Key);
        if (sortCol != null && !st.External) items = Sort(items, sortCol, st.Desc).ToList();
        g.SuspendLayout();
        // 換了排序方式就回到最上面，讓使用者看到前 10 名；否則保留捲動位置與選取
        var sig = st.Key + "|" + st.Desc;
        bool sortChanged = st.LastSig != null && st.LastSig != sig;
        st.LastSig = sig;
        var keep = sortChanged || g.SelectedRows.Count == 0 ? null : g.SelectedRows[0].Tag;
        int firstRow = sortChanged || g.Rows.Count == 0 ? 0 : g.FirstDisplayedScrollingRowIndex;
        g.Rows.Clear();
        var rows = new List<DataGridViewRow>();
        foreach (var x in items)
        {
            var r = new DataGridViewRow { Height = g.RowTemplate.Height };
            r.CreateCells(g);
            for (int i = 0; i < cols.Count; i++)
            {
                r.Cells[i].Value = cols[i].Text(x);
                if (cols[i].Signed && cols[i].Get(x) is decimal d && d != 0)
                    r.Cells[i].Style.ForeColor = d > 0 ? Up : Down;
            }
            r.Tag = x;
            rows.Add(r);
        }
        // 數字欄靠右：依第一筆非空值的型別判斷
        for (int i = 0; i < cols.Count; i++)
        {
            var sample = items.Select(cols[i].Get).FirstOrDefault(v => v != null);
            g.Columns[i].DefaultCellStyle.Alignment = sample is string || sample == null ? DataGridViewContentAlignment.MiddleLeft : DataGridViewContentAlignment.MiddleRight;
        }
        g.Rows.AddRange(rows.ToArray());
        // 依欄位名稱設定樣式要等列加入表格之後
        if (style != null)
            foreach (DataGridViewRow r in g.Rows) style(r, (T)r.Tag!);
        // 排序後前 10 名依名次上色；排序欄加粗
        foreach (DataGridViewColumn c in g.Columns) c.HeaderCell.SortGlyphDirection = SortOrder.None;
        if (sortCol != null && g.Columns[sortCol.Key] is DataGridViewColumn scol)
        {
            scol.HeaderCell.SortGlyphDirection = st.Desc ? SortOrder.Descending : SortOrder.Ascending;
            int si = scol.Index, n = 0;
            var bold = new Font(g.Font, FontStyle.Bold);
            foreach (DataGridViewRow r in g.Rows)
            {
                if (n >= 10) break;
                var v = sortCol.Get((T)r.Tag!);
                if (v == null || (v is string sv && sv == "")) continue;
                var color = TopColors[n];
                if (r.DefaultCellStyle.BackColor.IsEmpty) r.DefaultCellStyle.BackColor = color;
                r.Cells[si].Style.BackColor = color;
                r.Cells[si].Style.Font = bold;
                if (g.Columns.Contains("rank")) { r.Cells["rank"].Style.BackColor = color; r.Cells["rank"].Style.Font = bold; }
                n++;
            }
        }
        g.ClearSelection();   // 不預設選第一列，否則第 1 名的金色會被選取色蓋住
        if (keep != null)
            foreach (DataGridViewRow r in g.Rows)
                if (Equals(r.Tag, keep)) { r.Selected = true; g.CurrentCell = r.Cells[Math.Min(1, r.Cells.Count - 1)]; break; }
        try { if (firstRow > 0 && firstRow < g.Rows.Count) g.FirstDisplayedScrollingRowIndex = firstRow; } catch { }
        g.ResumeLayout();
    }

    public static IEnumerable<T> Sort<T>(IEnumerable<T> items, Col<T> c, bool desc)
    {
        // 空值永遠排最後
        object? K(T x) => c.Get(x);
        var withVal = items.Where(x => K(x) != null && !(K(x) is string s && s == ""));
        var noVal = items.Where(x => K(x) == null || (K(x) is string s && s == ""));
        var sorted = desc ? withVal.OrderByDescending(K, Comparer<object?>.Create(Cmp)) : withVal.OrderBy(K, Comparer<object?>.Create(Cmp));
        return sorted.Concat(noVal);
    }

    static int Cmp(object? a, object? b) => (a, b) switch
    {
        (decimal x, decimal y) => x.CompareTo(y),
        (long x, long y) => x.CompareTo(y),
        (int x, int y) => x.CompareTo(y),
        (DateTime x, DateTime y) => x.CompareTo(y),
        _ => string.Compare(a?.ToString(), b?.ToString(), StringComparison.Ordinal)
    };

    public static void ExportCsv<T>(IWin32Window owner, string defaultName, IList<Col<T>> cols, IEnumerable<T> items)
    {
        using var dlg = new SaveFileDialog { Filter = "CSV 檔 (*.csv)|*.csv", FileName = defaultName };
        if (dlg.ShowDialog(owner) != DialogResult.OK) return;
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", cols.Select(c => Q(c.Header))));
        foreach (var x in items) sb.AppendLine(string.Join(",", cols.Select(c => Q(c.Text(x)))));
        File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true)); // 含 BOM，Excel 才不會亂碼
        MessageBox.Show(owner, "已匯出：" + dlg.FileName, "匯出", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    static string Q(string s) => s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
}

public static class EtfColumns
{
    public static List<Col<EtfInfo>> All(Func<EtfInfo, int> rank) => new()
    {
        new("rank", "名次", e => rank(e), Width: 46),
        new("code", "代號", e => e.Code, Width: 64),
        new("name", "名稱", e => e.Name, Width: 170),
        new("cat", "分類", e => e.Category, Width: 88),
        new("mgr", "主/被動", e => e.ManagerType, Width: 52),
        new("mkt", "市場", e => e.Market, Width: 46),
        new("issuer", "投信", e => e.Issuer, Width: 70),
        new("close", "收盤", e => e.Close, "0.00", Width: 64),
        new("aum", "規模(億)", e => e.AumYi, "#,0.#", Width: 80),
        new("holders", "受益人數", e => e.Holders, Width: 84),
        new("r1w", "近1週%", e => e.Ret1W, "0.00", true, 64),
        new("r1m", "近1月%", e => e.Ret1M, "0.00", true, 64),
        new("r3m", "近3月%", e => e.Ret3M, "0.00", true, 64),
        new("r6m", "近6月%", e => e.Ret6M, "0.00", true, 64),
        new("ytd", "今年%", e => e.RetYtd, "0.00", true, 64),
        new("r1y", "近1年%", e => e.Ret1Y, "0.00", true, 68),
        new("r3y", "近3年%", e => e.Ret3Y, "0.00", true, 68),
        new("r3ya", "3年年化%", e => e.Ret3YAnn, "0.00", true, 72),
        new("r5y", "近5年%", e => e.Ret5Y, "0.00", true, 68),
        new("rall", "上市以來%", e => e.RetSinceList, "0.00", true, 78),
        new("vol", "波動度%", e => e.Volatility1Y, "0.0", false, 64, true),
        new("mdd", "最大回撤%", e => e.MaxDrawdown1Y, "0.0", true, 74),
        new("divttm", "近12月配息", e => e.DivTtm, "0.###", Width: 80),
        new("yield", "殖利率%", e => e.YieldTtm, "0.00", Width: 64),
        new("lastyield", "單次年化%", e => e.LastDivYield, "0.00", Width: 74),
        new("freq", "配息頻率", e => e.DivFrequency, Width: 64),
        new("lastdiv", "最近配息", e => e.LastDiv, "0.###", Width: 66),
        new("lastex", "最近除息日", e => e.LastExDate, Width: 86),
        new("nextex", "下次除息日", e => e.NextExDate, Width: 86),
        new("nextdiv", "下次配息", e => e.NextDiv, "0.###", Width: 66),
        new("fee", "總費用%", e => e.ExpenseRatio, "0.00", false, 64, true),
        new("prem", "折溢價%", e => e.PremiumPct, "0.00", true, 64),
        new("value", "日均成交(百萬)", e => e.AvgValueMillion, "#,0", Width: 96),
        new("hcount", "持股數", e => e.HoldingsCount, Width: 56),
        new("top10", "前十大%", e => e.Top10Weight, "0.0", Width: 64),
        new("tophold", "最大持股", e => e.TopHolding, Width: 120),
        new("hdate", "持股日期", e => e.HoldingsDate, Width: 82),
        new("manager", "經理人", e => e.Manager, Width: 70),
        new("region", "投資區域", e => e.Region, Width: 70),
        new("list", "上市日期", e => e.ListDate, Width: 82),
    };

    /// <summary>排行榜快速選單：(顯示名稱, 欄位, 由大到小)</summary>
    public static readonly (string Title, string Key, bool Desc)[] Rankings =
    {
        ("報酬率｜近1年", "r1y", true),
        ("報酬率｜今年以來", "ytd", true),
        ("報酬率｜近1月", "r1m", true),
        ("報酬率｜近3月", "r3m", true),
        ("報酬率｜近6月", "r6m", true),
        ("報酬率｜3年年化", "r3ya", true),
        ("報酬率｜近5年", "r5y", true),
        ("配息｜近12月殖利率", "yield", true),
        ("配息｜最近一次年化殖利率", "lastyield", true),
        ("配息｜近12月配息金額", "divttm", true),
        ("資金規模｜規模", "aum", true),
        ("資金規模｜受益人數", "holders", true),
        ("資金規模｜日均成交值", "value", true),
        ("風險｜波動度（低→高）", "vol", false),
        ("風險｜最大回撤（小→大）", "mdd", true),
        ("成本｜總費用率（低→高）", "fee", false),
        ("成分股｜持股集中度（前十大）", "top10", true),
    };
}
