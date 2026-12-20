using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Boss HUD built at runtime: no backing plate, just the two mech health sliders
/// (Rose pink on the left, Blu blue on the right) split by a thin white line, the
/// boss name centred above them, and the player's tactility charge as a small
/// white line underneath.
/// </summary>
[DisallowMultipleComponent]
public class BossHealthUI : MonoBehaviour
{
    private const string BossNameRu = "Меха любовь";

    // The two authored interface colours. Do not tint or blend these.
    private static readonly Color RoseColor = new Color(1f, 0f, 1f, 1f);
    private static readonly Color BluColor = new Color(0f, 0f, 1f, 1f);
    private static readonly Color DividerColor = new Color(1f, 1f, 1f, 0.95f);
    private static readonly Color NameColor = new Color(1f, 1f, 1f, 0.98f);
    private static readonly Color TrackColor = new Color(1f, 1f, 1f, 0.16f);
    private static readonly Color TactilityColor = new Color(1f, 1f, 1f, 0.95f);

    private const float SliderWidth = 400f;
    private const float SliderHeight = 22f;
    private const float SliderOffset = SliderWidth * 0.5f + 12f;
    private const float SliderY = 2f;
    private const float TactilityWidth = 600f;
    private const float TactilityHeight = 5f;
    private const float TactilityY = -22f;
    private const float BossTactilityY = -34f;
    private const float BossTactilityHeight = 4f;

    private BossHealth health;
    private Slider roseSlider;
    private Slider bluSlider;
    private TextMeshProUGUI nameLabel;
    private Image tactilityFill;
    private Image bossTactilityFill;

    private static readonly Color BossTactilityColor = new Color(0.35f, 0.95f, 1f, 0.95f);

    private static Sprite whiteSprite;

    /// <summary>Creates (or reuses) the boss HUD under the scene canvas.</summary>
    public static BossHealthUI Create(BossHealth health)
    {
        BossHealthUI existing = FindAnyObjectByType<BossHealthUI>(FindObjectsInactive.Include);
        if (existing != null)
        {
            existing.Bind(health);
            return existing;
        }

        Canvas canvas = FindHudCanvas();
        if (canvas == null)
        {
            GameObject canvasObject = new GameObject("BossHUDCanvas",
                typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvas = canvasObject.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 250;
        }

        GameObject root = new GameObject("BossHealthUI",
            typeof(RectTransform), typeof(CanvasRenderer), typeof(BossHealthUI));
        root.transform.SetParent(canvas.transform, false);
        root.transform.SetAsLastSibling();

        BossHealthUI ui = root.GetComponent<BossHealthUI>();
        ui.Build();
        ui.Bind(health);
        return ui;
    }

    /// <summary>
    /// Picks the gameplay overlay canvas. The scene-fade canvas is created at
    /// runtime and must be skipped: it fades its CanvasGroup out, which would
    /// hide the boss bar together with the scene.
    /// </summary>
    private static Canvas FindHudCanvas()
    {
        Canvas[] canvases = FindObjectsByType<Canvas>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);

        Canvas fallback = null;
        for (int i = 0; i < canvases.Length; i++)
        {
            Canvas candidate = canvases[i];
            if (candidate == null || candidate.renderMode != RenderMode.ScreenSpaceOverlay)
                continue;
            if (candidate.gameObject.name == "[SceneFade]") continue;
            if (candidate.gameObject.name == "Canvas") return candidate;
            if (fallback == null) fallback = candidate;
        }
        return fallback;
    }

    public void Bind(BossHealth target)
    {
        if (health == target) { Refresh(); return; }
        if (health != null) health.Changed -= OnHealthChanged;
        health = target;
        if (health != null) health.Changed += OnHealthChanged;
        Refresh();
        RefreshName();
        gameObject.SetActive(true);
        transform.SetAsLastSibling();
    }

    private void OnEnable()
    {
        Localization.LanguageChanged += RefreshName;
    }

    private void OnDisable()
    {
        Localization.LanguageChanged -= RefreshName;
    }

    public void Hide()
    {
        gameObject.SetActive(false);
    }

    public void Show()
    {
        gameObject.SetActive(true);
        transform.SetAsLastSibling();
        RefreshName();
        Refresh();
    }

    private void OnDestroy()
    {
        if (health != null) health.Changed -= OnHealthChanged;
    }

    private void OnHealthChanged(BossHealth _) => Refresh();

    private void RefreshName()
    {
        if (nameLabel != null) nameLabel.text = Localization.T(BossNameRu);
    }

    private void Update()
    {
        // The tactility lines are live values, not boss health events.
        PlayerHealth player = PlayerHealth.Instance;
        float value = player != null ? Mathf.Clamp01(player.Tactility) : 0f;
        if (tactilityFill != null)
        {
            tactilityFill.fillAmount = value;

            // A full meter pulses cyan-pink so the heal is obvious during a fight.
            if (value >= 1f)
            {
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 7.5f);
                tactilityFill.color = Color.Lerp(TactilityColor,
                    new Color(0.35f, 0.95f, 1f, 1f), pulse);
            }
            else
            {
                tactilityFill.color = TactilityColor;
            }
        }

        // Mecha Love charges his own slower heal meter. It is reset by damage
        // and, when full, restores his HP.
        float bossValue = health != null ? Mathf.Clamp01(health.Tactility) : 0f;
        if (bossTactilityFill != null)
        {
            bossTactilityFill.fillAmount = bossValue;
            if (bossValue >= 1f)
            {
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 6.5f);
                bossTactilityFill.color = Color.Lerp(BossTactilityColor,
                    new Color(1f, 0.22f, 0.72f, 1f), pulse);
            }
            else
            {
                bossTactilityFill.color = BossTactilityColor;
            }
        }
    }

    private void Build()
    {
        RectTransform rect = GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = new Vector2(0f, -28f);
        rect.sizeDelta = new Vector2(900f, 96f);

        // No backing plate: the bar is just the two sliders and the lines.

        RectTransform nameRect = RuntimeUI.Rect(transform, "BossName");
        RuntimeUI.Place(nameRect, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), new Vector2(0f, 34f), new Vector2(860f, 30f));
        nameLabel = RuntimeUI.AddText(nameRect, Localization.T(BossNameRu), 28f,
            TextAlignmentOptions.Center, NameColor);
        nameLabel.characterSpacing = 1.5f;

        // Rose (pink) owns the left half, Blu (blue) the right half.
        BuildHalf("Rose", -SliderOffset, RoseColor, false, out roseSlider);
        BuildHalf("Blu", SliderOffset, BluColor, true, out bluSlider);

        // Thin white separator between the two sliders.
        MakeRect(transform, "Divider", new Vector2(0f, SliderY),
            new Vector2(3f, 28f), DividerColor);

        // Player tactility charge as a small line under the HP bars.
        RectTransform track = RuntimeUI.Rect(transform, "Tactility");
        RuntimeUI.Place(track, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), new Vector2(0f, TactilityY),
            new Vector2(TactilityWidth, TactilityHeight));
        RuntimeUI.AddImage(track, TrackColor);

        RectTransform fillRect = RuntimeUI.Rect(track, "Fill");
        RuntimeUI.Stretch(fillRect);
        tactilityFill = RuntimeUI.AddImage(fillRect, TactilityColor);
        tactilityFill.sprite = WhiteSprite();
        tactilityFill.type = Image.Type.Filled;
        tactilityFill.fillMethod = Image.FillMethod.Horizontal;
        tactilityFill.fillOrigin = 0;
        tactilityFill.fillAmount = 0f;

        // Mecha Love's own slow heal charge, a second thin line below the player's.
        RectTransform bossTrack = RuntimeUI.Rect(transform, "BossTactility");
        RuntimeUI.Place(bossTrack, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), new Vector2(0f, BossTactilityY),
            new Vector2(TactilityWidth, BossTactilityHeight));
        RuntimeUI.AddImage(bossTrack, TrackColor);

        RectTransform bossFillRect = RuntimeUI.Rect(bossTrack, "Fill");
        RuntimeUI.Stretch(bossFillRect);
        bossTactilityFill = RuntimeUI.AddImage(bossFillRect, BossTactilityColor);
        bossTactilityFill.sprite = WhiteSprite();
        bossTactilityFill.type = Image.Type.Filled;
        bossTactilityFill.fillMethod = Image.FillMethod.Horizontal;
        bossTactilityFill.fillOrigin = 0;
        bossTactilityFill.fillAmount = 0f;

        RefreshName();
    }

    private void BuildHalf(string id, float x, Color fillColor, bool rightToLeft,
        out Slider slider)
    {
        RectTransform root = RuntimeUI.Rect(transform, id + "Slider");
        RuntimeUI.Place(root, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), new Vector2(x, SliderY),
            new Vector2(SliderWidth, SliderHeight));

        slider = root.gameObject.AddComponent<Slider>();
        slider.transition = Selectable.Transition.None;
        slider.interactable = false;
        slider.direction = rightToLeft ? Slider.Direction.RightToLeft
            : Slider.Direction.LeftToRight;
        slider.minValue = 0f;
        slider.maxValue = BossHealth.MaxHalfHp;
        slider.wholeNumbers = true;
        slider.value = BossHealth.MaxHalfHp;

        // Quiet track so an empty half still reads as a bar, not a gap.
        RectTransform trackRect = RuntimeUI.Rect(root, "Background");
        RuntimeUI.Stretch(trackRect, 0f, 8f, 0f, 8f);
        Image track = RuntimeUI.AddImage(trackRect, TrackColor);
        track.sprite = WhiteSprite();

        RectTransform fillArea = RuntimeUI.Rect(root, "Fill Area");
        RuntimeUI.Stretch(fillArea, 1f, 8f, 1f, 8f);
        RectTransform fillRect = RuntimeUI.Rect(fillArea, "Fill");
        RuntimeUI.Stretch(fillRect);
        Image fill = RuntimeUI.AddImage(fillRect, fillColor);
        fill.sprite = WhiteSprite();

        RectTransform handleArea = RuntimeUI.Rect(root, "Handle Slide Area");
        RuntimeUI.Stretch(handleArea);
        RectTransform handleRect = RuntimeUI.Rect(handleArea, "Handle");
        handleRect.sizeDelta = new Vector2(6f, 0f);
        Image handle = RuntimeUI.AddImage(handleRect, fillColor);
        handle.sprite = WhiteSprite();

        slider.fillRect = fillRect;
        slider.handleRect = handleRect;
        slider.targetGraphic = handle;
    }

    private void Refresh()
    {
        if (health == null) return;
        if (roseSlider != null) roseSlider.value = health.RoseHp;
        if (bluSlider != null) bluSlider.value = health.BluHp;
    }

    private static Image MakeRect(Transform parent, string name, Vector2 position,
        Vector2 size, Color color)
    {
        GameObject go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.transform.SetParent(parent, false);

        RectTransform rect = go.GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = position;
        rect.sizeDelta = size;

        Image image = go.GetComponent<Image>();
        image.sprite = WhiteSprite();
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    private static Sprite WhiteSprite()
    {
        if (whiteSprite != null) return whiteSprite;

        Texture2D texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
        texture.name = "BossHUDWhite";
        texture.hideFlags = HideFlags.HideAndDontSave;
        texture.SetPixel(0, 0, Color.white);
        texture.Apply();

        whiteSprite = Sprite.Create(texture, new Rect(0f, 0f, 1f, 1f), new Vector2(0.5f, 0.5f), 1f);
        whiteSprite.name = "BossHUDWhite";
        whiteSprite.hideFlags = HideFlags.HideAndDontSave;
        return whiteSprite;
    }
}
