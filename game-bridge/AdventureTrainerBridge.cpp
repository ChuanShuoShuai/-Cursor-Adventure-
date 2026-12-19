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
