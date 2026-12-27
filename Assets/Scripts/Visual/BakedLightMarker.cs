using UnityEngine;

/// <summary>
/// Runtime marker for a light whose contribution was baked by the Editor.
/// Unity 6 exposes Light.lightmapBakeType only to Editor scripts, so runtime
/// lighting systems use this component instead of reading that property in Play Mode.
/// </summary>
[DisallowMultipleComponent]
public sealed class BakedLightMarker : MonoBehaviour
{
    public static bool IsBaked(Light light)
    {
        return light != null && light.GetComponent<BakedLightMarker>() != null;
    }
}
