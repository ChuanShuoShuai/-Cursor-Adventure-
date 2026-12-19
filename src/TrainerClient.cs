// 与游戏内「修改器桥」（Source/CursorAdventure/{Public,Private}/AdventureTrainerBridge.*）的文件通信。
//
// 协议（纯文本，都在 <Saved>/Trainer/ 下）：
//   cmd.txt    修改器写 → 游戏读：完整期望状态（fly/god/onehit/infmp/noenc/speed/tp_seq/tp_x/tp_y/tp_z）
//   state.txt  游戏写 → 修改器读（约 4Hz）：seq/map/map_label/state/flying/x/y/z/foot_z + 每个 spot=名,x,y,脚底Z
//   battle.txt 游戏写 → 修改器读（约 4Hz，战场实时监控）：battle/ended/phase/turn/turn_party/acting_*/action_*/flags
//              + 每个 order=/party=/enemy= 行（制表符分列）+ 最近 8 条 log=；不在战斗时 battle=0
// 没有运行游戏时只读不到新的 state.txt / battle.txt ⇒ 界面显示「未连接」，cmd.txt 留在原地等游戏读取。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace CursorAdventureTrainer;

public sealed class TrainerSpot
{
    public string Label = "";
    public float X, Y, Z;   // Z = 脚底高度

    public override string ToString() => $"{Label}   ({X:0}, {Y:0}, 地面Z {Z:0})";
}

public sealed class TrainerLiveState
{
    public bool Fresh;
    public int Seq;
    public string MapKey = "";
    public string MapLabel = "";
    public int State = -1;
    public bool Flying;
    public float X, Y, Z, FootZ;
    public float Speed = 1f;
    public readonly List<TrainerSpot> Spots = new();

    public string StateText => State switch
    {
        0 => "探索",
        1 => "遭遇演出",
        2 => "对话",
        3 => "战斗",
        4 => "升级/结算",
        5 => "转场",
        6 => "剧情演出",
        7 => "暂停",
        _ => "—",
    };
}

public sealed class TrainerCmd
{
    public bool Fly, God, OneHit, InfMp, NoEnc;
    public float Speed = 1f;
    public int TpSeq;
    public float TpX, TpY, TpZ;
}

public static class TrainerClient
{
    public const string StateFile = "state.txt";
    public const string CmdFile = "cmd.txt";
    public const string BattleFile = "battle.txt";

    /// <summary>state.txt 多久没更新算「未连接」（游戏约 4 次/秒刷新）。</summary>
    private static readonly TimeSpan FreshWindow = TimeSpan.FromSeconds(2.5);

    public static string ResolveTrainerDir(string saveDir, out bool connected)
    {
        connected = false;
        var roots = new List<string>();
        string? sameRoot = null;
        if (!string.IsNullOrEmpty(saveDir))
        {
            try
            {
                sameRoot = Path.GetDirectoryName(Path.GetFullPath(saveDir));
            }
            catch { sameRoot = null; }
            if (!string.IsNullOrEmpty(sameRoot)) roots.Add(sameRoot!);
        }
        roots.AddRange(SaveLocator.SavedRootCandidates());

        string? bestFresh = null;
        DateTime bestTime = DateTime.MinValue;
        var now = DateTime.UtcNow;
        foreach (var r in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string st = Path.Combine(r, "Trainer", StateFile);
            try
            {
                if (!File.Exists(st)) continue;
                var t = File.GetLastWriteTimeUtc(st);
                if (now - t < FreshWindow && t > bestTime) { bestTime = t; bestFresh = r; }
            }
            catch { /* 忽略 */ }
        }

        if (bestFresh != null)
        {
            connected = true;
            return Path.Combine(bestFresh, "Trainer");
        }
        if (!string.IsNullOrEmpty(sameRoot)) return Path.Combine(sameRoot!, "Trainer");
        return Path.Combine(roots[0], "Trainer");
    }

    public static TrainerLiveState ReadState(string trainerDir)
    {
        var st = new TrainerLiveState();
        string path = Path.Combine(trainerDir, StateFile);
        try
        {
            if (!File.Exists(path)) return st;
            var t = File.GetLastWriteTimeUtc(path);
            if (DateTime.UtcNow - t >= FreshWindow) return st;
            st.Fresh = true;

            foreach (var raw in ReadLinesShared(path))
            {
                var line = raw.Trim();
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim();
                string v = line.Substring(eq + 1).Trim();
                switch (k)
                {
                    case "seq": st.Seq = ParseInt(v, 0); break;
                    case "map": st.MapKey = v; break;
                    case "map_label": st.MapLabel = v; break;
                    case "state": st.State = ParseInt(v, -1); break;
                    case "flying": st.Flying = v == "1"; break;
                    case "x": st.X = ParseFloat(v, 0f); break;
                    case "y": st.Y = ParseFloat(v, 0f); break;
                    case "z": st.Z = ParseFloat(v, 0f); break;
                    case "foot_z": st.FootZ = ParseFloat(v, 0f); break;
                    case "speed": st.Speed = ParseFloat(v, 1f); break;
                    case "spot":
                        {
                            var parts = v.Split(',');
                            if (parts.Length >= 4)
                            {
                                st.Spots.Add(new TrainerSpot
                                {
                                    Label = parts[0],
                                    X = ParseFloat(parts[1], 0f),
                                    Y = ParseFloat(parts[2], 0f),
                                    Z = ParseFloat(parts[3], 0f),
                                });
                            }
                            break;
                        }
                }
            }
        }
        catch { /* 读一半/被占用：当作没连上 */ }
        return st;
    }

    public static void WriteCmd(string trainerDir, TrainerCmd c)
    {
        try
        {
            Directory.CreateDirectory(trainerDir);
            var sb = new StringBuilder();
            sb.Append("v=1\n");
            sb.Append("fly=").Append(c.Fly ? 1 : 0).Append('\n');
            sb.Append("god=").Append(c.God ? 1 : 0).Append('\n');
            sb.Append("onehit=").Append(c.OneHit ? 1 : 0).Append('\n');
            sb.Append("infmp=").Append(c.InfMp ? 1 : 0).Append('\n');
            sb.Append("noenc=").Append(c.NoEnc ? 1 : 0).Append('\n');
            sb.Append("speed=").Append(c.Speed.ToString("0.##", CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("tp_seq=").Append(c.TpSeq).Append('\n');
            sb.Append("tp_x=").Append(c.TpX.ToString("0.##", CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("tp_y=").Append(c.TpY.ToString("0.##", CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("tp_z=").Append(c.TpZ.ToString("0.##", CultureInfo.InvariantCulture)).Append('\n');
            File.WriteAllText(Path.Combine(trainerDir, CmdFile), sb.ToString(), new UTF8Encoding(false));
        }
        catch { /* 写不进（权限等）：忽略，下次操作再试 */ }
    }

    // ---- 战场实时监控（battle.txt）----

    /// <summary>读战场监控文件。不在新鲜窗口内（游戏没开 / 桥未写）⇒ Fresh=false。</summary>
    public static BattleState ReadBattle(string trainerDir)
    {
        var st = new BattleState();
        string path = Path.Combine(trainerDir, BattleFile);
        try
        {
            if (!File.Exists(path)) return st;
            var t = File.GetLastWriteTimeUtc(path);
            if (DateTime.UtcNow - t >= FreshWindow) return st;
            st.Fresh = true;

            foreach (var raw in ReadLinesShared(path))
            {
                var line = raw.TrimEnd('\r');
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim();
                string v = line.Substring(eq + 1);
                switch (k)
                {
                    case "battle": st.InBattle = v == "1"; break;
                    case "ended": st.Ended = v == "1"; break;
                    case "phase": st.Phase = ParseInt(v, -1); break;
                    case "turn": st.Turn = ParseInt(v, 0); break;
                    case "menu": st.Menu = ParseInt(v, 0); break;
                    case "turn_party": st.TurnParty = ParseInt(v, -1); break;
                    case "acting_side": st.ActingSide = ParseInt(v, 0); break;
                    case "acting_idx": st.ActingIdx = ParseInt(v, -1); break;
                    case "acting_timer": st.ActingTimer = ParseFloat(v, 0f); break;
                    case "action_name": st.ActionName = v; break;
                    case "action_actor": st.ActionActor = v; break;
                    case "action_side": st.ActionSide = ParseInt(v, 0); break;
                    case "action_time": st.ActionTime = ParseFloat(v, 999f); break;
                    case "flags": st.FlagsRaw = v; break;
                    case "end_title": st.EndTitle = v; break;
                    case "end_sub": st.EndSub = v; break;
                    case "log": st.Log.Add(v); break;
                    case "order": ParseOrderLine(v, st.Order); break;
                    case "party": ParseUnitLine(v, st.Party, false); break;
                    case "enemy": ParseUnitLine(v, st.Enemies, true); break;
                }
            }
        }
        catch { /* 读一半/被占用：下一拍再读 */ }
        return st;
    }

    private static void ParseOrderLine(string v, List<BattleOrderEntry> target)
    {
        var f = v.Split('\t');
        if (f.Length < 4) return;
        target.Add(new BattleOrderEntry
        {
            IsEnemy = f[0] == "1",
            Name = f[1],
            Bar = ParseFloat(f[2], 0f),
            Acting = f[3] == "1",
        });
    }

    // party=索引 \t 名字 \t HP \t 上限 \t 真气 \t 上限 \t 行动条 \t 状态tags \t Buff串
    // enemy=索引 \t 名字 \t MonsterID \t HP \t 上限 \t 真气 \t 上限 \t 行动条 \t 状态tags \t Buff串
    private static void ParseUnitLine(string v, List<BattleUnit> target, bool enemy)
    {
        var f = v.Split('\t');
        if (f.Length < (enemy ? 10 : 9)) return;
        var u = new BattleUnit();
        int o = 0;
        u.Index = ParseInt(f[o++], target.Count);
        u.Name = f[o++];
        if (enemy) u.MonsterId = f[o++];
        u.HP = ParseInt(f[o++], 0);
        u.MaxHP = ParseInt(f[o++], 0);
        u.MP = ParseInt(f[o++], 0);
        u.MaxMP = ParseInt(f[o++], 0);
        u.Bar = ParseFloat(f[o++], 0f);
        string flags = f[o++];
        u.Buffs = o < f.Length ? f[o] : "";
        foreach (var tag in flags.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            switch (tag)
            {
                case "alive": u.Alive = true; break;
                case "dead": u.Alive = false; break;
                case "defend": u.Defend = true; break;
                case "acting": u.Acting = true; break;
                case "auto": u.Auto = true; break;
                case "boss": u.Boss = true; break;
            }
        }
        target.Add(u);
    }

    /// <summary>与游戏写入并发也能读（FileShare.ReadWrite）：避免读到写一半时抛共享冲突。</summary>
    private static string[] ReadLinesShared(string path)
    {
        var list = new List<string>();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs, Encoding.UTF8, true);
        string? ln;
        while ((ln = sr.ReadLine()) != null) list.Add(ln);
        return list.ToArray();
    }

    private static int ParseInt(string s, int fallback)
        => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;

    private static float ParseFloat(string s, float fallback)
        => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : fallback;
}
