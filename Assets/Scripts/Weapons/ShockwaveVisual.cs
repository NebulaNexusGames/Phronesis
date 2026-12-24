using UnityEngine;

/// <summary>
/// Visual-only companion for Shockwave. Uses the high-resolution white Kenney slash
/// sprite. It grows smoothly to its full shape before the wave starts travelling and
/// keeps fading even if the gameplay object is destroyed by scenery.
/// </summary>
[DisallowMultipleComponent]
public sealed class ShockwaveVisual : MonoBehaviour
{
    [SerializeField] private SpriteRenderer spriteRenderer;
    [SerializeField] private float finalScale = 1.8f;
    [SerializeField] private float growDuration = 0.55f;
    [SerializeField] private float fadeOutDuration = 1.6f;

    private static Sprite cachedSprite;
    private float age;
    private float travelAge = -1f;
    private Color baseColor;
    private bool released;

    public void Initialize(Vector3 direction, Color color, float delayBeforeTravel)
    {
        if (spriteRenderer == null) spriteRenderer = GetComponent<SpriteRenderer>();

        age = 0f;
        travelAge = -1f;
        released = false;
        baseColor = color;

        growDuration = Mathf.Clamp(growDuration, 0.05f, Mathf.Max(0.05f, delayBeforeTravel));
        // slash_04 is authored as an upward-bulging arc. Rotating it by direction-90
        // makes it a clean ")" bracket facing the strike direction in front of Love.
        float angle = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg - 90f;
        transform.localRotation = Quaternion.Euler(0f, 0f, angle);

        if (spriteRenderer != null)
        {
            spriteRenderer.sprite = SpriteRef();
            spriteRenderer.color = new Color(color.r, color.g, color.b, 0f);
            spriteRenderer.sortingOrder = 62;
        }

        transform.localScale = Vector3.one * (finalScale * 0.35f);
    }

    public void BeginTravel()
    {
        if (travelAge < 0f) travelAge = 0f;
    }

    /// <summary>Detaches the visual so it can finish fading after the wave is gone.</summary>
    public void Release()
    {
        released = true;
        BeginTravel();
        transform.SetParent(null, true);
    }

    private void Update()
    {
        // Gameplay time is frozen during replay playback; advance the wave
        // on the replay clock instead so it still grows and fades there.
        float dt = ReplayManager.IsPlaying
            ? Time.unscaledDeltaTime * ACEReplayIntegration.PlaybackSpeed
            : Time.deltaTime;
        age += dt;

        float growT = Mathf.Clamp01(age / growDuration);
        float smooth = growT * growT * (3f - 2f * growT);
        float scale = finalScale * Mathf.Lerp(0.35f, 1f, smooth);
        float alpha = smooth;

        if (travelAge >= 0f)
        {
            travelAge += dt;
            float fadeT = Mathf.Clamp01(travelAge / fadeOutDuration);
            alpha *= 1f - fadeT;
            scale *= Mathf.Lerp(1f, 1.12f, fadeT);
        }

        transform.localScale = new Vector3(scale, scale, 1f);
        if (spriteRenderer != null)
            spriteRenderer.color = new Color(baseColor.r, baseColor.g, baseColor.b, baseColor.a * alpha);

        if (released && alpha <= 0.01f) Destroy(gameObject);
    }

    private static Sprite SpriteRef()
    {
        if (cachedSprite == null)
            cachedSprite = Resources.Load<Sprite>("FX/Sprites/ShockwaveSlash");
        return cachedSprite;
    }
}
