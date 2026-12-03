using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace TwEtf.App;

/// <summary>簡易折線圖（累積報酬 %），滑鼠移動顯示當日數值</summary>
public class LineChart : Control
{
    public record Series(string Name, Color Color, List<(DateTime X, double Y)> Points);
    public List<Series> Data { get; } = new();
    public string Title { get; set; } = "";
    public string YSuffix { get; set; } = "%";
    int? hoverX;

    public LineChart()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = Color.White;
        MouseMove += (_, e) => { hoverX = e.X; Invalidate(); };
        MouseLeave += (_, _) => { hoverX = null; Invalidate(); };
    }

    public void SetData(IEnumerable<Series> s) { Data.Clear(); Data.AddRange(s.Where(x => x.Points.Count > 1)); Invalidate(); }

    protected override void OnPaint(PaintEventArgs pe)
    {
        var g = pe.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        using var font = new Font(Font.FontFamily, Font.Size);
        using var bold = new Font(Font.FontFamily, Font.Size + 1, FontStyle.Bold);
        g.DrawString(Title, bold, Brushes.Black, 8, 6);
        if (Data.Count == 0) { g.DrawString("無資料", font, Brushes.Gray, Width / 2 - 20, Height / 2); return; }

        var rc = new Rectangle(60, 34, Math.Max(10, Width - 80), Math.Max(10, Height - 70));
        var xmin = Data.Min(s => s.Points[0].X); var xmax = Data.Max(s => s.Points[^1].X);
        var ymin = Data.Min(s => s.Points.Min(p => p.Y)); var ymax = Data.Max(s => s.Points.Max(p => p.Y));
        if (ymax - ymin < 1e-6) { ymax += 1; ymin -= 1; }
        var pad = (ymax - ymin) * 0.06; ymin -= pad; ymax += pad;
        float X(DateTime d) => rc.Left + (float)((d - xmin).TotalDays / Math.Max(1, (xmax - xmin).TotalDays) * rc.Width);
        float Y(double v) => rc.Bottom - (float)((v - ymin) / (ymax - ymin) * rc.Height);

        // 格線與 Y 軸
        using var grid = new Pen(Color.FromArgb(230, 230, 230));
        double step = NiceStep((ymax - ymin) / 6);
        for (double v = Math.Ceiling(ymin / step) * step; v <= ymax; v += step)
        {
            var y = Y(v);
            g.DrawLine(Math.Abs(v) < step / 1000 ? Pens.Gray : grid, rc.Left, y, rc.Right, y);
            var s = (Math.Abs(v) < step / 1000 ? 0 : v).ToString(step < 1 ? "0.0" : "0") + YSuffix;
            var sz = g.MeasureString(s, font);
            g.DrawString(s, font, Brushes.DimGray, rc.Left - sz.Width - 4, y - sz.Height / 2);
        }
        // X 軸日期
        int ticks = Math.Max(2, rc.Width / 110);
        for (int i = 0; i <= ticks; i++)
        {
            var d = xmin.AddDays((xmax - xmin).TotalDays * i / ticks);
            var s = (xmax - xmin).TotalDays > 400 ? d.ToString("yyyy/MM") : d.ToString("yy/MM/dd");
            var x = X(d);
            g.DrawLine(grid, x, rc.Top, x, rc.Bottom);
            var sz = g.MeasureString(s, font);
            g.DrawString(s, font, Brushes.DimGray, x - sz.Width / 2, rc.Bottom + 4);
        }
        g.DrawRectangle(Pens.Silver, rc);

        foreach (var s in Data)
        {
            var pts = s.Points.Select(p => new PointF(X(p.X), Y(p.Y))).ToArray();
            using var pen = new Pen(s.Color, s == Data[0] ? 2f : 1.4f);
            if (pts.Length > 1) g.DrawLines(pen, pts);
        }

        // 圖例
        float lx = rc.Left + 10, ly = rc.Top + 6;
        foreach (var s in Data)
        {
            using var b = new SolidBrush(s.Color);
            g.FillRectangle(b, lx, ly + 5, 14, 4);
            var txt = $"{s.Name}  {s.Points[^1].Y:0.0}{YSuffix}";
            g.DrawString(txt, font, Brushes.Black, lx + 18, ly);
            ly += font.Height + 2;
        }

        // 滑鼠十字線
        if (hoverX is int hx && hx >= rc.Left && hx <= rc.Right)
        {
            var d = xmin.AddDays((hx - rc.Left) / (double)rc.Width * (xmax - xmin).TotalDays);
            g.DrawLine(Pens.Gray, hx, rc.Top, hx, rc.Bottom);
            var lines = new List<string> { d.ToString("yyyy/MM/dd") };
            foreach (var s in Data)
            {
                var p = s.Points.LastOrDefault(q => q.X <= d);
                if (p.X != default) lines.Add($"{s.Name}: {p.Y:0.00}{YSuffix}");
            }
            var text = string.Join("\n", lines);
            var sz = g.MeasureString(text, font);
            var bx = Math.Min(hx + 8, rc.Right - sz.Width - 4);
            using var bg = new SolidBrush(Color.FromArgb(235, 255, 255, 225));
            g.FillRectangle(bg, bx, rc.Top + 4, sz.Width + 6, sz.Height + 4);
            g.DrawRectangle(Pens.Gray, bx, rc.Top + 4, sz.Width + 6, sz.Height + 4);
            g.DrawString(text, font, Brushes.Black, bx + 3, rc.Top + 6);
        }
    }

    static double NiceStep(double raw)
    {
        if (raw <= 0) return 1;
        var mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var n = raw / mag;
        return (n < 1.5 ? 1 : n < 3 ? 2 : n < 7 ? 5 : 10) * mag;
    }
}
