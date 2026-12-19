#include "AdventureTrainerBridge.h"

#include "AdventureData.h"
#include "AdventureTypes.h"
#include "BattleManager.h"
#include "BirdCharacter.h"
#include "BirdPlayerController.h"
#include "Components/CapsuleComponent.h"
#include "CursorAdventureGameInstance.h"
#include "Engine/World.h"
#include "GameFramework/CharacterMovementComponent.h"
#include "GameFramework/PlayerController.h"
#include "HAL/FileManager.h"
#include "HAL/PlatformTime.h"
#include "InputCoreTypes.h"
#include "Misc/FileHelper.h"
#include "Misc/Paths.h"

namespace
{
	// 与 ABirdCharacter 构造函数里的 CMC->MaxWalkSpeed 一致；速度倍率作用在它上面。
	constexpr float TrainerWalkSpeedBase = 660.f;
	constexpr float TrainerCapsuleHalfHeightFallback = 90.f;

	constexpr double TrainerPollInterval = 0.08;      // 读 cmd.txt 的节流
	constexpr double TrainerWriteInterval = 0.25;     // 写 state.txt 的节流（约 4Hz）
	constexpr double TrainerTeleportGuardHold = 1.5;  // 传送后抑制看门狗兜底的时长（秒）

	struct FTrainerCmdState
	{
		bool bFly = false;
		bool bGod = false;
		bool bOneHit = false;
		bool bInfMp = false;
		bool bNoEncounter = false;
		float Speed = 1.f;
		int32 TpSeq = 0;
		FVector TpFoot = FVector::ZeroVector;   // 目标脚底位置
	};

	// 进程内唯一状态（全部在游戏线程访问，不需要锁）。
	FTrainerCmdState GCmd;
	int32 GAppliedTpSeq = 0;
	uint64 GLastTpCycle = 0;
	uint64 GLastCmdTicks = 0;
	double GLastPollSeconds = 0.0;
	double GLastWriteSeconds = 0.0;

	FString TrainerDir() { return FPaths::ProjectSavedDir() / TEXT("Trainer"); }
	FString TrainerCmdPath() { return TrainerDir() / TEXT("cmd.txt"); }
	FString TrainerStatePath() { return TrainerDir() / TEXT("state.txt"); }
	FString TrainerBattlePath() { return TrainerDir() / TEXT("battle.txt"); }

	bool ParseSwitch(const FString& V)
	{
		return V == TEXT("1") || V.Equals(TEXT("true"), ESearchCase::IgnoreCase);
	}

	void ApplyCmdText(const FString& Text)
	{
		FTrainerCmdState New;
		TArray<FString> Lines;
		Text.ParseIntoArrayLines(Lines, true);
		for (const FString& Raw : Lines)
		{
			FString Key, Val;
			if (!Raw.TrimStartAndEnd().Split(TEXT("="), &Key, &Val)) continue;
			Key.TrimStartAndEndInline();
			Val.TrimStartAndEndInline();
			if (Key == TEXT("fly")) New.bFly = ParseSwitch(Val);
			else if (Key == TEXT("god")) New.bGod = ParseSwitch(Val);
			else if (Key == TEXT("onehit")) New.bOneHit = ParseSwitch(Val);
			else if (Key == TEXT("infmp")) New.bInfMp = ParseSwitch(Val);
			else if (Key == TEXT("noenc")) New.bNoEncounter = ParseSwitch(Val);
			else if (Key == TEXT("speed")) New.Speed = FMath::Clamp(FCString::Atof(*Val), 1.f, 8.f);
			else if (Key == TEXT("tp_seq")) New.TpSeq = FCString::Atoi(*Val);
			else if (Key == TEXT("tp_x")) New.TpFoot.X = FCString::Atof(*Val);
			else if (Key == TEXT("tp_y")) New.TpFoot.Y = FCString::Atof(*Val);
			else if (Key == TEXT("tp_z")) New.TpFoot.Z = FCString::Atof(*Val);
		}
		GCmd = New;
	}

	void PollCmdFile()
	{
		const FString Path = TrainerCmdPath();
		IFileManager& FM = IFileManager::Get();
		if (!FM.FileExists(*Path)) return;
		const uint64 Ticks = (uint64)FM.GetTimeStamp(*Path).GetTicks();
		if (Ticks == GLastCmdTicks) return;   // 文件没变：不重读、不重置状态
		FString Text;
		if (!FFileHelper::LoadFileToString(Text, *Path)) return;
		GLastCmdTicks = Ticks;
		ApplyCmdText(Text);
	}

	float GroundZAt(const FAdventureMapDef& Map, float X)
	{
		for (const FTerrainSegment& Seg : Map.Terrain)
		{
			if (Seg.StartX <= X && X <= Seg.EndX) return Seg.TopZ;
		}
		return 0.f;
	}

	// 可传送地点：出生点 / 出口 / 村民与商人（青石寨 NPC 在 Qingshi 图，落霞村 NPC 在 Heimu 图）。
	void AppendSpots(FString& Out, const FAdventureMapDef* Map, const FString& MapKey)
	{
		if (!Map) return;
		auto AddSpot = [&Out](const FString& Label, float X, float Y, float FootZ)
		{
			Out += FString::Printf(TEXT("spot=%s,%.1f,%.1f,%.1f\n"), *Label, X, Y, FootZ);
		};
		AddSpot(TEXT("出生点"), Map->SpawnX, Map->SpawnY, GroundZAt(*Map, Map->SpawnX));
		AddSpot(TEXT("出口"), Map->ExitX, Map->ExitY, GroundZAt(*Map, Map->ExitX));

		FString VillageKey;
		if (MapKey == TEXT("Qingshi")) VillageKey = TEXT("Qingshi");
		else if (MapKey == TEXT("Heimu")) VillageKey = TEXT("Luoxia");
		if (!VillageKey.IsEmpty())
		{
			for (const FNpcInfo& N : UDataCatalog::GetAllNpcs())
			{
				if (N.MapName.ToString() != VillageKey) continue;
				FString Label = N.Name;
				if (N.Role == ENpcRole::Merchant) Label += TEXT("·商人");
				AddSpot(Label, N.X, N.Y, GroundZAt(*Map, N.X));
			}
		}
	}

	// 战场监控的字段分隔符是制表符：名字 / 日志里的制表符和换行一律压成空格，防止把一行拆错。
	FString CleanField(const FString& In)
	{
		FString S = In;
		S.ReplaceInline(TEXT("\t"), TEXT(" "));
		S.ReplaceInline(TEXT("\r"), TEXT(" "));
		S.ReplaceInline(TEXT("\n"), TEXT(" "));
		return S;
	}

	// 一位参战者的 Buff 摘要（中文短标签，修改器原样显示）：
	// 只有确实在生效的项才写，没有就返回空串。%+d 带正负号（减益是负数）。
	FString BuffSummary(const FBattleCombatant& C)
	{
		TArray<FString> Parts;
		if (C.BuffShenfaPct != 0 && C.BuffShenfaTurns > 0)
			Parts.Add(FString::Printf(TEXT("身法%+d%%(%d回合)"), C.BuffShenfaPct, C.BuffShenfaTurns));
		if (C.BuffFangyuPct != 0 && C.BuffFangyuTurns > 0)
			Parts.Add(FString::Printf(TEXT("防御%+d%%(%d回合)"), C.BuffFangyuPct, C.BuffFangyuTurns));
		if (C.BuffAllStatPct != 0)
			Parts.Add(FString::Printf(TEXT("全属性%+d%%"), C.BuffAllStatPct));
		if (C.BuffMaxHPPct != 0 && C.BuffMaxHPTurns > 0)
			Parts.Add(FString::Printf(TEXT("血上限-%d%%(%d回合)"), C.BuffMaxHPPct, C.BuffMaxHPTurns));
		if (C.PixelAbsorbTurns > 0 && C.PixelAbsorbPct > 0)
			Parts.Add(FString::Printf(TEXT("借取%d%%(%d回合)"), C.PixelAbsorbPct, C.PixelAbsorbTurns));
		if (C.DrainGainHP != 0 || C.DrainGainWu != 0 || C.DrainGainLing != 0
			|| C.DrainGainDef != 0 || C.DrainGainShen != 0 || C.DrainGainJY != 0)
		{
			Parts.Add(FString::Printf(TEXT("吸取(血%d 武%d 灵%d 防%d 身%d 运%d)"),
				C.DrainGainHP, C.DrainGainWu, C.DrainGainLing, C.DrainGainDef, C.DrainGainShen, C.DrainGainJY));
		}
		return FString::Join(Parts, TEXT(" · "));
	}

	// 单位状态标记（分号分隔的稳定英文 token，修改器据此上色 / 显示中文）。
	FString UnitFlags(const FBattleCombatant& C, bool bActing)
	{
		TArray<FString> Tags;
		Tags.Add(C.bAlive ? TEXT("alive") : TEXT("dead"));
		if (C.bDefending) Tags.Add(TEXT("defend"));
		if (bActing) Tags.Add(TEXT("acting"));
		if (C.bAutoParty) Tags.Add(TEXT("auto"));
		if (C.bBoss) Tags.Add(TEXT("boss"));
		return FString::Join(Tags, TEXT(";"));
	}

	// 本场战斗的特殊规则（同样是分号分隔的 token，带值用 =）。
	FString BattleFlags(const UBattleManager& B)
	{
		TArray<FString> Tags;
		bool bAnyBoss = false;
		for (const FBattleCombatant& E : B.Enemies)
		{
			if (E.bBoss) { bAnyBoss = true; break; }
		}
		if (bAnyBoss) Tags.Add(TEXT("boss"));
		if (B.bOracleTrialActive) Tags.Add(TEXT("oracle"));
		if (B.bGateAmbushBattle) Tags.Add(TEXT("ambush"));
		if (B.bGateAmbushLastStand) Tags.Add(TEXT("laststand"));
		if (B.bStoneBossForcedLoss) Tags.Add(TEXT("stoneboss"));
		if (B.bShuaiGuoQuizBattle) Tags.Add(TEXT("quiz"));
		if (B.bShuaiGuoAwaitAnswer) Tags.Add(FString::Printf(TEXT("quizawait=%d"), B.ShuaiGuoQuestionNo));
		if (B.bNoRewards) Tags.Add(TEXT("noreward"));
		if (B.bNoFlee) Tags.Add(TEXT("noflee"));
		if (B.bNoItems) Tags.Add(TEXT("noitems"));
		if (B.RoundLimitTurns > 0) Tags.Add(FString::Printf(TEXT("roundlimit=%d"), B.RoundLimitTurns));
		return FString::Join(Tags, TEXT(";"));
	}

	// 战场实时监控：把 Ctl->Battle 的当前状态写进 battle.txt（与 state.txt 同一节流、同一 4Hz）。
	// 不在战斗里也照写 `battle=0`：修改器据此区分「已连接但没在打」与「桥没在跑」。
	// ⚠ 只读战斗数据，不改任何战斗状态。
	void WriteBattleFile(const ABirdAdventurePlayerController* Ctl)
	{
		const UBattleManager* B = Ctl ? Ctl->Battle.Get() : nullptr;
		FString Out;
		Out += TEXT("v=1\n");

		if (!B || B->Party.Num() <= 0)
		{
			Out += TEXT("battle=0\n");
		}
		else if (B->bEnded)
		{
			Out += TEXT("battle=0\nended=1\n");
			Out += FString::Printf(TEXT("phase=%d\n"), (int32)B->Phase);
			Out += FString::Printf(TEXT("end_title=%s\n"), *CleanField(B->EndTitle));
			Out += FString::Printf(TEXT("end_sub=%s\n"), *CleanField(B->EndSub));
		}
		else
		{
			Out += TEXT("battle=1\nended=0\n");
			Out += FString::Printf(TEXT("phase=%d\n"), (int32)B->Phase);
			Out += FString::Printf(TEXT("turn=%d\n"), B->BattleTurns);
			Out += FString::Printf(TEXT("menu=%d\n"), (int32)B->MenuScreen);
			Out += FString::Printf(TEXT("turn_party=%d\n"), B->ActingPartyIdx);
			Out += FString::Printf(TEXT("acting_side=%d\n"), (int32)B->ActingSide);
			Out += FString::Printf(TEXT("acting_idx=%d\n"), B->ActingIdx);
			Out += FString::Printf(TEXT("acting_timer=%.2f\n"), B->ActingTimer);
			Out += FString::Printf(TEXT("action_name=%s\n"), *CleanField(B->ActionName));
			Out += FString::Printf(TEXT("action_actor=%s\n"), *CleanField(B->ActionActor));
			Out += FString::Printf(TEXT("action_side=%d\n"), (int32)B->ActionNameSide);
			Out += FString::Printf(TEXT("action_time=%.2f\n"), B->ActionNameTime);
			Out += FString::Printf(TEXT("flags=%s\n"), *BattleFlags(*B));

			for (const FTurnOrderEntry& O : B->GetTurnOrder())
			{
				Out += FString::Printf(TEXT("order=%d\t%s\t%.0f\t%d\n"),
					O.bEnemy ? 1 : 0, *CleanField(O.Name), O.Bar, O.bActing ? 1 : 0);
			}
			for (int32 i = 0; i < B->Party.Num(); ++i)
			{
				const FBattleCombatant& C = B->Party[i];
				const bool bActing = B->ActingSide == 1 && B->ActingIdx == i;
				Out += FString::Printf(TEXT("party=%d\t%s\t%d\t%d\t%d\t%d\t%.1f\t%s\t%s\n"),
					i, *CleanField(C.Name), C.HP, C.MaxHP, C.MP, C.MaxMP, C.Bar,
					*UnitFlags(C, bActing), *BuffSummary(C));
			}
			for (int32 i = 0; i < B->Enemies.Num(); ++i)
			{
				const FBattleCombatant& C = B->Enemies[i];
				const bool bActing = B->ActingSide == 2 && B->ActingIdx == i;
				Out += FString::Printf(TEXT("enemy=%d\t%s\t%s\t%d\t%d\t%d\t%d\t%.1f\t%s\t%s\n"),
					i, *CleanField(C.Name), *C.MonsterID.ToString(), C.HP, C.MaxHP, C.MP, C.MaxMP, C.Bar,
					*UnitFlags(C, bActing), *BuffSummary(C));
			}
			const TArray<FString>& LogLines = B->Log;
			const int32 FirstLine = FMath::Max(0, LogLines.Num() - 8);
			for (int32 i = FirstLine; i < LogLines.Num(); ++i)
			{
				Out += FString::Printf(TEXT("log=%s\n"), *CleanField(LogLines[i]));
			}
		}

		IFileManager::Get().MakeDirectory(*TrainerDir(), true);
		FFileHelper::SaveStringToFile(Out, *TrainerBattlePath(), FFileHelper::EEncodingOptions::ForceUTF8WithoutBOM);
	}

	void WriteStateFile(UWorld* World, APlayerController* PC, ABirdCharacter* Bird, UCursorAdventureGameInstance* GI)
	{
		if (!GI) return;
		const double Now = FPlatformTime::Seconds();
		if (Now - GLastWriteSeconds < TrainerWriteInterval) return;
		GLastWriteSeconds = Now;

		const FAdventureMapDef* Map = GI->GetCurrentMapDef();
		const FString MapKey = Map ? Map->MapName.ToString() : World->GetName();
		const FString MapLabel = (Map && !Map->DisplayName.IsEmpty()) ? Map->DisplayName : MapKey;

		FString Txt;
		Txt += TEXT("v=1\n");
		Txt += FString::Printf(TEXT("seq=%d\n"), GAppliedTpSeq);
		Txt += FString::Printf(TEXT("map=%s\n"), *MapKey);
		Txt += FString::Printf(TEXT("map_label=%s\n"), *MapLabel);
		const ABirdAdventurePlayerController* Ctl = Cast<ABirdAdventurePlayerController>(PC);
		Txt += FString::Printf(TEXT("state=%d\n"), Ctl ? (int32)Ctl->State : -1);
		const UCharacterMovementComponent* CMC = Bird ? Bird->GetCharacterMovement() : nullptr;
		const bool bFlying = CMC && CMC->MovementMode == MOVE_Flying;
		Txt += FString::Printf(TEXT("flying=%d\n"), bFlying ? 1 : 0);
		if (Bird)
		{
			const UCapsuleComponent* Capsule = Bird->GetCapsuleComponent();
			const float HalfH = Capsule ? Capsule->GetScaledCapsuleHalfHeight() : TrainerCapsuleHalfHeightFallback;
			const FVector Loc = Bird->GetActorLocation();
			Txt += FString::Printf(TEXT("x=%.1f\ny=%.1f\nz=%.1f\nfoot_z=%.1f\n"), Loc.X, Loc.Y, Loc.Z, Loc.Z - HalfH);
		}
		Txt += FString::Printf(TEXT("speed=%.2f\n"), GCmd.Speed);
		AppendSpots(Txt, Map, MapKey);

		IFileManager::Get().MakeDirectory(*TrainerDir(), true);
		FFileHelper::SaveStringToFile(Txt, *TrainerStatePath(), FFileHelper::EEncodingOptions::ForceUTF8WithoutBOM);
		WriteBattleFile(Ctl);
	}
}

namespace AdventureTrainerBridge
{
	void Tick(UWorld* World, APlayerController* PC)
	{
		if (!World || !PC) return;
		const double Now = FPlatformTime::Seconds();
		if (Now - GLastPollSeconds >= TrainerPollInterval)
		{
			GLastPollSeconds = Now;
			PollCmdFile();
		}

		UCursorAdventureGameInstance* GI = World->GetGameInstance<UCursorAdventureGameInstance>();
		ABirdAdventurePlayerController* Ctl = Cast<ABirdAdventurePlayerController>(PC);
		ABirdCharacter* Bird = Cast<ABirdCharacter>(PC->GetPawn());
		UCharacterMovementComponent* CMC = Bird ? Bird->GetCharacterMovement() : nullptr;
		const bool bExploring = Ctl && Ctl->State == EAdventureState::Exploring;
		const float Speed = FMath::Max(1.f, GCmd.Speed);

		// ---- 飞行 / 速度倍率 ----
		if (CMC && Bird)
		{
			if (GCmd.bFly && bExploring)
			{
				if (CMC->MovementMode != MOVE_Flying)
				{
					CMC->SetMovementMode(MOVE_Flying);
				}
				CMC->MaxFlySpeed = TrainerWalkSpeedBase * Speed;
				CMC->MaxWalkSpeed = TrainerWalkSpeedBase * Speed;
				// 空格上升 / Ctrl 或 C 下降；水平移动仍走主角 Tick 里 InputMove 的 AddMovementInput。
				const float Up = (PC->IsInputKeyDown(EKeys::SpaceBar) ? 1.f : 0.f)
					- ((PC->IsInputKeyDown(EKeys::LeftControl) || PC->IsInputKeyDown(EKeys::C)) ? 1.f : 0.f);
				if (Up != 0.f) Bird->AddMovementInput(FVector(0.f, 0.f, Up), 1.f);
			}
			else
			{
				// 关掉飞行（或离开探索态）⇒ 正常下落到地面
				if (CMC->MovementMode == MOVE_Flying) CMC->SetMovementMode(MOVE_Falling);
				CMC->MaxWalkSpeed = TrainerWalkSpeedBase * Speed;
			}
		}

		// ---- 无限真气：每帧补满（战斗里 A.MP -= Cost 之后下一帧回满 ⇒ 施法门槛永远通过）----
		if (GCmd.bInfMp && Ctl && Ctl->Battle)
		{
			for (FBattleCombatant& Member : Ctl->Battle->Party)
			{
				if (Member.bAlive && Member.MP < Member.MaxMP) Member.MP = Member.MaxMP;
			}
		}

		// ---- 传送：按 tp_seq 边沿触发一次（Pawn 还没就绪就不记已应用，下一帧再试）----
		if (Bird && GCmd.TpSeq != GAppliedTpSeq)
		{
			const UCapsuleComponent* Capsule = Bird->GetCapsuleComponent();
			const float HalfH = Capsule ? Capsule->GetScaledCapsuleHalfHeight() : TrainerCapsuleHalfHeightFallback;
			const FVector Target(GCmd.TpFoot.X, GCmd.TpFoot.Y, GCmd.TpFoot.Z + HalfH + 4.f);
			Bird->SetActorLocation(Target, false, nullptr, ETeleportType::TeleportPhysics);
			if (CMC) CMC->StopMovementImmediately();
			GAppliedTpSeq = GCmd.TpSeq;
			GLastTpCycle = FPlatformTime::Cycles64();
		}

		WriteStateFile(World, PC, Bird, GI);
	}

	bool IsFlyEnabled() { return GCmd.bFly; }
	bool IsGodEnabled() { return GCmd.bGod; }
	bool IsOneHitEnabled() { return GCmd.bOneHit; }
	bool IsInfMPEnabled() { return GCmd.bInfMp; }
	bool IsNoEncounterEnabled() { return GCmd.bNoEncounter; }
	float GetSpeedMultiplier() { return GCmd.Speed; }

	int32 PartyDamageTaken(int32 CurrentHP, int32 Dmg)
	{
		if (!GCmd.bGod || Dmg <= 0) return Dmg;
		if (CurrentHP <= 1) return 0;                 // 已经只剩 1 血：这击完全不掉血
		return FMath::Min(Dmg, CurrentHP - 1);        // 最多打到剩 1 血，不触发「倒下了」
	}

	int32 EnemyDamageTaken(int32 CurrentHP, int32 Dmg)
	{
		if (!GCmd.bOneHit || Dmg <= 0) return Dmg;
		if (CurrentHP <= 0) return 0;
		return CurrentHP;                             // HP -= CurrentHP ⇒ 0 ⇒ 原逻辑判「被击败」
	}

	bool ShouldSuppressGuards()
	{
		if (GCmd.bFly) return true;
		return GLastTpCycle != 0
			&& FPlatformTime::ToSeconds64(FPlatformTime::Cycles64() - GLastTpCycle) < TrainerTeleportGuardHold;
	}
}
