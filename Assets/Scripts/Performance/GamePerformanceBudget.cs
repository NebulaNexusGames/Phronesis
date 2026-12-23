using UnityEngine;

/// <summary>
/// Runtime-only effect budget shared by GameTestScene and Prototype.
/// It thins projectile trail FX when many are alive, and drives the mob
/// visibility pass every frame (so unseen mobs stop rendering without their AI
/// ever pausing). Visual culling of the authored scene and neon-light switching
/// stay removed: they made the authored scene pop and could leave the player
/// standing on an invisible floor.
/// </summary>
[DisallowMultipleComponent]
public sealed class GamePerformanceBudget : MonoBehaviour
{
    [SerializeField] private float calmTrailFx = 70f;
    [SerializeField] private float busyTrailFx = 190f;
    [SerializeField] private float maxTrailIntervalScale = 2.5f;
    [SerializeField] private float updateInterval = 0.1f;

    /// <summary>Applied by TrailEmitter. 1 = full authored trail density.</summary>
    public static float TrailIntervalScale { get; private set; } = 1f;

    /// <summary>Safety cap for short-lived sprites. High by default before install.</summary>
    public static int MaxLiveTrailFx { get; private set; } = 240;

    private float timer;

    /// <summary>Called from PlayerHealth.Awake so no extra assembly is needed.</summary>
    public static void Install()
    {
        GamePerformanceBudget budget = Object.FindAnyObjectByType<GamePerformanceBudget>();
        if (budget == null)
        {
            GameObject host = new GameObject("PerformanceBudget");
            budget = host.AddComponent<GamePerformanceBudget>();
        }

        if (budget.GetComponent<DarknessLightingFix>() == null)
            budget.gameObject.AddComponent<DarknessLightingFix>();
    }

    private void Start()
    {
        if (!ReplayManager.IsPlaying) UpdateFxBudget();
    }

    private void Update()
    {
        // Let both visibility systems see replay mode before returning. Their
        // replay branch restores renderers/lights that may have been culled
        // against the gameplay camera; skipping the ticks here leaves those
        // objects hidden throughout playback.
        if (ReplayManager.IsPlaying)
        {
            MobActivity.Tick();
            VisibilityCulling.Tick();
            return;
        }

        // Visibility culling must keep running while Time.timeScale is zero
        // (photo mode pause), so both the cull tick and the budget timer use
        // unscaled time. MobActivity additionally throttles itself.
        MobActivity.Tick();
        VisibilityCulling.Tick();

        timer -= Time.unscaledDeltaTime;
        if (timer > 0f) return;
        timer = Mathf.Max(0.05f, updateInterval);
        UpdateFxBudget();
    }

    /// <summary>
    /// A single projectile keeps the full thick white trail. Several at once make
    /// the emitters slow down just enough to avoid hundreds of live sprites.
    /// </summary>
    private void UpdateFxBudget()
    {
        // TrailEmitter maintains a live counter itself, so the budget never
        // scans the scene for components.
        int emitters = TrailEmitter.ActiveCount;

        int liveFx = TransientSpriteFx.LiveCount;
        float fxPressure = Mathf.InverseLerp(calmTrailFx, busyTrailFx, liveFx);
        float emitterPressure = emitters <= 2 ? 0f :
            Mathf.InverseLerp(2f, 6f, emitters);
        float pressure = Mathf.Max(fxPressure, emitterPressure);

        float targetScale = Mathf.Lerp(1f, Mathf.Max(1f, maxTrailIntervalScale), pressure);
        TrailIntervalScale = Mathf.Lerp(TrailIntervalScale, targetScale, 0.35f);
        MaxLiveTrailFx = Mathf.RoundToInt(Mathf.Lerp(240f, 120f, pressure));
    }
}
