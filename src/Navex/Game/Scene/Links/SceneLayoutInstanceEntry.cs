using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;

namespace Navex.Game.Scene.Links;

public readonly unsafe struct SceneLayoutInstanceEntry
(
    uint             instanceKey,
    ushort           layerKey,
    Vector3          position,
    ILayoutInstance* instance
)
{
    public uint InstanceKey { get; } = instanceKey;

    public ushort LayerKey { get; } = layerKey;

    public Vector3 Position { get; } = position;

    public ILayoutInstance* Instance { get; } = instance;
}
