using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Small helpers for building uGUI screens at runtime. The pause menu is not
/// authored in the scene, so every panel, label and button is created here.
/// </summary>
public static class RuntimeUI
{
    private static TMP_FontAsset font;
    private static Sprite roundedRectSprite;
    private static Sprite roundedPanelSprite;
    private static Sprite pillSprite;
    private static Sprite circleSprite;
    private static Sprite gradientPillSprite;
    private static Sprite sliderTrackSprite;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetSprites()
    {
        roundedRectSprite = null;
        roundedPanelSprite = null;
        pillSprite = null;
        circleSprite = null;
        gradientPillSprite = null;
        sliderTrackSprite = null;
    }

    /// <summary>Soft rounded-square sprite for cards and icons (near-square use).</summary>
    public static Sprite RoundedRectSprite
    {
        get
        {
            if (roundedRectSprite == null)
                roundedRectSprite = CreateRoundedSprite(128, 128, 28);
            return roundedRectSprite;
        }
    }

    /// <summary>
    /// Sliced rounded-corner sprite for runtime buttons, save cards and rows.
    /// The 16 px corner radius stays crisp at any width.
    /// </summary>
    public static Sprite RoundedPanelSprite
    {
        get
        {
            if (roundedPanelSprite == null)
                roundedPanelSprite = CreateRoundedSprite(64, 64, 16, new Vector4(18f, 18f, 18f, 18f));
            return roundedPanelSprite;
        }
    }

    /// <summary>Fully rounded pill/capsule sprite for toggle tracks.</summary>
    public static Sprite PillSprite
    {
        get
        {
            if (pillSprite == null)
                pillSprite = CreateRoundedSprite(128, 64, 32);
            return pillSprite;
        }
    }

    /// <summary>Anti-aliased circle sprite for knobs and slider handles.</summary>
    public static Sprite CircleSprite
    {
        get
        {
            if (circleSprite == null)
                circleSprite = CreateRoundedSprite(64, 64, 32);
            return circleSprite;
        }
    }

    /// <summary>
    /// Sliced track sprite with slightly rounded corners (not a full capsule).
    /// Used by every slider track and lava fill in the game.
    /// </summary>
    public static Sprite SliderTrackSprite
    {
        get
        {
            if (sliderTrackSprite == null)
                sliderTrackSprite = CreateRoundedSprite(64, 32, 6f, new Vector4(7f, 7f, 7f, 7f));
            return sliderTrackSprite;
        }
    }

    /// <summary>
    /// Blue-violet-to-hot-pink lava pill with baked gloss used as a fallback
    /// when the PinkBlue lava material is unavailable. Aspect 4:1.
    /// </summary>
    public static Sprite GradientPillSprite
    {
        get
        {
            if (gradientPillSprite == null)
                gradientPillSprite = CreateGradientPillSprite(128, 32);
            return gradientPillSprite;
        }
    }

    private static Sprite CreateGradientPillSprite(int width, int height)
    {
        Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
        {
            name = "RuntimeGradientPill",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.HideAndDontSave
        };

        float halfW = width * 0.5f;
        float halfH = height * 0.5f;
        float radius = Mathf.Min(halfW, halfH);
        float ix = halfW - radius;
        float iy = halfH - radius;
        Color blue = new Color(0.34f, 0.36f, 1f, 1f);
        Color violet = new Color(0.66f, 0.28f, 0.98f, 1f);
        Color pink = new Color(1f, 0.28f, 0.82f, 1f);
        Color32[] pixels = new Color32[width * height];
        for (int y = 0; y < height; y++)
        {
            float v = (y + 0.5f) / height;
            float shade = Mathf.Lerp(0.80f, 1.06f, Mathf.SmoothStep(0f, 1f, v));
            float gloss = Mathf.Clamp01((v - 0.58f) / 0.42f);
            for (int x = 0; x < width; x++)
            {
                float px = x + 0.5f - halfW;
                float py = y + 0.5f - halfH;
                float qx = Mathf.Abs(px) - ix;
                float qy = Mathf.Abs(py) - iy;
                float outside = new Vector2(Mathf.Max(qx, 0f), Mathf.Max(qy, 0f)).magnitude;
                float inside = Mathf.Min(Mathf.Max(qx, qy), 0f);
                float distance = outside + inside - radius;
                float alpha = Mathf.Clamp01(0.5f - distance);

                float t = (x + 0.5f) / width;
                Color color = t < 0.5f
                    ? Color.Lerp(blue, violet, t * 2f)
                    : Color.Lerp(violet, pink, (t - 0.5f) * 2f);
                color.r = Mathf.Clamp01(color.r * shade);
                color.g = Mathf.Clamp01(color.g * shade);
                color.b = Mathf.Clamp01(color.b * shade);
                color = Color.Lerp(color, Color.white, gloss * 0.20f);
                color.a = alpha;
                pixels[y * width + x] = color;
            }
        }
        texture.SetPixels32(pixels);
        texture.Apply(false, false);
        return Sprite.Create(texture, new Rect(0f, 0f, width, height),
            new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
    }

    private static Sprite CreateRoundedSprite(int width, int height, float radius,
        Vector4 border = default)
    {
        Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
        {
            name = "RuntimeRoundedUI",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.HideAndDontSave
        };

        float halfW = width * 0.5f;
        float halfH = height * 0.5f;
        float ix = halfW - radius;
        float iy = halfH - radius;
        Color32[] pixels = new Color32[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float px = x + 0.5f - halfW;
                float py = y + 0.5f - halfH;
                float qx = Mathf.Abs(px) - ix;
                float qy = Mathf.Abs(py) - iy;
                float outside = new Vector2(Mathf.Max(qx, 0f), Mathf.Max(qy, 0f)).magnitude;
                float inside = Mathf.Min(Mathf.Max(qx, qy), 0f);
                float distance = outside + inside - radius;
                float alpha = Mathf.Clamp01(0.5f - distance);
                pixels[y * width + x] = new Color(1f, 1f, 1f, alpha);
            }
        }
        texture.SetPixels32(pixels);
        texture.Apply(false, false);
        return border == default
            ? Sprite.Create(texture, new Rect(0f, 0f, width, height),
                new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect)
            : Sprite.Create(texture, new Rect(0f, 0f, width, height),
                new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, border);
    }

    public static TMP_FontAsset Font
    {
        get
        {
            if (font == null) font = ResolveFont();
            return font;
        }
    }

    private static TMP_FontAsset ResolveFont()
    {
        TMP_FontAsset fallback = TMP_Settings.defaultFontAsset;
        TMP_FontAsset chosen = null;
        TMP_FontAsset[] fonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();

        // The whole game (scene text and runtime panels) uses one display font
        // with Cyrillic, Latin and digits. Match it by name first, then accept
        // the legacy Cyrillic font, then whatever TMP defaults to.
        for (int i = 0; i < fonts.Length; i++)
        {
            TMP_FontAsset candidate = fonts[i];
            if (candidate == null) continue;
            if (candidate.name.IndexOf("Ruslan", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                chosen = candidate;
                break;
            }
        }

        for (int i = 0; chosen == null && i < fonts.Length; i++)
        {
            TMP_FontAsset candidate = fonts[i];
            if (candidate == null) continue;
            if (candidate.name.IndexOf("Cyr", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                chosen = candidate;
                break;
            }
        }

        if (chosen == null) return fallback;

        // The Cyrillic font has letters but no digits or parentheses. Add the
        // built-in Latin font as a glyph fallback so "100%", "(Love)" and
        // numbers inside dialogue render correctly. Runtime-only change; the
        // asset on disk is not modified.
        if (fallback != null && fallback != chosen)
        {
            if (chosen.fallbackFontAssetTable == null)
                chosen.fallbackFontAssetTable = new System.Collections.Generic.List<TMP_FontAsset>();
            if (!chosen.fallbackFontAssetTable.Contains(fallback))
                chosen.fallbackFontAssetTable.Add(fallback);
        }
        return chosen;
    }

    public static GameObject CreateCanvas(string name, int sortingOrder)
    {
        GameObject go = new GameObject(name, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        Canvas canvas = go.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = sortingOrder;

        CanvasScaler scaler = go.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        return go;
    }

    /// <summary>
    /// Finds the authored screen canvas rather than whichever runtime overlay
    /// happens to be first. Persistent debug/readout canvases use bracketed
    /// names and must never become the parent of gameplay HUD elements.
    /// </summary>
    public static Canvas FindAuthoredCanvas()
    {
        Canvas[] canvases = Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include);
        Canvas fallback = null;
        Canvas hudFallback = null;
        for (int i = 0; i < canvases.Length; i++)
        {
            Canvas canvas = canvases[i];
            if (canvas == null || canvas.name.StartsWith("[", System.StringComparison.Ordinal)) continue;

            bool hasHud = canvas.transform.Find("HUD") != null;
            if (hasHud && canvas.name == "Canvas") return canvas;
            if (hasHud && hudFallback == null) hudFallback = canvas;
            if (fallback == null || (fallback.name != "Canvas" && canvas.name == "Canvas"))
                fallback = canvas;
        }
        return hudFallback != null ? hudFallback : fallback;
    }

    public static RectTransform Rect(Transform parent, string name)
    {
        GameObject go = new GameObject(name, typeof(RectTransform));
        RectTransform rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        rect.localScale = Vector3.one;
        return rect;
    }

    public static void Stretch(RectTransform rect, float left = 0f, float bottom = 0f, float right = 0f, float top = 0f)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.offsetMin = new Vector2(left, bottom);
        rect.offsetMax = new Vector2(-right, -top);
    }

    public static void Place(RectTransform rect, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 position, Vector2 size)
    {
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.pivot = pivot;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
    }

    public static Image AddImage(RectTransform rect, Color color, bool raycastTarget = false)
    {
        Image image = rect.gameObject.AddComponent<Image>();
        image.color = color;
        image.raycastTarget = raycastTarget;
        return image;
    }

    public static RawImage AddRawImage(RectTransform rect, Color color)
    {
        RawImage image = rect.gameObject.AddComponent<RawImage>();
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    /// <summary>Adds a sliced rounded-corner Image (buttons, rows, cards).</summary>
    public static Image AddRoundedPanel(RectTransform rect, Color color, bool raycastTarget = false)
    {
        Image image = AddImage(rect, color, raycastTarget);
        image.sprite = RoundedPanelSprite;
        image.type = Image.Type.Sliced;
        return image;
    }

    /// <summary>Rounded panel filled with the shared dark lava background.</summary>
    public static Image AddLavaPanel(RectTransform rect, Color fallbackColor, bool raycastTarget = false)
    {
        Image image = AddRoundedPanel(rect, fallbackColor, raycastTarget);
        LavaLampMaterial.TryApplyBackground(image);
        return image;
    }

    /// <summary>
    /// Small rounded accent strip filled with the bright PinkBlue lava (used
    /// under notifications and as a highlight in dialogs). Falls back to the
    /// supplied flat colour if the material is missing.
    /// </summary>
    public static Image AddLavaAccent(RectTransform rect, Color fallbackColor)
    {
        Image image = AddImage(rect, fallbackColor, false);
        image.sprite = PillSprite;
        if (!LavaLampMaterial.TryApplyPinkBlue(image))
            image.color = fallbackColor;
        return image;
    }

    /// <summary>Turns an existing Image into a sliced rounded panel.</summary>
    public static void ApplyRoundedPanel(Image image)
    {
        if (image == null) return;
        image.sprite = RoundedPanelSprite;
        image.type = Image.Type.Sliced;
    }

    /// <summary>Turns an existing Image into a rounded dark-lava panel.</summary>
    public static void ApplyLavaPanel(Image image)
    {
        ApplyRoundedPanel(image);
        LavaLampMaterial.TryApplyBackground(image);
    }

    public static TextMeshProUGUI AddText(RectTransform rect, string text, float fontSize,
        TextAlignmentOptions alignment, Color color)
    {
        TextMeshProUGUI label = rect.gameObject.AddComponent<TextMeshProUGUI>();
        label.font = Font;
        label.text = text;
        label.fontSize = fontSize;
        label.alignment = alignment;
        label.color = color;
        label.raycastTarget = false;
        label.overflowMode = TextOverflowModes.Overflow;
        return label;
    }

    public static Button AddButton(RectTransform rect, string label, float fontSize, Color background,
        out TextMeshProUGUI labelText)
    {
        Image image = AddImage(rect, background, true);
        image.sprite = RoundedPanelSprite;
        image.type = Image.Type.Sliced;
        Button button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;

        ColorBlock colors = button.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(1.15f, 1.15f, 1.15f, 1f);
        colors.pressedColor = new Color(0.82f, 0.82f, 0.82f, 1f);
        colors.selectedColor = new Color(1.08f, 1.08f, 1.08f, 1f);
        colors.disabledColor = new Color(0.45f, 0.45f, 0.45f, 0.7f);
        colors.fadeDuration = 0.08f;
        button.colors = colors;

        RectTransform textRect = Rect(rect, "Label");
        Stretch(textRect, 10f, 4f, 10f, 4f);
        labelText = AddText(textRect, label, fontSize, TextAlignmentOptions.Center, Color.white);
        return button;
    }

    /// <summary>
    /// Single-line text field for the developer panel. The caller gets both the
    /// live text component and its placeholder so it can style them.
    /// </summary>
    public static TMP_InputField AddInputField(RectTransform rect, string placeholder, int characterLimit,
        out TextMeshProUGUI text, out TextMeshProUGUI placeholderText)
    {
        Image background = AddRoundedPanel(rect, new Color(0.12f, 0.14f, 0.24f, 0.65f), true);
        TMP_InputField field = rect.gameObject.AddComponent<TMP_InputField>();

        RectTransform viewport = Rect(rect, "Text Area");
        Stretch(viewport, 12f, 6f, 12f, 6f);
        viewport.gameObject.AddComponent<RectMask2D>();

        text = AddText(viewport, string.Empty, 22f, TextAlignmentOptions.MidlineLeft, Color.white);
        text.textWrappingMode = TextWrappingModes.NoWrap;

        // The placeholder must live on its own child: a single GameObject can
        // only hold one TextMeshProUGUI, so sharing the viewport silently fails.
        RectTransform placeholderRect = Rect(viewport, "Placeholder");
        Stretch(placeholderRect);
        placeholderText = AddText(placeholderRect, placeholder, 22f, TextAlignmentOptions.MidlineLeft,
            new Color(0.60f, 0.65f, 0.80f, 0.70f));
        placeholderText.textWrappingMode = TextWrappingModes.NoWrap;

        field.textViewport = viewport;
        field.textComponent = text;
        field.placeholder = placeholderText;
        field.targetGraphic = background;
        field.lineType = TMP_InputField.LineType.SingleLine;
        field.contentType = TMP_InputField.ContentType.IntegerNumber;
        field.characterLimit = Mathf.Max(1, characterLimit);
        field.caretWidth = 2;
        field.customCaretColor = true;
        field.caretColor = new Color(1f, 0f, 1f, 1f);
        field.selectionColor = new Color(0.55f, 0.38f, 0.90f, 0.55f);
        field.restoreOriginalTextOnEscape = true;
        return field;
    }

    public static Slider AddSlider(RectTransform rect, float value, out TextMeshProUGUI valueLabel,
        float valueFontSize = 22f, float valueWidth = 58f)
    {
        const float knobSize = 38f;
        const float knobPad = knobSize * 0.5f;
        const float chipGap = 12f;

        Slider slider = rect.gameObject.AddComponent<Slider>();
        float chipWidth = Mathf.Max(48f, valueWidth + 4f);
        float rightReserve = knobPad + chipGap + chipWidth;

        // Invisible full-height click/drag area over the whole track.
        RectTransform hitArea = Rect(rect, "Hit Area");
        Stretch(hitArea, 0f, 0f, chipWidth + 4f, 0f);
        Image hitImage = AddImage(hitArea, Color.clear, true);
        hitImage.sprite = SliderTrackSprite;
        hitImage.type = Image.Type.Sliced;

        RectTransform glow = Rect(rect, "Glow");
        StretchSliderPart(glow, knobPad, rightReserve, 28f);
        Image glowImage = AddImage(glow, new Color(0.72f, 0.32f, 1f, 0.15f));
        glowImage.sprite = SliderTrackSprite;
        glowImage.type = Image.Type.Sliced;

        // Slightly rounded pure-black track.
        RectTransform background = Rect(rect, "Background");
        StretchSliderPart(background, knobPad, rightReserve, 16f);
        Image trackImage = AddImage(background, Color.black);
        trackImage.sprite = SliderTrackSprite;
        trackImage.type = Image.Type.Sliced;

        // PinkBlue lava progress fill clipped to the rounded track silhouette.
        RectTransform fillArea = Rect(rect, "Fill Area");
        StretchSliderPart(fillArea, knobPad, rightReserve, 16f);
        RectTransform fill = Rect(fillArea, "Fill");
        Stretch(fill);
        Image fillImage = AddImage(fill, Color.white);
        if (LavaLampMaterial.TryApplyPinkBlue(fillImage))
        {
            fillImage.sprite = SliderTrackSprite;
            fillImage.type = Image.Type.Sliced;
        }
        else
        {
            fillImage.sprite = GradientPillSprite;
            fillImage.type = Image.Type.Filled;
            fillImage.fillMethod = Image.FillMethod.Horizontal;
            fillImage.fillOrigin = (int)Image.OriginHorizontal.Left;
            fillImage.fillAmount = Mathf.Clamp01(value);
        }

        RectTransform handleArea = Rect(rect, "Handle Slide Area");
        StretchSliderPart(handleArea, knobPad, rightReserve, knobSize);
        RectTransform handle = Rect(handleArea, "Handle");
        handle.anchorMin = new Vector2(0f, 0f);
        handle.anchorMax = new Vector2(0f, 1f);
        handle.pivot = new Vector2(0.5f, 0.5f);
        handle.anchoredPosition = Vector2.zero;
        handle.sizeDelta = new Vector2(knobSize, 0f);
        DecorateSliderHandle(handle, knobSize, out Image halo);

        // Rounded value chip on the right so the percentage reads as part of the
        // control instead of floating plain text.
        RectTransform chip = Rect(rect, "ValueChip");
        Place(chip, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
            new Vector2(1f, 0.5f), Vector2.zero, new Vector2(chipWidth, 44f));
        AddRoundedPanel(chip, new Color(0.03f, 0.04f, 0.09f, 0.72f));

        RectTransform valueRect = Rect(rect, "Value");
        Place(valueRect, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
            new Vector2(1f, 0.5f), Vector2.zero, new Vector2(chipWidth, 44f));
        valueLabel = AddText(valueRect, Mathf.RoundToInt(value * 100f) + "%", valueFontSize,
            TextAlignmentOptions.MidlineRight, Color.white);
        valueLabel.margin = new Vector4(4f, 0f, 10f, 0f);

        slider.fillRect = fill;
        slider.handleRect = handle;
        slider.targetGraphic = handle.GetComponent<Image>();
        slider.direction = Slider.Direction.LeftToRight;
        slider.minValue = 0f;
        slider.maxValue = 1f;
        slider.wholeNumbers = false;
        slider.value = Mathf.Clamp01(value);

        RuntimeSliderVisuals visuals = rect.gameObject.AddComponent<RuntimeSliderVisuals>();
        visuals.Configure(handle, halo, glowImage);
        return slider;
    }

    /// <summary>Anchors a slider sub-rect across the parent with fixed height, centered vertically.</summary>
    public static void StretchSliderPart(RectTransform part, float left, float right,
        float height, float centerY = 0f)
    {
        part.anchorMin = new Vector2(0f, 0.5f);
        part.anchorMax = new Vector2(1f, 0.5f);
        part.pivot = new Vector2(0.5f, 0.5f);
        part.offsetMin = new Vector2(left, centerY - height * 0.5f);
        part.offsetMax = new Vector2(-right, centerY + height * 0.5f);
    }

    /// <summary>
    /// Width/height of the authored main-menu emblem in its local units (four
    /// 100 px quadrants centered at +/-74.9). Used to scale the handle logo to
    /// any slider size while keeping its exact proportions.
    /// </summary>
    public const float SliderLogoExtent = 249.8f;

    /// <summary>
    /// Gives a slider handle a transparent raycast target and the authored
    /// main-menu Title/Logo emblem scaled to the handle size. The emblem keeps
    /// its original blue/pink quadrant colours; only raycasts are disabled.
    /// The caller owns the handle RectTransform and its Slider-driven anchors.
    /// </summary>
    public static void DecorateSliderHandle(RectTransform handle, float diameter, out Image halo)
    {
        Image hit = handle.GetComponent<Image>();
        if (hit == null) hit = handle.gameObject.AddComponent<Image>();
        hit.sprite = CircleSprite;
        hit.color = Color.clear;
        hit.raycastTarget = true;
        halo = null;

        GameObject prefab = Resources.Load<GameObject>("UI/LoadingLogo");
        if (prefab != null)
        {
            GameObject logo = Object.Instantiate(prefab, handle, false);
            logo.name = "Logo";
            RectTransform logoRect = logo.transform as RectTransform;
            if (logoRect != null)
            {
                logoRect.anchorMin = new Vector2(0.5f, 0.5f);
                logoRect.anchorMax = new Vector2(0.5f, 0.5f);
                logoRect.pivot = new Vector2(0.5f, 0.5f);
                logoRect.anchoredPosition = Vector2.zero;
                logoRect.localRotation = Quaternion.identity;
                logoRect.localScale = Vector3.one * (diameter / SliderLogoExtent);
            }

            Image[] images = logo.GetComponentsInChildren<Image>(true);
            for (int i = 0; i < images.Length; i++)
                images[i].raycastTarget = false;
            return;
        }

        // Safety fallback if the authored logo prefab is missing.
        RectTransform fallback = Rect(handle, "Logo");
        Place(fallback, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), Vector2.zero,
            new Vector2(diameter * 0.62f, diameter * 0.62f));
        fallback.localRotation = Quaternion.Euler(0f, 0f, 45f);
        Image mark = AddImage(fallback, Color.white);
        mark.sprite = RoundedRectSprite;
        mark.raycastTarget = false;
    }

    public static Texture2D CreateVerticalGradient(Color top, Color bottom, int height = 128)
    {
        Texture2D texture = new Texture2D(2, Mathf.Max(2, height), TextureFormat.RGBA32, false);
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.filterMode = FilterMode.Bilinear;
        for (int y = 0; y < texture.height; y++)
        {
            float t = texture.height <= 1 ? 0f : (float)y / (texture.height - 1);
            Color color = Color.Lerp(bottom, top, t);
            texture.SetPixel(0, y, color);
            texture.SetPixel(1, y, color);
        }
        texture.Apply();
        return texture;
    }
}


/// <summary>
/// Small unscaled-time hover/drag feedback for runtime sliders: the orb grows
/// slightly and its halo brightens while the pointer is over or dragging it.
/// </summary>
public sealed class RuntimeSliderVisuals : MonoBehaviour,
    IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler
{
    private RectTransform handle;
    private Image halo;
    private Image glow;
    private Color haloColor = Color.white;
    private Color glowColor = Color.white;
    private bool hovered;
    private bool dragging;
    private float amount;

    public void Configure(RectTransform handleRect, Image haloImage, Image glowImage)
    {
        handle = handleRect;
        halo = haloImage;
        glow = glowImage;
        if (halo != null) haloColor = halo.color;
        if (glow != null) glowColor = glow.color;
    }

    private void OnDisable()
    {
        hovered = false;
        dragging = false;
        amount = 0f;
        Apply();
    }

    public void OnPointerEnter(PointerEventData eventData) { hovered = true; }
    public void OnPointerExit(PointerEventData eventData) { hovered = false; }

    public void OnPointerDown(PointerEventData eventData)
    {
        if (eventData != null && eventData.button != PointerEventData.InputButton.Left) return;
        dragging = true;
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        if (eventData != null && eventData.button != PointerEventData.InputButton.Left) return;
        dragging = false;
    }

    private void Update()
    {
        float target = dragging ? 1f : hovered ? 0.65f : 0f;
        amount = Mathf.MoveTowards(amount, target, 6f * Time.unscaledDeltaTime);
        Apply();
    }

    private void Apply()
    {
        if (handle != null)
        {
            Vector3 scale = Vector3.one * Mathf.Lerp(1f, 1.12f, amount);
            if (!handle.localScale.Equals(scale)) handle.localScale = scale;
        }
        if (halo != null)
        {
            Color c = haloColor;
            c.a = Mathf.Lerp(0.18f, 0.42f, amount);
            if (!halo.color.Equals(c)) halo.color = c;
        }
        if (glow != null)
        {
            Color c = glowColor;
            c.a = Mathf.Lerp(0.14f, 0.28f, amount);
            if (!glow.color.Equals(c)) glow.color = c;
        }
    }
}
