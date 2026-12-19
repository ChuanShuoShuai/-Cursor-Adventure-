// 战场实时监控面板的控件（数据模型在 TrainerClient.cs）：单位卡片 + 日志框。
// 全部自绘（GDI+），风格与 Ui.cs 的暗色调一致；只读展示，不影响任何游戏数据。

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CursorAdventureTrainer;

/// <summary>一位参战者（我方或敌方）的战斗状态快照，由 battle.txt 的 party=/enemy= 行解析而来。</summary>
public sealed class BattleUnit
{
    public int Index;
    public string Name = "";
    public string MonsterId = "";
    public int HP, MaxHP, MP, MaxMP;
    public float Bar;
    public bool Alive, Defend, Acting, Auto, Boss;
    public string Buffs = "";
}

/// <summary>行动顺序条上的一项。</summary>
public sealed class BattleOrderEntry
{
    public bool IsEnemy;
    public string Name = "";
    public float Bar;
    public bool Acting;
}

/// <summary>battle.txt 的解析结果。</summary>
public sealed class BattleState
{
    public bool Fresh;          // battle.txt 存在且在新鲜窗口内（桥在跑）
    public bool InBattle;
    public bool Ended;
    public string EndTitle = "", EndSub = "";
    public int Phase = -1;
    public int Turn;
    public int Menu;
    public int TurnParty = -1;  // Phase == PlayerTurn 时轮到 Party 的哪一位
    public int ActingSide, ActingIdx;
    public float ActingTimer;
    public string ActionName = "", ActionActor = "";
    public int ActionSide;
    public float ActionTime = 999f;
    public string FlagsRaw = "";
    public readonly List<BattleUnit> Party = new();
    public readonly List<BattleUnit> Enemies = new();
    public readonly List<BattleOrderEntry> Order = new();
    public readonly List<string> Log = new();

    /// <summary>EBattlePhase → 中文（只追加在末尾的枚举，见 AdventureTypes.h）。</summary>
    public string PhaseText => Phase switch
    {
        0 => "空闲",
        1 => "等待我方指令",
        2 => "敌方回合",
        3 => "结算中",
        4 => "胜利",
        5 => "落败",
        6 => "逃脱",
        7 => "剧本收场",
        _ => "—",
    };

    /// <summary>战斗规则 token → 中文标签（与 AdventureTrainerBridge.cpp 的 BattleFlags 对应）。</summary>
    public List<string> FlagLabels() => TranslateFlags(FlagsRaw);

    public static List<string> TranslateFlags(string raw)
    {
        var labels = new List<string>();
        if (string.IsNullOrWhiteSpace(raw)) return labels;
        foreach (var token in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var t = token.Trim();
            if (t.Length == 0) continue;
            if (t == "boss") labels.Add("首领战");
            else if (t == "oracle") labels.Add("神树试炼");
            else if (t == "ambush") labels.Add("洞口三人埋伏");
            else if (t == "laststand") labels.Add("林深单挑");
            else if (t == "stoneboss") labels.Add("石像剧本");
            else if (t == "quiz") labels.Add("帅锅答题");
            else if (t.StartsWith("quizawait=", StringComparison.Ordinal)) labels.Add($"等待作答 第{t.Substring(10)}题");
            else if (t == "noreward") labels.Add("本场无奖励");
            else if (t == "noflee") labels.Add("禁止逃跑");
            else if (t == "noitems") labels.Add("禁用道具");
            else if (t.StartsWith("roundlimit=", StringComparison.Ordinal)) labels.Add($"回合上限 {t.Substring(11)}");
            else labels.Add(t);
        }
        return labels;
    }
}

/// <summary>一张单位卡片：名字 / 行动条百分比 / 生命条 / 真气条 / 状态与 Buff。</summary>
internal sealed class BattleUnitCard : Control
{
    public BattleUnit Unit = new();
    public bool IsEnemy;

    public BattleUnitCard()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Ui.Bg;
        Margin = new Padding(0, 0, 0, 6);
        Height = 84;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int w = ClientSize.Width, h = ClientSize.Height;
        if (w < 40 || h < 40) return;

        var u = Unit;
        bool dead = !u.Alive;
        var card = new Rectangle(0, 0, w - 1, h - 1);
        using (var path = RoundRect(card, 8))
        using (var bg = new SolidBrush(dead ? Ui.Panel : (u.Acting ? Ui.AccentDark : Ui.Panel2)))
        {
            g.FillPath(bg, path);
            using var border = new Pen(u.Acting ? Ui.Gold : Ui.Line, u.Acting ? 1.5f : 1f);
            g.DrawPath(border, path);
        }

        const int pad = 12;

        // ---- 第一行：名字（敌方附 MonsterID）+ 右侧行动条读数 ----
        string actingText = u.Acting ? $"● 出手中 · 行动 {u.Bar:0}%" : $"行动 {u.Bar:0}%";
        var actingSize = TextRenderer.MeasureText(g, actingText, Ui.F85, new Size(400, 20), TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, actingText, Ui.F85,
            new Rectangle(w - pad - actingSize.Width, 7, actingSize.Width + 2, 18),
            u.Acting ? Ui.Gold : Ui.Sub,
            TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter);

        string display = u.Name;
        if (IsEnemy && !string.IsNullOrEmpty(u.MonsterId)
            && !string.Equals(u.MonsterId, u.Name, StringComparison.OrdinalIgnoreCase))
            display += $"（{u.MonsterId}）";
        int nameW = Math.Max(40, w - pad * 2 - actingSize.Width - 10);
        TextRenderer.DrawText(g, display, Ui.F10B, new Rectangle(pad, 5, nameW, 22),
            dead ? Ui.Sub : (u.Acting ? Ui.Gold : Ui.Text),
            TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        // ---- 生命 / 真气条 ----
        DrawBar(g, new Rectangle(pad, 29, w - pad * 2, 17),
            u.MaxHP > 0 ? (float)u.HP / u.MaxHP : 0f,
            IsEnemy ? Ui.Danger : Ui.Ok, $"生命 {u.HP} / {u.MaxHP}", dead, false);
        DrawBar(g, new Rectangle(pad, 49, w - pad * 2, 14),
            u.MaxMP > 0 ? (float)u.MP / u.MaxMP : 0f,
            Color.FromArgb(96, 150, 238),
            u.MaxMP > 0 ? $"真气 {u.MP} / {u.MaxMP}" : "真气 —", dead, true);

        // ---- 底行：状态标签 + Buff ----
        string status;
        Color statusColor;
        if (dead)
        {
            status = "已倒下";
            statusColor = Ui.Danger;
        }
        else
        {
            var parts = new List<string>();
            if (u.Acting) parts.Add("出手中");
            if (u.Defend) parts.Add("防御中");
            if (u.Auto) parts.Add("AI 自动");
            if (u.Boss) parts.Add("首领");
            if (!string.IsNullOrEmpty(u.Buffs)) parts.Add(u.Buffs);
            status = string.Join(" · ", parts);
            statusColor = u.Acting ? Ui.Gold : Ui.Sub;
        }
        if (status.Length > 0)
        {
            TextRenderer.DrawText(g, status, Ui.F85, new Rectangle(pad, 65, w - pad * 2, 16), statusColor,
                TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    private static void DrawBar(Graphics g, Rectangle r, float frac, Color fill, string text, bool dead, bool small)
    {
        frac = Math.Clamp(frac, 0f, 1f);
        int radius = Math.Min(r.Height / 2, 6);
        using (var backPath = RoundRect(r, radius))
        using (var back = new SolidBrush(Ui.Bg))
            g.FillPath(back, backPath);

        if (frac > 0f)
        {
            int fw = Math.Max(2, (int)Math.Round(r.Width * frac));
            var fr = new Rectangle(r.X, r.Y, fw, r.Height);
            using var fillPath = RoundRect(fr, Math.Min(radius, Math.Max(1, fw / 2)));
            using var fb = new SolidBrush(dead ? Color.FromArgb(78, 88, 110) : fill);
            g.FillPath(fb, fillPath);
        }

        var font = small ? Ui.F85 : Ui.F9;
        var tr = new Rectangle(r.X, r.Y - 1, r.Width, r.Height + 1);
        TextRenderer.DrawText(g, text, font, tr, dead ? Ui.Sub : Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    internal static GraphicsPath RoundRect(Rectangle r, int radius)
    {
        int d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        var path = new GraphicsPath();
        if (d <= 2)
        {
            path.AddRectangle(r);
            return path;
        }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

/// <summary>战斗日志框：最近 8 条，底行是最新一条（高亮）。</summary>
internal sealed class BattleLogView : Control
{
    public string[] Lines = Array.Empty<string>();
    public string EmptyText = "";

    public BattleLogView()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Ui.Bg;
        Margin = new Padding(0);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = BattleUnitCard.RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), 8))
        using (var bg = new SolidBrush(Ui.Panel))
            g.FillPath(bg, path);

        const int pad = 14;
        const int lineH = 20;
        if (Lines.Length == 0)
        {
            if (!string.IsNullOrEmpty(EmptyText))
            {
                TextRenderer.DrawText(g, EmptyText, Ui.F9, new Rectangle(pad, 0, Width - pad * 2, Height), Ui.Sub,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
            return;
        }

        int max = Math.Max(1, (Height - 14) / lineH);
        int start = Math.Max(0, Lines.Length - max);
        int count = Lines.Length - start;
        int y = Height - 8 - count * lineH;
        for (int i = start; i < Lines.Length; i++)
        {
            bool latest = i == Lines.Length - 1;
            TextRenderer.DrawText(g, Lines[i], latest ? Ui.F9 : Ui.F85,
                new Rectangle(pad, y, Width - pad * 2, lineH),
                latest ? Ui.Text : Ui.Sub,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            y += lineH;
        }
    }
}
