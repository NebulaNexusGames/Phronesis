using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// <summary>
/// Makes shiny materials show the real surroundings instead of a flat skybox.
///
/// The probes are refreshed on a slow timer, and much faster while the party or
/// any platform/mob is moving, so reflections of moving objects stay current.
/// When a probe is rendered, geometry outside the player's camera view is
/// temporarily disabled: a mirror never shows objects the player cannot see.
/// Interior probes keep their nearly black clear colour, and BuildingDarkness
/// removes the smoothness/metallic response of anything it dims.
/// </summary>
[DisallowMultipleComponent]
public class ReflectionProbeUpdater : MonoBehaviour
{
    [Header("Обновление")]
    [Tooltip("Плановая перерисовка проб, когда в мире ничего не движется.")]
    [SerializeField] private float refreshInterval = 8f;
    [Tooltip("Перерисовка проб, пока движется игрок, моб или платформа.")]
    [SerializeField] private float movingRefreshInterval = 0.3f;
    [SerializeField] private float minMoveToRefresh = 0.35f;
    [SerializeField] private int probeResolution = 256;
    [SerializeField] private float boundsMargin = 4f;

    [Header("Отражения")]
    [Tooltip("Оставить только блики от источников света. Запечённые и custom reflection probes сохраняют authored reflections.")]
    [SerializeField] private bool lightOnlyReflections = true;

    [Header("Отсечение невидимого")]
    [Tooltip("Не захватывать в кубмапу объекты вне камеры игрока.")]
    [SerializeField] private bool cullToPlayerView = true;
    [SerializeField] private float viewCullMargin = 3f;
    [Tooltip("Мобы/объекты дальше этого расстояния не заставляют перерисовывать пробы.")]
    [SerializeField] private float motionProbeRadius = 26f;

    private static readonly string[] KnownZones = { "Сity", "City", "Castle", "Building", "TestMap", "Cave" };

    private static readonly Collider[] MotionBuffer = new Collider[96];
    private static readonly List<Renderer> HiddenRenderers = new List<Renderer>(512);

    private ReflectionProbe[] probes = System.Array.Empty<ReflectionProbe>();
    private Renderer[] cachedRenderers;
    private readonly Plane[] viewFrustum = new Plane[6];
    private float nextRendererRefresh;
    private float movingTimer;
    private float slowTimer;
    private bool ready;
    private Vector3 lastFocus;

    private static bool lightOnlyReflectionsEnabled = true;

    /// <summary>Whether the scene-wide light-only reflection policy is active.</summary>
    public static bool LightOnlyReflectionsEnabled => lightOnlyReflectionsEnabled;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        if (FindAnyObjectByType<ReflectionProbeUpdater>() != null) return;
        GameObject host = new GameObject("[ReflectionProbes]");
        // The updater owns scene-wide reflection settings, so it must outlive the
        // scene it was created in and re-apply them after every load (intro -> menu
        // -> gameplay would otherwise lose it on the first transition).
        Object.DontDestroyOnLoad(host);
        host.AddComponent<ReflectionProbeUpdater>();
    }

    private void OnEnable()
    {
        lightOnlyReflectionsEnabled = lightOnlyReflections;
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    private void OnDisable()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
    }

    private void Start()
    {
        if (lightOnlyReflections)
        {
            ApplyLightOnlyMode();
            return;
        }

        QualitySettings.realtimeReflectionProbes = true;
        StartCoroutine(InitializeProbes());
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        lightOnlyReflectionsEnabled = lightOnlyReflections;
        StopAllCoroutines();
        ready = false;
        probes = System.Array.Empty<ReflectionProbe>();
        cachedRenderers = null;

        if (lightOnlyReflections)
        {
            ApplyLightOnlyMode();
            return;
        }

        StartCoroutine(InitializeProbes());
    }

    private void Update()
    {
        if (!ready || lightOnlyReflections) return;

        float dt = Time.unscaledDeltaTime;
        slowTimer -= dt;
        movingTimer -= dt;

        Vector3 focus = FocusPosition();
        bool focusMoved = (focus - lastFocus).sqrMagnitude >
                          minMoveToRefresh * minMoveToRefresh;

        // The fast path runs at most a few times per second. It reacts to the
        // player moving, to any platform/door travelling and to any nearby
        // rigidbody (mobs) moving.
        if (movingTimer <= 0f && (focusMoved || AnyMotionNear(focus)))
        {
            movingTimer = Mathf.Max(0.15f, movingRefreshInterval);
            slowTimer = refreshInterval;
            lastFocus = focus;
            RenderNear(focus);
            return;
        }

        if (slowTimer > 0f) return;

        slowTimer = refreshInterval;
        lastFocus = focus;
        RenderAll();
    }

    private static Vector3 FocusPosition()
    {
        MergeController merge = MergeController.Instance;
        if (merge != null && merge.Love != null) return merge.Love.transform.position;
        Camera camera = Camera.main;
        return camera != null ? camera.transform.position : Vector3.zero;
    }

    private bool AnyMotionNear(Vector3 focus)
    {
        if (MovingWaypointObject.AnyMoving) return true;

        int count = Physics.OverlapSphereNonAlloc(focus, Mathf.Max(1f, motionProbeRadius), MotionBuffer,
            ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            Collider collider = MotionBuffer[i];
            if (collider == null || collider.isTrigger) continue;
            Rigidbody body = collider.attachedRigidbody;
            if (body == null || body.isKinematic) continue;
            if (body.linearVelocity.sqrMagnitude > 0.02f) return true;
        }
        return false;
    }

    /// <summary>
    /// True when the loaded scenes contain Baked or Custom reflection probes.
    /// Other lighting systems use this to avoid disabling their reflections.
    /// </summary>
    public static bool HasPrecomputedReflectionProbes()
    {
        ReflectionProbe[] probes = FindObjectsByType<ReflectionProbe>(FindObjectsInactive.Include);
        for (int i = 0; i < probes.Length; i++)
        {
            ReflectionProbe probe = probes[i];
            if (probe != null && probe.mode != ReflectionProbeMode.Realtime) return true;
        }
        return false;
    }

    /// <summary>
    /// Disables runtime reflection probes and, when no precomputed probes are
    /// present, removes environment (cubemap) reflections from every scene
    /// material and keeps only direct light specular. Baked and Custom probes
    /// stay enabled and their authored reflections are preserved.
    /// </summary>
    private void ApplyLightOnlyMode()
    {
        ready = false;
        QualitySettings.realtimeReflectionProbes = false;

        ReflectionProbe[] existing = FindObjectsByType<ReflectionProbe>(
            FindObjectsInactive.Include);
        bool hasPrecomputedProbes = false;
        for (int i = 0; i < existing.Length; i++)
        {
            ReflectionProbe probe = existing[i];
            if (probe == null) continue;
            if (probe.mode == ReflectionProbeMode.Realtime)
            {
                if (probe.enabled) probe.enabled = false;
            }
            else
            {
                hasPrecomputedProbes = true;
            }
        }

        // Do not erase the contribution of precomputed probes with the
        // light-only material and global reflection policy.
        if (hasPrecomputedProbes) return;

        if (RenderSettings.reflectionIntensity != 0f)
            RenderSettings.reflectionIntensity = 0f;

        HashSet<Material> seen = new HashSet<Material>();
        Renderer[] renderers = FindObjectsByType<Renderer>(
            FindObjectsInactive.Include);
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null) continue;

            Material[] materials = renderer.sharedMaterials;
            for (int m = 0; m < materials.Length; m++)
            {
                Material material = materials[m];
                if (material == null || !seen.Add(material)) continue;

                // Avoid invalidating URP shader variants when the authored
                // material already has the requested light-only values.
                if (material.HasProperty("_EnvironmentReflections") &&
                    material.GetFloat("_EnvironmentReflections") != 0f)
                    material.SetFloat("_EnvironmentReflections", 0f);
                if (material.HasProperty("_SpecularHighlights") &&
                    material.GetFloat("_SpecularHighlights") != 1f)
                    material.SetFloat("_SpecularHighlights", 1f);
                if (material.HasProperty("_GlossyReflections") &&
                    material.GetFloat("_GlossyReflections") != 0f)
                    material.SetFloat("_GlossyReflections", 0f);

                if (!material.IsKeywordEnabled("_ENVIRONMENTREFLECTIONS_OFF"))
                    material.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
                if (material.IsKeywordEnabled("_SPECULARHIGHLIGHTS_OFF"))
                    material.DisableKeyword("_SPECULARHIGHLIGHTS_OFF");
            }
        }
    }

    private IEnumerator InitializeProbes()
    {
        yield return null;
        yield return null;

        CollectOrCreateProbes();
        lastFocus = FocusPosition();
        RenderAll();
        movingTimer = movingRefreshInterval;
        slowTimer = refreshInterval;
        ready = true;
    }

    private void CollectOrCreateProbes()
    {
        probes = FindObjectsByType<ReflectionProbe>(FindObjectsInactive.Exclude);
        if (probes != null && probes.Length > 0) return;

        List<ReflectionProbe> created = new List<ReflectionProbe>();
        Scene scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded) return;

        GameObject[] roots = scene.GetRootGameObjects();
        for (int i = 0; i < roots.Length; i++)
        {
            GameObject root = roots[i];
            if (root == null || !IsKnownZone(root.name)) continue;
            if (!TryGetBounds(root, out Bounds bounds)) continue;
            created.Add(CreateProbe(root.name, bounds));
        }

        if (created.Count == 0 && TryGetBounds(null, out Bounds sceneBounds))
            created.Add(CreateProbe("Scene", sceneBounds));

        probes = created.ToArray();
    }

    private static bool IsKnownZone(string name)
    {
        for (int i = 0; i < KnownZones.Length; i++)
            if (name == KnownZones[i]) return true;
        return false;
    }

    /// <summary>Rooms whose geometry is intentionally dark must not reflect the sky.</summary>
    private static bool IsInteriorZone(string name)
    {
        return name == "Building" || name == "Castle" || name == "Cave";
    }

    private ReflectionProbe CreateProbe(string zoneName, Bounds bounds)
    {
        GameObject host = new GameObject("ReflectionProbe_" + zoneName);
        host.transform.SetParent(transform, false);
        host.transform.position = bounds.center;

        ReflectionProbe probe = host.AddComponent<ReflectionProbe>();
        probe.mode = ReflectionProbeMode.Realtime;
        probe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
        // NoTimeSlicing is required for the per-render view culling below:
        // the six faces must be captured while off-screen renderers are off.
        probe.timeSlicingMode = ReflectionProbeTimeSlicingMode.NoTimeSlicing;
        probe.resolution = Mathf.Max(64, probeResolution);
        probe.hdr = true;
        probe.boxProjection = true;
        probe.importance = IsInteriorZone(zoneName) ? 10 : 1;
        probe.nearClipPlane = 0.25f;
        probe.farClipPlane = 1000f;

        // Indoor zones are lit by authored dark materials, so a sky-reflecting
        // probe painted a bright sheen on every interior wall and crate. They
        // get a nearly black environment instead; only real room geometry shows.
        if (IsInteriorZone(zoneName))
        {
            probe.clearFlags = ReflectionProbeClearFlags.SolidColor;
            probe.backgroundColor = new Color(0.02f, 0.02f, 0.04f, 1f);
            probe.intensity = 0.45f;
        }
        else
        {
            probe.clearFlags = ReflectionProbeClearFlags.Skybox;
        }

        probe.center = Vector3.zero;
        probe.size = new Vector3(
            Mathf.Max(4f, bounds.size.x + boundsMargin * 2f),
            Mathf.Max(4f, bounds.size.y + boundsMargin * 2f),
            Mathf.Max(4f, bounds.size.z + boundsMargin * 2f));
        return probe;
    }

    private static bool TryGetBounds(GameObject root, out Bounds bounds)
    {
        bounds = new Bounds(Vector3.zero, Vector3.zero);
        bool has = false;

        Renderer[] renderers = root != null
            ? root.GetComponentsInChildren<Renderer>(true)
            : FindObjectsByType<Renderer>(FindObjectsInactive.Include);

        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null) continue;
            if (renderer is SpriteRenderer || renderer is LineRenderer || renderer is TrailRenderer) continue;
            if (renderer.GetComponentInParent<Canvas>() != null) continue;

            if (!has)
            {
                bounds = renderer.bounds;
                has = true;
            }
            else
            {
                bounds.Encapsulate(renderer.bounds);
            }
        }

        return has;
    }

    private void RenderNear(Vector3 focus)
    {
        bool rendered = false;
        for (int i = 0; i < probes.Length; i++)
        {
            ReflectionProbe probe = probes[i];
            if (probe == null || !probe.enabled) continue;
            if (!probe.bounds.Contains(focus)) continue;
            RenderProbe(probe);
            rendered = true;
        }
        if (rendered) return;

        // The player can stand between zone boxes. Refresh the nearest probe so
        // nearby reflective surfaces still follow moving objects.
        ReflectionProbe nearest = null;
        float best = float.MaxValue;
        for (int i = 0; i < probes.Length; i++)
        {
            ReflectionProbe probe = probes[i];
            if (probe == null || !probe.enabled) continue;
            float distance = (probe.transform.position - focus).sqrMagnitude;
            if (distance >= best) continue;
            best = distance;
            nearest = probe;
        }
        if (nearest != null) RenderProbe(nearest);
    }

    private void RenderAll()
    {
        for (int i = 0; i < probes.Length; i++)
        {
            ReflectionProbe probe = probes[i];
            if (probe == null || !probe.enabled) continue;
            RenderProbe(probe);
        }
    }

    private void RenderProbe(ReflectionProbe probe)
    {
        // These values are required for the scripted capture, but avoid
        // invalidating probe state when they already have the requested values.
        if (probe.mode != ReflectionProbeMode.Realtime)
            probe.mode = ReflectionProbeMode.Realtime;
        if (probe.refreshMode != ReflectionProbeRefreshMode.ViaScripting)
            probe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
        if (!probe.boxProjection) probe.boxProjection = true;
        if (probe.timeSlicingMode != ReflectionProbeTimeSlicingMode.NoTimeSlicing)
            probe.timeSlicingMode = ReflectionProbeTimeSlicingMode.NoTimeSlicing;

        bool culled = cullToPlayerView && BeginViewCull();
        probe.RenderProbe();
        if (culled) EndViewCull();
    }

    /// <summary>
    /// Disables every enabled renderer outside the player's camera frustum for
    /// the duration of one probe render. The probe can then never capture a
    /// room, sky or object that the player is not currently able to see.
    /// </summary>
    private bool BeginViewCull()
    {
        Camera camera = Camera.main;
        if (camera == null) return false;

        CameraVisibility.CalculateFrustum(camera, viewFrustum);
        for (int i = 0; i < viewFrustum.Length; i++)
            viewFrustum[i].distance += viewCullMargin;

        if (cachedRenderers == null || Time.unscaledTime >= nextRendererRefresh)
        {
            cachedRenderers = FindObjectsByType<Renderer>(
                FindObjectsInactive.Exclude);
            nextRendererRefresh = Time.unscaledTime + 3f;
        }

        HiddenRenderers.Clear();
        for (int i = 0; i < cachedRenderers.Length; i++)
        {
            Renderer renderer = cachedRenderers[i];
            if (renderer == null || !renderer.enabled) continue;
            if (renderer is SpriteRenderer || renderer is LineRenderer || renderer is TrailRenderer)
                continue;
            if (GeometryUtility.TestPlanesAABB(viewFrustum, renderer.bounds)) continue;

            renderer.enabled = false;
            HiddenRenderers.Add(renderer);
        }
        return true;
    }

    private static void EndViewCull()
    {
        for (int i = 0; i < HiddenRenderers.Count; i++)
        {
            Renderer renderer = HiddenRenderers[i];
            if (renderer != null) renderer.enabled = true;
        }
        HiddenRenderers.Clear();
    }
}
