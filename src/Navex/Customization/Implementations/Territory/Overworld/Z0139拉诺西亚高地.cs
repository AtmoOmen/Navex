using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Customization.Extensions;
using Navex.Game.Scene;
using Navex.Core.Build.Enums;
using AABB = Navex.Core.Geometry.AABB;

namespace Navex.Customization.Implementations.Territory.Overworld;

[CustomizationTerritory(139)]
internal class Z0139拉诺西亚高地 : NavmeshCustomization
{
    public override int Version => 4;

    public override void CustomizeScene
    (
        SceneExtractor scene
    )
    {
        if (scene.Meshes.TryGetValue("<box>", out var mesh0))
        {
            if (mesh0.ResolveInstance(0x39F8F400000000ul, 45) is { } instance0)
            {
                mesh0.UpdateInstanceTransform
                (
                    instance0,
                    new()
                    {
                        Row0 = new(1.2109348f, 0f, -0.57903975f),
                        Row1 = new(0f, 3.678f, 0f),
                        Row2 = new(0.08150698f, 0f, 0.17045398f),
                        Row3 = new(406.5698f, 8.528983f, 22.765104f)
                    }
                );
            }

            if (mesh0.ResolveInstance(0x39F8F500000000ul, 46) is { } instance1)
            {
                mesh0.UpdateInstanceTransform
                (
                    instance1,
                    new()
                    {
                        Row0 = new(1.2109348f, 0f, -0.57903975f),
                        Row1 = new(0f, 3.778f, 0f),
                        Row2 = new(0.08150698f, 0f, 0.17045398f),
                        Row3 = new(409.1308f, 8.4353895f, 21.540106f)
                    }
                );
            }

            if (mesh0.ResolveInstance(0x39F8F600000000ul, 47) is { } instance2)
            {
                mesh0.UpdateInstanceTransform
                (
                    instance2,
                    new()
                    {
                        Row0 = new(1.0185566f, 0f, -0.87418103f),
                        Row1 = new(0f, 4.378f, 0f),
                        Row2 = new(0.123051755f, 0f, 0.14337438f),
                        Row3 = new(415.60382f, 8.512573f, 17.035158f)
                    }
                );
            }

            if (mesh0.ResolveInstance(0x39F8F700000000ul, 48) is { } instance3)
            {
                mesh0.UpdateInstanceTransform
                (
                    instance3,
                    new()
                    {
                        Row0 = new(1.2012515f, 0f, -0.5988695f),
                        Row1 = new(0f, 4.378f, 0f),
                        Row2 = new(0.08429826f, 0f, 0.16909096f),
                        Row3 = new(417.8848f, 8.528983f, 15.425109f)
                    }
                );
            }

            if (mesh0.ResolveInstance(0x39F95800000000ul, 83) is { } instance4)
            {
                mesh0.UpdateInstanceTransform
                (
                    instance4,
                    new()
                    {
                        Row0 = new(3.0521717f, 0f, -4.080866f),
                        Row1 = new(0f, 3.078f, 0f),
                        Row2 = new(0.15091036f, 0f, 0.11286924f),
                        Row3 = new(399.99274f, 8.529965f, 28.993406f)
                    }
                );
            }

            if (mesh0.ResolveInstance(0x39F95900000000ul, 84) is { } instance5)
            {
                mesh0.UpdateInstanceTransform
                (
                    instance5,
                    new()
                    {
                        Row0 = new(1.804044f, 0f, -1.725368f),
                        Row1 = new(0f, 3.778f, 0f),
                        Row2 = new(0.13025147f, 0f, 0.13619088f),
                        Row3 = new(403.3705f, 8.528974f, 25.155504f)
                    }
                );
            }

            if (mesh0.ResolveInstance(0x39F95A00000000ul, 85) is { } instance6)
            {
                mesh0.UpdateInstanceTransform
                (
                    instance6,
                    new()
                    {
                        Row0 = new(2.0044036f, 0f, -1.4878964f),
                        Row1 = new(0f, 3.878f, 0f),
                        Row2 = new(0.11232427f, 0f, 0.15131642f),
                        Row3 = new(412.47958f, 8.433727f, 19.522573f)
                    }
                );
            }

            if (mesh0.ResolveInstance(0x39F95B00000000ul, 86) is { } instance7)
            {
                mesh0.UpdateInstanceTransform
                (
                    instance7,
                    new()
                    {
                        Row0 = new(2.3867178f, 0f, -0.73146963f),
                        Row1 = new(0f, 4.178f, 0f),
                        Row2 = new(0.055220105f, 0f, 0.18017808f),
                        Row3 = new(421.58566f, 8.528974f, 14.065789f)
                    }
                );
            }
        }

        scene.InsertAABoxCollider
        (
            new AABB
            {
                Min = new(401.63702f, 0.65079784f, 82.471825f),
                Max = new(402.63702f, 7.2507973f, 83.471825f)
            },
            PrimitiveFlags.ForceUnwalkable
        );
        scene.InsertAABoxCollider
        (
            new AABB
            {
                Min = new(403.7864f, 1.1228976f, 77.04017f),
                Max = new(404.7864f, 6.922898f, 78.04017f)
            },
            PrimitiveFlags.ForceUnwalkable
        );
        scene.InsertAABoxCollider
        (
            new AABB
            {
                Min = new(638.71655f, -3.6505f, 158.40239f),
                Max = new(647.1455f, -0.3935001f, 168.17238f)
            },
            PrimitiveFlags.ForceUnwalkable
        );
        scene.InsertAABoxCollider
        (
            new AABB
            {
                Min = new(615.9527f, -3.6504998f, 156.4376f),
                Max = new(622.0457f, -0.5095f, 161.0796f)
            },
            PrimitiveFlags.ForceUnwalkable
        );
    }

    public override void CustomizeOffMeshConnections
    (
        OffMeshConnectionBuilder builder
    )
    {
        builder.AddOffMeshConnection(new(389.47458f, 8.413181f, 36.191235f),   new(381.6874f, -3.1000004f, 26.508116f));
        builder.AddOffMeshConnection(new(652.77734f, -3.0527687f, 152.7778f),  new(658.2084f, -3.052744f, 153.20773f),   bidirectional: true);
        builder.AddOffMeshConnection(new(588.88586f, -3.0527709f, 152.8568f),  new(597.9923f, -3.002748f, 152.76297f),   bidirectional: true);
        builder.AddOffMeshConnection(new(616.8017f, -3.0527658f, 152.84084f),  new(625.735f, -3.052744f, 152.95517f),    bidirectional: true);
        builder.AddOffMeshConnection(new(602.55554f, -3.052746f, 153.16356f),  new(607.32764f, -3.0999994f, 152.94571f), bidirectional: true);
        builder.AddOffMeshConnection(new(610.01025f, -3.0640388f, 152.81105f), new(613.78125f, -3.0527718f, 152.88957f), bidirectional: true);
        builder.AddOffMeshConnection(new(619.02246f, -3.0527675f, 154.02652f), new(622.58417f, -3.0527458f, 154.46297f), bidirectional: true);
    }
}
