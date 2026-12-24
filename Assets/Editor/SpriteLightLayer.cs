using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;

/// <summary>
/// The light of the 2D sprites (WorldLook) shines on a rendering layer of its own. URP drops a layer that has no name in the
/// project settings and the light goes out without a word, so the name is given here whenever it is missing.
/// </summary>
[InitializeOnLoad]
internal static class SpriteLightLayer
{
    static SpriteLightLayer()
    {
        if ((RenderingLayerMask.GetDefinedRenderingLayersCombinedMaskValue() & WorldLook.SpriteLayer) == 0)
            RenderPipelineEditorUtility.TryAddRenderingLayerName("Sprites");
    }
}
