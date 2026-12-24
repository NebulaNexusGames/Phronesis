using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Hover card for weapons in the inventory. Shows the localized weapon name,
/// its exact behaviour description and fixed spec stats (never read from
/// WeaponDefinition.damage). Lives under the inventory panel so it opens and
/// closes with the inventory and never interferes with slot dragging.
/// </summary>
[DisallowMultipleComponent]
public sealed class WeaponTooltipUI : MonoBehaviour
{
    private const float PanelWidth = 640f;
    private const float Padding = 26f;
    private const float DescFontSize = 23f;
    private const float StatFontSize = 22f;
    private const float TitleFontSize = 32f;

    private static readonly Color PanelBorderColor = new Color(0.96f, 0.35f, 0.94f, 0.62f);
    private static readonly Color PanelFillColor = new Color(0.045f, 0.05f, 0.10f, 0.97f);
    private static readonly Color TitleColor = new Color(1f, 1f, 1f, 1f);
    private static readonly Color DescColor = new Color(0.94f, 0.94f, 0.97f, 1f);
    private static readonly Color PlusColor = new Color(0.56f, 0.96f, 0.62f, 1f);
    private static readonly Color RestrictColor = new Color(1f, 0.58f, 0.52f, 1f);
    private static readonly Color NoteColor = new Color(1f, 0.8f, 0.48f, 1f);

    private sealed class StatSpec
    {
        public string ru;
        public Color color;
        public bool infinity;
    }

    private PlayerInventory inventory;
    private RectTransform rootRect;
    private RectTransform panelRect;
    private TextMeshProUGUI titleText;
    private TextMeshProUGUI descText;
    private RectTransform titleDivider;
    private readonly List<GameObject> statRows = new List<GameObject>();

    private InventoryWeaponHover activeSource;
    private WeaponDefinition shownWeapon;
    private float shownHeight;

    private Sprite infinitySprite;
    private Texture2D infinityTexture;

    public static WeaponTooltipUI Create(PlayerInventory owner, RectTransform inventoryRect)
    {
        if (inventoryRect == null) return null;

        RectTransform root = RuntimeUI.Rect(inventoryRect, "WeaponTooltipRoot");
        RuntimeUI.Stretch(root, 0f, 0f, 0f, 0f);
        root.pivot = new Vector2(0.5f, 0.5f);

        WeaponTooltipUI tooltip = root.gameObject.AddComponent<WeaponTooltipUI>();
        tooltip.Initialize(owner, root);
        return tooltip;
    }

    private void Initialize(PlayerInventory owner, RectTransform root)
    {
        inventory = owner;
        rootRect = root;

        panelRect = RuntimeUI.Rect(rootRect, "WeaponTooltipCard");
        panelRect.anchorMin = new Vector2(0.5f, 0.5f);
        panelRect.anchorMax = new Vector2(0.5f, 0.5f);
        panelRect.pivot = new Vector2(0f, 1f);
        panelRect.anchoredPosition = Vector2.zero;
        panelRect.sizeDelta = new Vector2(PanelWidth, 260f);
        panelRect.localScale = Vector3.one;
        RuntimeUI.AddRoundedPanel(panelRect, PanelBorderColor, false);

        RectTransform fillRect = RuntimeUI.Rect(panelRect, "Fill");
        RuntimeUI.Stretch(fillRect, 3f, 3f, 3f, 3f);
        RuntimeUI.AddLavaPanel(fillRect, PanelFillColor, false);

        float contentW = PanelWidth - Padding * 2f;

        CreateLabel(panelRect, "Title", out titleText, TitleFontSize, TitleColor);
        titleText.textWrappingMode = TextWrappingModes.Normal;

        titleDivider = RuntimeUI.Rect(panelRect, "Divider");
        titleDivider.anchorMin = new Vector2(0f, 1f);
        titleDivider.anchorMax = new Vector2(0f, 1f);
        titleDivider.pivot = new Vector2(0f, 0.5f);
        titleDivider.sizeDelta = new Vector2(contentW, 4f);
        RuntimeUI.AddLavaAccent(titleDivider, new Color(0.96f, 0.35f, 0.94f, 0.55f));

        CreateLabel(panelRect, "Description", out descText, DescFontSize, DescColor);
        descText.textWrappingMode = TextWrappingModes.Normal;

        panelRect.gameObject.SetActive(false);
        Localization.LanguageChanged += HandleLanguageChanged;
    }

    private static void CreateLabel(RectTransform parent, string name,
        out TextMeshProUGUI label, float fontSize, Color color)
    {
        RectTransform rect = RuntimeUI.Rect(parent, name);
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 0.5f);
        label = RuntimeUI.AddText(rect, string.Empty, fontSize, TextAlignmentOptions.MidlineLeft, color);
        label.raycastTarget = false;
        label.overflowMode = TextOverflowModes.Overflow;
    }

    private void OnDestroy()
    {
        Localization.LanguageChanged -= HandleLanguageChanged;
        if (infinitySprite != null) Destroy(infinitySprite);
        if (infinityTexture != null) Destroy(infinityTexture);
        infinitySprite = null;
        infinityTexture = null;
    }

    private void HandleLanguageChanged()
    {
        if (panelRect != null && panelRect.gameObject.activeSelf && shownWeapon != null)
            Populate(shownWeapon);
    }

    public void NotifyEnter(InventoryWeaponHover source)
    {
        if (source == null) return;
        activeSource = source;
        WeaponDefinition weapon = source.CurrentWeapon();
        if (weapon == null)
        {
            HideNow();
            return;
        }
        if (shownWeapon != weapon || !panelRect.gameObject.activeSelf)
            Populate(weapon);

        panelRect.gameObject.SetActive(true);
        rootRect.SetAsLastSibling();
        PositionNearCursor();
    }

    public void NotifyExit(InventoryWeaponHover source)
    {
        if (source == null || source == activeSource) HideNow();
    }

    private void Update()
    {
        if (panelRect == null || !panelRect.gameObject.activeSelf) return;

        if (inventory == null || !inventory.IsOpen ||
            activeSource == null || !activeSource.IsHovered ||
            !activeSource.gameObject.activeInHierarchy)
        {
            HideNow();
            return;
        }

        WeaponDefinition weapon = activeSource.CurrentWeapon();
        if (weapon == null)
        {
            HideNow();
            return;
        }

        if (weapon != shownWeapon) Populate(weapon);
        PositionNearCursor();
    }

    private void HideNow()
    {
        activeSource = null;
        shownWeapon = null;
        if (panelRect != null) panelRect.gameObject.SetActive(false);
    }

    private void OnDisable()
    {
        activeSource = null;
        shownWeapon = null;
    }

    // ---------------------------------------------------------- content ----

    private static bool GetWeaponText(WeaponKind kind, out string descRu,
        out List<StatSpec> stats)
    {
        stats = new List<StatSpec>();
        Color green = PlusColor;
        Color red = RestrictColor;

        switch (kind)
        {
            case WeaponKind.Sword:
                descRu = "В момент удара создается ударная волна которая несется вперед пока не столкнется с чем либо нанеся урон";
                stats.Add(MakeStat("+2 урона", green));
                stats.Add(MakeStat("+1 урон от ударной волны", green));
                AddRestrictions(stats, red);
                return true;

            case WeaponKind.Knife:
                descRu = "Нож позволяет делать рывки даже в воздухе. Во время рывка любой кто попадется на пути получит урон. Но остановит владельца";
                stats.Add(MakeStat("+2 урона", green));
                AddRestrictions(stats, red);
                return true;

            case WeaponKind.Hammer:
                descRu = "В момент атаки заставляет владельца подлететь. урон накапливается с длительностью полета в атаке.";
                stats.Add(new StatSpec { ru = "+1-", color = green, infinity = true });
                AddRestrictions(stats, red);
                return true;

            case WeaponKind.Scythe:
                descRu = "При броске пролетает какое то расстояние а после возвращается к владельцу";
                stats.Add(MakeStat("+1 урон", green));
                stats.Add(MakeStat("Проходит сквозь врагов", green));
                AddRestrictions(stats, red);
                return true;

            case WeaponKind.Frisbee:
                descRu = "При броске отскакивает от любых препятствий.";
                stats.Add(MakeStat("+1 урон", green));
                stats.Add(MakeStat("+1 доп урон от отскакивания от врагов", green));
                stats.Add(MakeStat("-1 урон от отскакивания от неодушевленных объектов (Ниже стартового показателя урон не падает)", NoteColor));
                AddRestrictions(stats, red);
                return true;

            case WeaponKind.Acid:
                descRu = "При броске разбивается если столкнется с чем либо и выпускает облако кислотного дыма";
                stats.Add(MakeStat("+1 урон в секунду от нахождения в дыму", green));
                AddRestrictions(stats, red);
                stats.Add(MakeStat("Наносит урон игроку", red));
                return true;

            default:
                descRu = string.Empty;
                return false;
        }
    }

    private static StatSpec MakeStat(string ru, Color color)
    {
        return new StatSpec { ru = ru, color = color };
    }

    private static void AddRestrictions(List<StatSpec> stats, Color color)
    {
        stats.Add(MakeStat("Нельзя использовать за блу", color));
        stats.Add(MakeStat("Нельзя использовать за розу", color));
    }

    private void Populate(WeaponDefinition weapon)
    {
        shownWeapon = weapon;
        for (int i = 0; i < statRows.Count; i++)
        {
            if (statRows[i] != null) Destroy(statRows[i]);
        }
        statRows.Clear();

        float contentW = PanelWidth - Padding * 2f;
        string descRu;
        List<StatSpec> stats;
        float yCursor = 18f;

        if (!GetWeaponText(weapon.kind, out descRu, out stats))
        {
            titleText.gameObject.SetActive(true);
            titleText.text = Localization.T(weapon.weaponName);
            float fallbackTitleH = MeasureHeight(titleText, contentW, 36f);
            PositionRow((RectTransform)titleText.transform, Padding, fallbackTitleH, contentW, yCursor + fallbackTitleH * 0.5f);
            titleDivider.gameObject.SetActive(false);
            descText.gameObject.SetActive(false);
            shownHeight = yCursor + fallbackTitleH + 20f;
            panelRect.sizeDelta = new Vector2(PanelWidth, shownHeight);
            return;
        }

        titleText.gameObject.SetActive(true);
        titleText.text = Localization.T(weapon.weaponName);
        float titleBoxH = MeasureHeight(titleText, contentW, 38f);
        PositionRow((RectTransform)titleText.transform, Padding, titleBoxH, contentW, yCursor + titleBoxH * 0.5f);
        yCursor += titleBoxH + 6f;

        titleDivider.gameObject.SetActive(true);
        PositionRow(titleDivider, Padding, 2f, contentW, yCursor + 1f);
        yCursor += 10f;

        descText.gameObject.SetActive(true);
        descText.text = Localization.T(descRu);
        float descBoxH = MeasureHeight(descText, contentW, 28f);
        PositionRow((RectTransform)descText.transform, Padding, descBoxH, contentW, yCursor + descBoxH * 0.5f);
        yCursor += descBoxH + 14f;

        for (int i = 0; i < stats.Count; i++)
        {
            StatSpec spec = stats[i];
            float rowH;
            if (spec.infinity)
            {
                rowH = BuildInfinityRow(contentW, yCursor, spec.color);
            }
            else
            {
                TextMeshProUGUI text;
                CreateLabel(panelRect, "Stat_" + i, out text, StatFontSize, spec.color);
                text.text = Localization.T(spec.ru);
                text.textWrappingMode = TextWrappingModes.Normal;

                rowH = MeasureHeight(text, contentW, StatFontSize + 10f);
                PositionRow((RectTransform)text.transform, Padding, rowH, contentW, yCursor + rowH * 0.5f);
                statRows.Add(text.gameObject);
            }
            yCursor += rowH + 6f;
        }

        shownHeight = Mathf.Max(100f, yCursor + 16f);
        panelRect.sizeDelta = new Vector2(PanelWidth, shownHeight);
    }

    /// <summary>
    /// Renders "+1-" + infinity sprite + "Урона"/"Damage" on one line. The
    /// infinity glyph is missing from RuslanDisplay/SDF atlases, so a lemniscate
    /// texture is drawn instead of typing U+221E into TMP.
    /// </summary>
    private float BuildInfinityRow(float contentW, float yTop, Color color)
    {
        float fontSize = StatFontSize + 2f;
        RectTransform row = RuntimeUI.Rect(panelRect, "StatInfinity");
        row.anchorMin = new Vector2(0f, 1f);
        row.anchorMax = new Vector2(0f, 1f);
        row.pivot = new Vector2(0f, 0.5f);

        RectTransform preRect = RuntimeUI.Rect(row, "Prefix");
        TextMeshProUGUI pre = RuntimeUI.AddText(preRect, "+1-", fontSize, TextAlignmentOptions.MidlineLeft, color);
        pre.textWrappingMode = TextWrappingModes.NoWrap;
        pre.raycastTarget = false;

        RectTransform sufRect = RuntimeUI.Rect(row, "Suffix");
        TextMeshProUGUI suf = RuntimeUI.AddText(sufRect, Localization.T("Урона"), fontSize, TextAlignmentOptions.MidlineLeft, color);
        suf.textWrappingMode = TextWrappingModes.NoWrap;
        suf.raycastTarget = false;

        Vector2 prePref = pre.GetPreferredValues(pre.text, 4000f, 2000f);
        Vector2 sufPref = suf.GetPreferredValues(suf.text, 4000f, 2000f);
        float preW = prePref.x + 4f;
        float sufW = sufPref.x + 6f;
        float h = Mathf.Max(fontSize + 10f, Mathf.Max(prePref.y, sufPref.y) + 6f);

        PositionRow(row, Padding, h, contentW, yTop + h * 0.5f);

        float iconW = 38f;
        float iconH = 19f;

        // row has pivot (0, 0.5), so a child with anchor (0, 0.5) and pivot
        // (0, 0.5) has its left-middle at anchoredPosition relative to row's
        // left edge and vertical midline.
        preRect.anchorMin = new Vector2(0f, 0.5f);
        preRect.anchorMax = new Vector2(0f, 0.5f);
        preRect.pivot = new Vector2(0f, 0.5f);
        preRect.sizeDelta = new Vector2(preW, h);
        preRect.anchoredPosition = new Vector2(0f, 0f);

        RectTransform iconRect = RuntimeUI.Rect(row, "InfinitySymbol");
        iconRect.anchorMin = new Vector2(0f, 0.5f);
        iconRect.anchorMax = new Vector2(0f, 0.5f);
        iconRect.pivot = new Vector2(0f, 0.5f);
        iconRect.sizeDelta = new Vector2(iconW, iconH);
        iconRect.anchoredPosition = new Vector2(preW - 1f, 0f);
        Image icon = RuntimeUI.AddImage(iconRect, color, false);
        icon.sprite = GetInfinitySprite();
        icon.preserveAspect = true;
        icon.raycastTarget = false;

        sufRect.anchorMin = new Vector2(0f, 0.5f);
        sufRect.anchorMax = new Vector2(0f, 0.5f);
        sufRect.pivot = new Vector2(0f, 0.5f);
        sufRect.sizeDelta = new Vector2(Mathf.Max(40f, contentW - preW - iconW), h);
        sufRect.anchoredPosition = new Vector2(preW + iconW - 2f, 0f);

        statRows.Add(row.gameObject);
        return h;
    }

    private static void PositionRow(RectTransform rect, float x, float h, float w, float centerFromTop)
    {
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 0.5f);
        rect.sizeDelta = new Vector2(w, h);
        rect.anchoredPosition = new Vector2(x, -centerFromTop);
    }

    private static float MeasureHeight(TextMeshProUGUI text, float width, float fallback)
    {
        Vector2 pref = text.GetPreferredValues(text.text, width, 100000f);
        float h = pref.y + 8f;
        return h > fallback ? h : fallback;
    }

    // -------------------------------------------------------- placement ----

    private void PositionNearCursor()
    {
        if (panelRect == null || rootRect == null) return;

        Canvas canvas = rootRect.GetComponentInParent<Canvas>();
        Camera cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay
            ? canvas.worldCamera
            : null;

        Vector2 screen = PlayerInput.MouseScreenPosition();
        Vector2 local;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rootRect, screen, cam, out local))
            return;

        Rect bounds = rootRect.rect;
        float w = panelRect.sizeDelta.x;
        float h = shownHeight > 0f ? shownHeight : panelRect.sizeDelta.y;

        // Panel pivot is top-left, so the card occupies [x, x + w] x [y - h, y]
        // in rootRect local coordinates (whose pivot is centred in rootRect).
        float x = local.x + 28f;
        if (x + w > bounds.xMax - 4f) x = local.x - w - 28f;

        float y = local.y - 14f;
        if (y - h < bounds.yMin + 4f) y = local.y + h + 14f;

        x = Mathf.Clamp(x, bounds.xMin + 4f, Mathf.Max(bounds.xMin + 4f, bounds.xMax - w - 4f));
        y = Mathf.Clamp(y, bounds.yMin + h + 4f, Mathf.Max(bounds.yMin + h + 4f, bounds.yMax - 4f));

        panelRect.anchoredPosition = new Vector2(x, y);
    }

    // ------------------------------------------------- lemniscate sprite ---

    private Sprite GetInfinitySprite()
    {
        if (infinitySprite != null) return infinitySprite;

        const int w = 128;
        const int h = 64;
        const float brushRadius = 5.4f;

        infinityTexture = new Texture2D(w, h, TextureFormat.RGBA32, false);
        infinityTexture.name = "TooltipInfinityTexture";
        infinityTexture.hideFlags = HideFlags.HideAndDontSave;
        infinityTexture.wrapMode = TextureWrapMode.Clamp;
        infinityTexture.filterMode = FilterMode.Bilinear;

        float[] coverage = new float[w * h];
        const int steps = 1600;
        for (int s = 0; s <= steps; s++)
        {
            float t = (s / (float)steps) * Mathf.PI * 2f;
            float fx = w * 0.5f + Mathf.Cos(t) * 48f;
            float fy = h * 0.5f + Mathf.Sin(t) * Mathf.Cos(t) * 38f;

            int minX = Mathf.FloorToInt(fx - brushRadius - 2f);
            int maxX = Mathf.CeilToInt(fx + brushRadius + 2f);
            int minY = Mathf.FloorToInt(fy - brushRadius - 2f);
            int maxY = Mathf.CeilToInt(fy + brushRadius + 2f);

            for (int py = minY; py <= maxY; py++)
            {
                if (py < 0 || py >= h) continue;
                for (int px = minX; px <= maxX; px++)
                {
                    if (px < 0 || px >= w) continue;
                    float dx = (px + 0.5f) - fx;
                    float dy = (py + 0.5f) - fy;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = Mathf.Clamp01(brushRadius - dist + 0.5f);
                    int idx = py * w + px;
                    if (alpha > coverage[idx]) coverage[idx] = alpha;
                }
            }
        }

        Color32[] pixels = new Color32[w * h];
        for (int i = 0; i < pixels.Length; i++)
        {
            byte a = (byte)Mathf.RoundToInt(coverage[i] * 255f);
            pixels[i] = new Color32(255, 255, 255, a);
        }

        infinityTexture.SetPixels32(pixels);
        infinityTexture.Apply(false, false);
        infinitySprite = Sprite.Create(infinityTexture, new Rect(0f, 0f, w, h),
            new Vector2(0.5f, 0.5f), 100f);
        infinitySprite.name = "TooltipInfinity";
        infinitySprite.hideFlags = HideFlags.HideAndDontSave;
        return infinitySprite;
    }
}
