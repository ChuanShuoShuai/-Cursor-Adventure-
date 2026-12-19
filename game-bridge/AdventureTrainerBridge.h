#pragma once

#include "CoreMinimal.h"

class APlayerController;
class UWorld;

// 修改器桥（独立修改器 CursorAdventureTrainer 的「游戏内实时修改」游戏侧端点）。
//
// 只通过文本文件通信（都在 <ProjectSavedDir>/Trainer/ 下），不注入、不开端口、不改游戏内存：
//   cmd.txt    修改器写 → 游戏读：完整期望状态（fly/god/onehit/infmp/noenc/speed/tp_seq/tp_x/tp_y/tp_z）
//   state.txt  游戏写 → 修改器读（约 4Hz）：seq/map/map_label/state/flying/x/y/z/foot_z + 每个 spot=名,x,y,脚底Z
//   battle.txt 游戏写 → 修改器读（约 4Hz，战场实时监控面板）：phase/turn/acting_*/action_*/flags
//              + 每个 party=/enemy= 行（HP/MP/行动条/状态/Buff）+ order=/log= 行；不在战斗时 battle=0
//
// 没有 cmd.txt 时所有开关保持默认（关）；游戏侧只多花一次「文件是否存在」的检查。
//
// 支持：主角飞行、移动速度倍率（行走/飞行）、传送到坐标/地点、无敌、一击必杀、无限真气、不遇敌。
// 开关语义见各查询函数；战斗伤害的两个闸是纯函数，直接夹伤害值，不碰别的战斗逻辑。
namespace AdventureTrainerBridge
{
	// 由 ABirdAdventurePlayerController::PlayerTick 每帧调用（含 canvas-only 分支）。
	void Tick(UWorld* World, APlayerController* PC);

	// ---- 供游戏逻辑各接入点查询 ----
	bool IsFlyEnabled();
	bool IsGodEnabled();
	bool IsOneHitEnabled();
	bool IsInfMPEnabled();
	bool IsNoEncounterEnabled();
	float GetSpeedMultiplier();

	// 战斗伤害闸（纯函数）：
	//   PartyDamageTaken —— 无敌时对己方伤害最多打到剩 1 点血（HP -= 后不会 <= 0 ⇒ 不触发倒下判定）；
	//   EnemyDamageTaken —— 一击必杀时把对敌伤害夹成目标当前血量（HP -= 后归零 ⇒ 走原「被击败」分支）。
	int32 PartyDamageTaken(int32 CurrentHP, int32 Dmg);
	int32 EnemyDamageTaken(int32 CurrentHP, int32 Dmg);

	// 浮空 / 卡住兜底：飞行中或刚传送完 ⇒ 调用方应 ResetFloatWatchdog() 并跳过本帧的看门狗判定，
	// 否则「刚传送到远处 / 正带着翅膀在天上」会被那两道兜底当成异常把人拽回出生点。
	bool ShouldSuppressGuards();
}
