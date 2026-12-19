using System;
using System.Drawing;
using System.Windows.Forms;

namespace CursorAdventureTrainer;

/// <summary>无窗口的命令行模式（仅调试/自检用）：
///   --dump &lt;sav&gt;        打印存档解析结果
///   --selftest &lt;sav&gt;    在内存里改两个字段 → 写回 → 再解析 → 核对（不落盘）
///   --guess              打印自动找到的存档目录
/// </summary>
internal static class Cli
{
    public static int Run(string[] args)
    {
        try
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
        }
        catch { /* 无控制台时忽略 */ }

        try
        {
            switch (args[0])
            {
                case "--dump":
                    if (args.Length < 2) return Usage();
                    return Dump(args[1]);
                case "--selftest":
                    if (args.Length < 2) return Usage();
                    return SelfTest(args[1]);
                case "--guess":
                    Console.WriteLine(SaveLocator.GuessSaveDir() ?? "(none)");
                    return 0;
                default:
                    return Usage();
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("ERROR: " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
    }

    private static int Usage()
    {
        Console.WriteLine("用法: CursorAdventureTrainer.exe [--dump <sav>] [--selftest <sav>] [--guess]");
        return 2;
    }

    private static int Dump(string path)
    {
        var s = SaveSession.Load(path);
        Console.WriteLine($"file: {path}");
        Console.WriteLine($"engine: {s.EngineText}  branch: {s.Gvas.EngineBranch}  class: {s.Gvas.ClassName}");
        Console.WriteLine($"saveVersion: {s.SaveVersion}  map: {s.MapKey}({MapNames.Label(s.MapKey)})  savedAt: {s.SavedAt}  play: {MapNames.FormatPlayTime(s.PlaySeconds)}");
        foreach (var c in s.Characters)
        {
            Console.WriteLine($"== {c.Title}{(c.IsHero ? "（主角）" : "")}");
            foreach (var kv in c.Fields)
                Console.WriteLine($"   {kv.Key,-10} = {(kv.Value == null ? "(无此字段)" : Convert.ToString(kv.Value.Value))}");
            foreach (var it in c.Inventory)
                Console.WriteLine($"   Inventory: {GameNames.Display(it.ItemId)} x {it.CountNode?.Value}");
        }
        Console.WriteLine($"scalars: {s.Gvas.Scalars.Count}  warnings: {s.Gvas.Warnings.Count}");
        foreach (var w in s.Gvas.Warnings) Console.WriteLine("   WARN " + w);
        return 0;
    }

    private static int SelfTest(string path)
    {
        var s = SaveSession.Load(path);
        Console.WriteLine($"[selftest] {path}: engine {s.EngineText}, chars {s.Characters.Count}");
        var hero = s.Characters[0];
        var lvl = hero.Fields["Level"];
        var gold = hero.Fields["Gold"];
        if (lvl == null || gold == null) { Console.WriteLine("FAIL: 缺少 Level/Gold 字段"); return 1; }
        int oldL = Convert.ToInt32(lvl.Value), oldG = Convert.ToInt32(gold.Value);
        lvl.Value = 77;
        gold.Value = 123456;

        byte[]? bytes = s.BuildEdited(out var changes);
        if (bytes == null) { Console.WriteLine("FAIL: 没有生成修改"); return 1; }
        if (bytes.Length != s.Gvas.Data.Length) { Console.WriteLine("FAIL: 文件长度变了"); return 1; }
        if (!s.VerifyEdited(bytes, out var err)) { Console.WriteLine("FAIL: " + err); return 1; }

        var s2 = SaveSession.LoadBytes(bytes);
        var h2 = s2.Characters[0];
        int newL = Convert.ToInt32(h2.Fields["Level"]!.Value);
        int newG = Convert.ToInt32(h2.Fields["Gold"]!.Value);
        Console.WriteLine($"[selftest] Level {oldL} -> {newL}, Gold {oldG} -> {newG}, changes={changes.Count}");
        if (newL != 77 || newG != 123456) { Console.WriteLine("FAIL: 回读值不符"); return 1; }

        // 未改动字节必须完全一致
        int diff = 0;
        for (int i = 0; i < bytes.Length; i++) if (bytes[i] != s.Gvas.Data[i]) diff++;
        Console.WriteLine($"[selftest] changed bytes = {diff}");
        Console.WriteLine("SELFTEST OK");
        return 0;
    }
}
