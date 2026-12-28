using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Fixes the authored night lighting at runtime:
/// - unlit surfaces no longer get ambient fill or skybox reflections, so a place
///   without a nearby light is actually unreadable;
/// - the camera far plane covers the whole map, so the distant authored scenery
///   is not clipped away;
/// - map point/spot shadows are disabled, because the map contains many hard
///   shadow-casting lights and URP's small additional-light shadow atlas turns
///   them into blocky, crawling artefacts on the huge walls. Neon stays intact.
///   Building and castle lights are the exception: they must cast shadows or
///   they light the entire district through their own walls.
/// The authored skybox is kept, and no material, mesh or light asset is rewritten.
/// </summary>
[DisallowMultipleComponent]
public sealed class DarknessLightingFix : MonoBehaviour
{
    [Tooltip("Дальняя плоскость камеры. Карта уходит дальше authored 500.")]
    [SerializeField] private float minimumFarClip = 4000f;

    [Tooltip("Выключать тени у обычных point/spot ламп карты.")]
    [SerializeField] private bool disableMapLightShadows = true;

    [Tooltip("Как часто перепроверять лампы (сек). Свет в основном авторский, частый скан не нужен.")]
    [SerializeField] private float lightScanInterval = 5f;

    private float refreshTimer;

    private void Start()
    {
        Apply();
    }

    private void Update()
    {
        refreshTimer -= Time.deltaTime;
        if (refreshTimer > 0f) return;
        refreshTimer = Mathf.Max(1f, lightScanInterval);
        Apply();
    }

    private void Apply()
    {
        ApplyEnvironment();

        Camera cam = Camera.main;
        if (cam != null && cam.farClipPlane < minimumFarClip)
            cam.farClipPlane = minimumFarClip;

        ApplyLightShadows();
    }

    private static void ApplyEnvironment()
    {
        // These values are enforced periodically because another visual system
        // may change them. Avoid rewriting an unchanged value: URP can treat
        // render-setting writes as work even when the resulting value is equal.
        if (RenderSettings.ambientMode != AmbientMode.Flat)
            RenderSettings.ambientMode = AmbientMode.Flat;
        if (RenderSettings.ambientLight != Color.black)
            RenderSettings.ambientLight = Color.black;
        if (RenderSettings.ambientIntensity != 0f)
            RenderSettings.ambientIntensity = 0f;

        // Smooth authored materials (smoothness 0.5..1) otherwise mirror the
        // blue skybox and stay clearly visible in completely unlit rooms.
        // Precomputed reflection probes are part of the baked lighting result.
        // Keep their authored contribution instead of erasing it every scan.
        if (RenderSettings.reflectionIntensity != 0f &&
            (!ReflectionProbeUpdater.LightOnlyReflectionsEnabled ||
             !ReflectionProbeUpdater.HasPrecomputedReflectionProbes()))
            RenderSettings.reflectionIntensity = 0f;

        if (RenderSettings.fog) RenderSettings.fog = false;
        if (RenderSettings.haloStrength != 0f) RenderSettings.haloStrength = 0f;
        if (RenderSettings.flareStrength != 0f) RenderSettings.flareStrength = 0f;
    }

    private void ApplyLightShadows()
    {
        Light[] lights = Object.FindObjectsByType<Light>(
            FindObjectsInactive.Include);

        for (int i = 0; i < lights.Length; i++)
        {
            Light light = lights[i];
            if (light == null) continue;
            if (light.type != LightType.Point && light.type != LightType.Spot) continue;
            // Baked lights must keep their authored bake settings. Runtime
            // shadow writes invalidate the lighting data and add URP work.
            if (BakedLightMarker.IsBaked(light)) continue;
            if (IsUnder(light.transform, "NeonLighting")) continue;
            if (IsUnder(light.transform, "WeaponPreviewRig")) continue;

            // Interior lights sit inside real walls. Shadows are what stop them
            // from painting the whole neighbourhood (the yellow start area came
            // from the shop's lamp leaking through its floor). URP's additional
            // shadow atlas is small, so only these few lights cast shadows.
            if (IsInteriorLight(light.transform))
            {
                if (light.shadows != LightShadows.Hard)
                    light.shadows = LightShadows.Hard;
                if (light.shadowStrength != 0.95f)
                    light.shadowStrength = 0.95f;
                continue;
            }

            if (disableMapLightShadows && light.shadows != LightShadows.None)
                light.shadows = LightShadows.None;
        }
    }

    private static bool IsInteriorLight(Transform transform)
    {
        Transform root = transform;
        while (root.parent != null) root = root.parent;
        return root.name.StartsWith("Building") || root.name.StartsWith("Castle");
    }

    private static bool IsUnder(Transform transform, string rootName)
    {
        Transform t = transform;
        while (t != null)
        {
            if (t.name == rootName) return true;
            t = t.parent;
        }
        return false;
    }
}
