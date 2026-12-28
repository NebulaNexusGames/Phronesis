using UnityEngine;

/// <summary>
/// Runtime marker for a light whose contribution was baked by the Editor.
/// Light.lightmapBakeType is Editor-only, but Light.bakingOutput is serialized
/// runtime data. Use both so lights baked directly in the Inspector are also
/// recognized without requiring a marker component.
/// </summary>
[DisallowMultipleComponent]
public sealed class BakedLightMarker : MonoBehaviour
{
    public static bool IsBaked(Light light)
    {
        if (light == null) return false;
        if (light.GetComponent<BakedLightMarker>() != null) return true;

        LightBakingOutput output = light.bakingOutput;
        // Mixed lights still have a realtime direct contribution. Only skip
        // runtime writes for a fully baked light with an actual bake result.
        return output.isBaked && output.lightmapBakeType == LightmapBakeType.Baked;
    }
}
