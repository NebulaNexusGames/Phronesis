using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Short-lived screen-space damage value anchored to a world position.
/// Values are never zero: non-positive hits are ignored and positive hits are clamped to 1.
/// </summary>
[DisallowMultipleComponent]
public sealed class DamageNumber : MonoBehaviour
{
    [SerializeField] private float duration = 0.85f;
    [SerializeField] private float risePixels = 62f;

    private RectTransform rect;
    private CanvasGroup group;
    private RectTransform canvasRect;
    private Vector2 startPosition;
    private float startAt;
    private float expireAt;
    private float lifetime;
    private bool initialised;

    public static void Spawn(int amount, Vector3 worldPosition, Color color)
    {
        if (amount <= 0) return;

        Camera cam = Camera.main != null ? Camera.main : Object.FindAnyObjectByType<Camera>();
        Canvas canvas = Object.FindAnyObjectByType<Canvas>();
        if (cam == null || canvas == null) return;

        Vector3 screen = cam.WorldToScreenPoint(worldPosition);
        if (screen.z <= 0f) return;

        RectTransform canvasRect = canvas.transform as RectTransform;
        if (canvasRect == null) return;

        Camera uiCamera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : cam;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect, screen, uiCamera, out Vector2 local))
            return;

        GameObject go = new GameObject("DamageNumber", typeof(RectTransform), typeof(CanvasGroup));
        go.transform.SetParent(canvas.transform, false);

        RectTransform rect = go.GetComponent<RectTransform>();
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = new Vector2(180f, 64f);
        Vector2 anchored = local + new Vector2(Random.Range(-14f, 14f), 0f);
        rect.anchoredPosition = ClampToCanvas(anchored, canvasRect, rect);

        CanvasGroup group = go.GetComponent<CanvasGroup>();
        group.alpha = 1f;
        group.interactable = false;
        group.blocksRaycasts = false;

        Text label = go.AddComponent<Text>();
        label.font = ResolveFont();
        label.fontSize = 38;
        label.fontStyle = FontStyle.Bold;
        label.alignment = TextAnchor.MiddleCenter;
        label.color = color;
        label.raycastTarget = false;
        label.text = Mathf.Max(1, amount).ToString();

        Outline outline = go.AddComponent<Outline>();
        outline.effectColor = new Color(0f, 0f, 0f, 0.9f);
        outline.effectDistance = new Vector2(2f, -2f);

        DamageNumber entry = go.AddComponent<DamageNumber>();
        entry.Begin(rect, group, canvasRect);
    }

    /// <summary>Keeps the whole label on screen, including targets near the bottom edge.</summary>
    private static Vector2 ClampToCanvas(Vector2 position, RectTransform root, RectTransform label)
    {
        Rect area = root.rect;
        float halfWidth = label.sizeDelta.x * 0.5f + 12f;
        float halfHeight = label.sizeDelta.y * 0.5f + 12f;

        float x = position.x;
        float minX = area.xMin + halfWidth;
        float maxX = area.xMax - halfWidth;
        x = minX > maxX ? area.center.x : Mathf.Clamp(x, minX, maxX);

        float y = position.y;
        float minY = area.yMin + halfHeight;
        float maxY = area.yMax - halfHeight;
        y = minY > maxY ? area.center.y : Mathf.Clamp(y, minY, maxY);

        return new Vector2(x, y);
    }

    private static Font ResolveFont()
    {
        Font font = Resources.Load<Font>("Fonts/RuslanDisplay");
        if (font == null) font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (font == null) font = Resources.GetBuiltinResource<Font>("Arial.ttf");
        if (font == null) font = Font.CreateDynamicFontFromOSFont("Arial", 32);
        return font;
    }

    private void Begin(RectTransform targetRect, CanvasGroup targetGroup, RectTransform targetCanvasRect)
    {
        rect = targetRect;
        group = targetGroup;
        canvasRect = targetCanvasRect;
        startPosition = rect.anchoredPosition;
        lifetime = Mathf.Max(0.1f, duration);
        startAt = Time.unscaledTime;
        expireAt = startAt + lifetime;
        initialised = true;
    }

    /// <summary>
    /// Uses unscaled time. A paused game, dialogue freeze or disabled HUD must never
    /// leave a damage value stranded on screen.
    /// </summary>
    private void Update()
    {
        if (!initialised || rect == null || group == null) return;

        float now = Time.unscaledTime;
        float t = Mathf.Clamp01((now - startAt) / lifetime);

        if (canvasRect != null)
            rect.anchoredPosition = ClampToCanvas(startPosition + Vector2.up * risePixels * t, canvasRect, rect);
        group.alpha = 1f - t * t;

        // Absolute expiry survives inventory/dialogue UI hiding this object. If it
        // is re-enabled after the deadline it is destroyed on the very next frame.
        if (now >= expireAt) Destroy(gameObject);
    }
}
