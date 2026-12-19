# 鼠标 · 修改器（CursorAdventure Trainer）

《鼠标》（CursorAdventure，UE 5.8 / 5.9）的**独立单文件修改器**，三种模式：

- **存档修改（离线）**：改本地 `.sav`（GVAS，UE 5.4+ 标签布局，5.8 / 5.9 存档实测）。
- **游戏内修改（实时）**：游戏运行时即时生效 —— 主角飞行、移动加速（2× 等）、传送（地点 / 坐标）、无敌、一击必杀、无限真气、不遇敌。
- **战场监控（实时）**：战斗中实时查看我方 / 敌方单位（生命、真气、行动条、状态、Buff）、行动顺序与战斗日志（只读）。

不注入进程、不开端口、不联网。C# WinForms（.NET 8，`net8.0-windows`）。

| 仓库内容 | 说明 |
|---|---|
| `src/` | 修改器全部源码（`dotnet build` 即可） |
| `dist/CursorAdventureTrainer.exe` | 成品（单文件；需要本机有 .NET 8 Desktop Runtime x64） |
| `game-bridge/` | 游戏侧「修改器桥」的 2 个 C++ 文件 + 3 处接入说明（实时修改需要重新编译游戏） |

## 启动提示（开屏弹窗）

每次以界面方式启动都会先弹出确认框（命令行 `--selftest` / `--dump` / `--guess` 不弹）：

> 本修改器为帅锅官方修改器，可以修改游戏数据文件，但是会破坏游玩性，取而代之的是流程乏味无挑战性，使用修改器之后将无法获得大部分游戏成就（修改数据部分），是否继续？

- **继续使用**（或 Enter）→ 进入主界面；**退出**（或 Esc / 关窗）→ 直接结束，不进主界面。

## 快速开始

### A. 存档修改（离线，不用编译游戏）

1. 先退出游戏。双击 `dist/CursorAdventureTrainer.exe`，切到「存档修改 · 离线」。
2. 自动找存档目录（`%LOCALAPPDATA%\CursorAdventure\Saved\SaveGames` / `<游戏目录>\CursorAdventure\Saved\SaveGames` / 工程 `Saved\SaveGames`）；不对就点右上角 **选择目录…**。
3. 左侧选存档槽 → 右侧选角色标签（鼠标 / 林野 / 林啸…）→ 改数值或点快捷按钮
   （`满血满蓝`、`等级 99`、`经验 9999`、`金币 99999`、`五维 999`、`血蓝上限 9999`）。
   背包物品显示 **中文名（存档 ID）**，如 `草药（Herb）`；数量可直接改。
4. 点「保存修改」→ 自动备份 `.sav.bak` → 原地写回并复核 → 重新进游戏读档生效。

### B. 游戏内修改（实时，需要先编译带桥接的游戏）

1. 把 `game-bridge/AdventureTrainerBridge.h/.cpp` 拷进游戏模块（`Public/`、`Private/`），按 `game-bridge/INTEGRATION.md` 改 3 个文件，重新编译游戏。
2. 启动游戏并进入存档；打开修改器会自动连上（顶部显示 `● 已连接 · 地图 · 坐标`；已连接时启动直接进「游戏内修改 · 实时」页）。

| 开关 | 效果 |
|---|---|
| 主角飞行 | 探索态切到 `MOVE_Flying`：WASD 平移、**空格上升**、**Ctrl 或 C 下降**；关掉正常落地（战斗/剧情态自动暂停生效） |
| 无敌 | 我方受到伤害最多打到剩 1 血（不触发「倒下了」） |
| 一击必杀 | 对敌伤害夹成目标当前血量（普攻 / 技能 / 道具 / 长技全生效） |
| 无限真气 | 战斗中每帧把队伍真气补满（施法门槛恒过） |
| 不遇敌 | 碰到徘徊怪也不触发战斗 |

- 移动速度：`1× / 2× / 3× / 5×`（行走与飞行同步；2× 即「加快 2 倍脚步」）。
- 传送地点：下拉来自**当前地图** —— 出生点 / 出口 / 村民与商人（青石寨、落霞村按图归属，随地图切换刷新）。
- 传送坐标：X / Y / Z（**Z = 脚底高度，地面 0**）；「读取当前坐标」先填入再微调。
- 实时修改不写存档；**关闭修改器或退出游戏后自动失效**（关闭时把开关全关）。

### C. 战场监控（实时，同一份桥接即可）

顶部切到「战场监控 · 实时」，连上游戏后每 0.35s 刷新（游戏侧约 4Hz 写 `Saved/Trainer/battle.txt`）：

- 状态行：`● 战斗中 · 第 N 回合 · 阶段 · 轮到谁 / 谁出手中 · 最近出招`；不在战斗 / 已结算各有提示。
- 本场规则：首领战 / 神树试炼 / 洞口三人埋伏 / 林深单挑 / 石像剧本 / 帅锅答题 / 等待作答 / 本场无奖励 / 禁止逃跑 / 禁用道具 / 回合上限。
- 我方 / 敌方两栏，每位单位一张卡片：名字（敌方附 MonsterID）、生命条、真气条、行动条 %、状态（出手中 / 防御中 / AI 自动 / 已倒下 / 首领）与 Buff（身法、防御、全属性、血上限、属性借取、吸取）。
- 行动顺序（按身法，★ = 当前行动者）与最近 8 条战斗日志（最新一条高亮）。
- 只读展示，不改战斗状态；旧桥接版没有 `battle.txt` 时提示「游戏已连接，但未收到战场数据」。

## 游戏内修改是怎么实现的（不注入）

修改器与游戏只通过 `Saved/Trainer/` 下的三个纯文本文件通信（`cmd.txt` / `state.txt` / `battle.txt`）：

```
cmd.txt（修改器写 → 游戏读，约 0.08s 轮询）        state.txt（游戏写 → 修改器读，约 4Hz）
v=1                                               v=1
fly=0/1   god=0/1   onehit=0/1                    seq=<已应用的 tp_seq>   map=Heimu   map_label=黑木林
infmp=0/1  noenc=0/1  speed=2                     state=<EAdventureState>  flying=0/1
tp_seq=<递增序号>                                  x= y= z= foot_z=
tp_x= tp_y= tp_z=                                 spot=出生点,100.0,200.0,0.0   （可多行）

battle.txt（游戏写 → 修改器读，约 4Hz；单位行用制表符分列）
v=1
battle=0/1  ended=0/1  phase=  turn=  menu=  turn_party=  acting_side=  acting_idx=  acting_timer=
action_name=  action_actor=  action_side=  action_time=
flags=boss;oracle;ambush;laststand;stoneboss;quiz;quizawait=<题号>;noreward;noflee;noitems;roundlimit=<N>
order=<0我/1敌>\t<名字>\t<行动条>\t<0/1 当前行动>
party=<下标>\t<名字>\t<HP>\t<上限>\t<真气>\t<上限>\t<行动条>\t<状态tags>\t<Buff摘要>
enemy=<下标>\t<名字>\t<MonsterID>\t<HP>\t<上限>\t<真气>\t<上限>\t<行动条>\t<状态tags>\t<Buff摘要>
log=<战斗日志，最多最近 8 条>
```

游戏侧（`game-bridge/AdventureTrainerBridge.cpp`）：

- 在玩家控制器 `PlayerTick` 里调 `Tick`：读 `cmd.txt`；施加飞行 / 速度 / 无限真气 / 传送；写 `state.txt`（坐标、地图、可传送地点）与 `battle.txt`（只读 `Ctl->Battle` 的快照：阶段、回合、我方/敌方单位、行动顺序、日志；不在战斗时写 `battle=0`）。
- 存档/关卡侧的 3 处闸门：
  - 探索 Tick 的浮空/卡住兜底在「飞行中或刚传送完 1.5s」时被跳过并清零计时（否则会被拽回出生点）。
  - 接触遇敌的条件加 `!IsNoEncounterEnabled()`。
  - 战斗里 5 处我方扣血走 `PartyDamageTaken`（无敌）、6 处敌方扣血走 `EnemyDamageTaken`（一击必杀）。
- 没有 `cmd.txt` 时全部默认关；桥只多一次「文件是否存在」的检查。

## 自检与无头调试

```
CursorAdventureTrainer.exe --dump <sav>        打印解析结果（含中文名）
CursorAdventureTrainer.exe --selftest <sav>    内存改写→写回→再解析核对（不落盘）
CursorAdventureTrainer.exe --guess             打印自动找到的存档目录
CursorAdventureTrainer.exe --savedir <SaveGames 目录>   指定存档目录启动窗口
```

## 物品中文名

`src/GameNames.cs` 是 `ID → 中文名` 字典（123 条：物品 / 装备 / 技能 / 怪物），从游戏源码 `AdventureData.cpp` 的
`Add(TEXT("ID"), TEXT("名"), ...)` 提取；只影响界面显示，存档里始终存英文 ID。

## 从源码构建

```
cd src
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o ../dist
```

## 兼容性与注意

- 存档：UE 5.4+ GVAS 标签；字段名大小写不敏感（新档存在 `Exp/exp`、`Base/base` 两种写法）；老档缺少 `CurrentHP/CurrentMP` 时界面置灰不可改。
- 写回只做**等长标量原地 patch**（不增删属性、不改结构版本、不改文件长度）。
- 每次离线保存会把盘上当前档写入 `.sav.bak`（仅保留最近一次原始档）。
- 不修改 `MouseAdventure_Settings.sav`；实时修改不写任何存档。
- 离线保存时检测到游戏/编辑器在运行会弹确认；实时修改请在「游戏内修改」页使用。
- 一直「未连接」时看状态行：提示「检测到游戏在运行，但未收到桥数据」= 正在运行的游戏版本没包含桥接（旧打包版，或只重编了编辑器未重新打包）；重编译/重新打包游戏后，`%LOCALAPPDATA%\CursorAdventure\Saved\Trainer\state.txt`（发行版）或工程 `Saved/Trainer/state.txt`（编辑器）约每 0.25s 刷新。

## License

[MIT](LICENSE)
