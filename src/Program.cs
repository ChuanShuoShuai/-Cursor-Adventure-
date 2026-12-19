using System;
using System.Windows.Forms;

namespace CursorAdventureTrainer;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0].StartsWith("--", StringComparison.Ordinal) && args[0] != "--savedir")
            return Cli.Run(args);

        // 可选：--savedir <目录> 直接指定存档目录（默认自动探测）
        string? startDir = null;
        if (args.Length >= 2 && args[0] == "--savedir") startDir = args[1];

        // ⚠ 必须用 SystemAware，不能用 PerMonitorV2：
        //   本界面（MainForm）是按固定像素排版（ClientSize 1440×820、侧栏固定宽度、自绘卡片等）。
        //   PerMonitorV2 在跨不同 DPI 显示器时会发 WM_DPICHANGED，WinForms 按比例重算字体/控件尺寸，
        //   而写死的像素布局跟不上 ⇒ 往返拖动后组件越变越大、页签被裁切。
        //   改系统感知：主屏按系统 DPI 只定一次；拖到别的缩放显示器由 Windows 整体位图缩放，布局不变。
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        // 开屏警告（仅界面模式；上面的命令行模式早已返回，不弹窗）：
        // 选「退出」/ 关窗 ⇒ 直接结束，不创建主窗口。
        using (var warning = new WarningDialog())
        {
            if (warning.ShowDialog() != DialogResult.OK) return 0;
        }

        Application.Run(new MainForm(startDir));
        return 0;
    }
}
