using System.Drawing;
using System.Windows.Forms;

namespace CursorAdventureTrainer;

/// <summary>暗色主题的调色板与控件工厂。</summary>
internal static class Ui
{
    public static readonly Color Bg = Color.FromArgb(17, 19, 27);
    public static readonly Color Panel = Color.FromArgb(26, 30, 43);
    public static readonly Color Panel2 = Color.FromArgb(36, 42, 60);
    public static readonly Color Panel3 = Color.FromArgb(48, 56, 80);
    public static readonly Color Line = Color.FromArgb(56, 64, 88);
    public static readonly Color Text = Color.FromArgb(232, 235, 245);
    public static readonly Color Sub = Color.FromArgb(138, 148, 175);
    public static readonly Color Accent = Color.FromArgb(108, 168, 255);
    public static readonly Color AccentDark = Color.FromArgb(27, 52, 92);
    public static readonly Color Gold = Color.FromArgb(236, 198, 110);
    public static readonly Color Ok = Color.FromArgb(112, 214, 152);
    public static readonly Color Danger = Color.FromArgb(244, 116, 116);

    private static Font? _f85, _f9, _f95, _f10b, _f18b;

    public static Font F85 => _f85 ??= new Font("Microsoft YaHei UI", 8.5f);
    public static Font F9 => _f9 ??= new Font("Microsoft YaHei UI", 9f);
    public static Font F95 => _f95 ??= new Font("Microsoft YaHei UI", 9.5f);
    public static Font F10B => _f10b ??= new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
    public static Font F18B => _f18b ??= new Font("Microsoft YaHei UI", 17f, FontStyle.Bold);

    public static Button Btn(string text, bool primary = false, int height = 34)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = false,
            Height = height,
            FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Accent : Panel2,
            ForeColor = primary ? Color.FromArgb(13, 17, 26) : Text,
            Font = primary ? F10B : F95,
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false,
            TabStop = false,
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(140, 190, 255) : Panel3;
        b.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(88, 148, 240) : Line;
        return b;
    }
}
