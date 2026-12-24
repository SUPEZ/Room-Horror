using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Threads between the nodes of the upgrade tree and the glow under them, one mesh for the whole tree.
/// The shader moves them, so the mesh is built again only when a state changes.
/// </summary>
[AddComponentMenu("Room Horror/UI/Upgrade Links")]
[RequireComponent(typeof(CanvasRenderer))]
public sealed class UpgradeLinks : MaskableGraphic
{
    // Half of the strip a thread may use, sparks fly beside it.
    private const float HalfWidth = 20f;

    // What the shader draws in a quad.
    private const float ClosedThread = 0f, OpenThread = 1f, LearntThread = 2f, CalmGlow = 3f, PulsingGlow = 4f;

    [SerializeField] private Sprite _glow;

    private readonly List<(Vector2 from, Vector2 to, float kind)> _threads = new List<(Vector2, Vector2, float)>();
    private readonly List<(Vector2 place, float size, float kind)> _glows = new List<(Vector2, float, float)>();

    public override Texture mainTexture => _glow ? _glow.texture : base.mainTexture;

    public void Clear()
    {
        _threads.Clear();
        _glows.Clear();
        SetVerticesDirty();
    }

    /// <param name="state">Of the node the thread leads to.</param>
    public void AddThread(Vector2 from, Vector2 to, UpgradeState state) =>
        _threads.Add((from, to, state == UpgradeState.Learnt ? LearntThread : state == UpgradeState.Closed ? ClosedThread : OpenThread));

    public void AddGlow(Vector2 place, float size, bool pulsing) => _glows.Add((place, size, pulsing ? PulsingGlow : CalmGlow));

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        foreach (var (from, to, kind) in _threads)
        {
            Vector2 along = (to - from).normalized * HalfWidth, across = Vector2.Perpendicular(along);
            var ends = new Vector4(from.x, from.y, to.x, to.y);
            AddQuad(mesh, from - across, from + across, to + across, to - across, point => new Vector4(point.x, point.y, kind), ends);
        }

        if (!_glow) return;
        Vector4 uv = UnityEngine.Sprites.DataUtility.GetOuterUV(_glow);
        foreach (var (place, size, kind) in _glows)
        {
            Vector2 half = Vector2.one * size / 2f, side = new Vector2(half.x, -half.y);
            AddQuad(mesh, place - half, place - side, place + half, place + side,
                point => new Vector4(point.x < place.x ? uv.x : uv.z, point.y < place.y ? uv.y : uv.w, kind), default);
        }
    }

    private void AddQuad(VertexHelper mesh, Vector2 a, Vector2 b, Vector2 c, Vector2 d, System.Func<Vector2, Vector4> uv, Vector4 ends)
    {
        int first = mesh.currentVertCount;
        foreach (Vector2 point in new[] { a, b, c, d }) mesh.AddVert(point, color, uv(point), ends, Vector3.back, Vector4.zero);
        mesh.AddTriangle(first, first + 1, first + 2);
        mesh.AddTriangle(first + 2, first + 3, first);
    }
}
