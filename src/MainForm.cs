using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace CursorAdventureTrainer;

internal sealed class FieldSpec
{
    public string Key = "";
    public string Label = "";
    public decimal Min;
    public decimal Max;
}

internal sealed class ToggleSpec
{
    public string Key = "";
    public string Title = "";
    public string Hint = "";
    public int Row, Col;
}

internal sealed class MainForm : Form
{
    private static readonly FieldSpec[] Specs =
    {
        new() { Key = "Level",     Label = "等级",     Min = 1,   Max = 9_999 },
        new() { Key = "Exp",       Label = "经验",     Min = 0,   Max = 999_999_999 },
        new() { Key = "Gold",      Label = "金币",     Min = 0,   Max = 999_999_999 },
        new() { Key = "MaxHP",     Label = "生命上限", Min = 1,   Max = 999_999 },
        new() { Key = "MaxMP",     Label = "真气上限", Min = 0,   Max = 999_999 },
        new() { Key = "CurrentHP", Label = "当前生命", Min = 0,   Max = 999_999 },
        new() { Key = "CurrentMP", Label = "当前真气", Min = 0,   Max = 999_999 },
        new() { Key = "Wushu",     Label = "武术",     Min = 0,   Max = 999_999 },
        new() { Key = "Lingli",    Label = "灵力",     Min = 0,   Max = 999_999 },
        new() { Key = "Fangyu",    Label = "防御",     Min = 0,   Max = 999_999 },
        new() { Key = "Shenfa",    Label = "身法",     Min = 0,   Max = 999_999 },
        new() { Key = "Jiyun",     Label = "吉运",     Min = 0,   Max = 999_999 },
    };

    private static readonly ToggleSpec[] ToggleSpecs =
    {
        new() { Key = "fly",    Title = "主角飞行", Hint = "空格 上升 · Ctrl / C 下降", Row = 0, Col = 0 },
        new() { Key = "god",    Title = "无敌",     Hint = "我方生命不会低于 1",        Row = 0, Col = 1 },
        new() { Key = "onehit", Title = "一击必杀", Hint = "对敌伤害直接打空血量",      Row = 0, Col = 2 },
        new() { Key = "infmp",  Title = "无限真气", Hint = "战斗中真气每帧补满",        Row = 1, Col = 0 },
        new() { Key = "noenc",  Title = "不遇敌",   Hint = "碰到徘徊怪也不进战斗",      Row = 1, Col = 1 },
    };

    private static readonly float[] SpeedPresets = { 1f, 2f, 3f, 5f };

    private const string FooterIdle =
        "① 先退出游戏 → ② 选存档槽并修改数值 → ③ 点「保存修改」 → ④ 重新进入游戏读取该存档生效。保存前自动备份 .sav.bak。";
    private const string FooterRunning =
        "⚠ 检测到游戏 / 编辑器正在运行：存档修改请先退出游戏（或停止 PIE）再保存；游戏内实时修改请切到「游戏内修改」页。";

    private readonly string? _startDir;
    private string _saveDir = "";
    private List<SlotInfo> _slots = new();
    private SaveSession? _session;
    private int _slotIndex = -1;
    private int _charIdx = -1;
    private bool _uiLoading;

    private readonly List<Button> _charTabs = new();
    private readonly Dictionary<string, NumericUpDown> _nums = new();

    private ListBox _slotList = null!;
    private FlowLayoutPanel _tabsPanel = null!;
    private DataGridView _invGrid = null!;
    private Label _invTitle = null!, _status = null!, _dirLabel = null!, _footer = null!;
    private Button _browseBtn = null!, _refreshBtn = null!, _saveBtn = null!, _reloadBtn = null!;
    private System.Windows.Forms.Timer _timer = null!;

    // ---- 模式切换 / 实时页 ----
    private int _mode;
    private Button _modeSaveBtn = null!, _modeLiveBtn = null!;
    private Control _savePage = null!, _livePage = null!;
    private Label _liveStatus = null!, _liveNote = null!;
    private readonly Dictionary<string, Button> _toggleBtns = new();
    private readonly Dictionary<float, Button> _speedBtns = new();
    private NumericUpDown _tpX = null!, _tpY = null!, _tpZ = null!;
    private ComboBox _spotCombo = null!;
    private readonly TrainerCmd _cmd = new();
    private string _trainerDir = "";
    private TrainerLiveState _live = new();
    private string _spotsKey = "";
    private System.Windows.Forms.Timer _liveTimer = null!;

    // ---- 战场实时监控页 ----
    private Button _modeBattleBtn = null!;
    private Control _battlePage = null!;
    private Label _battleStatus = null!, _battleFlagsLabel = null!, _battleOrder = null!;
    private Label _partyHeader = null!, _enemyHeader = null!;
    private TableLayoutPanel _partyList = null!, _enemyList = null!;
    private BattleLogView _battleLog = null!;
    private BattleState _battle = new();
    private string _battleSig = "";
    private static DateTime _gameProbeAt = DateTime.MinValue;
    private static bool _gameProbeRunning;
    private readonly List<BattleUnitCard> _partyCards = new();
    private readonly List<BattleUnitCard> _enemyCards = new();

    public MainForm(string? startDir = null)
    {
        _startDir = startDir;
        Text = "鼠标 · 修改器";
        ClientSize = new Size(1440, 820);
        MinimumSize = new Size(1320, 760);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Ui.Bg;
        ForeColor = Ui.Text;
        Font = Ui.F95;
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;
        KeyPreview = true;

        BuildUi();

        Load += (_, _) =>
        {
            _saveDir = !string.IsNullOrEmpty(_startDir) ? _startDir! : (SaveLocator.GuessSaveDir() ?? "");
            if (_saveDir.Length > 0) RefreshSlots();
            else { _dirLabel.Text = "存档目录：未找到"; ShowNoSaveDir(); }
            UpdateRunState();

            LiveTick();                        // 定位游戏内桥目录 + 读一次状态
            SetMode(_live.Fresh ? 1 : 0);      // 已连上游戏就直接进「游戏内修改」页
            RefreshLiveStyles();
            if (!_live.Fresh) SendCmd();       // 写一份全关的默认 cmd，避免上次残留的开关被游戏读到
        };

        // 关闭修改器 ⇒ 把实时修改全部关掉（游戏内立即恢复）
        FormClosing += (_, _) =>
        {
            try
            {
                if (_trainerDir.Length > 0) TrainerClient.WriteCmd(_trainerDir, new TrainerCmd());
            }
            catch { /* 忽略 */ }
        };

        _timer = new System.Windows.Forms.Timer { Interval = 2000 };
        _timer.Tick += (_, _) => UpdateRunState();
        _timer.Start();

        _liveTimer = new System.Windows.Forms.Timer { Interval = 350 };
        _liveTimer.Tick += (_, _) => LiveTick();
        _liveTimer.Start();
    }

    // ============================================================ 骨架布局

    private void BuildUi()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(22, 14, 22, 8),
            BackColor = Ui.Bg,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        Controls.Add(root);

        root.Controls.Add(BuildHeader(), 0, 0);
        root.Controls.Add(BuildBody(), 0, 1);
        root.Controls.Add(BuildFooter(), 0, 2);
    }

    private Control BuildHeader()
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Bg };

        var title = new Label
        {
            Text = "鼠标 · 修改器",
            Font = Ui.F18B,
            ForeColor = Ui.Text,
            AutoSize = true,
            Location = new Point(2, 0),
            BackColor = Ui.Bg,
        };
        var sub = new Label
        {
            Text = "存档修改（离线） + 游戏内实时修改（飞行 / 加速 / 传送 / 无敌…）+ 战场实时监控 · 不注入、不联网",
            Font = Ui.F85,
            ForeColor = Ui.Sub,
            AutoSize = true,
            Location = new Point(5, 46),
            BackColor = Ui.Bg,
        };
        p.Controls.Add(title);
        p.Controls.Add(sub);

        var right = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Width = 660,
            Height = 70,
            Padding = new Padding(0, 17, 0, 0),
            BackColor = Ui.Bg,
        };
        _browseBtn = Ui.Btn("选择目录…");
        _browseBtn.Size = new Size(92, 34);
        _browseBtn.Margin = new Padding(8, 0, 0, 0);
        _browseBtn.Click += (_, _) => BrowseDir();

        _refreshBtn = Ui.Btn("刷新");
        _refreshBtn.Size = new Size(64, 34);
        _refreshBtn.Margin = new Padding(8, 0, 0, 0);
        _refreshBtn.Click += (_, _) => RefreshSlots();

        _dirLabel = new Label
        {
            Text = "存档目录：未找到",
            Font = Ui.F85,
            ForeColor = Ui.Sub,
            AutoSize = false,
            Size = new Size(480, 34),
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = true,
            BackColor = Ui.Bg,
            Margin = new Padding(0, 0, 0, 0),
            Padding = new Padding(0, 0, 6, 0),
        };
        right.Controls.Add(_browseBtn);
        right.Controls.Add(_refreshBtn);
        right.Controls.Add(_dirLabel);
        p.Controls.Add(right);
        return p;
    }

    private Control BuildBody()
    {
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Ui.Bg,
            Margin = new Padding(0, 6, 0, 0),
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 384));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.Controls.Add(BuildLeftPanel(), 0, 0);
        body.Controls.Add(BuildRightPanel(), 1, 0);
        return body;
    }

    private Control BuildLeftPanel()
    {
        var host = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Ui.Panel,
            Margin = new Padding(0, 0, 18, 0),
            Padding = new Padding(14, 12, 10, 8),
            ColumnCount = 1,
            RowCount = 3,
        };
        host.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        host.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));

        var lbl = new Label
        {
            Text = "存档槽",
            Font = Ui.F10B,
            ForeColor = Ui.Text,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Ui.Panel,
        };
        _slotList = new ListBox
        {
            Dock = DockStyle.Fill,
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = 70,
            BorderStyle = BorderStyle.None,
            BackColor = Ui.Panel,
            ForeColor = Ui.Text,
            Font = Ui.F95,
            IntegralHeight = false,
        };
        _slotList.DrawItem += SlotList_DrawItem;
        _slotList.SelectedIndexChanged += (_, _) => OnSlotSelected();

        var hint = new Label
        {
            Text = "点选存档槽 → 右侧「存档修改」页编辑角色数据",
            Font = Ui.F85,
            ForeColor = Ui.Sub,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Ui.Panel,
        };
        host.Controls.Add(lbl, 0, 0);
        host.Controls.Add(_slotList, 0, 1);
        host.Controls.Add(hint, 0, 2);
        return host;
    }

    // ============================================================ 右栏：模式切换 + 两页

    private Control BuildRightPanel()
    {
        var outer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Ui.Bg,
        };
        outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        outer.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        outer.Controls.Add(BuildModeBar(), 0, 0);

        _savePage = BuildSavePage();
        _livePage = BuildLivePage();
        _battlePage = BuildBattlePage();
        _livePage.Visible = false;
        _battlePage.Visible = false;
        outer.Controls.Add(_livePage, 0, 1);
        outer.Controls.Add(_battlePage, 0, 1);
        outer.Controls.Add(_savePage, 0, 1);
        return outer;
    }

    private Control BuildModeBar()
    {
        var f = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Ui.Bg,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(0, 4, 0, 4),
            Margin = new Padding(0),
        };
        _modeSaveBtn = Ui.Btn("存档修改 · 离线");
        _modeSaveBtn.Size = new Size(TextRenderer.MeasureText(_modeSaveBtn.Text, Ui.F10B, new Size(400, 40), TextFormatFlags.NoPadding).Width + 34, 34);
        _modeSaveBtn.Margin = new Padding(0, 0, 8, 0);
        _modeSaveBtn.Click += (_, _) => SetMode(0);

        _modeLiveBtn = Ui.Btn("游戏内修改 · 实时");
        _modeLiveBtn.Size = new Size(TextRenderer.MeasureText(_modeLiveBtn.Text, Ui.F10B, new Size(400, 40), TextFormatFlags.NoPadding).Width + 34, 34);
        _modeLiveBtn.Margin = new Padding(0, 0, 8, 0);
        _modeLiveBtn.Click += (_, _) => SetMode(1);

        _modeBattleBtn = Ui.Btn("战场监控 · 实时");
        _modeBattleBtn.Size = new Size(TextRenderer.MeasureText(_modeBattleBtn.Text, Ui.F10B, new Size(400, 40), TextFormatFlags.NoPadding).Width + 34, 34);
        _modeBattleBtn.Margin = new Padding(0, 0, 8, 0);
        _modeBattleBtn.Click += (_, _) => SetMode(2);

        f.Controls.Add(_modeSaveBtn);
        f.Controls.Add(_modeLiveBtn);
        f.Controls.Add(_modeBattleBtn);
        return f;
    }

    private void SetMode(int m)
    {
        _mode = m;
        if (_savePage != null) _savePage.Visible = m == 0;
        if (_livePage != null) _livePage.Visible = m == 1;
        if (_battlePage != null) _battlePage.Visible = m == 2;
        StyleModeButton(_modeSaveBtn, m == 0);
        StyleModeButton(_modeLiveBtn, m == 1);
        StyleModeButton(_modeBattleBtn, m == 2);
    }

    private static void StyleModeButton(Button b, bool on)
    {
        if (b == null) return;
        b.BackColor = on ? Ui.Accent : Ui.Panel2;
        b.ForeColor = on ? Color.FromArgb(13, 17, 26) : Ui.Text;
        b.Font = on ? Ui.F10B : Ui.F95;
        b.FlatAppearance.MouseOverBackColor = on ? Ui.Accent : Ui.Panel3;
    }

    // ---- 存档修改页（原右栏） ----

    private Control BuildSavePage()
    {
        var t = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6,
            BackColor = Ui.Bg,
        };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 190));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));

        _tabsPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Ui.Bg,
            Padding = new Padding(0, 2, 0, 6),
            Margin = new Padding(0),
        };
        t.Controls.Add(_tabsPanel, 0, 0);
        t.Controls.Add(BuildStatsPanel(), 0, 1);
        t.Controls.Add(BuildQuickPanel(), 0, 2);

        _invTitle = new Label
        {
            Text = "背包物品",
            Font = Ui.F10B,
            ForeColor = Ui.Text,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Ui.Bg,
        };
        t.Controls.Add(_invTitle, 0, 3);

        _invGrid = BuildGrid();
        t.Controls.Add(_invGrid, 0, 4);
        t.Controls.Add(BuildSaveBar(), 0, 5);
        return t;
    }

    private Control BuildStatsPanel()
    {
        var host = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Ui.Panel,
            Padding = new Padding(14, 8, 6, 6),
            Margin = new Padding(0, 0, 0, 6),
        };
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 8,
            RowCount = 3,
            BackColor = Ui.Panel,
        };
        for (int c = 0; c < 4; c++)
        {
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 86));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        }
        for (int r = 0; r < 3; r++)
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 33.33f));

        for (int i = 0; i < Specs.Length; i++)
        {
            var spec = Specs[i];
            int col = (i % 4) * 2, row = i / 4;
            var lbl = new Label
            {
                Text = spec.Label,
                Font = Ui.F85,
                ForeColor = Ui.Sub,
                AutoSize = false,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                BackColor = Ui.Panel,
                Margin = new Padding(0, 0, 2, 0),
            };
            var num = new NumericUpDown
            {
                Minimum = spec.Min,
                Maximum = spec.Max,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Ui.Panel2,
                ForeColor = Ui.Text,
                Font = Ui.F95,
                TextAlign = HorizontalAlignment.Right,
                ThousandsSeparator = false,
                DecimalPlaces = 0,
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0, 10, 12, 0),
                Width = 110,
            };
            _nums[spec.Key] = num;
            grid.Controls.Add(lbl, col, row);
            grid.Controls.Add(num, col + 1, row);
        }
        host.Controls.Add(grid);
        return host;
    }

    private Control BuildQuickPanel()
    {
        var p = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Ui.Bg,
            Padding = new Padding(0, 6, 0, 0),
            Margin = new Padding(0),
        };
        AddQuick(p, "满血满蓝", () =>
        {
            Preset("CurrentHP", Math.Max(_nums["CurrentHP"].Value, _nums["MaxHP"].Value));
            Preset("CurrentMP", Math.Max(_nums["CurrentMP"].Value, _nums["MaxMP"].Value));
        });
        AddQuick(p, "等级 99", () => { Preset("Level", 99); Preset("Exp", 0); });
        AddQuick(p, "经验 9999", () => Preset("Exp", 9999));
        AddQuick(p, "金币 99999", () => Preset("Gold", 99999));
        AddQuick(p, "五维 999", () =>
        {
            foreach (var k in new[] { "Wushu", "Lingli", "Fangyu", "Shenfa", "Jiyun" }) Preset(k, 999);
        });
        AddQuick(p, "血蓝上限 9999", () => { Preset("MaxHP", 9999); Preset("MaxMP", 9999); });
        return p;
    }

    private static void AddQuick(FlowLayoutPanel p, string text, Action onClick)
    {
        var b = Ui.Btn(text);
        b.ForeColor = Ui.Gold;
        b.Font = Ui.F9;
        int w = TextRenderer.MeasureText(text, b.Font, new Size(400, 40), TextFormatFlags.NoPadding).Width + 28;
        b.Size = new Size(Math.Max(88, w), 30);
        b.Margin = new Padding(0, 0, 8, 0);
        b.Click += (_, _) => onClick();
        p.Controls.Add(b);
    }

    private DataGridView BuildGrid()
    {
        var g = new DataGridView
        {
            Dock = DockStyle.Fill,
            BackgroundColor = Ui.Panel,
            BorderStyle = BorderStyle.None,
            GridColor = Ui.Line,
            EnableHeadersVisualStyles = false,
            RowHeadersVisible = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            AllowUserToResizeColumns = false,
            AllowUserToOrderColumns = false,
            MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.CellSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
            ColumnHeadersHeight = 36,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            EditMode = DataGridViewEditMode.EditOnEnter,
            Margin = new Padding(0, 0, 0, 8),
        };
        g.RowTemplate.Height = 32;
        g.ColumnHeadersDefaultCellStyle.BackColor = Ui.Panel2;
        g.ColumnHeadersDefaultCellStyle.ForeColor = Ui.Sub;
        g.ColumnHeadersDefaultCellStyle.Font = Ui.F9;
        g.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Ui.Panel2;
        g.DefaultCellStyle.BackColor = Ui.Panel;
        g.DefaultCellStyle.ForeColor = Ui.Text;
        g.DefaultCellStyle.SelectionBackColor = Ui.AccentDark;
        g.DefaultCellStyle.SelectionForeColor = Ui.Text;
        g.DefaultCellStyle.Font = Ui.F95;

        var c1 = new DataGridViewTextBoxColumn
        {
            Name = "id",
            HeaderText = "物品（中文名 · 存档 ID）",
            ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
        };
        c1.DefaultCellStyle.Padding = new Padding(8, 0, 0, 0);
        var c2 = new DataGridViewTextBoxColumn
        {
            Name = "count",
            HeaderText = "数量",
            Width = 150,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        };
        c2.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        c2.DefaultCellStyle.Padding = new Padding(0, 0, 8, 0);
        g.Columns.Add(c1);
        g.Columns.Add(c2);

        g.CellEndEdit += (_, e) =>
        {
            if (e.ColumnIndex != 1 || e.RowIndex < 0) return;
            string txt = Convert.ToString(g.Rows[e.RowIndex].Cells[1].Value) ?? "";
            if (!int.TryParse(txt.Trim(), out int v) || v < 0 || v > 9_999_999)
            {
                g.Rows[e.RowIndex].Cells[1].Value = "0";
            }
            else
            {
                g.Rows[e.RowIndex].Cells[1].Value = v.ToString();
            }
        };
        return g;
    }

    private Control BuildSaveBar()
    {
        var p = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Ui.Bg,
            Padding = new Padding(0, 6, 0, 0),
            Margin = new Padding(0),
        };
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 156));
        p.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _status = new Label
        {
            Text = "等待选择存档槽…",
            Font = Ui.F9,
            ForeColor = Ui.Sub,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            BackColor = Ui.Bg,
        };
        _reloadBtn = Ui.Btn("还原");
        _reloadBtn.Dock = DockStyle.Fill;
        _reloadBtn.Margin = new Padding(0, 2, 10, 2);
        _reloadBtn.Click += (_, _) => ReloadCurrentSlot();

        _saveBtn = Ui.Btn("保存修改", primary: true);
        _saveBtn.Dock = DockStyle.Fill;
        _saveBtn.Margin = new Padding(0, 2, 0, 2);
        _saveBtn.Click += (_, _) => SaveChanges();

        p.Controls.Add(_status, 0, 0);
        p.Controls.Add(_reloadBtn, 1, 0);
        p.Controls.Add(_saveBtn, 2, 0);
        return p;
    }

    // ---- 游戏内修改（实时）页 ----

    private Control BuildLivePage()
    {
        var t = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Ui.Bg,
            ColumnCount = 1,
            RowCount = 6,
            Padding = new Padding(0, 2, 0, 0),
        };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 196));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _liveStatus = new Label
        {
            Text = "○ 未连接 —— 启动游戏并进入存档后自动连接",
            Font = Ui.F10B,
            ForeColor = Ui.Sub,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Ui.Bg,
            AutoEllipsis = true,
        };
        t.Controls.Add(_liveStatus, 0, 0);

        // 开关面板：2 行 × 3 列（第 6 格 = 全部关闭）
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Ui.Panel,
            ColumnCount = 3,
            RowCount = 2,
            Padding = new Padding(10, 10, 10, 10),
            Margin = new Padding(0, 0, 0, 8),
        };
        for (int c = 0; c < 3; c++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        foreach (var ts in ToggleSpecs)
        {
            var b = new Button
            {
                Text = $"{ts.Title}\n{ts.Hint}",
                FlatStyle = FlatStyle.Flat,
                BackColor = Ui.Panel2,
                ForeColor = Ui.Text,
                Font = Ui.F9,
                Dock = DockStyle.Fill,
                Margin = new Padding(4),
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false,
            };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Ui.Panel3;
            string key = ts.Key;
            b.Click += (_, _) => { SetToggle(key, !GetToggle(key)); RefreshLiveStyles(); SendCmd(); };
            _toggleBtns[ts.Key] = b;
            grid.Controls.Add(b, ts.Col, ts.Row);
        }
        var reset = Ui.Btn("全部关闭（还原）");
        reset.Dock = DockStyle.Fill;
        reset.Margin = new Padding(4);
        reset.Click += (_, _) => ResetLiveToggles();
        grid.Controls.Add(reset, 2, 1);
        t.Controls.Add(grid, 0, 1);

        // 速度
        var speedRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Ui.Bg,
            WrapContents = false,
            Padding = new Padding(0, 6, 0, 0),
            Margin = new Padding(0),
        };
        speedRow.Controls.Add(new Label
        {
            Text = "移动速度",
            Font = Ui.F95,
            ForeColor = Ui.Sub,
            AutoSize = true,
            Margin = new Padding(0, 9, 10, 0),
            BackColor = Ui.Bg,
        });
        foreach (float mul in SpeedPresets)
        {
            float v = mul;
            var b = Ui.Btn(mul == 1f ? "1× 正常" : $"{mul:0}× 加速");
            int w = TextRenderer.MeasureText(b.Text, Ui.F95, new Size(300, 40), TextFormatFlags.NoPadding).Width + 30;
            b.Size = new Size(Math.Max(86, w), 32);
            b.Margin = new Padding(0, 0, 8, 0);
            b.Click += (_, _) => { _cmd.Speed = v; RefreshLiveStyles(); SendCmd(); };
            _speedBtns[mul] = b;
            speedRow.Controls.Add(b);
        }
        speedRow.Controls.Add(new Label
        {
            Text = "行走 / 飞行同步（2× = 两倍脚步）",
            Font = Ui.F85,
            ForeColor = Ui.Sub,
            AutoSize = true,
            Margin = new Padding(6, 11, 0, 0),
            BackColor = Ui.Bg,
        });
        t.Controls.Add(speedRow, 0, 2);

        // 传送地点
        var spotRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Ui.Bg,
            WrapContents = false,
            Padding = new Padding(0, 6, 0, 0),
            Margin = new Padding(0),
        };
        spotRow.Controls.Add(new Label
        {
            Text = "传送地点",
            Font = Ui.F95,
            ForeColor = Ui.Sub,
            AutoSize = true,
            Margin = new Padding(0, 9, 10, 0),
            BackColor = Ui.Bg,
        });
        _spotCombo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            DrawMode = DrawMode.OwnerDrawFixed,
            FlatStyle = FlatStyle.Flat,
            BackColor = Ui.Panel2,
            ForeColor = Ui.Text,
            Font = Ui.F95,
            ItemHeight = 28,
            Width = 440,
            Margin = new Padding(0, 4, 10, 0),
            IntegralHeight = false,
        };
        _spotCombo.DrawItem += SpotCombo_DrawItem;
        var spotBtn = Ui.Btn("传送到此地点");
        spotBtn.Size = new Size(TextRenderer.MeasureText(spotBtn.Text, Ui.F95, new Size(300, 40), TextFormatFlags.NoPadding).Width + 30, 32);
        spotBtn.Margin = new Padding(0, 2, 0, 0);
        spotBtn.Click += (_, _) => SendSpotTeleport();
        spotRow.Controls.Add(_spotCombo);
        spotRow.Controls.Add(spotBtn);
        t.Controls.Add(spotRow, 0, 3);

        // 传送坐标
        var tpRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Ui.Bg,
            WrapContents = false,
            Padding = new Padding(0, 6, 0, 0),
            Margin = new Padding(0),
        };
        tpRow.Controls.Add(new Label
        {
            Text = "传送坐标",
            Font = Ui.F95,
            ForeColor = Ui.Sub,
            AutoSize = true,
            Margin = new Padding(0, 9, 10, 0),
            BackColor = Ui.Bg,
        });
        _tpX = MakeCoordBox();
        _tpY = MakeCoordBox();
        _tpZ = MakeCoordBox();
        AddCoord(tpRow, "X", _tpX);
        AddCoord(tpRow, "Y", _tpY);
        AddCoord(tpRow, "Z", _tpZ);
        var tpBtn = Ui.Btn("传送到坐标");
        tpBtn.Size = new Size(TextRenderer.MeasureText(tpBtn.Text, Ui.F95, new Size(300, 40), TextFormatFlags.NoPadding).Width + 30, 32);
        tpBtn.Margin = new Padding(4, 2, 8, 0);
        tpBtn.Click += (_, _) => SendCoordTeleport();
        tpRow.Controls.Add(tpBtn);
        var fillBtn = Ui.Btn("读取当前坐标");
        fillBtn.Size = new Size(TextRenderer.MeasureText(fillBtn.Text, Ui.F95, new Size(300, 40), TextFormatFlags.NoPadding).Width + 26, 32);
        fillBtn.Margin = new Padding(0, 2, 8, 0);
        fillBtn.Click += (_, _) => FillCurrentCoords();
        tpRow.Controls.Add(fillBtn);
        t.Controls.Add(tpRow, 0, 4);

        _liveNote = new Label
        {
            Text =
                "● 游戏内修改即时生效、不写存档；退出游戏或关闭本修改器后自动失效。\n" +
                "● 需要运行含「修改器桥」的编译版（Source/CursorAdventure/Private/AdventureTrainerBridge.cpp）。\n" +
                "● 飞行只在探索状态生效：WASD 平移、空格上升、Ctrl 或 C 下降；关闭开关后正常落地。\n" +
                "● 地点来自当前地图：出生点 / 出口 / 村民与商人（随地图切换自动刷新）。\n" +
                "● 传送落点 Z 为脚底高度，可先「读取当前坐标」再微调。",
            Font = Ui.F85,
            ForeColor = Ui.Sub,
            Dock = DockStyle.Fill,
            BackColor = Ui.Bg,
            Padding = new Padding(0, 10, 0, 0),
        };
        t.Controls.Add(_liveNote, 0, 5);
        return t;
    }

    private static NumericUpDown MakeCoordBox() => new()
    {
        Minimum = -500_000,
        Maximum = 500_000,
        DecimalPlaces = 1,
        Increment = 100,
        Width = 96,
        BorderStyle = BorderStyle.FixedSingle,
        BackColor = Ui.Panel2,
        ForeColor = Ui.Text,
        Font = Ui.F95,
        TextAlign = HorizontalAlignment.Right,
        Margin = new Padding(0, 5, 6, 0),
        ThousandsSeparator = false,
    };

    private static void AddCoord(FlowLayoutPanel row, string name, NumericUpDown box)
    {
        row.Controls.Add(new Label
        {
            Text = name,
            Font = Ui.F9,
            ForeColor = Ui.Sub,
            AutoSize = true,
            Margin = new Padding(0, 10, 4, 0),
            BackColor = Ui.Bg,
        });
        row.Controls.Add(box);
    }

    private void SpotCombo_DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var combo = (ComboBox)sender!;
        bool sel = (e.State & DrawItemState.Selected) != 0;
        using (var b = new SolidBrush(sel ? Ui.AccentDark : Ui.Panel2))
        {
            e.Graphics.FillRectangle(b, e.Bounds);
        }
        string text = combo.Items[e.Index]?.ToString() ?? "";
        TextRenderer.DrawText(e.Graphics, text, Ui.F9,
            new Rectangle(e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height),
            Ui.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    // ---- 战场实时监控页 ----

    private Control BuildBattlePage()
    {
        var t = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Ui.Bg,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(0, 2, 0, 0),
        };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 208));

        _battleStatus = new Label
        {
            Text = "○ 未连接 —— 启动含修改器桥的游戏并进入存档后自动连接",
            Font = Ui.F10B,
            ForeColor = Ui.Sub,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            BackColor = Ui.Bg,
        };
        t.Controls.Add(_battleStatus, 0, 0);

        _battleFlagsLabel = new Label
        {
            Text = "",
            Font = Ui.F9,
            ForeColor = Ui.Gold,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            BackColor = Ui.Bg,
        };
        t.Controls.Add(_battleFlagsLabel, 0, 1);

        var cols = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Ui.Bg,
            Margin = new Padding(0),
        };
        cols.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        cols.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        cols.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _partyList = MakeUnitList(out _partyHeader, "我方");
        _enemyList = MakeUnitList(out _enemyHeader, "敌方");

        var partyBox = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Ui.Bg,
            Margin = new Padding(0, 0, 6, 0),
        };
        partyBox.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        partyBox.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        partyBox.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        partyBox.Controls.Add(_partyHeader, 0, 0);
        partyBox.Controls.Add(_partyList, 0, 1);

        var enemyBox = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Ui.Bg,
            Margin = new Padding(6, 0, 0, 0),
        };
        enemyBox.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        enemyBox.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        enemyBox.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        enemyBox.Controls.Add(_enemyHeader, 0, 0);
        enemyBox.Controls.Add(_enemyList, 0, 1);

        cols.Controls.Add(partyBox, 0, 0);
        cols.Controls.Add(enemyBox, 1, 0);
        t.Controls.Add(cols, 0, 2);

        _battleOrder = new Label
        {
            Text = "行动顺序：—",
            Font = Ui.F9,
            ForeColor = Ui.Sub,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            BackColor = Ui.Bg,
        };
        t.Controls.Add(_battleOrder, 0, 3);

        _battleLog = new BattleLogView
        {
            Dock = DockStyle.Fill,
            EmptyText = "（当前不在战斗中）",
            Margin = new Padding(0, 0, 0, 6),
        };
        t.Controls.Add(_battleLog, 0, 4);
        return t;
    }

    private static TableLayoutPanel MakeUnitList(out Label header, string title)
    {
        header = new Label
        {
            Text = title,
            Font = Ui.F10B,
            ForeColor = Ui.Text,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Ui.Bg,
            Padding = new Padding(2, 0, 0, 0),
        };
        var list = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            AutoScroll = true,
            BackColor = Ui.Bg,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return list;
    }

    private void UpdateBattleUi()
    {
        if (_battleStatus == null) return;
        var st = _battle;

        // ---- 顶部状态行 ----
        if (!_live.Fresh)
        {
            _battleStatus.Text = NotConnectedHint();
            _battleStatus.ForeColor = Ui.Sub;
        }
        else if (!st.Fresh)
        {
            _battleStatus.Text = "○ 游戏已连接，但未收到战场数据 —— 需使用含战场监控输出的桥接版（重新编译游戏）";
            _battleStatus.ForeColor = Ui.Gold;
        }
        else if (st.Ended)
        {
            string tail = string.IsNullOrEmpty(st.EndSub) ? "" : " — " + st.EndSub;
            _battleStatus.Text = $"● 战斗结束 · {st.EndTitle}{tail}";
            _battleStatus.ForeColor = Ui.Gold;
        }
        else if (st.InBattle)
        {
            string actor = "";
            if (st.Phase == 1)
            {
                if (st.TurnParty >= 0 && st.TurnParty < st.Party.Count)
                    actor = $" · 轮到 {st.Party[st.TurnParty].Name}";
            }
            else if (st.ActingSide == 1 && st.ActingIdx >= 0 && st.ActingIdx < st.Party.Count)
            {
                actor = $" · {st.Party[st.ActingIdx].Name} 出手中";
            }
            else if (st.ActingSide == 2 && st.ActingIdx >= 0 && st.ActingIdx < st.Enemies.Count)
            {
                actor = $" · {st.Enemies[st.ActingIdx].Name} 出手中";
            }

            string action = "";
            if (!string.IsNullOrEmpty(st.ActionName) && st.ActionTime < 5f)
            {
                string who = string.IsNullOrEmpty(st.ActionActor) ? "" : st.ActionActor + " · ";
                action = $" · 最近出招：{who}{st.ActionName}";
            }

            _battleStatus.Text = $"● 战斗中 · 第 {st.Turn} 回合 · {st.PhaseText}{actor}{action}";
            _battleStatus.ForeColor = Ui.Ok;
        }
        else
        {
            _battleStatus.Text = "● 已连接 · 当前不在战斗中（进入战斗后自动显示）";
            _battleStatus.ForeColor = Ui.Sub;
        }

        // ---- 本场规则标签 ----
        var flagLabels = (st.Fresh && (st.InBattle || st.Ended)) ? st.FlagLabels() : new List<string>();
        _battleFlagsLabel.Text = flagLabels.Count > 0 ? "本场规则：" + string.Join(" · ", flagLabels) : "";

        // ---- 单位卡片（结构变了才重建）----
        bool showUnits = st.Fresh && st.InBattle;
        string sig = showUnits
            ? "in|" + string.Join(",", st.Party.Select(u => u.Name + "/" + u.MonsterId))
              + "|" + string.Join(",", st.Enemies.Select(u => u.Name + "/" + u.MonsterId))
            : "off|" + (st.Fresh ? 1 : 0) + "|" + (st.Ended ? 1 : 0) + "|" + st.EndTitle;
        if (sig != _battleSig)
        {
            _battleSig = sig;
            string placeholder = PlaceholderText(st);
            RebuildCardList(_partyList, _partyCards, showUnits ? st.Party : new List<BattleUnit>(), false,
                showUnits ? "" : placeholder);
            RebuildCardList(_enemyList, _enemyCards, showUnits ? st.Enemies : new List<BattleUnit>(), true,
                showUnits ? "" : placeholder);
        }
        SyncCards(_partyCards, st.Party, showUnits);
        SyncCards(_enemyCards, st.Enemies, showUnits);

        _partyHeader.Text = showUnits ? $"我方（{st.Party.Count}）" : "我方";
        _enemyHeader.Text = showUnits ? $"敌方（{st.Enemies.Count}）" : "敌方";

        // ---- 行动顺序 ----
        if (showUnits && st.Order.Count > 0)
        {
            var parts = st.Order.Select(o => $"{(o.Acting ? "★ " : "")}{o.Name}（{(o.IsEnemy ? "敌" : "我")}·{o.Bar:0}%）");
            _battleOrder.Text = "行动顺序：" + string.Join(" → ", parts);
        }
        else
        {
            _battleOrder.Text = "行动顺序：—";
        }

        // ---- 战斗日志 ----
        _battleLog.Lines = st.Fresh && st.InBattle ? st.Log.ToArray() : Array.Empty<string>();
        _battleLog.EmptyText = !_live.Fresh
            ? "（未连接）"
            : (!st.Fresh ? "（未收到战场数据）" : (st.Ended ? $"战斗结束：{st.EndTitle}" : "（当前不在战斗中）"));
        _battleLog.Invalidate();
    }

    private string PlaceholderText(BattleState st)
    {
        if (!_live.Fresh) return "（未连接：启动游戏并进入存档后自动连接）";
        if (!st.Fresh) return "（未收到战场数据：需使用含战场监控输出的桥接版）";
        if (st.Ended) return $"（战斗已结束：{st.EndTitle}）";
        return "（当前不在战斗中：进入战斗后自动显示）";
    }

    private static void RebuildCardList(TableLayoutPanel list, List<BattleUnitCard> cards, List<BattleUnit> units,
        bool isEnemy, string placeholder)
    {
        list.SuspendLayout();
        list.Controls.Clear();
        list.RowStyles.Clear();
        cards.Clear();
        list.RowCount = 0;
        if (units.Count == 0)
        {
            var lbl = new Label
            {
                Text = placeholder,
                Font = Ui.F9,
                ForeColor = Ui.Sub,
                Dock = DockStyle.Fill,
                Height = 64,
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Ui.Bg,
                Margin = new Padding(0, 8, 0, 0),
            };
            list.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
            list.RowCount = 1;
            list.Controls.Add(lbl, 0, 0);
        }
        else
        {
            list.RowCount = units.Count;
            for (int i = 0; i < units.Count; i++)
            {
                var card = new BattleUnitCard { Unit = units[i], IsEnemy = isEnemy, Dock = DockStyle.Fill };
                list.RowStyles.Add(new RowStyle(SizeType.Absolute, 90));
                list.Controls.Add(card, 0, i);
                cards.Add(card);
            }
        }
        list.ResumeLayout();
    }

    private static void SyncCards(List<BattleUnitCard> cards, List<BattleUnit> units, bool showUnits)
    {
        if (!showUnits) return;
        for (int i = 0; i < cards.Count && i < units.Count; i++)
        {
            cards[i].Unit = units[i];
            cards[i].Invalidate();
        }
    }

    private Control BuildFooter()
    {
        _footer = new Label
        {
            Text = FooterIdle,
            Font = Ui.F85,
            ForeColor = Ui.Sub,
            BackColor = Ui.Bg,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
        };
        return _footer;
    }

    // ============================================================ 实时修改逻辑

    private bool GetToggle(string key)
    {
        return key switch
        {
            "fly" => _cmd.Fly,
            "god" => _cmd.God,
            "onehit" => _cmd.OneHit,
            "infmp" => _cmd.InfMp,
            "noenc" => _cmd.NoEnc,
            _ => false,
        };
    }

    private void SetToggle(string key, bool v)
    {
        switch (key)
        {
            case "fly": _cmd.Fly = v; break;
            case "god": _cmd.God = v; break;
            case "onehit": _cmd.OneHit = v; break;
            case "infmp": _cmd.InfMp = v; break;
            case "noenc": _cmd.NoEnc = v; break;
        }
    }

    private void RefreshLiveStyles()
    {
        foreach (var ts in ToggleSpecs)
        {
            if (!_toggleBtns.TryGetValue(ts.Key, out var b)) continue;
            bool on = GetToggle(ts.Key);
            b.BackColor = on ? Ui.Accent : Ui.Panel2;
            b.ForeColor = on ? Color.FromArgb(13, 17, 26) : Ui.Text;
            b.FlatAppearance.MouseOverBackColor = on ? Ui.Accent : Ui.Panel3;
        }
        foreach (var kv in _speedBtns)
        {
            bool on = Math.Abs(kv.Key - _cmd.Speed) < 0.01f;
            kv.Value.BackColor = on ? Ui.Gold : Ui.Panel2;
            kv.Value.ForeColor = on ? Color.FromArgb(24, 18, 6) : Ui.Text;
            kv.Value.FlatAppearance.MouseOverBackColor = on ? Ui.Gold : Ui.Panel3;
        }
    }

    private void ResetLiveToggles()
    {
        _cmd.Fly = _cmd.God = _cmd.OneHit = _cmd.InfMp = _cmd.NoEnc = false;
        RefreshLiveStyles();
        SendCmd();
    }

    private void SendCmd()
    {
        if (_trainerDir.Length == 0) LiveTick();
        if (_trainerDir.Length > 0) TrainerClient.WriteCmd(_trainerDir, _cmd);
    }

    private void LiveTick()
    {
        if (!IsHandleCreated) return;
        try
        {
            _trainerDir = TrainerClient.ResolveTrainerDir(_saveDir, out _);
            _live = TrainerClient.ReadState(_trainerDir);
            _battle = TrainerClient.ReadBattle(_trainerDir);
            UpdateLiveUi();
            UpdateBattleUi();
        }
        catch { /* 忽略瞬时 IO 异常 */ }
    }

    /// <summary>未收到 state.txt 时的状态行：区分「游戏没开」与「游戏在跑但没带桥」（旧打包版 / 只编了编辑器）。</summary>
    private static string NotConnectedHint()
    {
        var now = DateTime.UtcNow;
        if (now - _gameProbeAt >= TimeSpan.FromSeconds(2))
        {
            _gameProbeAt = now;
            _gameProbeRunning = SaveLocator.IsGameRunning();
        }
        return _gameProbeRunning
            ? "○ 检测到游戏在运行，但未收到桥数据 —— 当前游戏版本未包含修改器桥，请重新编译 / 重新打包游戏"
            : "○ 未连接 —— 启动含修改器桥的游戏并进入存档后自动连接";
    }

    private void UpdateLiveUi()
    {
        if (_liveStatus == null) return;
        if (_live.Fresh)
        {
            string fly = _live.Flying ? " · 飞行中" : "";
            _liveStatus.Text = $"● 已连接 · {_live.MapLabel}（{_live.StateText}）· 坐标 ({_live.X:0}, {_live.Y:0}) · 脚底Z {_live.FootZ:0}{fly}";
            _liveStatus.ForeColor = Ui.Ok;
        }
        else
        {
            _liveStatus.Text = NotConnectedHint();
            _liveStatus.ForeColor = Ui.Sub;
        }
        RebuildSpotsCombo();
    }

    private void RebuildSpotsCombo()
    {
        if (_spotCombo == null) return;
        string[] labels;
        if (_live.Fresh && _live.Spots.Count > 0)
            labels = _live.Spots.Select(s => s.ToString()).ToArray();
        else
            labels = new[] { _live.Fresh ? "（当前地图没有可传送地点）" : "（未连接）" };
        string key = _live.MapKey + "|" + string.Join("|", labels);
        if (key == _spotsKey) return;
        _spotsKey = key;
        int keep = _spotCombo.SelectedIndex;
        _spotCombo.Items.Clear();
        _spotCombo.Items.AddRange(labels);
        if (labels.Length > 0) _spotCombo.SelectedIndex = Math.Min(Math.Max(keep, 0), labels.Length - 1);
    }

    private void SendSpotTeleport()
    {
        if (!_live.Fresh) { WarnLive("○ 未连接：请先启动游戏并进入存档"); return; }
        int i = _spotCombo.SelectedIndex;
        if (i < 0 || i >= _live.Spots.Count) { WarnLive("○ 请先选择一个传送地点"); return; }
        var s = _live.Spots[i];
        SendTeleport(s.X, s.Y, s.Z);
    }

    private void SendCoordTeleport()
    {
        if (!_live.Fresh) { WarnLive("○ 未连接：请先启动游戏并进入存档"); return; }
        SendTeleport((float)_tpX.Value, (float)_tpY.Value, (float)_tpZ.Value);
    }

    private void SendTeleport(float x, float y, float z)
    {
        _cmd.TpSeq++;
        _cmd.TpX = x;
        _cmd.TpY = y;
        _cmd.TpZ = z;
        SendCmd();
        WarnLive($"● 已发送传送 → ({x:0}, {y:0}, 脚底Z {z:0})", Ui.Gold);
    }

    private void FillCurrentCoords()
    {
        if (!_live.Fresh) { WarnLive("○ 未连接：没有当前坐标"); return; }
        _tpX.Value = ClampCoord(_live.X);
        _tpY.Value = ClampCoord(_live.Y);
        _tpZ.Value = ClampCoord(_live.FootZ);
    }

    private static decimal ClampCoord(float v)
        => Math.Clamp((decimal)Math.Round(v, 1), -500_000m, 500_000m);

    /// <summary>临时在状态行显示一句提示；下一次 LiveTick（≤0.35s）会恢复常规状态文本。</summary>
    private void WarnLive(string msg, Color? color = null)
    {
        _liveStatus.Text = msg;
        _liveStatus.ForeColor = color ?? Ui.Gold;
    }

    // ============================================================ 槽位

    private void ShowNoSaveDir()
    {
        _uiLoading = true;
        _slots.Clear();
        _slotList.Items.Clear();
        _slotIndex = -1;
        _session = null;
        ClearUiForNoSlot();
        _status.Text = "没找到存档目录：请点右上角「选择目录…」指定 Saved/SaveGames 文件夹。";
        _status.ForeColor = Ui.Sub;
        _uiLoading = false;
    }

    private void RefreshSlots()
    {
        if (_saveDir.Length == 0) { ShowNoSaveDir(); return; }
        int prevSlot = _slotIndex;

        _uiLoading = true;
        _slotList.Items.Clear();
        _slots.Clear();
        _slotIndex = -1;
        try
        {
            _slots = SaveLocator.ListSlots(_saveDir);
        }
        catch (Exception ex)
        {
            SetStatus("读取存档目录失败：" + ex.Message, Ui.Danger);
        }
        _dirLabel.Text = "存档目录：" + _saveDir;
        _dirLabel.ForeColor = Ui.Sub;

        if (_slots.Count == 0)
        {
            _session = null;
            _slotList.Items.Add("（目录里没有 MouseAdventure_Slot*.sav）");
            ClearUiForNoSlot();
            SetStatus("该目录里没有存档文件；可点右上角「选择目录…」换一个。", Ui.Sub);
            _uiLoading = false;
            return;
        }
        foreach (var s in _slots) _slotList.Items.Add(s.Title);
        _uiLoading = false;

        int keep = Math.Clamp(prevSlot, 0, _slots.Count - 1);
        _slotList.SelectedIndex = keep;
    }

    private void OnSlotSelected()
    {
        if (_uiLoading) return;
        int i = _slotList.SelectedIndex;
        if (i < 0 || i >= _slots.Count) return;
        _slotIndex = i;
        LoadSlot(_slots[i], 0);
    }

    private void LoadSlot(SlotInfo info, int wantChar)
    {
        if (!info.Ok)
        {
            _session = null;
            ClearUiForNoSlot();
            SetStatus("这个存档无法解析：" + info.Error, Ui.Danger);
            return;
        }
        try
        {
            _session = SaveSession.Load(info.FilePath);
        }
        catch (Exception ex)
        {
            _session = null;
            ClearUiForNoSlot();
            SetStatus("读取存档失败：" + ex.Message, Ui.Danger);
            return;
        }
        _charIdx = -1;
        BuildTabs();
        SelectCharacter(Math.Clamp(wantChar, 0, _session.Characters.Count - 1));
        SetStatus($"已载入 {info.Title} · {info.MapLabel} · 引擎 {_session.EngineText} · 存档版本 {_session.SaveVersion}", Ui.Sub);
    }

    private void ReloadCurrentSlot()
    {
        if (_session == null || _slotIndex < 0 || _slotIndex >= _slots.Count) return;
        LoadSlot(_slots[_slotIndex], Math.Max(_charIdx, 0));
    }

    // ============================================================ 角色

    private void BuildTabs()
    {
        _tabsPanel.SuspendLayout();
        _tabsPanel.Controls.Clear();
        _charTabs.Clear();
        if (_session != null)
        {
            for (int i = 0; i < _session.Characters.Count; i++)
            {
                var c = _session.Characters[i];
                int idx = i;
                var b = Ui.Btn(c.Title);
                b.Font = Ui.F10B;
                b.Size = new Size(Math.Max(92, 34 + TextRenderer.MeasureText(c.Title, b.Font, new Size(300, 40), TextFormatFlags.NoPadding).Width), 36);
                b.Margin = new Padding(0, 0, 8, 0);
                b.Click += (_, _) => SelectCharacter(idx);
                _tabsPanel.Controls.Add(b);
                _charTabs.Add(b);
            }
        }
        _tabsPanel.ResumeLayout();
    }

    private void SelectCharacter(int idx)
    {
        if (_session == null || idx < 0 || idx >= _session.Characters.Count) return;
        if (_charIdx >= 0 && _charIdx != idx) FlushUiToModel();
        _charIdx = idx;
        for (int i = 0; i < _charTabs.Count; i++)
        {
            bool on = i == idx;
            var b = _charTabs[i];
            b.BackColor = on ? Ui.Accent : Ui.Panel2;
            b.ForeColor = on ? Color.FromArgb(13, 17, 26) : Ui.Text;
            b.FlatAppearance.MouseOverBackColor = on ? Ui.Accent : Ui.Panel3;
        }
        LoadCharacterToUi(_session.Characters[idx]);
    }

    private void LoadCharacterToUi(CharacterView c)
    {
        _uiLoading = true;
        foreach (var spec in Specs)
        {
            var num = _nums[spec.Key];
            var node = c.Fields.TryGetValue(spec.Key, out var n) ? n : null;
            if (node?.Value is int v)
            {
                num.Enabled = true;
                num.Value = Math.Clamp(v, num.Minimum, num.Maximum);
            }
            else
            {
                num.Enabled = false;
                num.Value = num.Minimum;
            }
        }
        _invGrid.Rows.Clear();
        for (int i = 0; i < c.Inventory.Count; i++)
        {
            var row = c.Inventory[i];
            int cnt = row.CountNode?.Value is int v ? v : 0;
            int r = _invGrid.Rows.Add(GameNames.Display(row.ItemId), cnt.ToString());
            _invGrid.Rows[r].Tag = i;   // 行 ↔ 背包项 的稳定映射（不依赖行号）
        }
        _invGrid.Enabled = c.Inventory.Count > 0;
        _invTitle.Text = c.Inventory.Count > 0 ? $"背包物品（{c.Inventory.Count}）" : "背包物品（无）";
        _uiLoading = false;
    }

    private void FlushUiToModel()
    {
        if (_session == null || _charIdx < 0 || _charIdx >= _session.Characters.Count) return;
        try { _invGrid.EndEdit(); } catch { /* 忽略 */ }
        var c = _session.Characters[_charIdx];
        foreach (var spec in Specs)
        {
            var num = _nums[spec.Key];
            if (!num.Enabled) continue;
            var node = c.Fields.TryGetValue(spec.Key, out var n) ? n : null;
            if (node == null) continue;
            node.Value = (int)num.Value;
        }
        foreach (DataGridViewRow gr in _invGrid.Rows)
        {
            if (gr.Tag is not int idx || idx < 0 || idx >= c.Inventory.Count) continue;
            var node = c.Inventory[idx].CountNode;
            if (node == null) continue;
            if (int.TryParse(Convert.ToString(gr.Cells[1].Value), out int cnt))
                node.Value = Math.Max(0, cnt);
        }
    }

    private void ClearUiForNoSlot()
    {
        _uiLoading = true;
        _tabsPanel.Controls.Clear();
        _charTabs.Clear();
        foreach (var kv in _nums)
        {
            kv.Value.Enabled = false;
            kv.Value.Value = kv.Value.Minimum;
        }
        _invGrid.Rows.Clear();
        _invGrid.Enabled = false;
        _invTitle.Text = "背包物品";
        _uiLoading = false;
        _charIdx = -1;
    }

    // ============================================================ 快捷预设

    private void Preset(string key, decimal value)
    {
        if (!_nums.TryGetValue(key, out var n)) return;
        if (!n.Enabled) return;
        n.Value = Math.Clamp(value, n.Minimum, n.Maximum);
    }

    // ============================================================ 保存

    private void SaveChanges()
    {
        if (_session == null || _charIdx < 0)
        {
            SetStatus("先选一个存档槽。", Ui.Sub);
            return;
        }
        FlushUiToModel();

        byte[]? bytes;
        List<string> changes;
        try
        {
            bytes = _session.BuildEdited(out changes);
        }
        catch (Exception ex)
        {
            SetStatus("生成修改失败：" + ex.Message, Ui.Danger);
            return;
        }
        if (bytes == null)
        {
            SetStatus("没有改动，无需保存。", Ui.Sub);
            return;
        }

        if (SaveLocator.IsGameRunning())
        {
            var r = MessageBox.Show(this,
                "检测到 CursorAdventure / 编辑器正在运行。\n\n游戏下一次自动存档会覆盖你刚写入的修改。\n建议先退出游戏（或停止 PIE）再保存。\n\n仍要继续写入吗？",
                "游戏正在运行", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (r != DialogResult.Yes) return;
        }

        if (!_session.VerifyEdited(bytes, out string err))
        {
            SetStatus("内部校验未通过，已取消写入：" + err, Ui.Danger);
            return;
        }

        try
        {
            string path = _session.FilePath;
            string bak = SaveWriter.Apply(path, bytes);
            int keepChar = _charIdx;
            var info = _slots[_slotIndex];
            try
            {
                var s = SaveSession.Load(info.FilePath);
                if (s.Characters[0].Fields["Level"]?.Value is int lv) info.Level = lv;
                info.MapKey = s.MapKey;
                info.SavedAt = s.SavedAt;
                info.PlaySeconds = s.PlaySeconds;
                info.Error = "";
            }
            catch { /* 摘要刷新失败不影响保存结果 */ }

            LoadSlot(info, keepChar);
            _slotList.Invalidate();
            SetStatus($"已保存 {changes.Count} 处修改 · 已备份为 {Path.GetFileName(bak)}", Ui.Ok);
        }
        catch (Exception ex)
        {
            SetStatus("保存失败：" + ex.Message, Ui.Danger);
        }
    }

    private void BrowseDir()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "选择存档目录（里面应有 MouseAdventure_Slot0.sav 等文件）",
            UseDescriptionForTitle = true,
            SelectedPath = _saveDir,
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _saveDir = dlg.SelectedPath;
            _slotIndex = -1;
            RefreshSlots();
            LiveTick();
        }
    }

    // ============================================================ 杂项

    private void SetStatus(string msg, Color color)
    {
        _status.Text = msg;
        _status.ForeColor = color;
    }

    private void UpdateRunState()
    {
        bool running = SaveLocator.IsGameRunning();
        _footer.Text = running ? FooterRunning : FooterIdle;
        _footer.ForeColor = running ? Ui.Danger : Ui.Sub;
    }

    private void SlotList_DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _slots.Count) return;
        var s = _slots[e.Index];
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool sel = (e.State & DrawItemState.Selected) != 0;

        var r = new Rectangle(e.Bounds.X + 1, e.Bounds.Y + 3, e.Bounds.Width - 3, e.Bounds.Height - 6);
        using (var path = RoundRect(r, 9))
        using (var fill = new SolidBrush(sel ? Ui.AccentDark : Ui.Panel2))
        {
            g.FillPath(fill, path);
            if (sel)
            {
                using var pen = new Pen(Ui.Accent, 1.5f);
                g.DrawPath(pen, path);
            }
        }

        var titleRect = new Rectangle(r.X + 12, r.Y + 6, r.Width - 24, 26);
        TextRenderer.DrawText(g, s.Title, Ui.F10B, titleRect, sel ? Ui.Accent : Ui.Text,
            TextFormatFlags.NoPadding | TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

        if (s.Ok)
        {
            string lv = "Lv." + s.Level;
            var lvSize = TextRenderer.MeasureText(g, lv, Ui.F10B, new Size(200, 26), TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, lv, Ui.F10B,
                new Rectangle(r.Right - 12 - lvSize.Width, r.Y + 6, lvSize.Width + 2, 26), Ui.Gold,
                TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter);

            string sub = $"{s.MapLabel} · {MapNames.FormatPlayTime(s.PlaySeconds)} · {s.SavedAt}";
            TextRenderer.DrawText(g, sub, Ui.F85, new Rectangle(r.X + 12, r.Y + 36, r.Width - 24, 20), Ui.Sub,
                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);
        }
        else
        {
            string sub = "无法读取：" + s.Error;
            TextRenderer.DrawText(g, sub, Ui.F85, new Rectangle(r.X + 12, r.Y + 36, r.Width - 24, 20), Ui.Danger,
                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);
        }
    }

    private static GraphicsPath RoundRect(Rectangle r, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
