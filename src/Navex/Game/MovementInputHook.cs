using System.Numerics;
using Dalamud.Game.Config;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using Dalamud.Utility.Signatures;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Navex.Core.Extensions;
using Navex.Core.Geometry;

namespace Navex.Game;

public sealed unsafe class MovementInputHook : IDisposable
{
    private const float FULL_TURN_INPUT_ANGLE = MathF.PI / 4;

    private delegate bool RMIWalkIsInputEnabled
    (
        void* self
    );

    private delegate void RMIWalkDelegate
    (
        void*  self,
        float* sumLeft,
        float* sumForward,
        float* sumTurnLeft,
        byte*  haveBackwardOrStrafe,
        byte*  a6,
        byte   bAdditiveUnk
    );

    private delegate void RMIFlyDelegate
    (
        void*                         self,
        PlayerMoveControllerFlyInput* result
    );

    private readonly IGameConfig  gameConfig;
    private readonly IObjectTable objectTable;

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
            if (value)
            {
                rmiWalkHook.Enable();
                rmiFlyHook.Enable();
            }
            else
            {
                UserInput = false;
                rmiWalkHook.Disable();
                rmiFlyHook.Disable();
            }
        }
    }

    public bool    IgnoreUserInput      { get; set; }
    public bool    AllowVerticalControl { get; set; } = true;
    public bool    EnableFacingAlign    { get; set; }
    public Vector3 DesiredPosition      { get; set; }
    public Angle   DesiredFacing        { get; set; }
    public float   Precision            { get; set; } = 0.01f;
    public float   FacingPrecisionRad   { get; set; } = 1.Degrees().Rad;
    public bool    UserInput            { get; private set; }

    public MovementInputHook
    (
        IGameInteropProvider gameInteropProvider,
        IGameConfig          gameConfig,
        IObjectTable         objectTable
    )
    {
        this.gameConfig  = gameConfig;
        this.objectTable = objectTable;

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
        void*  self,
        float* sumLeft,
        float* sumForward,
        float* sumTurnLeft,
        byte*  haveBackwardOrStrafe,
        byte*  a6,
        byte   bAdditiveUnk
    )
    {
        rmiWalkHook.Original(self, sumLeft, sumForward, sumTurnLeft, haveBackwardOrStrafe, a6, bAdditiveUnk);

        var movementAllowed = bAdditiveUnk == 0            &&
                              rmiWalkIsInputEnabled1(self) &&
                              rmiWalkIsInputEnabled2(self);
        UserInput = *sumLeft    != 0 ||
                    *sumForward != 0;

        if (movementAllowed &&
            (IgnoreUserInput ||
             (*sumLeft    == 0 &&
              *sumForward == 0)) &&
            DirectionToDestination() is { } relDir)
        {
            var dir = relDir.ToDirection();
            *sumLeft    = dir.X;
            *sumForward = dir.Y;
        }

        if (movementAllowed &&
            (IgnoreUserInput ||
             *sumTurnLeft == 0) &&
            ResolveFacingTurnInput() is { } turnInput)
        {
            *sumTurnLeft = turnInput;
        }
    }

    private void RMIFlyDetour
    (
        void*                         self,
        PlayerMoveControllerFlyInput* result
    )
    {
        rmiFlyHook.Original(self, result);
        UserInput = result->Forward != 0 ||
                    result->Left    != 0 ||
                    result->Up      != 0;

        if ((IgnoreUserInput ||
             (result->Forward == 0 &&
              result->Left    == 0 &&
              result->Up      == 0)) &&
            TryComputeFlightDirection(out var localDir))
        {
            WriteFlightInput(result, localDir);
        }

        if ((IgnoreUserInput ||
             result->Turn == 0) &&
            ResolveFacingTurnInput() is { } turnInput)
        {
            result->Turn = turnInput;
        }
    }

    private Angle? DirectionToDestination()
    {
        var player = objectTable.LocalPlayer;

        if (player == null)
        {
            return null;
        }

        var dist = DesiredPosition - player.Position;

        if (dist.LengthSquared() <= Precision * Precision)
        {
            return null;
        }

        var dirH = Angle.FromDirectionXZ(dist);
        var refDir = legacyMode ?
                         ((CameraEx*)CameraManager.Instance()->GetActiveCamera())->DirH.Radians() + 180.Degrees() :
                         player.Rotation.Radians();
        return dirH - refDir;
    }

    private bool TryComputeFlightDirection
    (
        out Vector3 localDir
    )
    {
        localDir = default;

        var player = objectTable.LocalPlayer;

        if (player == null)
        {
            return false;
        }

        var dist = DesiredPosition - player.Position;

        if (!AllowVerticalControl)
        {
            dist.Y = 0f;
        }

        var distSq = dist.LengthSquared();

        if (distSq <= Precision * Precision)
        {
            return false;
        }

        var invLen = 1f     / MathF.Sqrt(distSq);
        var worldX = dist.X * invLen;
        var worldY = dist.Y * invLen;
        var worldZ = dist.Z * invLen;

        var (sinYaw, cosYaw) = MathF.SinCos(player.Rotation);
        var localX = (worldX * cosYaw) - (worldZ * sinYaw);
        var localZ = (worldX * sinYaw) + (worldZ * cosYaw);

        localDir = new(localX, worldY, localZ);
        return true;
    }

    private static void WriteFlightInput
    (
        PlayerMoveControllerFlyInput* result,
        Vector3                       localDir
    )
    {
        result->DirMode              = 0;
        result->HaveBackwardOrStrafe = 0;
        result->Turn                 = 0f;

        var horizSq = (localDir.X * localDir.X) + (localDir.Z * localDir.Z);

        if (horizSq < 1e-8f)
        {
            result->Forward       = 0f;
            result->Left          = 0f;
            result->PitchOverride = 0f;
            result->Up = localDir.Y >= 0f ?
                             1f :
                             -1f;
            return;
        }

        var yzLen = MathF.Sqrt((localDir.Y * localDir.Y) + (localDir.Z * localDir.Z));

        if (yzLen <= 1e-5f)
        {
            result->Forward = 0f;
            result->Left = localDir.X >= 0f ?
                               1f :
                               -1f;
            result->Up            = 0f;
            result->PitchOverride = 1e-5f;
            return;
        }

        var forward = localDir.Z >= 0f ?
                          yzLen :
                          -yzLen;
        var pitch = forward > 0f ?
                        MathF.Atan2(-localDir.Y, localDir.Z) :
                        MathF.Atan2(localDir.Y,  -localDir.Z);

        if (MathF.Abs(pitch) < 1e-5f)
        {
            pitch = 1e-5f;
        }

        result->Forward       = forward;
        result->Left          = localDir.X;
        result->Up            = 0f;
        result->PitchOverride = pitch;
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
}
