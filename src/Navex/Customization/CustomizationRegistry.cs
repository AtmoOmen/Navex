using System.Reflection;
using Dalamud.Plugin.Services;
using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Game.Scene;

namespace Navex.Customization;

public sealed class CustomizationRegistry : INavmeshCustomizationSource
{
    private readonly Dictionary<uint, NavmeshCustomization> perTerritory = new();
    private readonly List<SceneNavmeshCustomization>        perScene;

    public NavmeshCustomization Default { get; } = new();

    public CustomizationRegistry
    (
        IEnumerable<NavmeshCustomization> customizations,
        IPluginLog                        log
    )
    {
        var sceneTypes     = new List<Type>();
        var sceneInstances = new Dictionary<Type, SceneNavmeshCustomization>();

        foreach (var instance in customizations
                                 .OrderBy
                                 (c => c.GetType().Namespace?.Contains(".Generated", StringComparison.Ordinal) == true ?
                                           1 :
                                           0
                                 )
                                 .ThenBy(c => c.GetType().FullName ?? c.GetType().Name, StringComparer.Ordinal))
        {
            var type = instance.GetType();

            if (instance is SceneNavmeshCustomization sceneCustomization)
            {
                sceneTypes.Add(type);
                sceneInstances.Add(type, sceneCustomization);
            }

            foreach (var attr in type.GetCustomAttributes<CustomizationTerritoryAttribute>())
            {
                if (!perTerritory.TryAdd(attr.TerritoryID, instance))
                    log.Warning($"忽略重复的 Territory 自定义: {type.FullName} -> {attr.TerritoryID}");
            }
        }

        perScene = OrderSceneCustomizations(sceneTypes, sceneInstances);
    }

    public bool TryGetForTerritory
    (
        uint                      territoryID,
        out NavmeshCustomization? customization
    ) =>
        perTerritory.TryGetValue(territoryID, out customization);

    public NavmeshCustomization GetForTerritory
    (
        uint territoryID
    ) =>
        perTerritory.GetValueOrDefault(territoryID, Default);

    public NavmeshCustomization ResolveForScene
    (
        SceneDefinition       scene,
        NavmeshCustomization? territoryOverride = null
    )
    {
        List<NavmeshCustomization> matches = [Default];

        foreach (var customization in perScene)
        {
            if (customization.Matches(scene))
                matches.Add(customization);
        }

        if (territoryOverride != null)
            matches.Add(territoryOverride);
        else if (perTerritory.TryGetValue(scene.TerritoryID, out var territoryCustomization))
            matches.Add(territoryCustomization);

        return matches.Count == 1 ?
                   matches[0] :
                   new CompositeNavmeshCustomization(matches);
    }

    private static List<SceneNavmeshCustomization> OrderSceneCustomizations
    (
        List<Type>                                  sceneTypes,
        Dictionary<Type, SceneNavmeshCustomization> sceneInstances
    )
    {
        var sceneTypeSet   = sceneTypes.ToHashSet();
        var outgoing       = sceneTypes.ToDictionary(static t => t, static _ => new HashSet<Type>());
        var incomingCounts = sceneTypes.ToDictionary(static t => t, static _ => 0);

        foreach (var sceneType in sceneTypes)
        {
            foreach (var attr in sceneType.GetCustomAttributes<CustomizationScenePriorityAboveAttribute>())
            {
                if (!typeof(SceneNavmeshCustomization).IsAssignableFrom(attr.LowerPriorityType))
                    throw new InvalidOperationException($"{sceneType.FullName} 指定了无效的 Scene 自定义优先级目标: {attr.LowerPriorityType.FullName}");

                if (!sceneTypeSet.Contains(attr.LowerPriorityType))
                    continue;

                if (attr.LowerPriorityType == sceneType)
                    throw new InvalidOperationException($"{sceneType.FullName} 不能将自己声明为更低优先级");

                if (outgoing[attr.LowerPriorityType].Add(sceneType))
                    incomingCounts[sceneType]++;
            }
        }

        var ready = new PriorityQueue<Type, string>();
        foreach (var sceneType in sceneTypes.Where(t => incomingCounts[t] == 0))
            ready.Enqueue(sceneType, sceneType.FullName ?? sceneType.Name);

        List<SceneNavmeshCustomization> ordered = [];

        while (ready.Count > 0)
        {
            var current = ready.Dequeue();
            ordered.Add(sceneInstances[current]);

            foreach (var next in outgoing[current])
            {
                incomingCounts[next]--;
                if (incomingCounts[next] == 0)
                    ready.Enqueue(next, next.FullName ?? next.Name);
            }
        }

        if (ordered.Count != sceneTypes.Count)
        {
            var blocked = sceneTypes.Where(t => incomingCounts[t] > 0).Select(t => t.FullName ?? t.Name).OrderBy(static n => n, StringComparer.Ordinal).ToArray();
            throw new InvalidOperationException($"Scene 自定义优先级存在循环依赖: {string.Join(" -> ", blocked)}");
        }

        return ordered;
    }
}
