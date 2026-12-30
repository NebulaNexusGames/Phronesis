using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Short-lived screen-space damage value anchored to a world position.
/// Values are never zero: non-positive hits are ignored and positive hits are clamped to 1.
/// </summary>
[DisallowMultipleComponent]
public sealed class DamageNumber : MonoBehaviour
{
    private const int DamageCanvasOrder = 1001;
    private static Canvas damageCanvas;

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

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        // A fallback canvas may survive Enter Play Mode with domain reload off.
        // Resolve it by name on the next spawn instead of retaining a stale ref.
        damageCanvas = null;
    }

    /// <summary>Spawns a mob value with the white-to-red damage scale.</summary>
    public static void Spawn(int amount, Vector3 worldPosition)
    {
        Spawn(amount, worldPosition, GetDamageColor(amount));
    }

    /// <summary>
    /// Spawns a value with a caller-supplied colour. Mob callers use the
    /// two-argument overload so their colour is derived from the applied damage.
    /// </summary>
    public static void Spawn(int amount, Vector3 worldPosition, Color color)
    {
        if (amount <= 0) return;
        GameSettings.EnsureLoaded();
        if (!GameSettings.DamageNumbersEnabled) return;
        if (GameFlow.Paused || GameFlow.PhotoMode || ReplayManager.IsPlaying ||
            ACEReplayIntegration.BlocksPauseMenu) return;

        Canvas canvas = EnsureCanvas();
        Camera cam = ResolveCamera();
        if (canvas == null || cam == null) return;

        Vector3 screen = cam.WorldToScreenPoint(worldPosition);
        if (screen.z <= 0f) return;

        RectTransform canvasRect = canvas.transform as RectTransform;
        if (canvasRect == null) return;

        // A newly-created overlay can have a zero-sized rect for its first
        // layout pass. Force one layout before projecting the world point.
        Canvas.ForceUpdateCanvases();
        if (canvasRect.rect.width <= 0f || canvasRect.rect.height <= 0f)
        {
            canvasRect.sizeDelta = new Vector2(Screen.width, Screen.height);
            Canvas.ForceUpdateCanvases();
        }

        Camera uiCamera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : cam;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                canvasRect, screen, uiCamera, out Vector2 local)) return;

        GameObject go = new GameObject("DamageNumber", typeof(RectTransform),
            typeof(CanvasRenderer), typeof(CanvasGroup));
        go.transform.SetParent(canvas.transform, false);

        RectTransform labelRect = go.GetComponent<RectTransform>();
        labelRect.anchorMin = new Vector2(0.5f, 0.5f);
        labelRect.anchorMax = new Vector2(0.5f, 0.5f);
        labelRect.pivot = new Vector2(0.5f, 0.5f);
        labelRect.sizeDelta = new Vector2(180f, 64f);
        Vector2 anchored = local + new Vector2(Random.Range(-14f, 14f), 0f);
        labelRect.anchoredPosition = ClampToCanvas(anchored, canvasRect, labelRect);

        CanvasGroup canvasGroup = go.GetComponent<CanvasGroup>();
        canvasGroup.alpha = 1f;
        canvasGroup.interactable = false;
        canvasGroup.blocksRaycasts = false;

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
        entry.Begin(labelRect, canvasGroup, canvasRect);
    }

    /// <summary>
    /// One damage is white, ten or more is pure red, with a continuous scale
    /// between them. Colour is based on damage, not on the label's lifetime.
    /// </summary>
    public static Color GetDamageColor(int amount)
    {
        float t = Mathf.Clamp01((amount - 1f) / 9f);
        return Color.Lerp(Color.white, Color.red, t);
    }

    private static Canvas EnsureCanvas()
    {
        // The authored gameplay canvas is preferred. The fallback is isolated
        // in its own persistent canvas and is never used as a gameplay HUD parent.
        Canvas authored = RuntimeUI.FindAuthoredCanvas();
        if (authored != null) return authored;

        if (damageCanvas != null)
        {
            ConfigureFallbackCanvas(damageCanvas);
            return damageCanvas;
        }

        Canvas[] existing = Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include);
        for (int i = 0; i < existing.Length; i++)
        {
            if (existing[i] != null && existing[i].name == "[DamageNumbers]")
            {
                damageCanvas = existing[i];
                if (damageCanvas.transform.parent == null)
                    Object.DontDestroyOnLoad(damageCanvas.gameObject);
                ConfigureFallbackCanvas(damageCanvas);
                return damageCanvas;
            }
        }

        GameObject host = RuntimeUI.CreateCanvas("[DamageNumbers]", DamageCanvasOrder);
        Object.DontDestroyOnLoad(host);
        damageCanvas = host.GetComponent<Canvas>();
        ConfigureFallbackCanvas(damageCanvas);
        return damageCanvas;
    }

    private static void ConfigureFallbackCanvas(Canvas canvas)
    {
        if (canvas == null) return;
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = DamageCanvasOrder;
        GraphicRaycaster raycaster = canvas.GetComponent<GraphicRaycaster>();
        if (raycaster != null) raycaster.enabled = false;
    }

    private static Camera ResolveCamera()
    {
        if (Camera.main != null) return Camera.main;

        Camera[] cameras = Object.FindObjectsByType<Camera>(FindObjectsInactive.Exclude);
        for (int i = 0; i < cameras.Length; i++)
            if (cameras[i] != null && cameras[i].isActiveAndEnabled) return cameras[i];
        return null;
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

        bool modal = GameFlow.Paused || GameFlow.PhotoMode;
        group.alpha = modal ? 0f : 1f - t * t;

        // Absolute expiry survives inventory/dialogue UI hiding this object. If it
        // is re-enabled after the deadline it is destroyed on the very next frame.
        if (now >= expireAt) Destroy(gameObject);
    }
}
