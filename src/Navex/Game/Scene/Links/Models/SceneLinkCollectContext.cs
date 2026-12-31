using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;

namespace Navex.Game.Scene.Links.Models;

public sealed unsafe class SceneLinkCollectContext
(
    LayoutManager* layout,
    GameWorldState worldState
)
{
    private readonly Dictionary<InstanceType, Dictionary<uint, Vector3>>                          instancePositionCache = [];
    private readonly Dictionary<InstanceType, Dictionary<uint, SceneLayoutInstanceEntry>>         instanceEntryCache    = [];
    private readonly Dictionary<InstanceType, Dictionary<ushort, List<SceneLayoutInstanceEntry>>> layerInstanceCache    = [];

    public LayoutManager* Layout { get; } = layout;

    public GameWorldState WorldState { get; } = worldState;

    public IReadOnlyDictionary<uint, Vector3> GetInstancePositions
    (
        InstanceType instanceType
    )
    {
        if (instancePositionCache.TryGetValue(instanceType, out var cached))
            return cached;

        var entries   = GetInstances(instanceType);
        var positions = new Dictionary<uint, Vector3>(entries.Count);

        foreach (var (key, entry) in entries)
            positions[key] = entry.Position;

        instancePositionCache[instanceType] = positions;
        return positions;
    }

    public IReadOnlyDictionary<uint, SceneLayoutInstanceEntry> GetInstances
    (
        InstanceType instanceType
    )
    {
        if (instanceEntryCache.TryGetValue(instanceType, out var cached))
            return cached;

        var entries   = new Dictionary<uint, SceneLayoutInstanceEntry>();
        var instances = Layout->InstancesByType.FindPtr(instanceType);

        if (instances != null)
        {
            foreach (var (layoutKey, entry) in *instances)
            {
                var inst = entry.Value;

                if (inst == null)
                    continue;

                var key = inst->Id.InstanceKey;
                entries[key] = new(key, layoutKey, inst->Id.LayerKey, inst->GetTransformImpl()->Translation, inst);
            }
        }

        instanceEntryCache[instanceType] = entries;
        return entries;
    }

    public IReadOnlyList<SceneLayoutInstanceEntry> GetInstancesInLayer
    (
        InstanceType instanceType,
        ushort       layerKey
    )
    {
        if (!layerInstanceCache.TryGetValue(instanceType, out var byLayer))
        {
            byLayer = new Dictionary<ushort, List<SceneLayoutInstanceEntry>>();

            foreach (var (_, entry) in GetInstances(instanceType))
            {
                if (!byLayer.TryGetValue(entry.LayerKey, out var list))
                {
                    list                    = [];
                    byLayer[entry.LayerKey] = list;
                }

                list.Add(entry);
            }

            layerInstanceCache[instanceType] = byLayer;
        }

        return byLayer.TryGetValue(layerKey, out var layerEntries) ?
                   layerEntries :
                   [];
    }
}
