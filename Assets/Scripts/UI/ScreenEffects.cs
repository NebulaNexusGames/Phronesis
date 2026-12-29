using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Screen-space combat feedback: a red damage vignette, a white tactility/heal
/// vignette and the white death flash. Everything is built at runtime on its
/// own high-order canvas, so it does not depend on the authored HUD and keeps
/// working in scenes that have no HUD at all.
/// </summary>
public static class ScreenEffects
{
    private static ScreenEffectsOverlay overlay;
    private static bool replaySuppressed;
    private static int visualClearVersion;

    public static bool ReplaySuppressed => replaySuppressed || ReplayManager.IsPlaying;

    /// <summary>
    /// Incremented whenever the overlay zeroes its targets. Consumers that cache
    /// their last pushed state (for example low-health) compare this to know the
    /// overlay was cleared behind their back during replay suppression.
    /// </summary>
    internal static int VisualClearVersion => visualClearVersion;

    internal static void NotifyVisualsCleared()
    {
        visualClearVersion++;
    }

    internal static void OnOverlayDestroyed(ScreenEffectsOverlay view)
    {
        // The overlay is scene-local. Clear the static reference during teardown
        // so the next scene cannot observe a destroyed canvas or recreate it
        // while the old scene is still unloading.
        if (overlay == view) overlay = null;
    }

    public static void SetReplaySuppressed(bool suppressed)
    {
        replaySuppressed = suppressed;
        if (overlay != null) overlay.SetReplaySuppressed(suppressed);
    }

    /// <summary>A short red pulse at the screen edges. Called for every hit.</summary>
    public static void DamagePulse()
    {
        if (ReplaySuppressed) return;
        ScreenEffectsOverlay view = Ensure();
        if (view != null) view.PulseDamage();
    }

    /// <summary>
    /// While true the red vignette never fades and keeps breathing, which is the
    /// low-health warning.
    /// </summary>
    public static void SetLowHealth(bool low)
    {
        if (ReplaySuppressed) return;
        ScreenEffectsOverlay view = Ensure();
        if (view != null) view.SetLowHealth(low);
    }

    /// <summary>Soft white vignette shown while the tactility heal is used.</summary>
    public static void SetHealing(bool healing)
    {
        if (ReplaySuppressed) return;
        ScreenEffectsOverlay view = Ensure();
        if (view != null) view.SetHealing(healing);
    }

    /// <summary>Full-screen white flash used right before the death scene.</summary>
    public static void FlashWhite(float fadeIn = 0.12f, float hold = 0.28f, float fadeOut = 0.5f)
    {
        if (ReplaySuppressed) return;
        ScreenEffectsOverlay view = Ensure();
        if (view != null) view.Flash(fadeIn, hold, fadeOut);
    }

    public static void SetDarkness(float amount)
    {
        if (ReplaySuppressed) return;
        ScreenEffectsOverlay view = Ensure();
        if (view != null) view.SetDarkness(amount);
    }

    private static ScreenEffectsOverlay Ensure()
    {
        if (overlay != null) return overlay;

        GameObject canvasObject = RuntimeUI.CreateCanvas("[ScreenEffects]", 5000);
        overlay = canvasObject.AddComponent<ScreenEffectsOverlay>();
        overlay.Build();
        return overlay;
    }
}

[DisallowMultipleComponent]
internal sealed class ScreenEffectsOverlay : MonoBehaviour
{
    private RawImage damageVignette;
    private RawImage healVignette;
    private RawImage deathFlash;
    private Image darkness;

    private Texture2D damageTexture;
    private Texture2D healTexture;

    private float damagePulse;
    private float lowHealth;
    private float lowHealthTarget;
    private float healAmount;
    private float healTarget;
    private float darknessAmount;
    private float darknessTarget;

    private float flashAge = -1f;
    private float flashIn = 0.12f;
    private float flashHold = 0.28f;
    private float flashOut = 0.5f;

    private float appliedDamageAlpha;
    private float appliedHealAlpha;
    private float appliedDarknessAlpha;
    private float appliedFlashAlpha;
    private bool flashColorApplied;

    public void Build()
    {
        RectTransform root = (RectTransform)transform;

        RectTransform darkRect = RuntimeUI.Rect(root, "Darkness");
        RuntimeUI.Stretch(darkRect);
        darkness = RuntimeUI.AddImage(darkRect, new Color(0f, 0f, 0f, 0f));

        RectTransform damageRect = RuntimeUI.Rect(root, "DamageVignette");
        RuntimeUI.Stretch(damageRect);
        damageVignette = RuntimeUI.AddRawImage(damageRect, new Color(1f, 1f, 1f, 0f));
        damageTexture = BuildVignetteTexture(new Color(1f, 0.05f, 0.09f), 4.2f);
        damageVignette.texture = damageTexture;

        RectTransform healRect = RuntimeUI.Rect(root, "HealVignette");
        RuntimeUI.Stretch(healRect);
        healVignette = RuntimeUI.AddRawImage(healRect, new Color(1f, 1f, 1f, 0f));
        healTexture = BuildVignetteTexture(new Color(1f, 1f, 1f), 3.4f);
        healVignette.texture = healTexture;

        RectTransform flashRect = RuntimeUI.Rect(root, "DeathFlash");
        RuntimeUI.Stretch(flashRect);
        deathFlash = RuntimeUI.AddRawImage(flashRect, new Color(1f, 1f, 1f, 0f));
        deathFlash.texture = Texture2D.whiteTexture;
    }

    private void OnDestroy()
    {
        ScreenEffects.OnOverlayDestroyed(this);
        if (damageTexture != null) Destroy(damageTexture);
        if (healTexture != null) Destroy(healTexture);
    }

    public void SetReplaySuppressed(bool suppressed)
    {
        if (suppressed) ClearVisuals();
    }

    private void ClearVisuals()
    {
        ScreenEffects.NotifyVisualsCleared();
        damagePulse = 0f;
        lowHealth = 0f;
        lowHealthTarget = 0f;
        healAmount = 0f;
        healTarget = 0f;
        darknessAmount = 0f;
        darknessTarget = 0f;
        flashAge = -1f;
        if (damageVignette != null && appliedDamageAlpha != 0f)
        {
            damageVignette.color = new Color(1f, 1f, 1f, 0f);
            appliedDamageAlpha = 0f;
        }
        if (healVignette != null && appliedHealAlpha != 0f)
        {
            healVignette.color = new Color(1f, 1f, 1f, 0f);
            appliedHealAlpha = 0f;
        }
        if (darkness != null && appliedDarknessAlpha != 0f)
        {
            darkness.color = new Color(0f, 0f, 0f, 0f);
            appliedDarknessAlpha = 0f;
        }
        if (deathFlash != null && (!flashColorApplied || appliedFlashAlpha != 0f))
        {
            deathFlash.color = new Color(1f, 1f, 1f, 0f);
            appliedFlashAlpha = 0f;
            flashColorApplied = true;
        }
    }

    public void PulseDamage()
    {
        damagePulse = 1f;
    }

    public void SetLowHealth(bool low)
    {
        lowHealthTarget = low ? 1f : 0f;
    }

    public void SetHealing(bool healing)
    {
        healTarget = healing ? 1f : 0f;
    }

    public void SetDarkness(float amount)
    {
        darknessTarget = Mathf.Clamp01(amount);
    }

    public void Flash(float fadeIn, float hold, float fadeOut)
    {
        flashIn = Mathf.Max(0.01f, fadeIn);
        flashHold = Mathf.Max(0f, hold);
        flashOut = Mathf.Max(0.01f, fadeOut);
        flashAge = 0f;
    }

    private void Update()
    {
        if (ScreenEffects.ReplaySuppressed)
        {
            ClearVisuals();
            return;
        }

        float dt = Time.unscaledDeltaTime;

        // Damage pulse decays quickly; low health keeps a slower heartbeat.
        damagePulse = Mathf.MoveTowards(damagePulse, 0f, dt * 2.8f);
        lowHealth = Mathf.MoveTowards(lowHealth, lowHealthTarget, dt * 3f);
        healAmount = Mathf.MoveTowards(healAmount, healTarget, dt * 3.2f);
        darknessAmount = Mathf.MoveTowards(darknessAmount, darknessTarget, dt * 2.5f);

        float redAlpha = 0f;
        if (damagePulse > 0f || lowHealth > 0f)
        {
            float heartbeat = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 5.2f);
            redAlpha = Mathf.Clamp01(damagePulse * 0.55f + lowHealth * (0.20f + heartbeat * 0.22f));
        }
        if (damageVignette != null && appliedDamageAlpha != redAlpha)
        {
            appliedDamageAlpha = redAlpha;
            damageVignette.color = new Color(1f, 1f, 1f, redAlpha);
        }

        float healAlpha = 0f;
        if (healAmount > 0f)
        {
            float breathe = 0.55f + 0.45f * Mathf.Sin(Time.unscaledTime * 3.4f);
            healAlpha = healAmount * 0.42f * breathe;
        }
        if (healVignette != null && appliedHealAlpha != healAlpha)
        {
            appliedHealAlpha = healAlpha;
            healVignette.color = new Color(1f, 1f, 1f, healAlpha);
        }

        if (darkness != null && appliedDarknessAlpha != darknessAmount)
        {
            appliedDarknessAlpha = darknessAmount;
            darkness.color = new Color(0f, 0f, 0f, darknessAmount);
        }

        UpdateFlash(dt);
    }

    private void UpdateFlash(float dt)
    {
        if (deathFlash == null || flashAge < 0f) return;

        flashAge += dt;
        float alpha;
        if (flashAge < flashIn)
        {
            alpha = flashAge / flashIn;
        }
        else if (flashAge < flashIn + flashHold)
        {
            alpha = 1f;
        }
        else if (flashAge < flashIn + flashHold + flashOut)
        {
            alpha = 1f - (flashAge - flashIn - flashHold) / flashOut;
        }
        else
        {
            alpha = 0f;
            flashAge = -1f;
        }

        float clamped = Mathf.Clamp01(alpha);
        if (!flashColorApplied || appliedFlashAlpha != clamped)
        {
            appliedFlashAlpha = clamped;
            flashColorApplied = true;
            deathFlash.color = new Color(1f, 1f, 1f, clamped);
        }
    }

    /// <summary>Transparent centre, coloured soft edge. Alpha grows towards the border.</summary>
    private static Texture2D BuildVignetteTexture(Color color, float power)
    {
        const int size = 256;
        Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.filterMode = FilterMode.Bilinear;

        Vector2 center = new Vector2((size - 1) * 0.5f, (size - 1) * 0.5f);
        float maxRadius = center.magnitude;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float radius = Vector2.Distance(new Vector2(x, y), center) / maxRadius;
                float edge = Mathf.Clamp01((radius - 0.42f) / 0.58f);
                float alpha = Mathf.Pow(edge, power);
                texture.SetPixel(x, y, new Color(color.r, color.g, color.b, alpha));
            }
        }
        texture.Apply();
        return texture;
    }
}
