using System.Runtime.InteropServices;

namespace Navex.Game;

[StructLayout(LayoutKind.Explicit, Size = 0x18)]
public struct PlayerMoveControllerFlyInput
{
    [FieldOffset(0x0)]
    public float Forward;

    [FieldOffset(0x4)]
    public float Left;

    [FieldOffset(0x8)]
    public float Up;

    [FieldOffset(0xC)]
    public float Turn;

    [FieldOffset(0x10)]
    public float PitchOverride;

    [FieldOffset(0x14)]
    public byte DirMode;

    [FieldOffset(0x15)]
    public byte HaveBackwardOrStrafe;
}
