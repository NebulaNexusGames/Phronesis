using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Short unscaled screen-space flash used when the player takes damage.
/// It only creates a transparent UI image; it does not change animation state.
/// </summary>
public static class DamageFlash
{
    private static DamageFlashOverlay overlay;
    private static bool replaySuppressed;
    public static bool ReplaySuppressed => replaySuppressed || ReplayManager.IsPlaying;

    public static void SetReplaySuppressed(bool suppressed)
    {
        replaySuppressed = suppressed;
        if (overlay != null && suppressed) overlay.Clear();
    }

    public static void Show(Color color, float duration = 0.35f)
    {
        if (ReplaySuppressed) return;
        Canvas canvas = Object.FindAnyObjectByType<Canvas>();
        if (canvas == null) return;

        if (overlay == null || overlay.transform.parent != canvas.transform)
        {
            GameObject go = new GameObject("DamageFlash", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            go.transform.SetParent(canvas.transform, false);
            go.transform.SetAsLastSibling();

            RectTransform rect = go.GetComponent<RectTransform>();
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            Image image = go.GetComponent<Image>();
            image.raycastTarget = false;

            overlay = go.AddComponent<DamageFlashOverlay>();
            overlay.image = image;
        }

        overlay.Show(color, duration);
    }
}

[DisallowMultipleComponent]
internal sealed class DamageFlashOverlay : MonoBehaviour
{
    [HideInInspector] public Image image;

    private float age;
    private float duration;
    private Color baseColor;
    private bool active;

    public void Show(Color color, float lifetime)
    {
        baseColor = color;
        duration = Mathf.Max(0.05f, lifetime);
        age = 0f;
        active = true;
        if (image != null) image.color = baseColor;
    }

    public void Clear()
    {
        active = false;
        age = 0f;
        if (image != null)
        {
            Color color = image.color;
            color.a = 0f;
            image.color = color;
        }
    }

    private void Update()
    {
        if (DamageFlash.ReplaySuppressed)
        {
            Clear();
            return;
        }
        if (!active || image == null) return;

        age += Time.unscaledDeltaTime;
        float t = Mathf.Clamp01(age / duration);
        Color color = baseColor;
        color.a = baseColor.a * (1f - t * t);
        image.color = color;

        if (t >= 1f)
        {
            active = false;
            color.a = 0f;
            image.color = color;
        }
    }
}
