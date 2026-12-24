using UnityEngine;

/// <summary>
/// One-shot sprite effect used for impact bursts, sparks and expanding rings.
/// It only animates its own transient GameObject; gameplay visuals remain in clips.
/// </summary>
[DisallowMultipleComponent]
public class TransientSpriteFx : MonoBehaviour
{
    /// <summary>Live count used by GamePerformanceBudget to thin trails under load.</summary>
    public static int LiveCount { get; private set; }

    [SerializeField] private SpriteRenderer spriteRenderer;

    private float age;
    private float duration;
    private float startScale;
    private float endScale;
    private float spinPerSecond;
    private Color baseColor;

    private void Awake()
    {
        LiveCount++;
        if (spriteRenderer == null) spriteRenderer = GetComponent<SpriteRenderer>();
    }

    private void OnDestroy()
    {
        LiveCount = Mathf.Max(0, LiveCount - 1);
    }

    public void Initialize(float fromScale, float toScale, float lifetime, float spinDegreesPerSecond, Color color)
    {
        if (spriteRenderer == null) spriteRenderer = GetComponent<SpriteRenderer>();

        age = 0f;
        duration = Mathf.Max(0.01f, lifetime);
        startScale = Mathf.Max(0.01f, fromScale);
        endScale = Mathf.Max(0.01f, toScale);
        spinPerSecond = spinDegreesPerSecond;
        baseColor = color;

        if (spriteRenderer != null) spriteRenderer.color = baseColor;
        transform.localScale = Vector3.one * startScale;
    }

    private void Update()
    {
        // Gameplay time is frozen during replay playback; advance FX on the
        // replay clock instead so recorded bursts still play out.
        float dt = ReplayManager.IsPlaying
            ? Time.unscaledDeltaTime * ACEReplayIntegration.PlaybackSpeed
            : Time.deltaTime;
        age += dt;
        float t = Mathf.Clamp01(age / duration);

        float scale = Mathf.Lerp(startScale, endScale, t);
        transform.localScale = new Vector3(scale, scale, 1f);
        transform.Rotate(0f, 0f, spinPerSecond * dt, Space.Self);

        if (spriteRenderer != null)
        {
            Color color = baseColor;
            color.a = baseColor.a * (1f - t * t);
            spriteRenderer.color = color;
        }

        if (age >= duration) Destroy(gameObject);
    }
}
