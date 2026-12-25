using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using Navex.Core.Extensions;
using Navex.Core.Geometry;
using Navex.Game;
using Navex.UI.Rendering;
using AABB = FFXIVClientStructs.FFXIV.Common.Component.BGCollision.Math.AABB;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

namespace Navex.UI.Debug.Common;

public unsafe class DebugDrawer : IDisposable
{
    public IPluginLog     Log           { get; }
    public GameWorldState WorldState    { get; }
    public RenderContext  RenderContext { get; init; } = new();
    public RenderTarget?  RenderTarget  { get; private set; }
    public EffectMesh?    EffectMesh    { get; init; }
    public EffectLine?    EffectLine    { get; init; }

    public Vector3   Origin;
    public Matrix4x4 View;
    public Matrix4x4 Proj;
    public Matrix4x4 ViewProj;
    public Vector4   NearPlane;
    public float     CameraAzimuth;  // facing north = 0, facing west = pi/4, facing south = +-pi/2, facing east = -pi/4
    public float     CameraAltitude; // facing horizontally = 0, facing down = pi/4, facing up = -pi/4
    public Vector2   ViewportSize;

    private readonly List<(Vector2 from, Vector2 to, uint col, int thickness)> viewportLines   = [];
    private readonly List<(Vector2 center, float radius, uint color)>          viewportCircles = [];
    private readonly List<(Vector2 pos, uint color, string text)>              viewportTexts   = [];

    private Vector2 viewportPos;
    private Vector4 frustumLeft;
    private Vector4 frustumRight;
    private Vector4 frustumBottom;
    private Vector4 frustumTop;
    private Vector4 frustumNear;
    private bool    meshSurfaceActive;

    public DebugDrawer
    (
        IPluginLog     log,
        GameWorldState worldState
    )
    {
        Log        = log;
        WorldState = worldState;

        try
        {
            EffectMesh = new(RenderContext, log);
            EffectLine = new(RenderContext, log);
        }
        catch (Exception ex)
        {
            log.Error($"渲染器设置失败；部分调试可视化将不可用：{ex}");
        }
    }

    public void Dispose()
    {
        EffectLine?.Dispose();
        EffectMesh?.Dispose();
        RenderTarget?.Dispose();
        RenderContext.Dispose();
        GC.SuppressFinalize(this);
    }

    public void StartFrame
    (
        bool prepareMeshSurface = true
    )
    {
        meshSurfaceActive = false;

        var controlCamera = CameraManager.Instance()->GetActiveCamera();
        var renderCamera = controlCamera != null ?
                               controlCamera->SceneCamera.RenderCamera :
                               null;

        if (renderCamera != null)
        {
            Origin   = renderCamera->Origin;
            View     = renderCamera->ViewMatrix;
            View.M44 = 1; // for whatever reason, game doesn't initialize it...
            Proj     = renderCamera->ProjectionMatrix;
            ViewProj = View * Proj;

            // note that game uses reverse-z by default, so we can't just get full plane equation by reading column 3 of vp matrix
            // so just calculate it manually: column 3 of view matrix is plane equation for a plane equation going through origin
            // proof:
            // plane equation p is such that p.dot(Q, 1) = 0 if Q lines on the plane => pw = -Q.dot(n); for view matrix, V43 is -origin.dot(forward)
            // plane equation for near plane has Q.dot(n) = O.dot(n) - near => pw = V43 + near
            NearPlane = new(View.M13, View.M23, View.M33, View.M43 + renderCamera->NearPlane);

            CameraAzimuth  = MathF.Atan2(View.M13, View.M33);
            CameraAltitude = MathF.Asin(View.M23);
            var device = Device.Instance();
            ViewportSize = new(device->Width, device->Height);

            frustumLeft   = new(ViewProj.M14 + ViewProj.M11, ViewProj.M24 + ViewProj.M21, ViewProj.M34 + ViewProj.M31, ViewProj.M44 + ViewProj.M41);
            frustumRight  = new(ViewProj.M14 - ViewProj.M11, ViewProj.M24 - ViewProj.M21, ViewProj.M34 - ViewProj.M31, ViewProj.M44 - ViewProj.M41);
            frustumBottom = new(ViewProj.M14 + ViewProj.M12, ViewProj.M24 + ViewProj.M22, ViewProj.M34 + ViewProj.M32, ViewProj.M44 + ViewProj.M42);
            frustumTop    = new(ViewProj.M14 - ViewProj.M12, ViewProj.M24 - ViewProj.M22, ViewProj.M34 - ViewProj.M32, ViewProj.M44 - ViewProj.M42);
            frustumNear   = -NearPlane;
        }

        viewportPos = ImGuiHelpers.MainViewport.Pos;

        if (!prepareMeshSurface  ||
            ViewportSize.X <= 0f ||
            ViewportSize.Y <= 0f)
            return;

        ClearDistanceClip();

        if (RenderTarget      == null ||
            RenderTarget.Size != ViewportSize)
        {
            RenderTarget?.Dispose();
            RenderTarget = new(RenderContext, (int)ViewportSize.X, (int)ViewportSize.Y);
        }

        RenderTarget.Bind(RenderContext);
        meshSurfaceActive = true;
    }

    public void SetDistanceClip
    (
        Vector3 center,
        float   maxHorizontalDistance,
        float   maxVerticalDistance
    )
    {
        var maxHorizontalDistSq = maxHorizontalDistance * maxHorizontalDistance;

        EffectMesh?.UpdateConstants
        (
            RenderContext,
            new()
            {
                ViewProj                = ViewProj,
                CameraPos               = Origin,
                LightingWorldYThreshold = 55.Degrees().Cos(),
                ClipCenter              = center,
                ClipMaxHorizontalDistSq = maxHorizontalDistSq,
                ClipMaxVerticalDist     = maxVerticalDistance
            }
        );

        EffectLine?.UpdateConstants
        (
            RenderContext,
            new()
            {
                ViewProj                = ViewProj,
                CameraPos               = Origin,
                ClipCenter              = center,
                ClipMaxHorizontalDistSq = maxHorizontalDistSq,
                ClipMaxVerticalDist     = maxVerticalDistance
            }
        );
    }

    public void ClearDistanceClip()
    {
        EffectMesh?.UpdateConstants
        (
            RenderContext,
            new()
            {
                ViewProj                = ViewProj,
                CameraPos               = Origin,
                LightingWorldYThreshold = 55.Degrees().Cos()
            }
        );

        EffectLine?.UpdateConstants
        (
            RenderContext,
            new()
            {
                ViewProj  = ViewProj,
                CameraPos = Origin
            }
        );
    }

    public bool IsBoundsVisible
    (
        Vector3 min,
        Vector3 max
    ) =>
        IsBoundsOnPositiveSide(frustumNear,   min, max) &&
        IsBoundsOnPositiveSide(frustumLeft,   min, max) &&
        IsBoundsOnPositiveSide(frustumRight,  min, max) &&
        IsBoundsOnPositiveSide(frustumBottom, min, max) &&
        IsBoundsOnPositiveSide(frustumTop,    min, max);

    public void EndFrame()
    {
        var hasOverlay = meshSurfaceActive         ||
                         viewportLines.Count   > 0 ||
                         viewportCircles.Count > 0 ||
                         viewportTexts.Count   > 0;

        if (!hasOverlay)
            return;

        var dl = ImGui.GetForegroundDrawList();

        if (meshSurfaceActive)
        {
            RenderContext.Execute();

            if (RenderTarget != null)
                dl.AddImage(RenderTarget.ImguiHandle, viewportPos, viewportPos + new Vector2(RenderTarget.Size.X, RenderTarget.Size.Y));

            meshSurfaceActive = false;
        }

        foreach (var l in viewportLines)
            dl.AddLine(l.from, l.to, l.col, l.thickness);

        foreach (var c in viewportCircles)
            dl.AddCircleFilled(c.center, c.radius, c.color);

        foreach (var t in viewportTexts)
            dl.AddText(t.pos, t.color, t.text);

        viewportLines.Clear();
        viewportCircles.Clear();
        viewportTexts.Clear();
    }

    public void DrawWorldLine
    (
        Vector3 start,
        Vector3 end,
        uint    color,
        int     thickness = 1
    )
    {
        if (!ClipLineToNearPlane(ref start, ref end))
            return;

        var screenStart = WorldToScreen(start);
        var screenEnd   = WorldToScreen(end);
        var vpMax       = viewportPos + ViewportSize;

        if ((screenStart.X < viewportPos.X && screenEnd.X < viewportPos.X) ||
            (screenStart.X > vpMax.X       && screenEnd.X > vpMax.X)       ||
            (screenStart.Y < viewportPos.Y && screenEnd.Y < viewportPos.Y) ||
            (screenStart.Y > vpMax.Y       && screenEnd.Y > vpMax.Y))
            return;

        viewportLines.Add((screenStart, screenEnd, color, thickness));
    }

    public void DrawWorldPolygon
    (
        IEnumerable<Vector3> points,
        uint                 color,
        int                  thickness = 1
    )
    {
        foreach (var (a, b) in AdjacentPairs(points))
            DrawWorldLine(a, b, color, thickness);
    }

    public void DrawWorldAabb
    (
        Vector3 origin,
        Vector3 halfSize,
        uint    color,
        int     thickness = 1
    )
    {
        var min = origin - halfSize;
        var max = origin + halfSize;
        var aaa = new Vector3(min.X, min.Y, min.Z);
        var aab = new Vector3(min.X, min.Y, max.Z);
        var aba = new Vector3(min.X, max.Y, min.Z);
        var abb = new Vector3(min.X, max.Y, max.Z);
        var baa = new Vector3(max.X, min.Y, min.Z);
        var bab = new Vector3(max.X, min.Y, max.Z);
        var bba = new Vector3(max.X, max.Y, min.Z);
        var bbb = new Vector3(max.X, max.Y, max.Z);
        DrawWorldLine(aaa, aab, color, thickness);
        DrawWorldLine(aab, bab, color, thickness);
        DrawWorldLine(bab, baa, color, thickness);
        DrawWorldLine(baa, aaa, color, thickness);
        DrawWorldLine(aba, abb, color, thickness);
        DrawWorldLine(abb, bbb, color, thickness);
        DrawWorldLine(bbb, bba, color, thickness);
        DrawWorldLine(bba, aba, color, thickness);
        DrawWorldLine(aaa, aba, color, thickness);
        DrawWorldLine(aab, abb, color, thickness);
        DrawWorldLine(baa, bba, color, thickness);
        DrawWorldLine(bab, bbb, color, thickness);
    }

    public void DrawWorldAabb
    (
        AABB aabb,
        uint color,
        int  thickness = 1
    ) => DrawWorldAabb
        ((aabb.Min + aabb.Max) * 0.5f, (aabb.Max - aabb.Min) * 0.5f, color, thickness);

    public void DrawWorldCylinder
    (
        Vector3 origin,
        Vector3 halfSize,
        uint    color,
        int     thickness = 1
    )
    {
        var radius      = MathF.Max(MathF.Max(MathF.Abs(halfSize.X), MathF.Abs(halfSize.Z)), 0.01f);
        var numSegments = Math.Max(24, CalculateCircleSegments(radius, 360.Degrees(), 0.08f));
        var prevBottom  = origin + new Vector3(halfSize.X, -halfSize.Y, 0);
        var prevMid     = origin + new Vector3(halfSize.X, 0,           0);
        var prevTop = origin +
                      halfSize with
                      {
                          Z = 0
                      };

        for (var i = 1; i <= numSegments; ++i)
        {
            var dir    = (i * 360.0f / numSegments).Degrees().ToDirection();
            var bottom = origin + new Vector3(dir.X * halfSize.X, -halfSize.Y, dir.Y * halfSize.Z);
            var mid    = origin + new Vector3(dir.X * halfSize.X, 0,           dir.Y * halfSize.Z);
            var top    = origin + new Vector3(dir.X * halfSize.X, halfSize.Y,  dir.Y * halfSize.Z);
            DrawWorldLine(prevBottom, bottom, color, thickness);
            DrawWorldLine(prevMid,    mid,    color, thickness);
            DrawWorldLine(prevTop,    top,    color, thickness);
            DrawWorldLine(bottom,     top,    color, thickness);
            prevBottom = bottom;
            prevMid    = mid;
            prevTop    = top;
        }
    }

    public void DrawWorldCylinder
    (
        AABB aabb,
        uint color,
        int  thickness = 1
    ) => DrawWorldCylinder
        ((aabb.Min + aabb.Max) * 0.5f, (aabb.Max - aabb.Min) * 0.5f, color, thickness);

    public void DrawWorldSphere
    (
        Vector3 center,
        float   radius,
        uint    color,
        int     thickness = 1
    )
    {
        var numSegments = CalculateCircleSegments(radius, 360.Degrees(), 0.1f);
        var prev1       = center + new Vector3(0,      0,      radius);
        var prev2       = center + new Vector3(0,      radius, 0);
        var prev3       = center + new Vector3(radius, 0,      0);

        for (var i = 1; i <= numSegments; ++i)
        {
            var dir   = (i * 360.0f      / numSegments).Degrees().ToDirection();
            var curr1 = center + (radius * new Vector3(dir.X, 0,     dir.Y));
            var curr2 = center + (radius * new Vector3(0,     dir.Y, dir.X));
            var curr3 = center + (radius * new Vector3(dir.Y, dir.X, 0));
            DrawWorldLine(curr1, prev1, color, thickness);
            DrawWorldLine(curr2, prev2, color, thickness);
            DrawWorldLine(curr3, prev3, color, thickness);
            prev1 = curr1;
            prev2 = curr2;
            prev3 = curr3;
        }
    }

    public void DrawWorldTriangle
    (
        Vector3 v1,
        Vector3 v2,
        Vector3 v3,
        uint    color,
        int     thickness = 1
    )
    {
        DrawWorldLine(v1, v2, color, thickness);
        DrawWorldLine(v2, v3, color, thickness);
        DrawWorldLine(v3, v1, color, thickness);
    }

    public void DrawWorldPoint
    (
        Vector3 p,
        float   radius,
        uint    color,
        int     thickness = 1
    )
    {
        if (Vector4.Dot(new(p, 1), NearPlane) >= 0)
            return;

        var ps = WorldToScreen(p);
        foreach (var (from, to) in AdjacentPairs(SampleCircle(ps, radius, 1)))
            viewportLines.Add((from, to, color, thickness));
    }

    public void DrawWorldPointFilled
    (
        Vector3 p,
        float   radius,
        uint    color
    )
    {
        if (Vector4.Dot(new(p, 1), NearPlane) >= 0)
            return;
        viewportCircles.Add((WorldToScreen(p), radius, color));
    }

    public void DrawWorldText
    (
        Vector3 p,
        string  text,
        uint    color
    )
    {
        if (string.IsNullOrWhiteSpace(text) || Vector4.Dot(new(p, 1), NearPlane) >= 0)
            return;

        viewportTexts.Add((WorldToScreen(p), color, text));
    }

    public bool TryWorldToScreen
    (
        Vector3     p,
        out Vector2 screen
    )
    {
        if (Vector4.Dot(new(p, 1), NearPlane) >= 0)
        {
            screen = default;
            return false;
        }

        screen = WorldToScreen(p);
        return true;
    }

    // arrow with pointer at p coming from the direction of q
    public void DrawWorldArrowPoint
    (
        Vector3 p,
        Vector3 q,
        float   l,
        uint    color,
        int     thickness = 1
    )
    {
        if (Vector4.Dot(new(p, 1), NearPlane) >= 0)
            return;

        ClipLineToNearPlane(ref p, ref q);
        var ps = WorldToScreen(p);
        var qs = WorldToScreen(q);
        var d  = Vector2.Normalize(qs - ps) * l;
        var n  = new Vector2(-d.Y, d.X)     * 0.5f;
        viewportLines.Add((ps, ps     + d + n, color, thickness));
        viewportLines.Add((ps, ps + d - n, color, thickness));
    }

    public void DrawWorldArc
    (
        Vector3 a,
        Vector3 b,
        float   h,
        float   arrowA,
        float   arrowB,
        uint    color,
        int     thickness = 1
    )
    {
        var delta = b - a;
        var len   = delta.Length();
        h *= len;

        const int   NUM_POINTS = 8;
        const float U0         = 0.05f;
        const float DU         = (1.0f - (U0 * 2)) / NUM_POINTS;
        var         from       = Eval(a, delta, U0);

        if (arrowA > 1)
            DrawWorldArrowPoint(from, Eval(a, delta, 2 * U0), arrowA, color, thickness);

        for (var i = 1; i <= NUM_POINTS; ++i)
        {
            var to = Eval(a, delta, U0 + (i * DU));
            DrawWorldLine(from, to, color, thickness);
            from = to;
        }

        if (arrowB > 1)
            DrawWorldArrowPoint(from, Eval(a, delta, 1 - (2 * U0)), arrowB, color, thickness);

        return;

        Vector3 Eval
        (
            Vector3 start,
            Vector3 span,
            float   u
        )
        {
            var res   = start + (u * span);
            var coeff = (u         * 2) - 1;
            res.Y += h * (1             - (coeff * coeff));
            return res;
        }
    }

    private bool ClipLineToNearPlane
    (
        ref Vector3 a,
        ref Vector3 b
    )
    {
        var an = Vector4.Dot(new(a, 1), NearPlane);
        var bn = Vector4.Dot(new(b, 1), NearPlane);
        if (an >= 0 && bn >= 0)
            return false; // line fully behind near plane

        if (an > 0 || bn > 0)
        {
            var ab  = b - a;
            var abn = Vector3.Dot(ab, new(NearPlane.X, NearPlane.Y, NearPlane.Z));
            var t   = -an / abn;
            var p   = a + (t * ab);
            if (an > 0)
                a = p;
            else
                b = p;
        }

        return true;
    }

    private Vector2 WorldToScreen
    (
        Vector3 w
    )
    {
        var pp = Vector4.Transform(w, ViewProj);
        var iw = 1 / pp.W;
        return new Vector2(0.5f * ViewportSize.X * (1 + (pp.X * iw)), 0.5f * ViewportSize.Y * (1 - (pp.Y * iw))) + viewportPos;
    }

    private static bool IsBoundsOnPositiveSide
    (
        Vector4 plane,
        Vector3 min,
        Vector3 max
    )
    {
        var px = plane.X >= 0f ?
                     max.X :
                     min.X;
        var py = plane.Y >= 0f ?
                     max.Y :
                     min.Y;
        var pz = plane.Z >= 0f ?
                     max.Z :
                     min.Z;
        return (plane.X * px) + (plane.Y * py) + (plane.Z * pz) + plane.W >= 0f;
    }

    private static IEnumerable<(T, T)> AdjacentPairs<T>
    (
        IEnumerable<T> v
    ) where T : struct
    {
        using var en = v.GetEnumerator();
        if (!en.MoveNext())
            yield break;
        var first = en.Current;
        var from  = en.Current;

        while (en.MoveNext())
        {
            yield return (from, en.Current);
            from = en.Current;
        }

        yield return (from, first);
    }

    public static int CalculateCircleSegments
    (
        float radius,
        Angle angularLength,
        float maxError
    )
    {
        var tessAngle       = 2 * MathF.Acos(1 - MathF.Min(maxError / radius, 1));
        var tessNumSegments = (int)MathF.Ceiling(angularLength.Rad / tessAngle);
        tessNumSegments = (tessNumSegments + 1) & ~1;
        return Math.Clamp(tessNumSegments, 4, 512);
    }

    private static IEnumerable<Vector2> SampleCircle
    (
        Vector2 center,
        float   radius,
        float   maxError
    )
    {
        var numSegments = CalculateCircleSegments(radius, (2 * MathF.PI).Radians(), maxError);
        var angle       = (2 * MathF.PI / numSegments).Radians();
        for (var i = 0; i < numSegments; ++i)
            yield return center + (radius * (i * angle).ToDirection());
    }
}
