using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Small helpers for building uGUI screens at runtime. The pause menu is not
/// authored in the scene, so every panel, label and button is created here.
/// </summary>
public static class RuntimeUI
{
    private static TMP_FontAsset font;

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
        Image background = AddImage(rect, new Color(0f, 0f, 0f, 0.39f), true);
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
        Slider slider = rect.gameObject.AddComponent<Slider>();

        RectTransform background = Rect(rect, "Background");
        Stretch(background, 0f, 11f, valueWidth + 8f, 11f);
        // The track must accept pointer events, otherwise clicking a point on the
        // bar (rather than grabbing the tiny handle) does nothing.
        AddImage(background, new Color(0.08f, 0.09f, 0.15f, 0.9f), true);

        RectTransform fillArea = Rect(rect, "Fill Area");
        Stretch(fillArea, 8f, 11f, valueWidth + 16f, 11f);
        RectTransform fill = Rect(fillArea, "Fill");
        Stretch(fill);
        AddImage(fill, new Color(0f, 0f, 1f, 1f));

        RectTransform handleArea = Rect(rect, "Handle Slide Area");
        Stretch(handleArea, 0f, 0f, valueWidth + 8f, 0f);
        RectTransform handle = Rect(handleArea, "Handle");
        Place(handle, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0.5f, 0.5f),
            Vector2.zero, new Vector2(26f, 26f));
        Image handleImage = AddImage(handle, new Color(1f, 0f, 1f, 1f), true);

        RectTransform valueRect = Rect(rect, "Value");
        Place(valueRect, new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(1f, 0.5f),
            Vector2.zero, new Vector2(valueWidth, 0f));
        valueLabel = AddText(valueRect, Mathf.RoundToInt(value * 100f) + "%", valueFontSize,
            TextAlignmentOptions.Right, Color.white);

        slider.fillRect = fill;
        slider.handleRect = handle;
        slider.targetGraphic = handleImage;
        slider.direction = Slider.Direction.LeftToRight;
        slider.minValue = 0f;
        slider.maxValue = 1f;
        slider.wholeNumbers = false;
        slider.value = Mathf.Clamp01(value);
        return slider;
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
