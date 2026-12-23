using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Visibility-driven lighting budget. Shadows are only cast by renderers that
/// intersect the active camera frustum, and point/spot lights whose influence
/// sphere is completely outside the view stop rendering and casting shadows.
/// The test follows Camera.main, which is also the free camera in photo mode,
/// so panning the photo camera immediately updates what is lit and shadowed.
///
/// The work is spread over frames (a chunk of renderers per tick) and all
/// timing uses unscaled time so it keeps running while the game is paused.
/// </summary>
public static class VisibilityCulling
{
    private const float TickInterval = 0.2f;
    private const float RendererScanInterval = 3f;
    private const float LightScanInterval = 2f;
    private const float Margin = 12f;
    private const int RendererChunk = 400;

    private sealed class RendererEntry
    {
        public Renderer Renderer;
        public ShadowCastingMode Original;
        public bool Hidden;
    }

    private sealed class LightEntry
    {
        public Light Light;
        public LightShadows OriginalShadows;
        public bool OriginalEnabled;
        public bool DisabledByUs;
        public bool ShadowsForcedOff;
    }

    private static readonly Plane[] Frustum = new Plane[6];
    private static readonly List<RendererEntry> Renderers = new List<RendererEntry>(2048);
    private static readonly List<LightEntry> Lights = new List<LightEntry>(64);
    private static readonly Dictionary<Renderer, RendererEntry> RendererLookup =
        new Dictionary<Renderer, RendererEntry>();
    private static readonly Dictionary<Light, LightEntry> LightLookup =
        new Dictionary<Light, LightEntry>();

    private static float nextTick;
    private static float nextRendererScan;
    private static float nextLightScan;
    private static int cursor;
    private static Camera cachedCamera;
    private static bool replayMode;

    public static void SetReplayMode(bool active)
    {
        replayMode = active;
        if (active) RestoreAll();
        nextTick = 0f;
        nextRendererScan = 0f;
        nextLightScan = 0f;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Renderers.Clear();
        Lights.Clear();
        RendererLookup.Clear();
        LightLookup.Clear();
        nextTick = 0f;
        nextRendererScan = 0f;
        nextLightScan = 0f;
        cursor = 0;
        cachedCamera = null;
        replayMode = false;
        for (int i = 0; i < Frustum.Length; i++) Frustum[i] = new Plane();
    }

    public static void Tick()
    {
        if (ReplayManager.IsPlaying)
        {
            if (!replayMode) SetReplayMode(true);
            return;
        }
        if (replayMode) SetReplayMode(false);

        float now = Time.unscaledTime;
        if (now < nextTick) return;
        // Photo mode pauses the world; update every frame while the free
        // camera moves, otherwise a few times per second.
        nextTick = now + (Time.timeScale <= 0.001f ? 0f : TickInterval);

        Camera camera = ResolveCamera();
        if (camera == null)
        {
            RestoreAll();
            return;
        }

        GeometryUtility.CalculateFrustumPlanes(camera, Frustum);
        for (int i = 0; i < Frustum.Length; i++)
        {
            Plane plane = Frustum[i];
            plane.distance += Margin;
            Frustum[i] = plane;
        }

        if (now >= nextRendererScan)
        {
            nextRendererScan = now + RendererScanInterval;
            ScanRenderers();
        }
        if (now >= nextLightScan)
        {
            nextLightScan = now + LightScanInterval;
            ScanLights();
        }

        UpdateLights();
        UpdateRendererChunk();
    }

    private static Camera ResolveCamera()
    {
        Camera camera = Camera.main;
        if (camera != null && camera.isActiveAndEnabled)
        {
            cachedCamera = camera;
            return camera;
        }

        if (cachedCamera != null && cachedCamera.isActiveAndEnabled) return cachedCamera;

        Camera[] cameras = Camera.allCameras;
        cachedCamera = cameras.Length > 0 ? cameras[0] : null;
        return cachedCamera;
    }

    private static void ScanRenderers()
    {
        // Drop destroyed renderers.
        for (int i = Renderers.Count - 1; i >= 0; i--)
        {
            RendererEntry entry = Renderers[i];
            if (entry.Renderer != null) continue;
            RendererLookup.Remove(entry.Renderer);
            Renderers.RemoveAt(i);
        }

        Renderer[] found = Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude);
        for (int i = 0; i < found.Length; i++)
        {
            Renderer renderer = found[i];
            if (renderer == null) continue;
            if (RendererLookup.ContainsKey(renderer)) continue;
            // Renderers authored without shadows stay untouched.
            if (renderer.shadowCastingMode == ShadowCastingMode.Off) continue;
            if (IsExcluded(renderer.transform)) continue;

            RendererEntry entry = new RendererEntry
            {
                Renderer = renderer,
                Original = renderer.shadowCastingMode,
                Hidden = false
            };
            Renderers.Add(entry);
            RendererLookup.Add(renderer, entry);
        }
        if (cursor >= Renderers.Count) cursor = 0;
    }

    private static void UpdateRendererChunk()
    {
        int count = Renderers.Count;
        if (count == 0) return;

        int end = Mathf.Min(cursor + RendererChunk, count);
        for (int i = cursor; i < end; i++)
        {
            RendererEntry entry = Renderers[i];
            Renderer renderer = entry.Renderer;
            if (renderer == null) continue;
            if (!renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;

            bool visible = GeometryUtility.TestPlanesAABB(Frustum, renderer.bounds);
            if (visible == !entry.Hidden) continue;

            entry.Hidden = !visible;
            renderer.shadowCastingMode = visible ? entry.Original : ShadowCastingMode.Off;
        }
        cursor = end >= count ? 0 : end;
    }

    private static void ScanLights()
    {
        for (int i = Lights.Count - 1; i >= 0; i--)
        {
            LightEntry entry = Lights[i];
            if (entry.Light != null) continue;
            LightLookup.Remove(entry.Light);
            Lights.RemoveAt(i);
        }

        Light[] found = Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude);
        for (int i = 0; i < found.Length; i++)
        {
            Light light = found[i];
            if (light == null) continue;
            if (light.type != LightType.Point && light.type != LightType.Spot) continue;
            if (LightLookup.ContainsKey(light)) continue;
            if (IsExcluded(light.transform)) continue;

            LightEntry entry = new LightEntry
            {
                Light = light,
                OriginalShadows = light.shadows,
                OriginalEnabled = light.enabled,
                DisabledByUs = false,
                ShadowsForcedOff = false
            };
            Lights.Add(entry);
            LightLookup.Add(light, entry);
        }
    }

    private static void UpdateLights()
    {
        for (int i = 0; i < Lights.Count; i++)
        {
            LightEntry entry = Lights[i];
            Light light = entry.Light;
            if (light == null) continue;
            if (!light.gameObject.activeInHierarchy) continue;

            // The whole influence sphere is tested, not just the light's
            // position: a nearby big-range lamp must stay on while it lights
            // something that is still in view.
            Bounds influence = new Bounds(light.transform.position,
                Vector3.one * Mathf.Max(0.5f, light.range) * 2f);
            bool visible = GeometryUtility.TestPlanesAABB(Frustum, influence);

            if (visible)
            {
                if (entry.DisabledByUs)
                {
                    light.enabled = entry.OriginalEnabled;
                    entry.DisabledByUs = false;
                }
                if (entry.ShadowsForcedOff)
                {
                    light.shadows = entry.OriginalShadows;
                    entry.ShadowsForcedOff = false;
                }
                else
                {
                    // Keep tracking whatever the authored lighting policy chose.
                    entry.OriginalShadows = light.shadows;
                    entry.OriginalEnabled = light.enabled;
                }
            }
            else
            {
                if (light.enabled)
                {
                    light.enabled = false;
                    entry.DisabledByUs = true;
                }
                if (light.shadows != LightShadows.None)
                {
                    light.shadows = LightShadows.None;
                    entry.ShadowsForcedOff = true;
                }
            }
        }
    }

    private static bool IsExcluded(Transform transform)
    {
        Transform current = transform;
        while (current != null)
        {
            string name = current.name;
            if (name == "WeaponPreviewRig" || name == "Player" ||
                name == "StasisCrystal" || name == "Boss" ||
                name == "DeveloperMenu" || name.StartsWith("PreviewCamera"))
                return true;
            current = current.parent;
        }
        return false;
    }

    private static void RestoreAll()
    {
        for (int i = 0; i < Renderers.Count; i++)
        {
            RendererEntry entry = Renderers[i];
            if (entry.Renderer == null) continue;
            entry.Hidden = false;
            entry.Renderer.shadowCastingMode = entry.Original;
        }

        for (int i = 0; i < Lights.Count; i++)
        {
            LightEntry entry = Lights[i];
            if (entry.Light == null) continue;
            if (entry.DisabledByUs)
            {
                entry.Light.enabled = entry.OriginalEnabled;
                entry.DisabledByUs = false;
            }
            if (entry.ShadowsForcedOff)
            {
                entry.Light.shadows = entry.OriginalShadows;
                entry.ShadowsForcedOff = false;
            }
        }
    }
}
