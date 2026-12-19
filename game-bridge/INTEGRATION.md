# 游戏侧接入说明（修改器桥）

把 `AdventureTrainerBridge.h` 拷到 `Source/CursorAdventure/Public/`，
`AdventureTrainerBridge.cpp` 拷到 `Source/CursorAdventure/Private/`，
然后按下面对 3 个既有文件各改一处（行号为 UE 5.9 时的大致位置，按代码片段定位为准）。

> 战场监控（`battle.txt`）完全由桥的 `WriteStateFile` 顺带写出（读 `ABirdAdventurePlayerController::Battle`），
> 不需要在任何既有文件里再加钩子；从旧版桥升级时只需替换上面 2 个文件。

> 目标工程：《鼠标》（CursorAdventure，模块 `CursorAdventure`，UE 5.8 / 5.9）。
> UBT 会自动编入新文件，不需要改 `.Build.cs`（`InputCore` 已是 Public 依赖）。

## 1. `Private/BirdPlayerController.cpp` —— 每帧驱动桥

顶部 include：

```cpp
#include "BirdPlayerController.h"
#include "AdventureTrainerBridge.h"
```

`ABirdAdventurePlayerController::PlayerTick` 的两条分支各调一次：

```cpp
void ABirdAdventurePlayerController::PlayerTick(float DeltaTime)
{
	if (IsCanvasOnlyWorld())
	{
		if (!IsInState(NAME_Playing)) ChangeState(NAME_Playing);
		TickPlayerInput(DeltaTime, DeltaTime == 0.f);
		AdventureTrainerBridge::Tick(GetWorld(), this);   // ← 新增
		return;
	}
	Super::PlayerTick(DeltaTime);
	AdventureTrainerBridge::Tick(GetWorld(), this);       // ← 新增
}
```

## 2. `Private/AdventureLevelActor.cpp` —— 兜底与遇敌闸

顶部 include：

```cpp
#include "AdventureWorldPresentation.h"
#include "AdventureTrainerBridge.h"
```

探索分支（`AdventureController->State == EAdventureState::Exploring`）里原本的两句：

```cpp
		TickFloatWatchdog(DeltaTime);
		// 与上面配套的第二道：人被塞进碰撞体里出不来时，就近弹出来。
		TickPlayerStuckGuard(DeltaTime);
```

改成：

```cpp
		if (AdventureTrainerBridge::ShouldSuppressGuards())
		{
			// 修改器：飞行中 / 刚传送完 ⇒ 这两道兜底会把玩家「救回」出生点，先停判并清零观察窗
			ResetFloatWatchdog();
		}
		else
		{
			TickFloatWatchdog(DeltaTime);
			TickPlayerStuckGuard(DeltaTime);
		}
```

接触遇敌的 `if` 条件里加一条 `!AdventureTrainerBridge::IsNoEncounterEnabled()`：

```cpp
	if (AdventureController->State == EAdventureState::Exploring && EncounterGraceTimer <= 0.f
		&& !AdventureTrainerBridge::IsNoEncounterEnabled()
		&& !AdventureController->IsRockVeinPuzzleBlockingInput() && RockVeinStage != 5)
```

## 3. `Private/BattleManager.cpp` —— 无敌 / 一击必杀伤害闸

顶部 include：

```cpp
#include "BattleManager.h"
#include "AdventureTrainerBridge.h"
```

**我方扣血（5 处）** —— 把 `HP -= X` 换成经 `PartyDamageTaken` 的夹值（无敌时最多打到剩 1 血）：

| 所在函数 | 改法 |
|---|---|
| `DoEnemyAction` | `P.HP -= AdventureTrainerBridge::PartyDamageTaken(P.HP, Dmg);` |
| `UseEnemySkill`（单体） | 同上 |
| `UseEnemySkill`（群体循环） | `T.HP -= AdventureTrainerBridge::PartyDamageTaken(T.HP, DmgEach);` |
| `ResolveGateAmbushQte` | `P.HP -= AdventureTrainerBridge::PartyDamageTaken(P.HP, Dmg);` |
| `ApplyShuaiGuoWave` | `Target.HP -= AdventureTrainerBridge::PartyDamageTaken(Target.HP, Dmg);` |

**敌方扣血（6 处）** —— 统一替换这一句（出现 6 次）：

```cpp
if (!d) T.HP -= Dmg;
// →
if (!d) T.HP -= AdventureTrainerBridge::EnemyDamageTaken(T.HP, Dmg);
```

所在函数：`PlayerAttack`、`PlayerSkill`（3 处）、`LongJiSecondStrike`、`PlayerItemOn`。

## 验证

1. 重新编译并进游戏（编辑器 PIE 或打包版）。
2. 看 `<ProjectSavedDir>/Trainer/state.txt` 是否约每 0.25s 刷新；打开修改器应显示 `● 已连接`。
3. 依次试：主角飞行（空格升 / Ctrl·C 降 / WASD 平移）、2× 加速、传送到地点、无敌、一击必杀。
4. 关闭修改器（`cmd.txt` 被写回全 0）后：飞行落地、速度恢复 660、无敌/一击必杀失效。
5. 进入任意战斗：修改器「战场监控 · 实时」页应显示回合/阶段/双方卡片/行动顺序/日志（`Saved/Trainer/battle.txt` 每 ~0.25s 刷新）；非战斗时显示「当前不在战斗中」。

## 协议速查

```
cmd.txt（修改器→游戏；整体覆盖写，游戏按文件 mtime 重读）
v=1
fly=0|1  god=0|1  onehit=0|1  infmp=0|1  noenc=0|1
speed=1..8
tp_seq=<int>   tp_x=<float>   tp_y=<float>   tp_z=<float 脚底高度>

state.txt（游戏→修改器；约 4Hz）
v=1
seq=<已应用的 tp_seq>
map=<FName>    map_label=<显示名>
state=<EAdventureState 整型>   flying=0|1
x= y= z= foot_z=
spot=<名称>,<x>,<y>,<脚底z>      （每个地点一行）

battle.txt（游戏→修改器；约 4Hz，战场实时监控；单位行用制表符分列）
v=1
battle=1|0  ended=0|1
phase=<EBattlePhase 整型>  turn=<BattleTurns>  menu=<EMenuScreen 整型>  turn_party=<ActingPartyIdx>
acting_side=0|1|2  acting_idx=<下标/-1>  acting_timer=<秒>
action_name=<最近出招>  action_actor=<出手者>  action_side=<0|1|2>  action_time=<秒>
flags=boss;oracle;ambush;laststand;stoneboss;quiz;quizawait=<题号>;noreward;noflee;noitems;roundlimit=<N>
order=<0我/1敌>\t<名字>\t<行动条>\t<0|1 当前行动>
party=<下标>\t<名字>\t<HP>\t<上限>\t<真气>\t<上限>\t<行动条>\t<状态tags>\t<Buff摘要>
enemy=<下标>\t<名字>\t<MonsterID>\t<HP>\t<上限>\t<真气>\t<上限>\t<行动条>\t<状态tags>\t<Buff摘要>
log=<最近 8 条战斗日志>
（不在战斗时只写 v=1 / battle=0；结算后写 battle=0 / ended=1 / phase / end_title / end_sub）
```
