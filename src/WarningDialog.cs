using System;
using System.Drawing;
using System.Windows.Forms;

namespace CursorAdventureTrainer;

/// <summary>
/// 启动开屏提示（模态）：每次以界面方式启动修改器都先弹这个确认框。
/// 选「继续使用」（或按 Enter）才进主界面；选「退出」（或按 Esc / 关窗）直接结束进程。
/// ⚠ 命令行模式（--selftest / --dump / --guess）在 Program.Main 就已返回，不走这里。
/// </summary>
internal sealed class WarningDialog : Form
{
    public const string WarningText =
        "本修改器为帅锅官方修改器，可以修改游戏数据文件，但是会破坏游玩性，取而代之的是流程乏味无挑战性，使用修改器之后将无法获得大部分游戏成就（修改数据部分），是否继续？";

    public WarningDialog()
    {
        Text = "鼠标 · 修改器 — 使用提示";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Ui.Bg;
        ForeColor = Ui.Text;
        Font = Ui.F95;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(640, 336);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(26, 20, 26, 18),
            BackColor = Ui.Bg,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 10));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        Controls.Add(root);

        var title = new Label
        {
            Text = "⚠ 使用前请确认",
            Font = Ui.F18B,
            ForeColor = Ui.Gold,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Ui.Bg,
        };
        root.Controls.Add(title, 0, 0);

        var line = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Line, Margin = new Padding(0, 0, 0, 2) };
        root.Controls.Add(line, 0, 1);

        var body = new Label
        {
            Text = WarningText,
            Font = new Font("Microsoft YaHei UI", 10.5f),
            ForeColor = Ui.Text,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Ui.Bg,
            Padding = new Padding(0, 8, 0, 8),
        };
        root.Controls.Add(body, 0, 2);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Ui.Bg,
            Margin = new Padding(0),
            Padding = new Padding(0, 10, 0, 0),
        };

        var ok = Ui.Btn("继续使用", primary: true, height: 36);
        ok.Width = 132;
        ok.Margin = new Padding(0);
        ok.DialogResult = DialogResult.OK;

        var quit = Ui.Btn("退出", primary: false, height: 36);
        quit.Width = 104;
        quit.Margin = new Padding(0, 0, 10, 0);
        quit.DialogResult = DialogResult.Cancel;

        buttons.Controls.Add(ok);
        buttons.Controls.Add(quit);
        root.Controls.Add(buttons, 0, 3);

        AcceptButton = ok;     // Enter = 继续使用
        CancelButton = quit;   // Esc / 关窗 = 退出
    }
}
