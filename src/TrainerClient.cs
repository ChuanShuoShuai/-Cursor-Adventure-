// 与游戏内「修改器桥」（Source/CursorAdventure/{Public,Private}/AdventureTrainerBridge.*）的文件通信。
//
// 协议（纯文本，都在 <Saved>/Trainer/ 下）：
//   cmd.txt    修改器写 → 游戏读：完整期望状态（fly/god/onehit/infmp/noenc/speed/tp_seq/tp_x/tp_y/tp_z）
//   state.txt  游戏写 → 修改器读（约 4Hz）：seq/map/map_label/state/flying/x/y/z/foot_z + 每个 spot=名,x,y,脚底z
// 没有运行游戏时只读不到新的 state.txt ⇒ 界面显示「未连接」，cmd.txt 留在原地等游戏读取。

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

            foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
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

    private static int ParseInt(string s, int fallback)
        => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;

    private static float ParseFloat(string s, float fallback)
        => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : fallback;
}
