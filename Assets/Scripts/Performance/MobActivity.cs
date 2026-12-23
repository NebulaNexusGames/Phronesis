using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Hides mob models that the player cannot see, without ever pausing their AI.
///
/// Earlier this class disabled behaviours of distant mobs, which looked like the
/// enemies went AFK and made packs drift apart. Now the AI always runs: only the
/// renderers are switched off while a mob is outside the camera frustum. The
/// rigidbody, colliders, animations and attacks keep working, so a mob that
/// walks back into view is exactly where it should be and in the right pose.
///
/// Visibility is sampled with <see cref="Camera.main"/> and unscaled time, so the
/// culling also updates in photo mode while the game itself is paused.
/// </summary>
public static class MobActivity
{
    /// <summary>Mobs farther than this from the camera are hidden even inside the frustum.</summary>
    public static float MaxRenderDistance = 140f;

    /// <summary>How often renderers are re-tested against the camera.</summary>
    private const float TickInterval = 0.1f;

    /// <summary>Keeps a mob visible for a moment after it leaves the screen, avoiding pops.</summary>
    private const float RevealHoldSeconds = 0.25f;

    /// <summary>Runtime-created model parts (pupils, blades) are picked up by this refresh.</summary>
    private const float RendererRefreshInterval = 4f;

    private sealed class Entry
    {
        public MonoBehaviour Behaviour;
        public Transform Transform;
        public Renderer[] Renderers;
        public bool Hidden;
        public float VisibleUntil;
        public float NextRendererRefresh;
        public Bounds Bounds;
        public bool HasBounds;
    }

    private static readonly List<Entry> Entries = new List<Entry>();
    private static readonly Plane[] Frustum = new Plane[6];
    private static float nextTick;
    private static Camera cachedCamera;
    private static bool replayMode;

    public static void SetReplayMode(bool active)
    {
        replayMode = active;
        if (!active)
        {
            nextTick = 0f;
            return;
        }

        float now = Time.unscaledTime;
        for (int i = 0; i < Entries.Count; i++)
        {
            Entry entry = Entries[i];
            if (entry.Behaviour == null) continue;
            RefreshRenderers(entry, now);
            entry.Hidden = false;
            entry.VisibleUntil = now + RevealHoldSeconds;
            if (entry.Renderers == null) continue;
            for (int rendererIndex = 0; rendererIndex < entry.Renderers.Length; rendererIndex++)
            {
                Renderer renderer = entry.Renderers[rendererIndex];
                if (renderer != null) renderer.forceRenderingOff = false;
            }
        }
    }

    public static void Register(MonoBehaviour behaviour)
    {
        if (behaviour == null) return;
        for (int i = 0; i < Entries.Count; i++)
            if (Entries[i].Behaviour == behaviour) return;

        // Runtime-spawned mobs join the replay correction map immediately, so
        // playback does not need recurring full-scene searches to find them.
        ReplayManager.RegisterCommandReplayActor(behaviour.transform);

        Entries.Add(new Entry
        {
            Behaviour = behaviour,
            Transform = behaviour.transform
        });
    }

    public static void Unregister(MonoBehaviour behaviour)
    {
        if (behaviour == null) return;
        for (int i = Entries.Count - 1; i >= 0; i--)
            if (Entries[i].Behaviour == behaviour) Entries.RemoveAt(i);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Entries.Clear();
        nextTick = 0f;
        cachedCamera = null;
        replayMode = false;
        for (int i = 0; i < Frustum.Length; i++) Frustum[i] = new Plane();
    }

    /// <summary>
    /// Called every frame by <see cref="GamePerformanceBudget"/>; the real work is
    /// throttled to <see cref="TickInterval"/> and uses unscaled time so photo
    /// mode with an active pause still keeps the models up to date.
    /// </summary>
    public static void Tick()
    {
        if (ReplayManager.IsPlaying)
        {
            if (!replayMode) SetReplayMode(true);
            return;
        }
        if (replayMode) SetReplayMode(false);

        float now = Time.unscaledTime;

        // While the game is paused (photo mode) the camera can be panned, so
        // the visibility test runs every frame instead of on the normal
        // throttle. Nothing else is moving then, so this is cheap.
        float interval = Time.timeScale <= 0.001f ? 0f : TickInterval;
        if (now < nextTick) return;
        nextTick = now + interval;

        Camera camera = ResolveCamera();
        if (camera == null)
        {
            // No camera means no reliable visibility information: show everything.
            for (int i = 0; i < Entries.Count; i++) Show(Entries[i], now);
            return;
        }

        GeometryUtility.CalculateFrustumPlanes(camera, Frustum);
        Vector3 cameraPosition = camera.transform.position;
        float maxSqr = MaxRenderDistance * MaxRenderDistance;

        for (int i = Entries.Count - 1; i >= 0; i--)
        {
            Entry entry = Entries[i];
            if (entry.Behaviour == null)
            {
                Entries.RemoveAt(i);
                continue;
            }

            // Dead mobs are deactivated by MobHealth. Leave the corpse alone.
            if (!entry.Behaviour.gameObject.activeInHierarchy)
                continue;

            RefreshRenderers(entry, now);

            if (entry.Renderers == null || entry.Renderers.Length == 0)
            {
                Show(entry, now);
                continue;
            }

            entry.HasBounds = TryComputeBounds(entry, out entry.Bounds);
            if (!entry.HasBounds)
            {
                // Nothing is currently renderable (for example a hidden eye
                // state). Do not force anything on: just keep the entry awake.
                Show(entry, now);
                continue;
            }

            bool inFrustum = GeometryUtility.TestPlanesAABB(Frustum, entry.Bounds);
            bool inRange = (entry.Bounds.center - cameraPosition).sqrMagnitude <= maxSqr;
            bool visible = inFrustum && inRange;

            if (visible) entry.VisibleUntil = now + RevealHoldSeconds;
            else visible = now <= entry.VisibleUntil;

            SetHidden(entry, !visible);
        }
    }

    private static void RefreshRenderers(Entry entry, float now)
    {
        if (entry.Renderers != null && now < entry.NextRendererRefresh)
            return;

        entry.NextRendererRefresh = now + RendererRefreshInterval;
        entry.Renderers = entry.Behaviour.GetComponentsInChildren<Renderer>(true);

        // A model part created at runtime (pupils, weapon) was not present when
        // the mob was hidden; carry the current visibility state over to it.
        if (entry.Hidden)
        {
            for (int i = 0; i < entry.Renderers.Length; i++)
            {
                Renderer renderer = entry.Renderers[i];
                if (renderer != null) renderer.forceRenderingOff = true;
            }
        }
    }

    private static bool TryComputeBounds(Entry entry, out Bounds bounds)
    {
        bounds = new Bounds(entry.Transform.position, Vector3.one);
        bool found = false;

        for (int i = 0; i < entry.Renderers.Length; i++)
        {
            Renderer renderer = entry.Renderers[i];
            if (renderer == null) continue;
            if (!renderer.gameObject.activeInHierarchy || !renderer.enabled) continue;

            if (!found)
            {
                bounds = renderer.bounds;
                found = true;
            }
            else
            {
                bounds.Encapsulate(renderer.bounds);
            }
        }

        return found;
    }

    private static void SetHidden(Entry entry, bool hidden)
    {
        if (entry.Hidden == hidden) return;
        entry.Hidden = hidden;

        for (int i = 0; i < entry.Renderers.Length; i++)
        {
            Renderer renderer = entry.Renderers[i];
            if (renderer != null) renderer.forceRenderingOff = hidden;
        }
    }

    private static void Show(Entry entry, float now)
    {
        entry.VisibleUntil = now + RevealHoldSeconds;
        if (entry.Renderers == null) return;
        SetHidden(entry, false);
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
}
