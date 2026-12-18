using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Customization.Extensions;
using Navex.Game.Scene;

namespace Navex.Customization.Implementations.Territory.Overworld;

[CustomizationTerritory(1191)]
internal class Z1191遗产之地 : NavmeshCustomization
{
    public override int Version => 1;

    public override void CustomizeScene
    (
        SceneExtractor scene
    )
    {
        if (scene.Meshes.TryGetValue("bg/ex5/01_xkt_x6/fld/x6f2/collision/x6f2_d1_grk1c.pcb", out var mesh0))
        {
            // 地图左下角FATE小石头加高1
            if (mesh0.ResolveInstance(0x99943900000000ul, 9) is { } instance0)
            {
                mesh0.UpdateInstanceTransform
                (
                    instance0,
                    new()
                    {
                        Row0 = new(-0.8939932f, -7.815536E-08f, 0.29047602f),
                        Row1 = new(-4.1655397E-07f, 3.64f, -3.0264414E-07f),
                        Row2 = new(-0.29047602f, -1.0757164E-07f, -0.8939932f),
                        Row3 = new(-610.4479f, -14.00001f, 673.8964f)
                    }
                );
            }

            // 地图左下角FATE小石头加高3
            if (mesh0.ResolveInstance(0x9E809700000000ul, 41) is { } instance1)
            {
                mesh0.UpdateInstanceTransform
                (
                    instance1,
                    new()
                    {
                        Row0 = new(1f, 0f, 0f),
                        Row1 = new(0f, 3.9f, 0f),
                        Row2 = new(0f, 0f, 1f),
                        Row3 = new(-577.0337f, -13.89243f, 674.726f)
                    }
                );
            }

            if (mesh0.ResolveInstance(0x9F079300000000ul, 114) is { } instance2)
            {
                mesh0.UpdateInstanceTransform
                (
                    instance2,
                    new()
                    {
                        Row0 = new(0.9969984f, 0.077421784f, 0f),
                        Row1 = new(-0.27097633f, 3.4894946f, 0f),
                        Row2 = new(0f, 0f, 1f),
                        Row3 = new(-458.461f, -10.9592f, 511.9943f)
                    }
                );
            }
        }

        if (scene.Meshes.TryGetValue("bg/ex5/01_xkt_x6/fld/x6f2/collision/x6f2_d1_grk2b.pcb", out var mesh1))
        {
            // 地图左下角FATE小石头加高2
            if (mesh1.ResolveInstance(0x99AF3700000000ul, 4) is { } instance0)
            {
                mesh1.UpdateInstanceTransform
                (
                    instance0,
                    new()
                    {
                        Row0 = new(0.99465585f, 0f, -0.1753846f),
                        Row1 = new(0f, 2.51f, 0f),
                        Row2 = new(0.1753846f, 0f, 0.99465585f),
                        Row3 = new(-576.5275f, -14.00001f, 671.7339f)
                    }
                );
            }
        }

        if (scene.Meshes.TryGetValue("bg/ex5/01_xkt_x6/fld/x6f2/collision/x6f2_d0_gr2m2.pcb", out var mesh2))
        {
            // 蛇FATE加高墙
            if (mesh2.ResolveInstance(0x99B66100000000ul, 2) is { } instance0)
            {
                mesh2.UpdateInstanceTransform
                (
                    instance0,
                    new()
                    {
                        Row0 = new(-0.14698899f, 2.2f, -0.9891381f),
                        Row1 = new(-1.6142769E-09f, 2.1f, -2.184532E-08f),
                        Row2 = new(0.9891381f, 0.20000002f, -0.14698899f),
                        Row3 = new(-459.8482f, -6.892f, 511.1482f)
                    }
                );
            }
        }
    }
}
