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

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm(startDir));
        return 0;
    }
}
