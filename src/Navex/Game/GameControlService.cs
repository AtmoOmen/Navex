using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control;
using FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control.MoveControl;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using Navex.Core.World;
using Navex.Game.Scene.Links.Enums;
using NativeControl = FFXIVClientStructs.FFXIV.Client.Game.Control.Control;
using WarpInfo = FFXIVClientStructs.Expansion.FFXIV.Client.Game.UI.WarpInfo;
using WarpState = FFXIVClientStructs.Expansion.FFXIV.Client.Game.UI.WarpState;

namespace Navex.Game;

public sealed unsafe class GameControlService
(
    ICondition condition
)
{
    public void ResetAFKTime()
    {
        var uiModule = UIModule.Instance();

        if (uiModule == null)
            return;

        var module = uiModule->GetInputTimerModule();

        if (module == null)
            return;

        module->AfkTimer          = 0;
        module->ContentInputTimer = 0;
        module->InputTimer        = 0;
    }

    public static NativeControl.FlightAllowedStatus GetFlightAllowedStatus() =>
        Control.GetFlightAllowedStatus();

    public bool IsFlightZoneAllowed()
    {
        var status = GetFlightAllowedStatus();

        if (status == NativeControl.FlightAllowedStatus.CanFly)
            return true;

        if (status != NativeControl.FlightAllowedStatus.NotMounted)
            return false;

        var uiState = UIState.Instance();

        if (uiState == null                ||
            !uiState->PlayerState.IsLoaded ||
            !uiState->PlayerState.CanFly)
            return false;

        var territoryInfo = TerritoryInfo.Instance();
        return territoryInfo == null ||
               (!territoryInfo->FlyingDisabled             &&
                !territoryInfo->MountsAndOrnamentsDisabled &&
                !territoryInfo->LalafellOnly);
    }

    public static bool TryStartFlight() =>
        PlayerController.TryStartFlight();

    public bool IsDiveUnlocked()
    {
        var uiState = UIState.Instance();
        return uiState != null               &&
               uiState->PlayerState.IsLoaded &&
               uiState->IsUnlockLinkUnlocked(DIVE_UNLOCK_LINK_ID);
    }

    public bool IsLocalPlayerLalafell()
    {
        var localPlayer = Control.GetLocalPlayer();
        return localPlayer                              != null &&
               localPlayer->DrawData.CustomizeData.Race == LALAFELL_RACE_ID;
    }

    public bool CanEnterDive()
    {
        var playerController = PlayerController.Instance();

        if (playerController == null)
            return false;

        Vector3 outPosition;
        return playerController->CheckCanEnterDive(&outPosition) == 0;
    }

    public bool TryStartDive()
    {
        var playerController = PlayerController.Instance();
        return playerController != null &&
               playerController->TryStartDive();
    }

    public bool CanExitDive()
    {
        var playerController = PlayerController.Instance();

        if (playerController == null)
            return false;

        Vector3 outPosition;
        return playerController->CheckCanExitDive(&outPosition) == 0;
    }

    public bool TrySurface()
    {
        var playerController = PlayerController.Instance();
        return playerController != null &&
               playerController->TrySurface();
    }

    public bool IsWarping()
    {
        var warpInfo = WarpInfo.Instance();
        return warpInfo != null &&
               warpInfo->IsWarping();
    }

    public bool IsInGimmickJump()
    {
        if (condition[ConditionFlag.Jumping61])
            return true;

        if (CanPlayerMove())
            return false;

        var localPlayer = Control.GetLocalPlayer();
        return localPlayer != null &&
               ((MoveController*)&localPlayer->MoveController)->IsGimmickJumping;
    }

    public bool IsInClientPath()
    {
        var localPlayer = Control.GetLocalPlayer();

        if (localPlayer != null &&
            ((MoveController*)&localPlayer->MoveController)->IsClientPathJumping)
            return true;

        var conditions = Conditions.Instance();

        if (conditions != null &&
            (conditions->Flags[101] ||
             conditions->Flags[64]  ||
             conditions->Jumping61))
            return true;

        if (CanPlayerMove())
            return false;

        var playerController = PlayerController.Instance();
        return playerController != null &&
               (playerController->MovementMode == PlayerController.MovementModeType.Special ||
                condition[ConditionFlag.OccupiedInEvent]                                    ||
                condition[ConditionFlag.OccupiedInQuestEvent]);
    }

    public bool IsInNativeTransferTransition() =>
        IsWarping()                             ||
        condition[ConditionFlag.BetweenAreas]   ||
        condition[ConditionFlag.BetweenAreas51] ||
        IsInGimmickJump()                       ||
        IsInClientPath();

    public bool IsInTransferTransition
    (
        TransferTransitionKind kind
    ) =>
        kind switch
        {
            TransferTransitionKind.Warp => IsWarping()                           ||
                                           condition[ConditionFlag.BetweenAreas] ||
                                           condition[ConditionFlag.BetweenAreas51],
            TransferTransitionKind.GimmickJump => IsInGimmickJump(),
            TransferTransitionKind.ClientPath  => IsInClientPath(),
            _ => IsInNativeTransferTransition() ||
                 !CanPlayerMove()
        };

    public bool IsTransferControlReturned
    (
        TransferTransitionKind kind
    ) =>
        !IsInTransferTransition(kind) &&
        CanPlayerMove();

    public bool IsDiveWarpReady()
    {
        var warpInfo = WarpInfo.Instance();
        return warpInfo                   != null           &&
               warpInfo->State            == WarpState.Idle &&
               warpInfo->GetElapsedTime() >= DIVE_WARP_COOLDOWN_SECONDS;
    }

    public bool IsAutoControlActive()
    {
        var playerController = PlayerController.Instance();
        return playerController              != null &&
               playerController->ControlMode != 0;
    }

    public void CancelAutoControl()
    {
        var playerController = PlayerController.Instance();

        if (playerController              == null ||
            playerController->ControlMode == 0)
            return;

        playerController->CancelAutoControl();
    }

    public bool CanPlayerMove()
    {
        var control = Control.Instance();
        return control != null               &&
               !control->IsMovementBlocked() &&
               control->PlayerController.CanPlayerMove();
    }

    public PlayerMovementState GetMovementState()
    {
        var localPlayer = Control.GetLocalPlayer();

        if (localPlayer == null)
            return PlayerMovementState.Ground;

        return (PlayerMovementState)localPlayer->MoveController.MovementState;
    }

    public bool IsFlying() =>
        condition[ConditionFlag.InFlight] ||
        GetMovementState() == PlayerMovementState.Flying;

    public bool IsDiving() =>
        condition[ConditionFlag.Diving] ||
        GetMovementState() == PlayerMovementState.Diving;

    public bool IsSwimming() =>
        GetMovementState() == PlayerMovementState.Swimming;

    public bool IsMounted() =>
        condition[ConditionFlag.Mounted] ||
        condition[ConditionFlag.RidingPillion];

    public bool IsCasting() =>
        condition[ConditionFlag.Casting] ||
        condition[ConditionFlag.Casting87];

    public bool IsInCombat() =>
        condition[ConditionFlag.InCombat];

    public bool IsMountUnlocked
    (
        uint mountID
    )
    {
        if (mountID == 0)
            return false;

        var uiState = UIState.Instance();
        return uiState != null               &&
               uiState->PlayerState.IsLoaded &&
               uiState->PlayerState.IsMountUnlocked(mountID);
    }

    public bool IsMountActionAvailable
    (
        uint preferredMountID
    )
    {
        var actionManager = ActionManager.Instance();

        if (actionManager == null)
            return false;

        var (actionType, actionID) = ResolveMountAction(preferredMountID);
        return actionManager->GetActionStatus(actionType, actionID) == 0;
    }

    public bool TrySummonMount
    (
        uint preferredMountID
    )
    {
        var actionManager = ActionManager.Instance();

        if (actionManager == null)
            return false;

        var (actionType, actionID) = ResolveMountAction(preferredMountID);
        return actionManager->GetActionStatus(actionType, actionID) == 0 &&
               actionManager->UseAction(actionType, actionID);
    }

    public MoveController.JumpPhase GetJumpState()
    {
        var localPlayer = Control.GetLocalPlayer();
        return localPlayer == null ?
                   MoveController.JumpPhase.None :
                   ((MoveController*)&localPlayer->MoveController)->JumpState;
    }

    public bool IsJumping() =>
        GetJumpState() != MoveController.JumpPhase.None;

    public bool IsMidAirJump() =>
        GetJumpState() is MoveController.JumpPhase.Ascending or MoveController.JumpPhase.Falling;

    public bool CanJump()
    {
        var actionManager = ActionManager.Instance();
        return actionManager                                               != null &&
               actionManager->GetActionStatus(ActionType.GeneralAction, 2) == 0;
    }

    public float GetCurrentMoveSpeed()
    {
        var walkController = PlayerMoveControllerWalk.Instance();

        if (walkController == null)
            return 0f;

        var speed = walkController->CurrentSpeed;
        return float.IsFinite(speed) &&
               speed > 0f ?
                   speed :
                   0f;
    }

    public float GetTargetMoveSpeed()
    {
        var walkController = PlayerMoveControllerWalk.Instance();

        if (walkController == null)
            return WorldCharacterPhysics.MOVE_SPEED;

        if (walkController->Parent != null)
        {
            var calculatedSpeed = walkController->CalculateTargetSpeed(false, FORWARD_MOVE_DIRECTION);

            if (float.IsFinite(calculatedSpeed) &&
                calculatedSpeed > 0f)
                return calculatedSpeed;
        }

        var targetSpeed = walkController->GetTargetSpeed();

        if (float.IsFinite(targetSpeed) &&
            targetSpeed > 0f)
            return targetSpeed;

        var baseSpeed = walkController->BaseMovementSpeed;
        return float.IsFinite(baseSpeed) &&
               baseSpeed > 0f ?
                   baseSpeed :
                   WorldCharacterPhysics.MOVE_SPEED;
    }

    public float GetBaseMoveSpeed()
    {
        var walkController = PlayerMoveControllerWalk.Instance();

        if (walkController == null)
            return WorldCharacterPhysics.MOVE_SPEED;

        var speed = walkController->BaseMovementSpeed;
        return float.IsFinite(speed) &&
               speed > 0f ?
                   speed :
                   WorldCharacterPhysics.MOVE_SPEED;
    }

    public void ExecuteJump()
    {
        var actionManager = ActionManager.Instance();

        if (actionManager == null)
            return;

        actionManager->UseAction(ActionType.GeneralAction, 2);
    }

    private (ActionType ActionType, uint ActionID) ResolveMountAction
    (
        uint preferredMountID
    ) =>
        preferredMountID != 0 &&
        IsMountUnlocked(preferredMountID) ?
            (ActionType.Mount, preferredMountID) :
            (ActionType.GeneralAction, RANDOM_MOUNT_GENERAL_ACTION_ID);

    #region 常量

    private const uint DIVE_UNLOCK_LINK_ID = 340;

    private const uint RANDOM_MOUNT_GENERAL_ACTION_ID = 9;

    private const byte LALAFELL_RACE_ID = 3;

    private const float DIVE_WARP_COOLDOWN_SECONDS = 4.0f;

    private const int FORWARD_MOVE_DIRECTION = 1;

    #endregion
}
