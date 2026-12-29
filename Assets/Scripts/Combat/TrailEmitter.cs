using UnityEngine;

/// <summary>
/// Spawns short-lived fading sprites behind a moving object. It never touches the
/// object's model or animation state; it is purely a following visual effect.
/// </summary>
[DisallowMultipleComponent]
public sealed class TrailEmitter : MonoBehaviour
{
    /// <summary>Enabled emitters, maintained without scene scans every frame.</summary>
    public static int ActiveCount { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        ActiveCount = 0;
    }

    private void OnEnable()
    {
        ActiveCount++;
    }

    private void OnDisable()
    {
        if (ActiveCount > 0) ActiveCount--;
    }

    private float timer;
    private float stopIn = -1f;
    private Color color;
    private float interval;
    private float lifetime;
    private float size;
    private Vector3 offset;
    private string spriteName;

    public void Initialize(Color trailColor, float emitInterval, float trailLifetime,
        float trailSize, Vector3 worldOffset, float stopAfter = -1f, string sprite = "Debris")
    {
        color = trailColor;
        interval = Mathf.Max(0.015f, emitInterval);
        lifetime = Mathf.Max(0.05f, trailLifetime);
        size = Mathf.Max(0.05f, trailSize);
        offset = worldOffset;
        spriteName = sprite;
        stopIn = stopAfter;
        timer = 0f;
        enabled = true;
    }

    public void StopAfter(float seconds)
    {
        stopIn = seconds;
    }

    private void Update()
    {
        if (stopIn > 0f)
        {
            stopIn -= Time.deltaTime;
            if (stopIn <= 0f)
            {
                enabled = false;
                return;
            }
        }

        timer -= Time.deltaTime;
        if (timer > 0f) return;

        // GamePerformanceBudget raises this only when many projectiles/FX are live.
        // A lone weapon keeps the authored dense white square trail.
        timer = interval * Mathf.Max(1f, GamePerformanceBudget.TrailIntervalScale);
        GameplayFx.SpawnTrail(transform.position + offset, color, size, lifetime, spriteName);
    }
}
