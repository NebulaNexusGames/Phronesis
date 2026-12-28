using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Menu button hover: the label itself is filled with the bright PinkBlue lava
/// material and returns to its original white font material when the pointer
/// leaves. No extra frame/overlay is added over the authored background.
/// </summary>
[DisallowMultipleComponent]
public sealed class MenuButtonHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    // Authored interface accents: exactly #0000FF and #FF00FF.
    public static readonly Color Blue = new Color(0f, 0f, 1f);
    public static readonly Color Pink = new Color(1f, 0f, 1f);

    [SerializeField] private float fadeSpeed = 7f;
    [SerializeField, Range(1f, 1.2f)] private float hoverScale = 1.08f;
    [SerializeField] private float iconSize = 90f;
    [SerializeField] private float iconGap = 18f;
    [SerializeField] private float iconSpinDuration = 0.55f;

    /// <summary>
    /// Can be switched off for a button whose label must not switch to the
    /// lava-lamp material on hover. Defaults to on for every menu button.
    /// </summary>
    [SerializeField] private bool lavaLamp = true;

    public bool LavaLamp
    {
        get { return lavaLamp; }
        set { lavaLamp = value; }
    }

    private TMP_Text label;
    private Image background;
    private Color baseColor = Color.white;
    private float amount;
    private bool hovered;
    private Vector3 baseScale = Vector3.one;
    private Material originalFontMaterial;
    private Material lavaTextMaterial;
    private bool labelCaptured;

    private RectTransform iconRoot;
    private Image iconBase;
    private Image iconHover;
    private Image iconMaterialTarget;
    private Material originalIconMaterial;
    private Material lavaIconMaterial;
    private float currentIconSize;
    private RectTransform shiftedLabelRect;
    private Vector2 labelBaseOffsetMin;
    private Vector2 labelBaseOffsetMax;
    private float appliedLabelShift;
    private float iconSpinTime = -1f;
    private string lastLabelText;
    private Vector2 lastLabelRect;
    private float lastLabelFontSize = -1f;
    private RectTransform lastLabelTransform;
    private bool iconLayoutReady;
    private bool hasTextMetrics;
    private float measuredTextRight;
    private float measuredCapCenterY;

    private void Awake()
    {
        baseScale = transform.localScale;
        EnsureLabelReference();
        EnsureBackground();
    }

    private void EnsureLabelReference()
    {
        if (label == null) label = GetComponentInChildren<TMP_Text>(true);
        if (label == null || labelCaptured) return;
        baseColor = label.color;
        label.enableVertexGradient = false;
        originalFontMaterial = label.fontSharedMaterial;
        labelCaptured = true;
    }

    private void OnDestroy()
    {
        if (lavaTextMaterial != null)
        {
            Destroy(lavaTextMaterial);
            lavaTextMaterial = null;
        }
        if (lavaIconMaterial != null)
        {
            Destroy(lavaIconMaterial);
            lavaIconMaterial = null;
        }
    }

    /// <summary>
    /// Makes sure the button owns a full-rect background graphic it can tint and
    /// use for the hover lava. The authored main-menu buttons have no root
    /// Image and no Button.targetGraphic, so the old fallback picked the first
    /// child Image (the 90 px Icon) as the background: hover events never fired
    /// and the lava could only appear under the icon. Create a clear root Image
    /// behind the label and icon instead and wire it to the Button.
    /// </summary>
    private void EnsureBackground()
    {
        Image rootImage = GetComponent<Image>();
        Button button = GetComponent<Button>();
        if (rootImage == null && button != null)
        {
            Image target = button.targetGraphic as Image;
            if (target != null && target.transform == transform) rootImage = target;
        }
        if (rootImage == null)
        {
            rootImage = gameObject.AddComponent<Image>();
            rootImage.color = Color.clear;
            rootImage.sprite = null;
            rootImage.type = Image.Type.Simple;
            // A fully transparent Graphic still receives raycasts, so the whole
            // button area now triggers PointerEnter/Exit and click.
            rootImage.raycastTarget = true;
        }
        rootImage.raycastTarget = true;
        background = rootImage;
        if (button != null && button.targetGraphic != background)
            button.targetGraphic = background;
    }

    private void OnEnable()
    {
        amount = 0f;
        hovered = false;
        iconSpinTime = -1f;
        iconLayoutReady = false;
        if (iconRoot != null) iconRoot.localRotation = Quaternion.identity;
        EnsureLabelReference();
        Apply();
    }

    private void OnDisable()
    {
        hovered = false;
        amount = 0f;
        iconSpinTime = -1f;
        if (iconRoot != null) iconRoot.localRotation = Quaternion.identity;
        transform.localScale = baseScale;
        Apply();
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        hovered = true;
        if (iconRoot != null) iconSpinTime = 0f;
        Apply();
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        hovered = false;
        Apply();
    }

    private void Update()
    {
        float target = hovered ? 1f : 0f;
        amount = Mathf.MoveTowards(amount, target, fadeSpeed * Time.unscaledDeltaTime);
        Vector3 scale = baseScale * Mathf.Lerp(1f, hoverScale, amount);
        if (!transform.localScale.Equals(scale)) transform.localScale = scale;
        Apply();
        UpdateIconAnimation();
    }

    private void LateUpdate()
    {
        UpdateIconLayout();
    }

    private void Apply()
    {
        EnsureLabelReference();
        ApplyTextLava();
        ApplyIconTint();

        if (label == null) return;

        // The hover colour comes from the glyph material itself; the vertex
        // colour only carries the original alpha.
        if (label.enableVertexGradient) label.enableVertexGradient = false;
        if (label.color != baseColor) label.color = baseColor;
    }

    private void ApplyTextLava()
    {
        if (label == null) return;

        if (!lavaLamp || !hovered)
        {
            RestoreFontMaterial();
            return;
        }

        if (lavaTextMaterial == null)
        {
            Material source = originalFontMaterial != null
                ? originalFontMaterial
                : label.fontSharedMaterial;
            lavaTextMaterial = LavaLampMaterial.CreateTextMaterial(source);
        }
        if (lavaTextMaterial == null) return;

        if (label.fontSharedMaterial != lavaTextMaterial)
            label.fontSharedMaterial = lavaTextMaterial;
    }

    private void RestoreFontMaterial()
    {
        if (label == null || originalFontMaterial == null) return;
        if (label.fontSharedMaterial == originalFontMaterial) return;
        label.fontSharedMaterial = originalFontMaterial;
    }

    // ------------------------------------------------------------- icon

    private static readonly Dictionary<string, Sprite> IconCache = new Dictionary<string, Sprite>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetIconCache()
    {
        // With domain reload disabled, static caches keep destroyed sprites from
        // the previous play session. Start every run with a clean cache.
        IconCache.Clear();
    }

    /// <summary>Shared white icon lookup for menu headers and custom controls.</summary>
    public static Sprite LoadIconSprite(string name)
    {
        return LoadIcon(name);
    }

    private static Sprite LoadIcon(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;

        if (IconCache.TryGetValue(name, out Sprite cached))
        {
            // Unity objects can be destroyed between scenes / play sessions.
            if (cached != null) return cached;
            IconCache.Remove(name);
        }

        Sprite sprite = Resources.Load<Sprite>("MenuIcons/" + name);
        if (sprite == null)
        {
            // Fallback for a texture imported without Sprite (single) mode.
            Texture2D texture = Resources.Load<Texture2D>("MenuIcons/" + name);
            if (texture != null)
            {
                texture.filterMode = FilterMode.Bilinear;
                texture.wrapMode = TextureWrapMode.Clamp;
                sprite = Sprite.Create(texture,
                    new Rect(0f, 0f, texture.width, texture.height),
                    new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
                sprite.name = name;
            }
        }

        // Never cache null: a transient load failure must not permanently hide
        // the icon until the next scene / session.
        if (sprite != null) IconCache[name] = sprite;
        return sprite;
    }

    /// <summary>
    /// Finds or adds the shared hover behaviour for a button. Menu buttons built
    /// at runtime use this so every menu gets the same label gradient, lava
    /// overlay, scale and icon animation as the main menu.
    /// </summary>
    public static MenuButtonHover Ensure(Button button, string iconName = null,
        bool lavaLamp = true, float iconSizeOverride = 0f)
    {
        if (button == null) return null;
        MenuButtonHover hover = button.GetComponent<MenuButtonHover>();
        if (hover == null) hover = button.gameObject.AddComponent<MenuButtonHover>();
        hover.LavaLamp = lavaLamp;
        if (!string.IsNullOrEmpty(iconName)) hover.AttachIcon(iconName, iconSizeOverride);
        return hover;
    }

    /// <summary>
    /// Adds a white icon right after the button label. It stays white over the
    /// PinkBlue hover lava and spins once on hover. When the scene
    /// already contains an authored "Icon" child it is adopted instead of
    /// creating a duplicate. The icon scales with the label so small runtime
    /// buttons keep a proportionate glyph; an empty label centers the icon.
    /// </summary>
    public void AttachIcon(string iconName, float sizeOverride = 0f)
    {
        if (string.IsNullOrEmpty(iconName)) return;
        AttachIconInternal(iconName, sizeOverride, true);
    }

    /// <summary>
    /// Adopts an icon Image that the caller already created (for example the
    /// replay toolbar icons from Resources/ReplayIcons). Keeps its sprite and
    /// adds the same lava recolour and one-shot hover spin.
    /// </summary>
    public void AttachExistingIcon(float sizeOverride = 0f)
    {
        AttachIconInternal(null, sizeOverride, false);
    }

    private void AttachIconInternal(string iconName, float sizeOverride, bool loadSprites)
    {
        if (label == null) label = GetComponentInChildren<TMP_Text>(true);
        if (background == null) EnsureBackground();

        Sprite baseSprite = loadSprites ? LoadIcon(iconName) : null;
        Sprite hoverSprite = loadSprites ? LoadIcon(iconName + "_hover") : null;

        float labelFontSize = label != null ? label.fontSize : 0f;
        currentIconSize = sizeOverride > 0f ? sizeOverride
            : labelFontSize > 0.001f ? Mathf.Clamp(labelFontSize * 0.69f, 30f, iconSize)
            : iconSize;

        Transform existing = transform.Find("Icon");
        RectTransform root = existing as RectTransform;
        if (root == null && iconRoot != null) root = iconRoot;
        if (root == null)
        {
            if (baseSprite == null) return;
            root = RuntimeUI.Rect(transform, "Icon");
        }
        iconRoot = root;
        iconRoot.anchorMin = iconRoot.anchorMax = new Vector2(0.5f, 0.5f);
        iconRoot.pivot = new Vector2(0.5f, 0.5f);
        iconRoot.localScale = Vector3.one;
        iconRoot.localRotation = Quaternion.identity;
        iconRoot.sizeDelta = new Vector2(currentIconSize, currentIconSize);
        iconRoot.anchoredPosition = Vector2.zero;

        Image previousIcon = iconBase;
        iconBase = root.GetComponent<Image>();
        if (iconBase == null) iconBase = root.gameObject.AddComponent<Image>();
        if (iconBase != iconMaterialTarget)
        {
            if (previousIcon != null && previousIcon != iconBase && iconMaterialTarget == previousIcon)
                RestoreIconMaterial();
            iconMaterialTarget = iconBase;
            originalIconMaterial = iconBase.material;
        }
        if (baseSprite != null) iconBase.sprite = baseSprite;
        iconBase.color = Color.white;
        iconBase.preserveAspect = true;
        iconBase.raycastTarget = false;
        iconBase.enabled = true;

        Transform hoverExisting = root.Find("Hover");
        RectTransform hoverRect = hoverExisting as RectTransform;
        if (hoverRect == null && hoverSprite != null)
        {
            hoverRect = RuntimeUI.Rect(root, "Hover");
        }
        if (hoverRect != null)
        {
            RuntimeUI.Stretch(hoverRect);
            hoverRect.SetAsLastSibling();
            iconHover = hoverRect.GetComponent<Image>();
            if (iconHover == null) iconHover = hoverRect.gameObject.AddComponent<Image>();
            if (hoverSprite != null) iconHover.sprite = hoverSprite;
            iconHover.color = new Color(1f, 1f, 1f, 0f);
            iconHover.preserveAspect = true;
            iconHover.raycastTarget = false;
            iconHover.enabled = false;
        }

        // Keep the icon above the label so it is never covered by text.
        iconRoot.SetAsLastSibling();

        iconLayoutReady = false;
        ApplyIconTint();
    }

    private void ApplyIconTint()
    {
        if (iconBase != null)
        {
            if (!iconBase.enabled) iconBase.enabled = true;
            if (!iconBase.color.Equals(Color.white)) iconBase.color = Color.white;
            if (lavaLamp && hovered)
                ApplyIconLava();
            else
                RestoreIconMaterial();
        }
        // The hover overlay image is kept disabled: the icon itself is filled
        // with the same PinkBlue lava as the label while hovered.
        if (iconHover != null)
        {
            if (iconHover.enabled) iconHover.enabled = false;
            Color hidden = new Color(1f, 1f, 1f, 0f);
            if (!iconHover.color.Equals(hidden)) iconHover.color = hidden;
        }
    }

    private void ApplyIconLava()
    {
        if (iconBase == null) return;
        if (iconMaterialTarget != iconBase)
        {
            iconMaterialTarget = iconBase;
            originalIconMaterial = iconBase.material;
        }
        if (lavaIconMaterial == null)
        {
            Material source = LavaLampMaterial.PinkBlue;
            if (source == null) return;
            lavaIconMaterial = new Material(source)
            {
                name = "LavaLampPinkBluIcon (runtime)",
                hideFlags = HideFlags.HideAndDontSave
            };
        }
        if (iconBase.material != lavaIconMaterial)
            iconBase.material = lavaIconMaterial;
    }

    private void RestoreIconMaterial()
    {
        if (iconBase == null || iconMaterialTarget != iconBase || originalIconMaterial == null) return;
        if (iconBase.material != originalIconMaterial)
            iconBase.material = originalIconMaterial;
    }

    private void UpdateIconAnimation()
    {
        if (iconRoot == null || iconSpinTime < 0f) return;
        iconSpinTime += Time.unscaledDeltaTime;
        float t = Mathf.Clamp01(iconSpinTime / Mathf.Max(0.05f, iconSpinDuration));
        float eased = t * t * (3f - 2f * t);
        iconRoot.localRotation = Quaternion.Euler(0f, 0f, -360f * eased);
        if (t >= 1f)
        {
            iconRoot.localRotation = Quaternion.identity;
            iconSpinTime = -1f;
        }
    }

    private void UpdateIconLayout()
    {
        if (iconRoot == null) return;
        if (label == null)
        {
            label = GetComponentInChildren<TMP_Text>(true);
            if (label == null) return;
        }

        RectTransform labelRect = label.rectTransform;
        Vector2 rectSize = labelRect.rect.size;
        bool changed = !iconLayoutReady ||
            lastLabelTransform != labelRect ||
            lastLabelText != label.text ||
            lastLabelRect != rectSize ||
            !Mathf.Approximately(lastLabelFontSize, label.fontSize);

        if (changed)
        {
            // TMP lays text out asynchronously after Awake/SetText; force one
            // measure when text, rect or auto-size changed so the icon follows
            // the rendered glyphs instead of guessing their width.
            label.ForceMeshUpdate();
            rectSize = labelRect.rect.size;
            lastLabelTransform = labelRect;
            lastLabelText = label.text;
            lastLabelRect = rectSize;
            lastLabelFontSize = label.fontSize;
            iconLayoutReady = true;
            MeasureTextMetrics(labelRect);
        }

        PlaceIcon(labelRect);
    }

    /// <summary>
    /// Reads the actual rendered glyph metrics in label-local space. Horizontal
    /// placement uses the tight text bounds; vertical placement centers the icon
    /// on the capital-letter band (baseline + capLine * glyph scale), matching
    /// the authored Capline labels and keeping icons level on Middle-aligned
    /// runtime labels with descenders.
    /// </summary>
    private void MeasureTextMetrics(RectTransform labelRect)
    {
        hasTextMetrics = false;
        measuredTextRight = 0f;
        measuredCapCenterY = 0f;

        Bounds bounds = label.textBounds;
        if (bounds.size.x > 0.001f || bounds.size.y > 0.001f)
        {
            measuredTextRight = bounds.max.x;
            measuredCapCenterY = bounds.center.y;
            hasTextMetrics = bounds.size.x > 0.001f;
        }

        TMP_TextInfo info = label.textInfo;
        if (info == null || info.characterInfo == null || info.characterCount <= 0) return;

        float capTop = float.NegativeInfinity;
        float baselineLow = float.PositiveInfinity;
        int visible = 0;
        int count = Mathf.Min(info.characterCount, info.characterInfo.Length);
        for (int i = 0; i < count; i++)
        {
            TMP_CharacterInfo character = info.characterInfo[i];
            if (!character.isVisible) continue;
            TMP_FontAsset font = character.fontAsset != null ? character.fontAsset : label.font;
            if (font == null || character.scale <= 0f) continue;

            float capLine = font.faceInfo.capLine;
            if (capLine <= 0f) capLine = font.faceInfo.ascentLine;
            float top = character.baseLine + capLine * character.scale;
            capTop = Mathf.Max(capTop, top);
            baselineLow = Mathf.Min(baselineLow, character.baseLine);
            visible++;
        }
        if (visible > 0 && !float.IsInfinity(capTop) && !float.IsInfinity(baselineLow))
            measuredCapCenterY = (capTop + baselineLow) * 0.5f;
    }

    private void PlaceIcon(RectTransform labelRect)
    {
        float size = currentIconSize > 0.001f ? currentIconSize : Mathf.Max(24f, iconSize);
        float gap = iconGap * Mathf.Clamp(size / Mathf.Max(1f, iconSize), 0.25f, 1f);
        float width = hasTextMetrics ? measuredTextRight - label.textBounds.min.x : 0f;
        if (width <= 0.001f) width = label.preferredWidth;
        if (width <= 0.001f)
        {
            // Icon-only buttons (for example the replay delete button) keep the
            // glyph perfectly centered instead of shifting it by the gap.
            ApplyLabelShift(labelRect, 0f);
            Vector2 iconOnlySize = new Vector2(size, size);
            if (!iconRoot.sizeDelta.Equals(iconOnlySize)) iconRoot.sizeDelta = iconOnlySize;
            if (!iconRoot.anchoredPosition.Equals(Vector2.zero)) iconRoot.anchoredPosition = Vector2.zero;
            return;
        }

        // Runtime buttons center their label inside the whole button. Shift the
        // label left by half of the icon+gap so the label+icon pair stays
        // visually centered on the button.
        bool centered = label.horizontalAlignment == HorizontalAlignmentOptions.Center;
        float shift = centered ? (size + gap) * 0.5f : 0f;
        ApplyLabelShift(labelRect, shift);

        // Convert the right edge of the rendered text and the center of its
        // capital-letter band from label space into the button's local space.
        // This accounts for margins, layout offsets and TMP's vertical alignment
        // instead of assuming the label's pivot equals the button's center.
        Vector3 localPoint = new Vector3(measuredTextRight,
            hasTextMetrics ? measuredCapCenterY : 0f, 0f);
        Vector3 buttonPoint = transform.InverseTransformPoint(labelRect.TransformPoint(localPoint));
        float x = buttonPoint.x + gap + size * 0.5f;
        float y = buttonPoint.y;
        // The icon is anchored at the button centre. anchoredPosition is an
        // offset from that anchor reference, which is not the button pivot when
        // the pivot is off-centre (for example left/top aligned runtime rows).
        RectTransform buttonRect = (RectTransform)transform;
        Rect rect = buttonRect.rect;
        float anchorRefX = (-buttonRect.pivot.x + 0.5f) * rect.width;
        float anchorRefY = (-buttonRect.pivot.y + 0.5f) * rect.height;
        Vector2 desiredSize = new Vector2(size, size);
        if (!iconRoot.sizeDelta.Equals(desiredSize)) iconRoot.sizeDelta = desiredSize;
        Vector2 iconPosition = new Vector2(x - anchorRefX, y - anchorRefY);
        if (!iconRoot.anchoredPosition.Equals(iconPosition)) iconRoot.anchoredPosition = iconPosition;
    }

    private void ApplyLabelShift(RectTransform labelRect, float shift)
    {
        if (labelRect == null) return;
        if (shiftedLabelRect != labelRect)
        {
            shiftedLabelRect = labelRect;
            labelBaseOffsetMin = labelRect.offsetMin;
            labelBaseOffsetMax = labelRect.offsetMax;
            appliedLabelShift = 0f;
        }
        if (Mathf.Abs(appliedLabelShift - shift) < 0.01f) return;

        labelRect.offsetMin = labelBaseOffsetMin + new Vector2(-shift, 0f);
        labelRect.offsetMax = labelBaseOffsetMax + new Vector2(-shift, 0f);
        appliedLabelShift = shift;
    }
}
