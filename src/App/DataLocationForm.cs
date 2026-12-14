using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using TwEtf.Core;

namespace TwEtf.App;

/// <summary>指定資料庫（持股快照、快取、ETF 名冊）存放位置</summary>
public class DataLocationForm : Form
{
    readonly string current;
    readonly TextBox txtPath = new() { Width = 520 };
    readonly CheckBox chkCopy = new() { Text = "把目前的資料複製到新位置（保留歷史持股快照，才能繼續比較異動）", AutoSize = true, Checked = true };
    readonly Label lblNew = new() { AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(640, 0) };
    readonly Label lblProgress = new() { AutoSize = true, ForeColor = Color.DarkBlue };
    readonly Button btnApply = new() { Text = "套用並重新啟動", AutoSize = true };
    /// <summary>使用者已套用新位置，需重新啟動</summary>
    public bool Changed { get; private set; }

    public DataLocationForm(string currentRoot, float fontSize)
    {
        current = currentRoot;
        Text = "資料庫存放位置";
        Font = new Font("Microsoft JhengHei UI", fontSize);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var (mb, snaps) = DataLocation.Stats(current);
        var p = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        p.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(640, 0),
            Text = $"目前位置：{current}{(DataLocation.SamePath(current, DataLocation.DefaultPath) ? "（預設）" : "（自訂）")}\n" +
                   $"資料量：{mb} MB，持股快照 {snaps:#,0} 份\n\n" +
                   "資料庫包含：每天的 ETF 持股快照（比較異動用）、價格與配息快取、ETF 名冊。\n" +
                   "可以放在 D 槽、隨身碟或網路磁碟（例如公司伺服器的分享資料夾 \\\\伺服器\\分享名稱\\ETF），\n" +
                   "放在網路磁碟時，多台電腦可以共用同一份持股歷史。"
        });
        var row = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
        var btnBrowse = new Button { Text = "瀏覽…", AutoSize = true };
        txtPath.Text = current;
        row.Controls.AddRange(new Control[] { new Label { Text = "新位置", AutoSize = true, Padding = new Padding(0, 6, 0, 0) }, txtPath, btnBrowse });
        p.Controls.Add(row);
        p.Controls.Add(chkCopy);
        p.Controls.Add(lblNew);
        p.Controls.Add(lblProgress);
        var btns = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
        var btnDefault = new Button { Text = "還原預設位置", AutoSize = true };
        var btnOpen = new Button { Text = "開啟目前資料夾", AutoSize = true };
        var btnCancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
        btns.Controls.AddRange(new Control[] { btnApply, btnDefault, btnOpen, btnCancel });
        p.Controls.Add(btns);
        Controls.Add(p);
        CancelButton = btnCancel;

        btnBrowse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "選擇資料庫存放的資料夾", UseDescriptionForTitle = true, ShowNewFolderButton = true, InitialDirectory = Directory.Exists(txtPath.Text) ? txtPath.Text : "" };
            if (dlg.ShowDialog(this) == DialogResult.OK) txtPath.Text = dlg.SelectedPath;
        };
        txtPath.TextChanged += (_, _) => Describe();
        btnOpen.Click += (_, _) => { try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{current}\"") { UseShellExecute = true }); } catch { } };
        btnDefault.Click += async (_, _) => { txtPath.Text = DataLocation.DefaultPath; await ApplyAsync(); };
        btnApply.Click += async (_, _) => await ApplyAsync();
        Describe();
    }

    void Describe()
    {
        var t = txtPath.Text.Trim();
        if (t == "" || DataLocation.SamePath(SafeFull(t), current)) { lblNew.Text = "（與目前位置相同）"; chkCopy.Enabled = false; return; }
        chkCopy.Enabled = true;
        lblNew.Text = DataLocation.HasData(t)
            ? "新位置已經有本程式的資料：勾選複製會合併（較新的檔案不會被覆蓋）；不勾選就直接改用該處的資料。"
            : "新位置目前沒有資料。";
    }

    static string SafeFull(string p) { try { return Path.GetFullPath(p); } catch { return p; } }

    async Task ApplyAsync()
    {
        var target = txtPath.Text.Trim();
        if (target == "") return;
        try { target = Path.GetFullPath(target); }
        catch { MessageBox.Show(this, "路徑格式不正確。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        if (DataLocation.SamePath(target, current)) { Close(); return; }
        if (!DataLocation.CanWrite(target))
        {
            MessageBox.Show(this, $"無法寫入「{target}」。\n請確認磁碟已連線，且有寫入權限。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        Enabled = false;
        try
        {
            if (chkCopy.Enabled && chkCopy.Checked)
            {
                lblProgress.Text = "複製資料中…";
                var n = await Task.Run(() => DataLocation.Copy(current, target, c => BeginInvoke(new Action(() => lblProgress.Text = $"複製資料中… {c:#,0} 個檔案"))));
                lblProgress.Text = $"已複製 {n:#,0} 個檔案。";
            }
            DataLocation.Set(target);
            Changed = true;
            MessageBox.Show(this, $"資料位置已改為：\n{target}\n\n程式將重新啟動。" +
                (chkCopy.Enabled && chkCopy.Checked ? "\n（舊位置的資料仍保留，確認沒問題後可自行刪除）" : ""), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "變更失敗：" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { Enabled = true; }
    }
}
