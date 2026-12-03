using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace TwEtf.App;

/// <summary>整個視窗的字體大小調整：一般控制項跟著表單字體走，表格的列高、標題、欄寬等比例放大</summary>
public static class FontScaler
{
    public const float Min = 8f, Max = 22f, Default = 9.5f;

    public static void Apply(Form f, float oldSize, float newSize)
    {
        newSize = Math.Clamp(newSize, Min, Max);
        if (Math.Abs(oldSize - newSize) < 0.01f) return;
        float ratio = newSize / oldSize;
        // 自行指定字體的控制項（與父層不同）要個別放大
        var explicitFonts = new List<(Control C, Font F)>();
        Collect(f, explicitFonts);
        f.SuspendLayout();
        f.Font = new Font(f.Font.FontFamily, newSize, f.Font.Style);
        foreach (var (c, font) in explicitFonts)
            c.Font = new Font(font.FontFamily, Math.Max(6f, font.Size * ratio), font.Style);
        Grids(f, g => ScaleGrid(g, ratio, newSize));
        f.ResumeLayout(true);
    }

    static void Collect(Control parent, List<(Control, Font)> list)
    {
        foreach (Control c in parent.Controls)
        {
            if (c is not DataGridView && c is not StatusStrip && c is not ToolStrip && !FontEquals(c.Font, parent.Font))
                list.Add((c, c.Font));
            Collect(c, list);
        }
    }

    static bool FontEquals(Font a, Font b) => a.Name == b.Name && Math.Abs(a.Size - b.Size) < 0.01f && a.Style == b.Style;

    static void Grids(Control parent, Action<DataGridView> act)
    {
        foreach (Control c in parent.Controls) { if (c is DataGridView g) act(g); Grids(c, act); }
    }

    public static void ScaleGrid(DataGridView g, float ratio, float size)
    {
        g.ColumnHeadersDefaultCellStyle.Font = new Font(g.Font.FontFamily, size, FontStyle.Bold);
        g.ColumnHeadersHeight = (int)Math.Round(size * 4.2f);
        int rowH = (int)Math.Round(size * 2.5f);
        g.RowTemplate.Height = rowH;
        foreach (DataGridViewRow r in g.Rows) r.Height = rowH;
        foreach (DataGridViewColumn c in g.Columns)
            if (c.AutoSizeMode != DataGridViewAutoSizeColumnMode.Fill) c.Width = Math.Max(20, (int)Math.Round(c.Width * ratio));
    }

    /// <summary>新開的表格（例如明細視窗）依目前字體大小設定</summary>
    public static void Init(Form f, float size)
    {
        if (Math.Abs(f.Font.Size - size) > 0.01f) Apply(f, f.Font.Size, size);
    }
}
