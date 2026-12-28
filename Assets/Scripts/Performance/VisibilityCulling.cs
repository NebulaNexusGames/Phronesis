using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Visibility-driven renderer budget. Shadow casting is limited to renderers
/// that intersect the active camera frustum. Authored lights are deliberately
/// not toggled here: stationary lights are baked, and runtime light switching
/// would invalidate their lighting data and add URP work.
///
/// The work is spread over frames (a chunk of renderers per tick) and all
/// timing uses unscaled time so it keeps running while the game is paused.
/// </summary>
public static class VisibilityCulling
{
    private const float TickInterval = 0.2f;
    private const float RendererScanInterval = 3f;
    private const float Margin = 12f;
    private const int RendererChunk = 400;

    private sealed class RendererEntry
    {
        public Renderer Renderer;
        public ShadowCastingMode Original;
        public bool Hidden;
    }

    private static readonly Plane[] Frustum = new Plane[6];
    private static readonly List<RendererEntry> Renderers = new List<RendererEntry>(2048);
    private static readonly Dictionary<Renderer, RendererEntry> RendererLookup =
        new Dictionary<Renderer, RendererEntry>();

    private static float nextTick;
    private static float nextRendererScan;
    private static int cursor;
    private static Camera cachedCamera;
    private static bool replayMode;

    public static void SetReplayMode(bool active)
    {
        replayMode = active;
        if (active) RestoreAll();
        nextTick = 0f;
        nextRendererScan = 0f;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Renderers.Clear();
        RendererLookup.Clear();
        nextTick = 0f;
        nextRendererScan = 0f;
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
            // A lightmapped renderer already has its static shadow contribution
            // in the bake. Do not rewrite its shadow-casting mode at runtime.
            if (IsLightmapped(renderer)) continue;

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
            if (IsLightmapped(renderer))
            {
                // The renderer may have received a lightmap after the scan.
                // Restore only a mode changed by this class, then leave it alone.
                if (entry.Hidden)
                {
                    renderer.shadowCastingMode = entry.Original;
                    entry.Hidden = false;
                }
                continue;
            }

            bool visible = GeometryUtility.TestPlanesAABB(Frustum, renderer.bounds);
            if (visible == !entry.Hidden) continue;

            entry.Hidden = !visible;
            renderer.shadowCastingMode = visible ? entry.Original : ShadowCastingMode.Off;
        }
        cursor = end >= count ? 0 : end;
    }

    private static bool IsLightmapped(Renderer renderer)
    {
        int index = renderer.lightmapIndex;
        // Unity reserves 0xFFFF for no lightmap and 0xFFFE for lightmap
        // scale-zero objects. Valid baked lightmap indices end at 0xFFFD.
        return index >= 0 && index < 0xFFFE;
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
            Renderer renderer = entry.Renderer;
            if (renderer == null) continue;
            if (IsLightmapped(renderer))
            {
                // If this renderer became lightmapped while hidden, undo only
                // our earlier change and leave the baked renderer alone now.
                if (entry.Hidden) renderer.shadowCastingMode = entry.Original;
                entry.Hidden = false;
                continue;
            }
            entry.Hidden = false;
            renderer.shadowCastingMode = entry.Original;
        }
    }
}
