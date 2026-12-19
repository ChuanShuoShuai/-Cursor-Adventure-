// 存档定位、槽位列表、角色视图、写回校验 —— 修改器的业务层。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace CursorAdventureTrainer;

public static class MapNames
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Qingshi"] = "青石寨", ["Rock"] = "怪石嶙峋", ["Heimu"] = "黑木林", ["Dream"] = "神树之梦",
        ["Cave"] = "黑木林洞穴", ["Puzzle"] = "回声之厅", ["Tunnel"] = "迷宫隧洞", ["Pixel"] = "混淆世界",
        ["Entry"] = "入口", ["Battle"] = "战斗", ["Versus"] = "对战",
    };

    public static string Label(string key)
        => string.IsNullOrEmpty(key) ? "未知之地" : (Names.TryGetValue(key, out var v) ? v : key);

    public static string FormatPlayTime(float seconds)
    {
        int total = Math.Max(0, (int)Math.Floor(seconds));
        int h = total / 3600, m = (total / 60) % 60, s = total % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m}:{s:00}";
    }
}

public sealed class SlotInfo
{
    public int Index;
    public string FilePath = "";
    public int Level;
    public string MapKey = "";
    public string SavedAt = "";
    public float PlaySeconds;
    public string Error = "";
    public bool Ok => Error.Length == 0;

    public string Title => Index == 0 ? "自动存档" : $"手动存档 {Index}";
    public string MapLabel => MapNames.Label(MapKey);
}

public sealed class InvRow
{
    public string ItemId = "";
    public PropNode? CountNode;
}

public sealed class CharacterView
{
    public string Title = "";
    public bool IsHero;
    public PropNode Root = null!;
    public readonly Dictionary<string, PropNode?> Fields = new();
    public readonly List<InvRow> Inventory = new();
}

public sealed class SaveSession
{
    public string FilePath = "";
    public GvasFile Gvas = null!;
    public readonly List<CharacterView> Characters = new();
    public string MapKey = "";
    public string SavedAt = "";
    public float PlaySeconds;
    public int SaveVersion;

    public string EngineText => Gvas.EngineText;

    public static SaveSession Load(string path) => FromBytes(File.ReadAllBytes(path), path);

    public static SaveSession LoadBytes(byte[] data) => FromBytes(data, "");

    private static SaveSession FromBytes(byte[] data, string path)
    {
        var s = new SaveSession { FilePath = path, Gvas = GvasFile.Parse(data) };
        var dataNode = s.Gvas.Root.FirstOrDefault(p => p.Name == "Data" && p.Props != null)
                       ?? throw new GvasException("存档里找不到 Data 结构。");

        if (dataNode.Get("SaveVersion")?.Value is int sv) s.SaveVersion = sv;
        if (dataNode.Get("CurrentMap")?.Value is string map) s.MapKey = map;
        if (dataNode.Get("SavedAtText")?.Value is string at) s.SavedAt = at;
        if (dataNode.Get("PlaySeconds")?.Value is float ps) s.PlaySeconds = ps;

        var hero = dataNode.Get("Hero");
        if (hero?.Props != null) s.Characters.Add(BuildCharacter(hero, true));

        var comps = dataNode.Get("Companions");
        if (comps?.Items != null)
        {
            foreach (var it in comps.Items)
            {
                if (it.Props != null) s.Characters.Add(BuildCharacter(it, false));
            }
        }
        if (s.Characters.Count == 0) throw new GvasException("存档里没有角色数据（Hero）。");
        return s;
    }

    private static CharacterView BuildCharacter(PropNode root, bool isHero)
    {
        var v = new CharacterView { Root = root, IsHero = isHero };
        if (isHero)
        {
            v.Title = "鼠标";
        }
        else
        {
            string nm = root.Get("Name")?.Value as string ?? "";
            if (nm.Length == 0) nm = root.Get("MonsterID")?.Value as string ?? "队友";
            v.Title = nm;
        }

        var baseNode = root.Get("Base");
        v.Fields["Level"] = root.Get("Level");
        v.Fields["Exp"] = root.Get("Exp");
        v.Fields["Gold"] = root.Get("Gold");
        v.Fields["MaxHP"] = baseNode?.Get("MaxHP");
        v.Fields["MaxMP"] = baseNode?.Get("MaxMP");
        v.Fields["CurrentHP"] = root.Get("CurrentHP");
        v.Fields["CurrentMP"] = root.Get("CurrentMP");
        v.Fields["Wushu"] = baseNode?.Get("Wushu");
        v.Fields["Lingli"] = baseNode?.Get("Lingli");
        v.Fields["Fangyu"] = baseNode?.Get("Fangyu");
        v.Fields["Shenfa"] = baseNode?.Get("Shenfa");
        v.Fields["Jiyun"] = baseNode?.Get("Jiyun");

        var inv = root.Get("Inventory");
        if (inv?.Items != null)
        {
            foreach (var it in inv.Items)
            {
                if (it.Props == null) continue;
                v.Inventory.Add(new InvRow
                {
                    ItemId = it.Get("ID")?.Value as string ?? "?",
                    CountNode = it.Get("Count"),
                });
            }
        }
        return v;
    }

    public byte[]? BuildEdited(out List<string> changes) => Gvas.BuildEditedBytes(out changes);

    /// <summary>把写回后的字节再解析一遍，逐项核对标量值是否与内存里一致。</summary>
    public bool VerifyEdited(byte[] edited, out string error)
    {
        try
        {
            var g = GvasFile.Parse(edited);
            if (g.Scalars.Count != Gvas.Scalars.Count)
            {
                error = $"标量数量不一致（原 {Gvas.Scalars.Count} / 新 {g.Scalars.Count}）";
                return false;
            }
            for (int i = 0; i < Gvas.Scalars.Count; i++)
            {
                var a = Gvas.Scalars[i];
                var b = g.Scalars[i];
                if (!Equals(a.Value, b.Value))
                {
                    error = $"写回校验失败：{a.Name} 期望 {a.Value}，实得 {b.Value}";
                    return false;
                }
            }
            error = "";
            return true;
        }
        catch (Exception ex)
        {
            error = "写回校验失败（重新解析出错）：" + ex.Message;
            return false;
        }
    }
}

public static class SaveLocator
{
    public const int MaxSlot = 20;

    public static string SlotPath(string dir, int index)
        => Path.Combine(dir, $"MouseAdventure_Slot{index}.sav");

    public static string? GuessSaveDir()
    {
        var cands = new List<string>();

        string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(la))
        {
            cands.Add(Path.Combine(la, "CursorAdventure", "Saved", "SaveGames"));
            cands.Add(Path.Combine(la, "鼠标", "Saved", "SaveGames"));
        }

        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                cands.Add(Path.Combine(dir.FullName, "Saved", "SaveGames"));
                cands.Add(Path.Combine(dir.FullName, "CursorAdventure", "Saved", "SaveGames"));
            }
        }
        catch { /* 忽略 */ }

        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (!d.IsReady) continue;
                cands.Add(Path.Combine(d.RootDirectory.FullName, "UE4", "CursorAdventure", "Saved", "SaveGames"));
            }
        }
        catch { /* 忽略 */ }

        string? best = null;
        DateTime bestTime = DateTime.MinValue;
        foreach (var c in cands.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(c)) continue;
            bool any = false;
            DateTime newest = DateTime.MinValue;
            try
            {
                foreach (var f in Directory.EnumerateFiles(c, "MouseAdventure_Slot*.sav"))
                {
                    any = true;
                    var t = File.GetLastWriteTimeUtc(f);
                    if (t > newest) newest = t;
                }
            }
            catch { continue; }
            if (!any) continue;
            if (best == null || newest > bestTime) { best = c; bestTime = newest; }
        }
        return best;
    }

    /// <summary>可能存放「Saved」根目录的候选（修改器桥用的 &lt;Saved&gt;/Trainer 就在它下面）。</summary>
    public static List<string> SavedRootCandidates()
    {
        var roots = new List<string>();
        string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(la))
        {
            roots.Add(Path.Combine(la, "CursorAdventure", "Saved"));
            roots.Add(Path.Combine(la, "鼠标", "Saved"));
        }
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                roots.Add(Path.Combine(dir.FullName, "Saved"));
                roots.Add(Path.Combine(dir.FullName, "CursorAdventure", "Saved"));
            }
        }
        catch { /* 忽略 */ }
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (!d.IsReady) continue;
                roots.Add(Path.Combine(d.RootDirectory.FullName, "UE4", "CursorAdventure", "Saved"));
            }
        }
        catch { /* 忽略 */ }
        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<SlotInfo> ListSlots(string dir)
    {
        var list = new List<SlotInfo>();
        for (int i = 0; i <= MaxSlot; i++)
        {
            string p = SlotPath(dir, i);
            if (!File.Exists(p)) continue;
            var info = new SlotInfo { Index = i, FilePath = p };
            try
            {
                var s = SaveSession.Load(p);
                info.Level = s.Characters[0].Fields["Level"]?.Value is int lv ? lv : 1;
                info.MapKey = s.MapKey;
                info.SavedAt = s.SavedAt;
                info.PlaySeconds = s.PlaySeconds;
            }
            catch (Exception ex)
            {
                info.Error = ex.Message;
            }
            list.Add(info);
        }
        return list;
    }

    /// <summary>游戏（打包版）或编辑器是否正在运行 —— 运行中写入的修改会被下一次自动存档覆盖。</summary>
    public static bool IsGameRunning()
    {
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                string n;
                try { n = p.ProcessName; } catch { continue; }
                if (n.Equals("CursorAdventure", StringComparison.OrdinalIgnoreCase) ||
                    n.StartsWith("CursorAdventure-Win64", StringComparison.OrdinalIgnoreCase) ||
                    n.StartsWith("UnrealEditor", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch { /* 忽略 */ }
        return false;
    }
}

public static class SaveWriter
{
    /// <summary>先备份为 .sav.bak，再原子替换写回。返回备份文件路径。</summary>
    public static string Apply(string path, byte[] newBytes)
    {
        string bak = path + ".bak";
        File.Copy(path, bak, overwrite: true);
        string tmp = path + ".tmp";
        File.WriteAllBytes(tmp, newBytes);
        File.Move(tmp, path, overwrite: true);
        return bak;
    }
}
