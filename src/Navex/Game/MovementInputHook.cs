using System.Numerics;
using Dalamud.Game.Config;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using Dalamud.Utility.Signatures;
using FFXIVClientStructs.Expansion.FFXIV.Client.Game;
using FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Navex.Core.Extensions;
using Navex.Core.Geometry;
using TargetSystem = FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control.TargetSystem;

namespace Navex.Game;

public sealed unsafe class MovementInputHook : IDisposable
{
    private delegate bool RMIWalkIsInputEnabled
    (
        PlayerMoveControllerWalk* self
    );

    private delegate void RMIWalkDelegate
    (
        PlayerMoveControllerWalk* self,
        float*                    sumLeft,
        float*                    sumForward,
        float*                    sumTurnLeft,
        byte*                     haveBackwardOrStrafe,
        byte*                     a6,
        byte                      bAdditiveUnk
    );

    private delegate void RMIFlyDelegate
    (
        void*     self,
        FlyInput* result
    );

    private readonly IGameConfig        gameConfig;
    private readonly IObjectTable       objectTable;
    private readonly GameWorldState     worldState;
    private readonly GameControlService gameControl;

    [Signature("E8 ?? ?? ?? ?? 84 C0 75 10 38 43 3C")]
    private readonly RMIWalkIsInputEnabled rmiWalkIsInputEnabled1 = null!;

    [Signature("E8 ?? ?? ?? ?? 84 C0 75 03 88 47 3F")]
    private readonly RMIWalkIsInputEnabled rmiWalkIsInputEnabled2 = null!;

    [Signature("E8 ?? ?? ?? ?? 80 7B 3E 00 48 8D 3D", DetourName = nameof(RMIWalkDetour))]
    private readonly Hook<RMIWalkDelegate> rmiWalkHook = null!;

    [Signature("E8 ?? ?? ?? ?? 0F B6 0D ?? ?? ?? ?? B8", DetourName = nameof(RMIFlyDetour))]
    private readonly Hook<RMIFlyDelegate> rmiFlyHook = null!;

    private bool legacyMode;

    public bool Enabled
    {
        get => rmiWalkHook.IsEnabled;
        set
        {
            if (value == rmiWalkHook.IsEnabled)
                return;

            if (value)
            {
                rmiWalkHook.Enable();
                rmiFlyHook.Enable();
            }
            else
            {
                DesiredMoveDirection = Vector3.Zero;
                UserInput            = false;
                WalkInputAllowed     = true;
                TurnInputAllowed     = true;
                NativeInputAllowed   = true;
                rmiWalkHook.Disable();
                rmiFlyHook.Disable();
            }
        }
    }

    public bool    IgnoreUserInput      { get; set; }
    public bool    EnableFacingAlign    { get; set; }
    public Vector3 DesiredMoveDirection { get; set; }
    public Angle   DesiredFacing        { get; set; }
    public float   FacingPrecisionRad   { get; set; } = 1.Degrees().Rad;
    public bool    UserInput            { get; private set; }
    public bool    WalkInputAllowed     { get; private set; } = true;
    public bool    TurnInputAllowed     { get; private set; } = true;
    public bool    NativeInputAllowed   { get; private set; } = true;

    public MovementInputHook
    (
        IGameInteropProvider gameInteropProvider,
        IGameConfig          gameConfig,
        IObjectTable         objectTable,
        GameWorldState       worldState,
        GameControlService   gameControl
    )
    {
        this.gameConfig  = gameConfig;
        this.objectTable = objectTable;
        this.worldState  = worldState;
        this.gameControl = gameControl;

        gameInteropProvider.InitializeFromAttributes(this);
        this.gameConfig.UiControlChanged += OnConfigChanged;
        UpdateLegacyMode();
    }

    public void Dispose()
    {
        gameConfig.UiControlChanged -= OnConfigChanged;
        rmiWalkHook.Dispose();
        rmiFlyHook.Dispose();
    }

    private void RMIWalkDetour
    (
        PlayerMoveControllerWalk* self,
        float*                    sumLeft,
        float*                    sumForward,
        float*                    sumTurnLeft,
        byte*                     haveBackwardOrStrafe,
        byte*                     a6,
        byte                      bAdditiveUnk
    )
    {
        rmiWalkHook.Original(self, sumLeft, sumForward, sumTurnLeft, haveBackwardOrStrafe, a6, bAdditiveUnk);

        if (bAdditiveUnk != 0)
            return;

        var walkAllowed = rmiWalkIsInputEnabled1(self);
        var turnAllowed = rmiWalkIsInputEnabled2(self);
        WalkInputAllowed   = walkAllowed;
        TurnInputAllowed   = turnAllowed;
        NativeInputAllowed = walkAllowed && turnAllowed;

        var autoControl = gameControl.IsAutoControlActive();
        UserInput = !autoControl &&
                    (*sumLeft     != 0f ||
                     *sumForward  != 0f ||
                     *sumTurnLeft != 0f);

        if (NativeInputAllowed              &&
            (IgnoreUserInput || !UserInput) &&
            TryComputeWalkInput(self, out var walkDir))
        {
            *sumLeft              = walkDir.X;
            *sumForward           = walkDir.Y;
            *haveBackwardOrStrafe = 0;
        }

        if (turnAllowed &&
            (IgnoreUserInput ||
             *sumTurnLeft == 0f) &&
            ResolveFacingTurnInput() is { } turnInput)
            *sumTurnLeft = turnInput;
    }

    private void RMIFlyDetour
    (
        void*     self,
        FlyInput* result
    )
    {
        rmiFlyHook.Original(self, result);

        var movementAllowed = gameControl.CanPlayerMove();
        WalkInputAllowed   = movementAllowed;
        TurnInputAllowed   = movementAllowed;
        NativeInputAllowed = movementAllowed;

        var autoControl = gameControl.IsAutoControlActive();
        UserInput = !autoControl &&
                    (result->Forward != 0f ||
                     result->Left    != 0f ||
                     result->Up      != 0f ||
                     result->Turn    != 0f);

        if (movementAllowed                 &&
            (IgnoreUserInput || !UserInput) &&
            TryComputeFlightDirection(out var localDir))
            WriteFlightInput(result, localDir);

        if (movementAllowed &&
            (IgnoreUserInput ||
             result->Turn == 0f) &&
            ResolveFacingTurnInput() is { } turnInput)
            result->Turn = turnInput;
    }

    private bool TryComputeWalkInput
    (
        PlayerMoveControllerWalk* walkController,
        out Vector2               localInput
    )
    {
        localInput = default;

        var player = objectTable.LocalPlayer;

        if (player == null)
            return false;

        var desired = DesiredMoveDirection;
        var horizSq = (desired.X * desired.X) + (desired.Z * desired.Z);

        if (horizSq <= DIRECTION_EPSILON_SQ)
            return false;

        var dirH = Angle.FromDirectionXZ
        (
            desired with
            {
                Y = 0f
            }
        );
        var refDir = ResolveWalkReferenceDirection(walkController, worldState.ReferencePosition, player.Rotation);
        localInput = (dirH - refDir).ToDirection();
        return true;
    }

    private Angle ResolveWalkReferenceDirection
    (
        PlayerMoveControllerWalk* walkController,
        Vector3                   currentPos,
        float                     playerRotation
    )
    {
        if (TryGetLockedTargetPosition(out var lockedTargetPos))
            return Angle.FromDirectionXZ(lockedTargetPos - currentPos);

        var cameraManager = CameraManager.Instance();
        var activeCamera = cameraManager != null ?
                               (CameraExtra*)cameraManager->GetActiveCamera() :
                               null;

        if (activeCamera != null &&
            (walkController->IsCameraOrientationActive ||
             (legacyMode                                           &&
              activeCamera->ZoomMode != CameraZoomMode.FirstPerson &&
              (walkController->ForceCameraOrientation ||
               !walkController->IsCameraRelativeMode))))
            return activeCamera->DirH.Radians() + 180.Degrees();

        return playerRotation.Radians();
    }

    private static bool TryGetLockedTargetPosition
    (
        out Vector3 targetPosition
    )
    {
        targetPosition = default;

        var targetSystem = TargetSystem.Instance();

        if (targetSystem == null)
            return false;

        GameObject* lockedObj = null;

        if (targetSystem->SoftTarget != null)
        {
            if (targetSystem->IsSoftTargetLocked)
                lockedObj = targetSystem->SoftTarget;
        }
        else if (targetSystem->Target != null &&
                 targetSystem->IsTargetLocked)
            lockedObj = targetSystem->Target;

        if (lockedObj == null)
            return false;

        targetPosition = lockedObj->Position;
        return true;
    }

    private bool TryComputeFlightDirection
    (
        out Vector3 localDir
    )
    {
        localDir = default;

        var player = objectTable.LocalPlayer;

        if (player == null)
            return false;

        var desired = DesiredMoveDirection;
        var lenSq   = desired.LengthSquared();

        if (lenSq <= DIRECTION_EPSILON_SQ)
            return false;

        var invLen = 1f        / MathF.Sqrt(lenSq);
        var worldX = desired.X * invLen;
        var worldY = desired.Y * invLen;
        var worldZ = desired.Z * invLen;

        var (sinYaw, cosYaw) = MathF.SinCos(player.Rotation);
        var localX = (worldX * cosYaw) - (worldZ * sinYaw);
        var localZ = (worldX * sinYaw) + (worldZ * cosYaw);

        localDir = new(localX, worldY, localZ);
        return true;
    }

    private static void WriteFlightInput
    (
        FlyInput* result,
        Vector3   localDir
    )
    {
        result->DirectionReference = 0;
        result->HasMovementInput   = false;
        result->Turn               = 0f;

        var horizSq = (localDir.X * localDir.X) + (localDir.Z * localDir.Z);

        if (horizSq < DIRECTION_EPSILON_SQ)
        {
            result->Forward = 1f;
            result->Left    = 0f;
            result->Up      = 0f;
            result->Rotation = localDir.Y >= 0f ?
                                   -(MathF.PI * 0.5f) :
                                   MathF.PI * 0.5f;
            return;
        }

        var yzLen = MathF.Sqrt((localDir.Y * localDir.Y) + (localDir.Z * localDir.Z));

        if (yzLen <= FLIGHT_PITCH_ZERO_GUARD)
        {
            result->Forward = 0f;
            result->Left = localDir.X >= 0f ?
                               1f :
                               -1f;
            result->Up       = 0f;
            result->Rotation = FLIGHT_PITCH_ZERO_GUARD;
            return;
        }

        var forward = localDir.Z >= 0f ?
                          yzLen :
                          -yzLen;
        var pitch = forward > 0f ?
                        MathF.Atan2(-localDir.Y, localDir.Z) :
                        MathF.Atan2(localDir.Y,  -localDir.Z);

        if (MathF.Abs(pitch) < FLIGHT_PITCH_ZERO_GUARD)
            pitch = FLIGHT_PITCH_ZERO_GUARD;

        result->Forward  = forward;
        result->Left     = localDir.X;
        result->Up       = 0f;
        result->Rotation = pitch;
    }

    private float? ResolveFacingTurnInput()
    {
        if (!EnableFacingAlign)
            return null;

        var player = objectTable.LocalPlayer;
        if (player == null)
            return null;

        var delta = (DesiredFacing - player.Rotation.Radians()).Normalized().Rad;
        if (MathF.Abs(delta) <= FacingPrecisionRad)
            return 0;

        return Math.Clamp(delta / FULL_TURN_INPUT_ANGLE, -1f, 1f);
    }

    private void OnConfigChanged
    (
        object?           sender,
        ConfigChangeEvent evt
    ) =>
        UpdateLegacyMode();

    private void UpdateLegacyMode() =>
        legacyMode = gameConfig.UiControl.TryGetUInt("MoveMode", out var mode) &&
                     mode == 1;

    #region 常量

    private const float FULL_TURN_INPUT_ANGLE = MathF.PI / 4;

    private const float DIRECTION_EPSILON_SQ = 1e-8f;

    // FlyInput.Rotation == 0 在游戏内是回退相机俯仰角的哨兵值
    private const float FLIGHT_PITCH_ZERO_GUARD = 1e-5f;

    #endregion
}
