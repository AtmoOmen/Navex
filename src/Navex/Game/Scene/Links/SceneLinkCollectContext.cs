using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;

namespace Navex.Game.Scene.Links;

public sealed unsafe class SceneLinkCollectContext
(
    LayoutManager* layout,
    GameWorldState worldState
)
{
    private readonly Dictionary<InstanceType, Dictionary<uint, Vector3>> instancePositionCache = [];

    public LayoutManager* Layout { get; } = layout;

    public GameWorldState WorldState { get; } = worldState;

    public IReadOnlyDictionary<uint, Vector3> GetInstancePositions
    (
        InstanceType instanceType
    )
    {
        if (instancePositionCache.TryGetValue(instanceType, out var cached))
            return cached;

        var positions = new Dictionary<uint, Vector3>();
        var instances = Layout->InstancesByType.FindPtr(instanceType);

        if (instances != null)
        {
            foreach (var (_, entry) in *instances)
            {
                var inst = entry.Value;

                if (inst != null)
                    positions[inst->Id.InstanceKey] = inst->GetTransformImpl()->Translation;
            }
        }

        instancePositionCache[instanceType] = positions;
        return positions;
    }
}
