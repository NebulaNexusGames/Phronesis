using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// The second section of the inventory: a 2D side-view plan of the level with
/// a marker that follows the player, zone name labels from ZoneTitleTrigger
/// and a player-placed waypoint.
///
/// Only the geometry the player can actually stand on is drawn. Background
/// walls and the buildings themselves are filtered out: the buildings are
/// replaced with labels, so the plan stays clean and readable.
///
/// The plan is generated once from the scene colliders, so it always matches
/// the authored geometry without extra assets. Everything is filled as one
/// silhouette (a single outline around the union), which removes the seams
/// that appear when every box is stroked separately.
/// </summary>
[DisallowMultipleComponent]
public sealed class PlayerMap : MonoBehaviour
{
    private const float PlaneHalfThickness = 2.5f;
    private const int TextureWidth = 2048;
    private const int MinTextureHeight = 192;
    private const int MaxTextureHeight = 1024;
    private const float MinimumArea = 8f;
    private const int CharacterModelLayer = 8;

    private static readonly Color32 Background = new Color32(14, 15, 23, 255);
    private static readonly Color32 StructureFill = new Color32(36, 32, 48, 255);
    private static readonly Color32 GeometryFill = new Color32(78, 64, 104, 255);
    private static readonly Color32 GeometryOutline = new Color32(168, 132, 205, 255);

    private static readonly Color TabButtonColor = new Color(0.21f, 0.21f, 0.21f, 0.96f);
    private static readonly Color TabAccentColor = new Color(0.52f, 0.30f, 0.56f, 0.98f);
    private static readonly Color FrameColor = new Color(0.08f, 0.08f, 0.09f, 1f);
    private static readonly Color WaypointColor = new Color(0.36f, 0.96f, 0.94f, 1f);
    private static readonly Color RouteLineColor = new Color(WaypointColor.r, WaypointColor.g, WaypointColor.b, 0.85f);
    private static readonly Color ZoneDotColor = new Color(0.95f, 0.85f, 0.52f, 0.95f);
    private static readonly Color ZonePillColor = new Color(0.06f, 0.07f, 0.14f, 0.82f);

    /// <summary>
    /// Actors, buildings and background houses are never drawn: the buildings
    /// get labels instead, and the houses/city sit behind the player plane.
    /// A root name is matched with its children ("Building (1)" hides too).
    /// </summary>
    private static readonly string[] HiddenRootPrefixes =
    {
        "Player",
        "Mapper",
        "Сity",
        "Building",
        "Castle",
        "House",
        "CrystalFrog",
        "CrystalRoller",
        "LoveShard"
    };

    private sealed class Landmark
    {
        public Vector3 world;
        public string labelRu;
        public string labelEn;
    }

    private struct HeapNode
    {
        public float f;
        public int cell;
    }

    private PlayerInventory inventory;
    private GameObject section;
    private RawImage mapImage;
    private RectTransform mapRect;
    private RectTransform marker;
    private RectTransform waypoint;
    private RectTransform waypointLine;
    private Button inventoryTab;
    private Button mapTab;
    private Image inventoryTabImage;
    private Image mapTabImage;
    private TextMeshProUGUI hintText;

    private Texture2D mapTexture;
    private Sprite markerSprite;
    private Sprite pinSprite;
    private Bounds worldBounds;
    private readonly List<Landmark> landmarks = new List<Landmark>();
    private readonly List<RectTransform> zoneLabels = new List<RectTransform>();
    private readonly List<TextMeshProUGUI> zoneLabelTexts = new List<TextMeshProUGUI>();
    private bool labelsDirty = true;
    private Vector2 lastLabelMapSize = new Vector2(-1f, -1f);

    // Obstacle rectangles used to compute obstacle-avoiding beacon routes.
    private readonly List<Rect> mapSolidRects = new List<Rect>(256);
    private readonly List<Vector2> routeWorld = new List<Vector2>();
    private readonly List<RectTransform> routeSegments = new List<RectTransform>(32);
    private float nextRouteComputeTime;
    private Vector2 lastRoutePlayerPos;
    private Vector2 lastRouteGoalNorm;
    private bool routeDirty = true;

    private bool[] routeSolid;
    private bool[] routeNear;
    private float[] routeGScore;
    private int[] routeCameFrom;
    private int[] routeSeenStamp;
    private int[] routeClosedStamp;
    private int routeStamp = 1;
    private readonly List<HeapNode> routeHeap = new List<HeapNode>(2048);
    private int routeGridW;
    private int routeGridH;
    private float routeCellW;
    private float routeCellH;

    // Direction arrow shown on the regular game HUD pointing along the route.
    private RectTransform hudRect;
    private float nextHudSearchTime;
    private RectTransform beaconArrow;
    private Sprite beaconArrowSprite;
    private Texture2D beaconArrowTexture;

    private bool visible;
    private bool hasWaypoint;
    private Vector2 waypointNormalized;
    private int lastShownDistance = -1;

    private GameObject worldWaypoint;
    private Transform worldWaypointPin;
    private Transform worldWaypointBeam;

    // Cartographer goods. The map is the map screen itself, the locator shows
    // the player position on it, and the beacon allows world waypoints.
    private static bool mapOwned;
    private static bool locatorOwned;
    private static bool beaconOwned;

    public static bool MapOwned => mapOwned;
    public static bool LocatorOwned => locatorOwned;
    public static bool BeaconOwned => beaconOwned;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetOwnership()
    {
        mapOwned = false;
        locatorOwned = false;
        beaconOwned = false;
    }

    /// <summary>Grants a cartographer item; used by the shop purchase.</summary>
    public static void Unlock(string itemId)
    {
        bool changed = false;
        switch ((itemId ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "map":
            case "карта":
                if (!mapOwned) { mapOwned = true; changed = true; }
                break;
            case "locator":
            case "локатор":
                if (!locatorOwned) { locatorOwned = true; changed = true; }
                break;
            case "beacon":
            case "маяк":
            case "magic_beacon":
                if (!beaconOwned) { beaconOwned = true; changed = true; }
                break;
        }
        if (!changed) return;

        PlayerMap[] maps = Object.FindObjectsByType<PlayerMap>(FindObjectsInactive.Include);
        for (int i = 0; i < maps.Length; i++) maps[i].RefreshOwnership();
    }

    public static bool IsOwned(string itemId)
    {
        switch ((itemId ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "map":
            case "карта": return mapOwned;
            case "locator":
            case "локатор": return locatorOwned;
            case "beacon":
            case "маяк":
            case "magic_beacon": return beaconOwned;
            default: return false;
        }
    }

    /// <summary>Restores ownership and the saved waypoint after loading a save.</summary>
    public void RestoreOwnership(bool map, bool locator, bool beacon, bool waypoint, Vector2 normalized)
    {
        mapOwned = map;
        locatorOwned = locator;
        beaconOwned = beacon;
        hasWaypoint = waypoint && beacon;
        waypointNormalized = normalized;
        routeDirty = true;
        RefreshOwnership();
        RefreshWaypoint(true);
    }

    public void RefreshOwnership()
    {
        if (mapTab != null) mapTab.gameObject.SetActive(mapOwned);
        if (!mapOwned && visible)
        {
            if (inventory != null) inventory.ShowSection(0);
            else SetVisible(false);
        }
        if (!locatorOwned && marker != null) marker.gameObject.SetActive(false);
        if (!beaconOwned)
        {
            hasWaypoint = false;
            routeDirty = true;
        }
        RefreshMarker();
        RefreshWaypoint(true);
    }

    private void OnEnable()
    {
        Localization.LanguageChanged += HandleLanguageChanged;
    }

    private void OnDestroy()
    {
        Localization.LanguageChanged -= HandleLanguageChanged;
        if (beaconArrowSprite != null) Destroy(beaconArrowSprite);
        if (beaconArrowTexture != null) Destroy(beaconArrowTexture);
        beaconArrowSprite = null;
        beaconArrowTexture = null;
    }

    private void HandleLanguageChanged()
    {
        labelsDirty = true;
        UpdateZoneLabels(true);
        RefreshHintText(true);
    }

    public static void GetOwnership(out bool map, out bool locator, out bool beacon,
        out bool waypoint, out Vector2 normalized)
    {
        map = mapOwned;
        locator = locatorOwned;
        beacon = beaconOwned;
        waypoint = false;
        normalized = Vector2.zero;
        PlayerMap mapComponent = Object.FindAnyObjectByType<PlayerMap>();
        if (mapComponent != null)
        {
            waypoint = mapComponent.hasWaypoint;
            normalized = mapComponent.waypointNormalized;
        }
    }

    public bool IsBuilt => section != null;

    /// <summary>Builds the tabs, the map section, the markers and the plan texture.</summary>
    public void Build(PlayerInventory owner, GameObject inventoryPanel, GameObject weaponsSection)
    {
        if (section != null || inventoryPanel == null) return;

        inventory = owner;
        CollectLandmarks();
        BuildMapTexture();
        BuildSection(inventoryPanel);
        BuildLandmarkLabels();
        BuildTabs(inventoryPanel);
        RefreshOwnership();
        SetVisible(false);
    }

    public void SetVisible(bool value)
    {
        if (value && !mapOwned) value = false;
        visible = value;
        if (section != null) section.SetActive(value);
        RefreshTabColors();
        if (value)
        {
            labelsDirty = true;
            UpdateZoneLabels();
            RefreshMarker();
            RefreshWaypoint(true);
        }
    }

    private void Update()
    {
        // The beacon marker lives in the world and must keep glowing while the
        // map panel is closed.
        if (worldWaypoint != null && worldWaypoint.activeSelf)
        {
            float pulse = 1f + 0.08f * Mathf.Sin(Time.unscaledTime * 4f);
            if (worldWaypointBeam != null)
                worldWaypointBeam.localScale = new Vector3(0.42f, 4.5f * pulse, 1f);
            if (worldWaypointPin != null)
                worldWaypointPin.localScale = new Vector3(2.1f * pulse, 2.1f * pulse, 1f);
        }

        // Route cache, HUD direction arrow and lazy label layout must run even
        // while the map panel itself is closed (before the !visible return).
        UpdateBeaconRouteCache();
        UpdateBeaconArrow();
        UpdateZoneLabels();

        if (!visible) return;
        RefreshMarker();
        RefreshWaypoint(false);
    }

    // ------------------------------------------------------------- UI build --

    private void BuildSection(GameObject inventoryPanel)
    {
        RectTransform sectionRect = RuntimeUI.Rect(inventoryPanel.transform, "MapSection");
        RuntimeUI.Stretch(sectionRect, 24f, 24f, 24f, 24f);
        section = sectionRect.gameObject;

        RectTransform frame = RuntimeUI.Rect(sectionRect, "Frame");
        RuntimeUI.Place(frame, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), new Vector2(0f, -32f), new Vector2(1710f, 870f));
        RuntimeUI.AddLavaPanel(frame, FrameColor, true);

        RectTransform map = RuntimeUI.Rect(frame, "Map");
        RuntimeUI.Stretch(map, 18f, 18f, 18f, 18f);

        mapImage = RuntimeUI.AddRawImage(map, Color.white);
        mapImage.texture = mapTexture;
        mapImage.uvRect = new Rect(0f, 0f, 1f, 1f);
        mapImage.raycastTarget = true;
        mapRect = map;

        map.gameObject.AddComponent<MapClickArea>().Clicked = OnMapClicked;

        AspectRatioFitter fitter = map.gameObject.AddComponent<AspectRatioFitter>();
        fitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
        fitter.aspectRatio = mapTexture != null
            ? mapTexture.width / (float)mapTexture.height
            : 2f;

        RectTransform line = RuntimeUI.Rect(map, "WaypointLine");
        line.anchorMin = Vector2.zero;
        line.anchorMax = Vector2.zero;
        line.pivot = new Vector2(0f, 0.5f);
        line.sizeDelta = new Vector2(0f, 3.5f);
        Image lineImage = RuntimeUI.AddImage(line, RouteLineColor);
        lineImage.raycastTarget = false;
        waypointLine = line;
        routeSegments.Add(line);

        RectTransform waypointRect = RuntimeUI.Rect(map, "Waypoint");
        waypointRect.anchorMin = Vector2.zero;
        waypointRect.anchorMax = Vector2.zero;
        waypointRect.pivot = new Vector2(0.5f, 0.5f);
        waypointRect.sizeDelta = new Vector2(34f, 34f);
        Image waypointImage = RuntimeUI.AddImage(waypointRect, WaypointColor);
        pinSprite = CreatePinSprite();
        waypointImage.sprite = pinSprite;
        waypointImage.raycastTarget = false;
        waypoint = waypointRect;

        RectTransform markerRect = RuntimeUI.Rect(map, "PlayerMarker");
        markerRect.anchorMin = Vector2.zero;
        markerRect.anchorMax = Vector2.zero;
        markerRect.pivot = new Vector2(0.5f, 0.5f);
        markerRect.sizeDelta = new Vector2(36f, 36f);
        Image markerImage = RuntimeUI.AddImage(markerRect, Color.white);
        markerImage.sprite = CreateMarkerSprite();
        markerImage.raycastTarget = false;
        marker = markerRect;

        RectTransform hintRect = RuntimeUI.Rect(sectionRect, "Hint");
        RuntimeUI.Place(hintRect, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, 8f), new Vector2(1400f, 32f));
        hintText = RuntimeUI.AddText(hintRect, DefaultHint(), 24f,
            TextAlignmentOptions.Center, new Color(0.78f, 0.78f, 0.84f, 0.85f));

        waypoint.gameObject.SetActive(false);
        waypointLine.gameObject.SetActive(false);
    }

    private static string DefaultHint()
    {
        if (!locatorOwned)
            return Localization.T("Локатор не куплен — положение на карте неизвестно");
        if (!beaconOwned)
            return Localization.T("Волшебный маяк не куплен — метки ставить нельзя");
        return Localization.T("Розовая метка — вы · ЛКМ по карте — поставить метку");
    }

    /// <summary>
    /// Labels for locations taken from ZoneTitleTrigger.ZoneName (region names
    /// are intentionally never shown on the map; ZoneTitleUI's in-game banner
    /// is left unchanged).
    /// </summary>
    private void BuildLandmarkLabels()
    {
        if (mapRect == null) return;

        while (zoneLabels.Count < landmarks.Count) zoneLabels.Add(null);
        while (zoneLabelTexts.Count < landmarks.Count) zoneLabelTexts.Add(null);

        for (int i = 0; i < landmarks.Count; i++)
        {
            Landmark landmark = landmarks[i];
            if (landmark == null || string.IsNullOrEmpty(landmark.labelRu)) continue;
            Vector2 normalized = Normalize(landmark.world);

            RectTransform label = zoneLabels[i];
            if (label == null)
            {
                label = RuntimeUI.Rect(mapRect, "ZoneLabel_" + i);
                Image pill = RuntimeUI.AddRoundedPanel(label, ZonePillColor);
                pill.raycastTarget = false;

                RectTransform textRect = RuntimeUI.Rect(label, "Text");
                RuntimeUI.Stretch(textRect);
                TextMeshProUGUI text = RuntimeUI.AddText(textRect, string.Empty, 20f,
                    TextAlignmentOptions.Center, new Color(0.96f, 0.95f, 1f, 1f));
                text.textWrappingMode = TextWrappingModes.NoWrap;
                text.overflowMode = TextOverflowModes.Overflow;
                text.raycastTarget = false;

                zoneLabels[i] = label;
                zoneLabelTexts[i] = text;
            }

            label.anchorMin = normalized;
            label.anchorMax = normalized;
            label.pivot = new Vector2(0.5f, 0.5f);
            label.anchoredPosition = Vector2.zero;
            label.sizeDelta = new Vector2(180f, 36f);
            label.gameObject.SetActive(true);
            zoneLabelTexts[i].text = ZoneLabelText(landmark);
        }

        labelsDirty = true;
    }

    private static string ZoneLabelText(Landmark landmark)
    {
        if (landmark == null) return string.Empty;
        if (Localization.Language == GameLanguage.English && !string.IsNullOrEmpty(landmark.labelEn))
            return landmark.labelEn;
        return Localization.T(landmark.labelRu);
    }

    private void UpdateZoneLabels()
    {
        UpdateZoneLabels(false);
    }

    private void UpdateZoneLabels(bool force)
    {
        if (mapRect == null || zoneLabels.Count == 0) return;
        Vector2 mapSize = mapRect.rect.size;
        if (mapSize.x <= 10f || mapSize.y <= 10f) return;
        if (!force && !labelsDirty && (lastLabelMapSize - mapSize).sqrMagnitude < 0.25f) return;

        float mapW = mapSize.x;
        float mapH = mapSize.y;
        Rect bounds = mapRect.rect;
        List<Rect> placed = new List<Rect>(zoneLabels.Count);

        for (int i = 0; i < zoneLabels.Count; i++)
        {
            RectTransform label = zoneLabels[i];
            TextMeshProUGUI text = zoneLabelTexts[i];
            if (label == null || text == null) continue;

            string content = ZoneLabelText(landmarks[i]);
            text.text = content;
            float preferredW = text.GetPreferredValues(content, 8000f, 200f).x;
            float w = Mathf.Max(80f, Mathf.Min(mapW - 16f, preferredW + 24f));
            float h = 36f;
            label.sizeDelta = new Vector2(w, h);

            // With anchorMin == anchorMax == normalized and label pivot (0.5, 0.5),
            // label.anchoredPosition offsets the label centre from anchorLocal
            // (both in mapRect's local rect space).
            Vector2 anchorLocal = new Vector2(
                mapRect.rect.xMin + label.anchorMin.x * mapW,
                mapRect.rect.yMin + label.anchorMin.y * mapH);
            Vector2 halfSize = new Vector2(w * 0.5f, h * 0.5f);

            Vector2[] candidates =
            {
                Vector2.zero,
                new Vector2(0f, 32f),
                new Vector2(0f, -32f),
                new Vector2(0f, 72f),
                new Vector2(0f, -72f),
                new Vector2(-halfSize.x - 28f, 16f),
                new Vector2(halfSize.x + 28f, 16f),
                new Vector2(-halfSize.x - 28f, -18f),
                new Vector2(halfSize.x + 28f, -18f),
                new Vector2(0f, 114f),
                new Vector2(0f, -114f),
                new Vector2(0f, 156f),
                new Vector2(0f, -156f),
            };

            Vector2 bestOffset = Vector2.zero;
            float bestPenalty = float.MaxValue;
            for (int c = 0; c < candidates.Length; c++)
            {
                Vector2 offset = candidates[c];
                Vector2 center = ClampLabelCenter(anchorLocal + offset, halfSize, bounds);
                Vector2 chosenOffset = center - anchorLocal;
                Rect candidate = new Rect(center.x - halfSize.x - 5f,
                    center.y - halfSize.y - 4f, w + 10f, h + 8f);

                float penalty = OverlapPenalty(candidate, placed) + Vector2.SqrMagnitude(offset) * 0.00005f;
                if (penalty < bestPenalty)
                {
                    bestPenalty = penalty;
                    bestOffset = chosenOffset;
                }
            }

            Vector2 bestCenter = ClampLabelCenter(anchorLocal + bestOffset, halfSize, bounds);
            label.anchoredPosition = bestCenter - anchorLocal;
            placed.Add(new Rect(bestCenter.x - halfSize.x - 5f,
                bestCenter.y - halfSize.y - 4f, w + 10f, h + 8f));
        }

        lastLabelMapSize = mapSize;
        labelsDirty = false;

        // Keep route markers readable above label plates if needed, with the
        // player's pin and the beacon pin always on top of route segments.
        for (int i = 0; i < routeSegments.Count; i++)
            if (routeSegments[i] != null) routeSegments[i].SetAsLastSibling();
        for (int i = 0; i < zoneLabels.Count; i++)
            if (zoneLabels[i] != null) zoneLabels[i].SetAsLastSibling();
        if (waypoint != null) waypoint.SetAsLastSibling();
        if (marker != null) marker.SetAsLastSibling();
    }

    private static Vector2 ClampLabelCenter(Vector2 center, Vector2 halfSize, Rect bounds)
    {
        float minX = bounds.xMin + halfSize.x + 6f;
        float maxX = Mathf.Max(minX, bounds.xMax - halfSize.x - 6f);
        float minY = bounds.yMin + halfSize.y + 6f;
        float maxY = Mathf.Max(minY, bounds.yMax - halfSize.y - 6f);
        return new Vector2(Mathf.Clamp(center.x, minX, maxX), Mathf.Clamp(center.y, minY, maxY));
    }

    private static float OverlapPenalty(Rect rect, List<Rect> others)
    {
        float area = 0f;
        for (int i = 0; i < others.Count; i++)
        {
            Rect o = others[i];
            float ox = Mathf.Min(rect.xMax, o.xMax) - Mathf.Max(rect.xMin, o.xMin);
            float oy = Mathf.Min(rect.yMax, o.yMax) - Mathf.Max(rect.yMin, o.yMin);
            if (ox > 0f && oy > 0f) area += ox * oy;
        }
        return area;
    }

    private void BuildTabs(GameObject inventoryPanel)
    {
        RectTransform bar = RuntimeUI.Rect(inventoryPanel.transform, "InventoryTabs");
        RuntimeUI.Place(bar, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(32f, -22f), new Vector2(580f, 68f));

        RectTransform inventoryRect = RuntimeUI.Rect(bar, "InventoryTab");
        RuntimeUI.Place(inventoryRect, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
            Vector2.zero, new Vector2(260f, 64f));
        inventoryTab = RuntimeUI.AddButton(inventoryRect, Localization.T("Инвентарь"), 34f,
            TabAccentColor, out _);
        MenuButtonHover.Ensure(inventoryTab, "inventory");
        inventoryTabImage = inventoryRect.GetComponent<Image>();
        inventoryTab.onClick.AddListener(() => { if (inventory != null) inventory.ShowSection(0); });

        RectTransform mapRectTab = RuntimeUI.Rect(bar, "MapTab");
        RuntimeUI.Place(mapRectTab, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(280f, 0f), new Vector2(260f, 64f));
        mapTab = RuntimeUI.AddButton(mapRectTab, Localization.T("Карта"), 34f,
            TabButtonColor, out _);
        MenuButtonHover.Ensure(mapTab, "map");
        mapTabImage = mapRectTab.GetComponent<Image>();
        mapTab.onClick.AddListener(() => { if (inventory != null) inventory.ShowSection(1); });

        RefreshTabColors();
    }

    private void RefreshTabColors()
    {
        bool mapActive = visible;
        if (inventoryTabImage != null)
            inventoryTabImage.color = mapActive ? TabButtonColor : TabAccentColor;
        if (mapTabImage != null)
            mapTabImage.color = mapActive ? TabAccentColor : TabButtonColor;
    }

    // -------------------------------------------------------------- markers ---

    private void RefreshMarker()
    {
        if (marker == null) return;

        // Without the locator the player does not know where they are.
        if (!locatorOwned)
        {
            marker.gameObject.SetActive(false);
            return;
        }

        Transform player = ResolvePlayer();
        if (player == null)
        {
            marker.gameObject.SetActive(false);
            return;
        }

        marker.gameObject.SetActive(true);
        Vector2 normalized = Normalize(player.position);
        marker.anchorMin = normalized;
        marker.anchorMax = normalized;
        marker.anchoredPosition = Vector2.zero;
    }

    private void RefreshWaypoint(bool forceHint)
    {
        if (waypoint == null || waypointLine == null) return;

        Transform player = ResolvePlayer();
        bool show = hasWaypoint && beaconOwned && player != null && mapRect != null;
        waypoint.gameObject.SetActive(show);
        RefreshWorldWaypoint(show);

        if (!show)
        {
            HideRouteSegments();
            RefreshHintText(forceHint);
            return;
        }

        waypoint.anchorMin = waypointNormalized;
        waypoint.anchorMax = waypointNormalized;
        waypoint.anchoredPosition = Vector2.zero;

        // A gentle pulse makes the target easy to find at a glance.
        float pulse = 1f + 0.08f * Mathf.Sin(Time.unscaledTime * 5f);
        waypoint.localScale = new Vector3(pulse, pulse, 1f);

        UpdateBeaconRouteCache();
        DrawRouteSegments();
        RefreshHintText(forceHint);
    }

    private void RefreshHintText(bool forceHint)
    {
        if (hintText == null) return;
        Transform player = ResolvePlayer();
        bool show = hasWaypoint && beaconOwned && player != null && mapRect != null;

        if (!show)
        {
            if (forceHint || lastShownDistance != -1)
            {
                hintText.text = DefaultHint();
                lastShownDistance = -1;
            }
            return;
        }

        Vector3 world = Denormalize(waypointNormalized);
        int distance = Mathf.Max(0, Mathf.RoundToInt(Vector3.Distance(
            new Vector3(player.position.x, player.position.y, 0f),
            new Vector3(world.x, world.y, 0f))));

        if (forceHint || distance != lastShownDistance)
        {
            hintText.text = string.Format(Localization.T("До метки: {0} м · ПКМ — убрать"), distance);
            lastShownDistance = distance;
        }
    }

    /// <summary>
    /// Draws the obstacle-avoiding route as a polyline of pooled segments under
    /// the map rectangle instead of one straight line through walls.
    /// </summary>
    private void DrawRouteSegments()
    {
        Vector2 size = mapRect.rect.size;
        int segCount = routeWorld.Count > 1 ? routeWorld.Count - 1 : 0;

        while (routeSegments.Count < segCount)
        {
            RectTransform seg = RuntimeUI.Rect(mapRect, "WaypointRoute_" + routeSegments.Count);
            seg.anchorMin = Vector2.zero;
            seg.anchorMax = Vector2.zero;
            seg.pivot = new Vector2(0f, 0.5f);
            seg.localScale = Vector3.one;
            Image img = RuntimeUI.AddImage(seg, RouteLineColor);
            img.raycastTarget = false;
            routeSegments.Add(seg);
        }

        for (int i = 0; i < routeSegments.Count; i++)
        {
            RectTransform line = routeSegments[i];
            if (line == null) continue;
            if (i >= segCount)
            {
                if (line.gameObject.activeSelf) line.gameObject.SetActive(false);
                continue;
            }

            Vector2 n0 = Normalize(routeWorld[i]);
            Vector2 n1 = Normalize(routeWorld[i + 1]);
            Vector3 from = new Vector3(n0.x * size.x, n0.y * size.y, 0f);
            Vector3 to = new Vector3(n1.x * size.x, n1.y * size.y, 0f);
            Vector3 delta = to - from;

            if (!line.gameObject.activeSelf) line.gameObject.SetActive(true);
            line.anchorMin = Vector2.zero;
            line.anchorMax = Vector2.zero;
            line.pivot = new Vector2(0f, 0.5f);
            line.anchoredPosition = from;
            line.sizeDelta = new Vector2(delta.magnitude, 3.5f);
            line.localRotation = Quaternion.Euler(0f, 0f,
                Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg);
        }

        if (waypoint != null) waypoint.SetAsLastSibling();
        if (marker != null) marker.SetAsLastSibling();
    }

    private void HideRouteSegments()
    {
        for (int i = 0; i < routeSegments.Count; i++)
        {
            if (routeSegments[i] != null && routeSegments[i].gameObject.activeSelf)
                routeSegments[i].gameObject.SetActive(false);
        }
    }

    /// <summary>Mirrors the map waypoint into the world as a glowing beacon.</summary>
    private void RefreshWorldWaypoint(bool show)
    {
        if (!show)
        {
            if (worldWaypoint != null) worldWaypoint.SetActive(false);
            return;
        }

        if (worldWaypoint == null) BuildWorldWaypoint();
        if (worldWaypoint == null) return;

        Vector3 world = Denormalize(waypointNormalized);
        // Just in front of the gameplay plane so it is never hidden by walls.
        worldWaypoint.transform.position = new Vector3(world.x, world.y, -1f);
        worldWaypoint.SetActive(true);
    }

    private void BuildWorldWaypoint()
    {
        GameObject root = new GameObject("WorldWaypoint");
        root.transform.position = new Vector3(0f, 0f, -1f);

        Sprite pin = pinSprite != null ? pinSprite : CreatePinSprite();

        GameObject pinGo = new GameObject("Pin");
        pinGo.transform.SetParent(root.transform, false);
        SpriteRenderer pinRenderer = pinGo.AddComponent<SpriteRenderer>();
        pinRenderer.sprite = pin;
        pinRenderer.color = WaypointColor;
        pinRenderer.sortingOrder = 30;
        worldWaypointPin = pinGo.transform;

        GameObject beamGo = new GameObject("Beam");
        beamGo.transform.SetParent(root.transform, false);
        beamGo.transform.localPosition = Vector3.zero;
        SpriteRenderer beamRenderer = beamGo.AddComponent<SpriteRenderer>();
        beamRenderer.sprite = CreateBeamSprite();
        beamRenderer.color = new Color(WaypointColor.r, WaypointColor.g, WaypointColor.b, 0.42f);
        beamRenderer.sortingOrder = 29;
        worldWaypointBeam = beamGo.transform;

        worldWaypoint = root;
    }

    private void OnMapClicked(PointerEventData eventData)
    {
        if (eventData == null || mapRect == null) return;

        // Placing or removing map marks requires the magic beacon.
        if (!beaconOwned) return;

        if (eventData.button == PointerEventData.InputButton.Right)
        {
            hasWaypoint = false;
            routeDirty = true;
            routeWorld.Clear();
            RefreshWaypoint(true);
            return;
        }

        if (eventData.button != PointerEventData.InputButton.Left) return;

        Canvas canvas = mapRect.GetComponentInParent<Canvas>();
        Camera camera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay
            ? canvas.worldCamera
            : null;

        Vector2 local;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(mapRect,
            eventData.position, camera, out local)) return;

        Vector2 normalized = Rect.PointToNormalized(mapRect.rect, local);
        if (normalized.x < 0f || normalized.x > 1f ||
            normalized.y < 0f || normalized.y > 1f) return;

        waypointNormalized = normalized;
        hasWaypoint = true;
        routeDirty = true;
        RefreshWaypoint(true);
    }

    private static Transform ResolvePlayer()
    {
        MergeController merge = MergeController.Instance;
        if (merge != null && merge.Love != null) return merge.Love.transform;

        PlayerController controller = FindAnyObjectByType<PlayerController>();
        if (controller != null) return controller.transform;
        return null;
    }

    private Vector2 Normalize(Vector3 world)
    {
        float x = Mathf.InverseLerp(worldBounds.min.x, worldBounds.max.x, world.x);
        float y = Mathf.InverseLerp(worldBounds.min.y, worldBounds.max.y, world.y);
        return new Vector2(Mathf.Clamp01(x), Mathf.Clamp01(y));
    }

    private Vector3 Denormalize(Vector2 normalized)
    {
        return new Vector3(
            Mathf.Lerp(worldBounds.min.x, worldBounds.max.x, normalized.x),
            Mathf.Lerp(worldBounds.min.y, worldBounds.max.y, normalized.y),
            0f);
    }

    // ------------------------------------------------------------- landmarks --

    private void CollectLandmarks()
    {
        landmarks.Clear();
        ZoneTitleTrigger[] triggers = FindObjectsByType<ZoneTitleTrigger>(
            FindObjectsInactive.Include);
        for (int i = 0; i < triggers.Length; i++)
        {
            ZoneTitleTrigger trigger = triggers[i];
            if (trigger == null || string.IsNullOrWhiteSpace(trigger.ZoneName)) continue;

            Collider col = trigger.GetComponent<Collider>();
            Vector3 world = col != null ? col.bounds.center : trigger.transform.position;
            landmarks.Add(new Landmark
            {
                world = world,
                labelRu = trigger.ZoneName,
                labelEn = trigger.ZoneNameEnglish
            });
            // Note: RegionName / RegionNameEnglish are never read for the map.
        }
    }

    // ------------------------------------------------------------- world map --

    private void BuildMapTexture()
    {
        List<Rect> rectangles = new List<Rect>(512);
        List<Rect> structures = new List<Rect>(64);
        mapSolidRects.Clear();
        Bounds bounds = new Bounds();
        bool hasBounds = false;

        Collider[] colliders = FindObjectsByType<Collider>(FindObjectsInactive.Exclude);
        for (int i = 0; i < colliders.Length; i++)
        {
            Collider collider = colliders[i];
            if (!IsMapCollider(collider)) continue;

            Bounds bound = collider.bounds;
            if (!hasBounds)
            {
                bounds = bound;
                hasBounds = true;
            }
            else
            {
                bounds.Encapsulate(bound);
            }

            Rect rect = new Rect(bound.min.x, bound.min.y, bound.size.x, bound.size.y);
            if (IsStructurePath(PathOf(collider.transform))) structures.Add(rect);
            else rectangles.Add(rect);
            // Every rect that contributes to the solid silhouette on the map is
            // also treated as an obstacle when computing beacon routes.
            mapSolidRects.Add(rect);
        }

        // Landmarks stay visible even when every building is hidden.
        for (int i = 0; i < landmarks.Count; i++)
        {
            bounds.Encapsulate(landmarks[i].world);
            hasBounds = true;
        }

        if (!hasBounds)
        {
            bounds = new Bounds(Vector3.zero, new Vector3(200f, 100f, 1f));
            rectangles.Add(new Rect(-100f, -50f, 200f, 100f));
        }
        // A small margin keeps the outer edges off the border of the image.
        Vector3 size = bounds.size;
        float marginX = Mathf.Max(8f, size.x * 0.02f);
        float marginY = Mathf.Max(8f, size.y * 0.02f);
        worldBounds = new Bounds(
            new Vector3(bounds.center.x, bounds.center.y, 0f),
            new Vector3(size.x + marginX * 2f, size.y + marginY * 2f, 1f));

        int width = TextureWidth;
        int height = Mathf.Clamp(
            Mathf.RoundToInt(width * worldBounds.size.y / worldBounds.size.x),
            MinTextureHeight, MaxTextureHeight);

        bool[] walkable = new bool[width * height];
        bool[] structure = new bool[width * height];
        for (int i = 0; i < structures.Count; i++)
        {
            Rect rect = structures[i];
            FillMask(structure, width, height,
                WorldToPixelX(rect.xMin, width), WorldToPixelY(rect.yMin, height),
                WorldToPixelX(rect.xMax, width), WorldToPixelY(rect.yMax, height));
        }
        for (int i = 0; i < rectangles.Count; i++)
        {
            Rect rect = rectangles[i];
            FillMask(walkable, width, height,
                WorldToPixelX(rect.xMin, width), WorldToPixelY(rect.yMin, height),
                WorldToPixelX(rect.xMax, width), WorldToPixelY(rect.yMax, height));
        }

        bool[] solid = new bool[width * height];
        for (int i = 0; i < solid.Length; i++) solid[i] = walkable[i] || structure[i];

        // One outline around the whole silhouette. Interior seams never appear,
        // because nothing is stroked per collider any more.
        bool[] border = new bool[solid.Length];
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                int index = row + x;
                if (!solid[index]) continue;
                if (x == 0 || y == 0 || x == width - 1 || y == height - 1 ||
                    !solid[index - 1] || !solid[index + 1] ||
                    !solid[index - width] || !solid[index + width])
                {
                    border[index] = true;
                }
            }
        }

        // Thicken the edge by one pixel so it stays visible when the texture
        // is scaled down to the panel size.
        bool[] thick = new bool[solid.Length];
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                int index = row + x;
                if (!solid[index]) continue;
                if (border[index]) { thick[index] = true; continue; }
                for (int oy = -1; oy <= 1 && !thick[index]; oy++)
                {
                    int ny = y + oy;
                    if (ny < 0 || ny >= height) continue;
                    int nrow = ny * width;
                    for (int ox = -1; ox <= 1; ox++)
                    {
                        int nx = x + ox;
                        if (nx < 0 || nx >= width) continue;
                        if (border[nrow + nx]) { thick[index] = true; break; }
                    }
                }
            }
        }

        Color32[] pixels = new Color32[solid.Length];
        for (int i = 0; i < pixels.Length; i++)
        {
            if (!solid[i]) pixels[i] = Background;
            else if (thick[i]) pixels[i] = GeometryOutline;
            else pixels[i] = walkable[i] ? GeometryFill : StructureFill;
        }

        mapTexture = new Texture2D(width, height, TextureFormat.RGBA32, false);
        mapTexture.name = "LevelMap";
        mapTexture.wrapMode = TextureWrapMode.Clamp;
        mapTexture.filterMode = FilterMode.Bilinear;
        mapTexture.SetPixels32(pixels);
        mapTexture.Apply(false, false);
    }

    private static bool IsMapCollider(Collider collider)
    {
        if (collider == null || collider.isTrigger || !collider.enabled ||
            !collider.gameObject.activeInHierarchy) return false;
        if (collider.gameObject.layer == CharacterModelLayer) return false;

        Bounds bound = collider.bounds;
        if (bound.max.z < -PlaneHalfThickness || bound.min.z > PlaneHalfThickness) return false;
        if (bound.size.x * bound.size.y < MinimumArea) return false;

        return !IsHiddenPath(PathOf(collider.transform));
    }

    private static string PathOf(Transform transform)
    {
        string path = transform.name;
        Transform parent = transform.parent;
        while (parent != null)
        {
            path = parent.name + "/" + path;
            parent = parent.parent;
        }
        return path;
    }

    private static bool IsHiddenPath(string path)
    {
        int slash = path.IndexOf('/');
        string root = slash < 0 ? path : path.Substring(0, slash);
        for (int i = 0; i < HiddenRootPrefixes.Length; i++)
        {
            if (root.StartsWith(HiddenRootPrefixes[i])) return true;
        }
        return false;
    }

    /// <summary>The big wall slabs are drawn as a dark mass behind the platforms.</summary>
    private static bool IsStructurePath(string path)
    {
        return path == "TestMap/Walls" || path.StartsWith("TestMap/Walls/");
    }

    private int WorldToPixelX(float x, int width)
    {
        return Mathf.RoundToInt((x - worldBounds.min.x) / worldBounds.size.x * (width - 1));
    }

    private int WorldToPixelY(float y, int height)
    {
        return Mathf.RoundToInt((y - worldBounds.min.y) / worldBounds.size.y * (height - 1));
    }

    private static void FillMask(bool[] mask, int width, int height,
        int x0, int y0, int x1, int y1)
    {
        if (x0 > x1) { int t = x0; x0 = x1; x1 = t; }
        if (y0 > y1) { int t = y0; y0 = y1; y1 = t; }
        x0 = Mathf.Clamp(x0, 0, width - 1);
        x1 = Mathf.Clamp(x1, 0, width - 1);
        y0 = Mathf.Clamp(y0, 0, height - 1);
        y1 = Mathf.Clamp(y1, 0, height - 1);

        for (int y = y0; y <= y1; y++)
        {
            int row = y * width;
            for (int x = x0; x <= x1; x++) mask[row + x] = true;
        }
    }

    // ---------------------------------------------- beacon route & arrow ---

    private const int RouteGridWidth = 220;
    private const float RouteSolidCost = 60f;
    private const float RouteNearCost = 1.5f;
    private const float RouteSimplifyBudget = 2f;

    private static readonly int[] DirX = { -1, 1, 0, 0, -1, 1, -1, 1 };
    private static readonly int[] DirY = { 0, 0, -1, 1, -1, -1, 1, 1 };

    private void UpdateBeaconRouteCache()
    {
        if (!beaconOwned || !hasWaypoint)
        {
            if (routeWorld.Count > 0) routeWorld.Clear();
            routeDirty = true;
            return;
        }

        Transform player = ResolvePlayer();
        if (player == null) return;

        Vector2 playerPos = new Vector2(player.position.x, player.position.y);
        bool moved = (playerPos - lastRoutePlayerPos).sqrMagnitude > 16f;
        bool goalChanged = lastRouteGoalNorm != waypointNormalized;

        if (routeDirty || moved || goalChanged || routeWorld.Count == 0 ||
            Time.unscaledTime >= nextRouteComputeTime)
        {
            routeDirty = false;
            nextRouteComputeTime = Time.unscaledTime + 0.35f;
            lastRoutePlayerPos = playerPos;
            lastRouteGoalNorm = waypointNormalized;
            ComputeRoute(playerPos, Denormalize(waypointNormalized));
            if (visible) DrawRouteSegments();
        }
    }

    private void EnsureRouteGrid()
    {
        if (routeSolid != null && routeGridW > 0) return;
        if (mapSolidRects.Count == 0) return;

        routeGridW = RouteGridWidth;
        routeGridH = Mathf.Clamp(
            Mathf.RoundToInt(routeGridW * worldBounds.size.y / Mathf.Max(1f, worldBounds.size.x)),
            24, 220);
        routeCellW = worldBounds.size.x / routeGridW;
        routeCellH = worldBounds.size.y / routeGridH;

        int total = routeGridW * routeGridH;
        routeSolid = new bool[total];
        routeNear = new bool[total];
        routeGScore = new float[total];
        routeCameFrom = new int[total];
        routeSeenStamp = new int[total];
        routeClosedStamp = new int[total];

        float bx0 = worldBounds.min.x;
        float by0 = worldBounds.min.y;
        for (int y = 0; y < routeGridH; y++)
        {
            float wy = by0 + (y + 0.5f) * routeCellH;
            for (int x = 0; x < routeGridW; x++)
            {
                float wx = bx0 + (x + 0.5f) * routeCellW;
                routeSolid[y * routeGridW + x] = IsWorldInSolid(wx, wy);
            }
        }

        for (int y = 0; y < routeGridH; y++)
        {
            for (int x = 0; x < routeGridW; x++)
            {
                bool near = false;
                for (int dy = -1; dy <= 1 && !near; dy++)
                {
                    int ny = y + dy;
                    if (ny < 0 || ny >= routeGridH) continue;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx;
                        if (nx < 0 || nx >= routeGridW) continue;
                        if (routeSolid[ny * routeGridW + nx]) { near = true; break; }
                    }
                }
                routeNear[y * routeGridW + x] = near;
            }
        }
    }

    private bool IsWorldInSolid(float x, float y)
    {
        for (int i = 0; i < mapSolidRects.Count; i++)
        {
            Rect r = mapSolidRects[i];
            if (x >= r.xMin && x <= r.xMax && y >= r.yMin && y <= r.yMax) return true;
        }
        return false;
    }

    private Vector2 CellCenter(int cx, int cy)
    {
        float bx0 = worldBounds.min.x;
        float by0 = worldBounds.min.y;
        return new Vector2(bx0 + (cx + 0.5f) * routeCellW, by0 + (cy + 0.5f) * routeCellH);
    }

    private Vector2Int WorldToCell(Vector2 world)
    {
        float bx0 = worldBounds.min.x;
        float by0 = worldBounds.min.y;
        int cx = Mathf.Clamp(Mathf.FloorToInt((world.x - bx0) / Mathf.Max(0.001f, routeCellW)), 0, routeGridW - 1);
        int cy = Mathf.Clamp(Mathf.FloorToInt((world.y - by0) / Mathf.Max(0.001f, routeCellH)), 0, routeGridH - 1);
        return new Vector2Int(cx, cy);
    }

    private Vector2Int NearestFreeCell(Vector2Int start)
    {
        if (!routeSolid[start.y * routeGridW + start.x]) return start;
        for (int rad = 1; rad < Mathf.Max(routeGridW, routeGridH); rad++)
        {
            Vector2Int best = new Vector2Int(-1, -1);
            int bestDist = int.MaxValue;
            for (int dx = -rad; dx <= rad; dx++)
            {
                CheckFreeCandidate(start.x + dx, start.y - rad, ref best, ref bestDist, start);
                CheckFreeCandidate(start.x + dx, start.y + rad, ref best, ref bestDist, start);
            }
            for (int dy = -rad + 1; dy <= rad - 1; dy++)
            {
                CheckFreeCandidate(start.x - rad, start.y + dy, ref best, ref bestDist, start);
                CheckFreeCandidate(start.x + rad, start.y + dy, ref best, ref bestDist, start);
            }
            if (best.x >= 0) return best;
        }
        return start;
    }

    private void CheckFreeCandidate(int nx, int ny, ref Vector2Int best, ref int bestDist, Vector2Int origin)
    {
        if (nx < 0 || ny < 0 || nx >= routeGridW || ny >= routeGridH) return;
        if (routeSolid[ny * routeGridW + nx]) return;
        int dx = nx - origin.x;
        int dy = ny - origin.y;
        int d = dx * dx + dy * dy;
        if (d < bestDist) { bestDist = d; best = new Vector2Int(nx, ny); }
    }

    private void ComputeRoute(Vector2 start, Vector2 goal)
    {
        routeWorld.Clear();
        EnsureRouteGrid();
        if (routeSolid == null)
        {
            // No level geometry loaded — keep the simple direct connection.
            routeWorld.Add(start);
            routeWorld.Add(goal);
            return;
        }

        List<Vector2> raw = FindAStarCells(start, goal, false);
        if (raw != null)
        {
            float rawSolid = PathSolidMeters(raw);
            float straight = Vector2.Distance(start, goal);
            if (rawSolid > Mathf.Max(6f, straight * 0.06f))
            {
                List<Vector2> wide = FindAStarCells(start, goal, true);
                if (wide != null && PathSolidMeters(wide) < rawSolid) raw = wide;
            }
        }
        else
        {
            raw = FindAStarCells(start, goal, true);
        }

        if (raw == null || raw.Count == 0)
        {
            routeWorld.Add(start);
            routeWorld.Add(goal);
            return;
        }

        // Greedy line-of-sight simplification, keeping chords that skim at most
        // a couple of metres of solid so detours stay straight but clean.
        routeWorld.Add(raw[0]);
        int i = 0;
        while (i < raw.Count - 1)
        {
            int next = -1;
            for (int cand = raw.Count - 1; cand > i; cand--)
            {
                if (SegmentSolidMeters(raw[i], raw[cand], RouteSimplifyBudget) <= RouteSimplifyBudget)
                {
                    next = cand;
                    break;
                }
            }
            if (next < 0) next = i + 1;
            routeWorld.Add(raw[next]);
            i = next;
        }

        routeWorld[0] = start;
        routeWorld[routeWorld.Count - 1] = goal;
    }

    private float PathSolidMeters(List<Vector2> pts)
    {
        float sum = 0f;
        for (int i = 0; i < pts.Count - 1; i++)
            sum += SegmentSolidMeters(pts[i], pts[i + 1], float.MaxValue);
        return sum;
    }

    private float SegmentSolidMeters(Vector2 a, Vector2 b, float earlyExitAbove)
    {
        float dx = b.x - a.x;
        float dy = b.y - a.y;
        float dist = Mathf.Sqrt(dx * dx + dy * dy);
        if (dist < 0.001f) return 0f;

        int samples = Mathf.Max(1, Mathf.CeilToInt(dist / 1.5f));
        float stepLen = dist / samples;
        float solidMeters = 0f;
        for (int s = 0; s < samples; s++)
        {
            float t = (s + 0.5f) / samples;
            if (IsWorldInSolid(a.x + dx * t, a.y + dy * t)) solidMeters += stepLen;
            if (solidMeters > earlyExitAbove) return solidMeters;
        }
        return solidMeters;
    }

    private List<Vector2> FindAStarCells(Vector2 start, Vector2 goal, bool fullGrid)
    {
        Vector2Int startCell = NearestFreeCell(WorldToCell(start));
        Vector2Int goalCell = NearestFreeCell(WorldToCell(goal));

        int x0, y0, x1, y1;
        if (fullGrid)
        {
            x0 = 0; y0 = 0; x1 = routeGridW - 1; y1 = routeGridH - 1;
        }
        else
        {
            float dist = Vector2.Distance(start, goal);
            float mx = Mathf.Clamp(dist * 0.8f, 80f, 380f);
            float my = Mathf.Clamp(dist * 0.8f, 80f, 300f);
            float bx0 = worldBounds.min.x;
            float by0 = worldBounds.min.y;
            x0 = Mathf.Clamp(Mathf.FloorToInt((Mathf.Min(start.x, goal.x) - mx - bx0) / routeCellW), 0, routeGridW - 1);
            x1 = Mathf.Clamp(Mathf.FloorToInt((Mathf.Max(start.x, goal.x) + mx - bx0) / routeCellW), 0, routeGridW - 1);
            y0 = Mathf.Clamp(Mathf.FloorToInt((Mathf.Min(start.y, goal.y) - my - by0) / routeCellH), 0, routeGridH - 1);
            y1 = Mathf.Clamp(Mathf.FloorToInt((Mathf.Max(start.y, goal.y) + my - by0) / routeCellH), 0, routeGridH - 1);
        }

        x0 = Mathf.Max(0, Mathf.Min(x0, Mathf.Min(startCell.x, goalCell.x)));
        x1 = Mathf.Min(routeGridW - 1, Mathf.Max(x1, Mathf.Max(startCell.x, goalCell.x)));
        y0 = Mathf.Max(0, Mathf.Min(y0, Mathf.Min(startCell.y, goalCell.y)));
        y1 = Mathf.Min(routeGridH - 1, Mathf.Max(y1, Mathf.Max(startCell.y, goalCell.y)));

        int gw = routeGridW;
        int startIdx = startCell.y * gw + startCell.x;
        int goalIdx = goalCell.y * gw + goalCell.x;

        routeStamp++;
        if (routeStamp == int.MaxValue)
        {
            System.Array.Clear(routeSeenStamp, 0, routeSeenStamp.Length);
            System.Array.Clear(routeClosedStamp, 0, routeClosedStamp.Length);
            routeStamp = 1;
        }
        int stamp = routeStamp;

        routeHeap.Clear();
        routeSeenStamp[startIdx] = stamp;
        routeGScore[startIdx] = 0f;
        routeCameFrom[startIdx] = -1;
        PushHeap(new HeapNode { f = Vector2.Distance(start, goal), cell = startIdx });

        float diagStep = Mathf.Sqrt(routeCellW * routeCellW + routeCellH * routeCellH);
        bool found = false;

        while (routeHeap.Count > 0)
        {
            HeapNode current = PopHeap();
            int cur = current.cell;
            if (routeClosedStamp[cur] == stamp) continue;
            if (cur == goalIdx) { found = true; break; }
            routeClosedStamp[cur] = stamp;

            int cx = cur % gw;
            int cy = cur / gw;
            for (int d = 0; d < 8; d++)
            {
                int dx = DirX[d];
                int dy = DirY[d];
                int nx = cx + dx;
                int ny = cy + dy;
                if (nx < x0 || nx > x1 || ny < y0 || ny > y1) continue;
                int ni = ny * gw + nx;
                if (routeClosedStamp[ni] == stamp) continue;

                // Prevent cutting diagonally when both orthogonal sides are walls.
                if (dx != 0 && dy != 0 &&
                    routeSolid[cy * gw + nx] && routeSolid[ny * gw + cx]) continue;

                float step = dy == 0 ? routeCellW : (dx == 0 ? routeCellH : diagStep);
                float mult = routeSolid[ni] ? RouteSolidCost : (routeNear[ni] ? RouteNearCost : 1f);

                if (routeSeenStamp[ni] != stamp)
                {
                    routeSeenStamp[ni] = stamp;
                    routeGScore[ni] = float.MaxValue;
                    routeCameFrom[ni] = -1;
                }

                float ng = routeGScore[cur] + step * mult;
                if (ng < routeGScore[ni])
                {
                    routeGScore[ni] = ng;
                    routeCameFrom[ni] = cur;
                    Vector2 c = CellCenter(nx, ny);
                    float h = Vector2.Distance(c, goal);
                    PushHeap(new HeapNode { f = ng + h, cell = ni });
                }
            }
        }

        if (!found) return null;

        List<Vector2> reversed = new List<Vector2>(64);
        int walk = goalIdx;
        int guard = 0;
        while (walk >= 0 && guard++ < routeGridW * routeGridH)
        {
            reversed.Add(CellCenter(walk % gw, walk / gw));
            walk = routeCameFrom[walk];
        }
        reversed.Reverse();

        // Ordered waypoints in metres: exact start, cell centres along the
        // walked path, and exact goal point of the beacon.
        List<Vector2> chain = new List<Vector2>(reversed.Count + 2) { start };
        for (int k = 0; k < reversed.Count; k++)
        {
            Vector2 p = reversed[k];
            if (Vector2.Distance(p, chain[chain.Count - 1]) > 0.6f) chain.Add(p);
        }
        if (Vector2.Distance(goal, chain[chain.Count - 1]) > 0.05f) chain.Add(goal);
        else chain[chain.Count - 1] = goal;
        return chain;
    }

    private void PushHeap(HeapNode node)
    {
        routeHeap.Add(node);
        int i = routeHeap.Count - 1;
        while (i > 0)
        {
            int parent = (i - 1) / 2;
            if (routeHeap[parent].f <= node.f) break;
            routeHeap[i] = routeHeap[parent];
            i = parent;
        }
        routeHeap[i] = node;
    }

    private HeapNode PopHeap()
    {
        HeapNode result = routeHeap[0];
        int lastIndex = routeHeap.Count - 1;
        HeapNode last = routeHeap[lastIndex];
        routeHeap.RemoveAt(lastIndex);
        if (routeHeap.Count == 0) return result;

        int i = 0;
        int count = routeHeap.Count;
        while (true)
        {
            int left = i * 2 + 1;
            if (left >= count) break;
            int smallest = left;
            if (left + 1 < count && routeHeap[left + 1].f < routeHeap[left].f)
                smallest = left + 1;
            if (routeHeap[smallest].f >= last.f) break;
            routeHeap[i] = routeHeap[smallest];
            i = smallest;
        }
        routeHeap[i] = last;
        return result;
    }

    // -------------------------------------------------------- HUD arrow ----

    private void UpdateBeaconArrow()
    {
        if (hudRect == null && Time.unscaledTime >= nextHudSearchTime)
        {
            nextHudSearchTime = Time.unscaledTime + 1f;
            FindHudRect();
        }

        Transform player = (beaconOwned && hasWaypoint) ? ResolvePlayer() : null;
        Camera cam = Camera.main;
        bool show = beaconOwned && hasWaypoint && hudRect != null &&
                    hudRect.gameObject.activeInHierarchy && player != null && cam != null;

        if (!show)
        {
            if (beaconArrow != null && beaconArrow.gameObject.activeSelf)
                beaconArrow.gameObject.SetActive(false);
            return;
        }

        EnsureBeaconArrow();
        if (beaconArrow == null) return;
        if (!beaconArrow.gameObject.activeSelf) beaconArrow.gameObject.SetActive(true);
        beaconArrow.SetAsLastSibling();

        Vector2 target = RouteDirectionTarget(player.position);
        Vector3 targetWorld = new Vector3(target.x, target.y, player.position.z);
        Vector3 aScreen = cam.WorldToScreenPoint(player.position);
        Vector3 bScreen = cam.WorldToScreenPoint(targetWorld);

        Vector2 dir;
        if (aScreen.z > 0.01f && bScreen.z > 0.01f)
        {
            Vector2 screenDelta = new Vector2(bScreen.x - aScreen.x, bScreen.y - aScreen.y);
            Vector2 worldDir = target - new Vector2(player.position.x, player.position.y);
            dir = screenDelta.sqrMagnitude > 0.0001f
                ? screenDelta.normalized
                : (worldDir.sqrMagnitude > 0.0001f ? worldDir.normalized : Vector2.up);
        }
        else
        {
            Vector2 worldDelta = target - new Vector2(player.position.x, player.position.y);
            dir = worldDelta.sqrMagnitude > 0.0001f ? worldDelta.normalized : Vector2.up;
        }
        if (dir.sqrMagnitude < 0.001f) dir = Vector2.up;

        Canvas canvas = hudRect.GetComponentInParent<Canvas>();
        float scaleFactor = canvas != null && canvas.scaleFactor > 0.01f ? canvas.scaleFactor : 1f;
        Vector2 screenPos = new Vector2(aScreen.x, aScreen.y) + dir * (105f * scaleFactor);

        Camera uiCam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay
            ? canvas.worldCamera
            : null;
        Vector2 local;
        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(hudRect, screenPos, uiCam, out local))
        {
            beaconArrow.localPosition = new Vector3(local.x, local.y, 0f);
        }

        float angle = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg - 90f;
        beaconArrow.localRotation = Quaternion.Euler(0f, 0f, angle);
    }

    private Vector2 RouteDirectionTarget(Vector3 playerPos)
    {
        Vector2 playerXY = new Vector2(playerPos.x, playerPos.y);
        for (int i = 0; i < routeWorld.Count; i++)
        {
            if (Vector2.Distance(playerXY, routeWorld[i]) > 8f) return routeWorld[i];
        }
        return Denormalize(waypointNormalized);
    }

    private void FindHudRect()
    {
        Canvas[] canvases = FindObjectsByType<Canvas>(FindObjectsInactive.Include);
        // Prefer the main gameplay canvas named "Canvas" (its child is HUD).
        for (int i = 0; i < canvases.Length; i++)
        {
            Canvas c = canvases[i];
            if (c == null || c.name != "Canvas") continue;
            Transform hud = c.transform.Find("HUD");
            if (hud is RectTransform rect) { hudRect = rect; return; }
        }
        // Fallback: a child named "HUD" directly under any Canvas.
        for (int i = 0; i < canvases.Length; i++)
        {
            Canvas c = canvases[i];
            if (c == null) continue;
            Transform hud = c.transform.Find("HUD");
            if (hud is RectTransform rect) { hudRect = rect; return; }
        }
    }

    private void EnsureBeaconArrow()
    {
        if (beaconArrow != null || hudRect == null) return;

        beaconArrow = RuntimeUI.Rect(hudRect, "MagicBeaconArrow");
        beaconArrow.anchorMin = new Vector2(0.5f, 0.5f);
        beaconArrow.anchorMax = new Vector2(0.5f, 0.5f);
        beaconArrow.pivot = new Vector2(0.5f, 0.5f);
        beaconArrow.sizeDelta = new Vector2(46f, 46f);
        beaconArrow.localScale = Vector3.one;

        Image img = RuntimeUI.AddImage(beaconArrow, Color.white, false);
        img.sprite = GetBeaconArrowSprite();
        img.preserveAspect = true;
        img.raycastTarget = false;
        beaconArrow.SetAsLastSibling();
    }

    private Sprite GetBeaconArrowSprite()
    {
        if (beaconArrowSprite != null) return beaconArrowSprite;

        const int size = 96;
        // Arrow points straight up (+Y): tip, right wing, tail notch, left wing.
        Vector2[] poly =
        {
            new Vector2(48f, 82f),
            new Vector2(84f, 14f),
            new Vector2(48f, 30f),
            new Vector2(12f, 14f)
        };

        beaconArrowTexture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        beaconArrowTexture.name = "BeaconArrowTexture";
        beaconArrowTexture.hideFlags = HideFlags.HideAndDontSave;
        beaconArrowTexture.wrapMode = TextureWrapMode.Clamp;
        beaconArrowTexture.filterMode = FilterMode.Bilinear;

        Color32 dark = new Color32(16, 26, 36, 255);
        Color32 fill = new Color32(92, 245, 240, 255);
        Color32[] pixels = new Color32[size * size];

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                Vector2 p = new Vector2(x + 0.5f, y + 0.5f);
                float dist = DistanceToPolygonEdge(p, poly);
                bool inside = PointInPolygon(p, poly);
                float signed = inside ? -dist : dist;
                float alpha = Mathf.Clamp01(0.5f - signed);
                if (alpha <= 0f) { pixels[y * size + x] = new Color32(0, 0, 0, 0); continue; }

                float t = Mathf.Clamp01((-signed - 2.5f) / 2f);
                byte r = (byte)Mathf.RoundToInt(Mathf.Lerp(dark.r, fill.r, t));
                byte g = (byte)Mathf.RoundToInt(Mathf.Lerp(dark.g, fill.g, t));
                byte b = (byte)Mathf.RoundToInt(Mathf.Lerp(dark.b, fill.b, t));
                byte a = (byte)Mathf.RoundToInt(alpha * 255f);
                pixels[y * size + x] = new Color32(r, g, b, a);
            }
        }

        beaconArrowTexture.SetPixels32(pixels);
        beaconArrowTexture.Apply(false, false);
        beaconArrowSprite = Sprite.Create(beaconArrowTexture, new Rect(0f, 0f, size, size),
            new Vector2(0.5f, 0.5f), 100f);
        beaconArrowSprite.name = "BeaconArrowSprite";
        beaconArrowSprite.hideFlags = HideFlags.HideAndDontSave;
        return beaconArrowSprite;
    }

    private static float DistanceToPolygonEdge(Vector2 p, Vector2[] poly)
    {
        float best = float.MaxValue;
        for (int i = 0; i < poly.Length; i++)
        {
            Vector2 a = poly[i];
            Vector2 b = poly[(i + 1) % poly.Length];
            Vector2 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            float t = lenSq > 0.0001f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq) : 0f;
            Vector2 proj = a + ab * t;
            float d = (p - proj).sqrMagnitude;
            if (d < best) best = d;
        }
        return Mathf.Sqrt(best);
    }

    private static bool PointInPolygon(Vector2 p, Vector2[] poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
        {
            Vector2 a = poly[i];
            Vector2 b = poly[j];
            if ((a.y > p.y) != (b.y > p.y))
            {
                float px = a.x + (p.y - a.y) * (b.x - a.x) / (b.y - a.y);
                if (p.x < px) inside = !inside;
            }
        }
        return inside;
    }

    // -------------------------------------------------------------- sprites ---

    private static Sprite CreateMarkerSprite()
    {
        const int size = 64;
        Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        texture.name = "PlayerMarker";
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.filterMode = FilterMode.Bilinear;

        Color32 white = new Color32(255, 255, 255, 255);
        Color32 pink = new Color32(255, 92, 168, 255);
        Color32 clear = new Color32(0, 0, 0, 0);
        Color32[] pixels = new Color32[size * size];

        float center = (size - 1) * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = x - center;
                float dy = y - center;
                float distance = Mathf.Sqrt(dx * dx + dy * dy);
                float alpha = Mathf.Clamp01(30.5f - distance);

                Color32 color = clear;
                if (alpha > 0f)
                {
                    Color32 source = distance <= 7f ? white : (distance <= 23f ? pink : white);
                    color = new Color32(source.r, source.g, source.b,
                        (byte)Mathf.RoundToInt(255f * alpha));
                }
                pixels[y * size + x] = color;
            }
        }

        texture.SetPixels32(pixels);
        texture.Apply(false, false);
        return Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
    }

    /// <summary>Soft vertical glow rising from the world waypoint.</summary>
    private static Sprite CreateBeamSprite()
    {
        const int width = 16;
        const int height = 128;
        Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
        texture.name = "WaypointBeam";
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.filterMode = FilterMode.Bilinear;

        Color32 clear = new Color32(255, 255, 255, 0);
        Color32[] pixels = new Color32[width * height];
        for (int y = 0; y < height; y++)
        {
            float v = y / (float)(height - 1);
            // Fade out towards the top and taper the edges horizontally.
            float fade = (1f - v) * Mathf.Clamp01(v * 8f);
            for (int x = 0; x < width; x++)
            {
                float u = (x + 0.5f) / width;
                float edge = Mathf.Clamp01(1f - Mathf.Abs(u - 0.5f) * 2f);
                byte a = (byte)Mathf.RoundToInt(255f * fade * edge);
                pixels[y * width + x] = a > 0 ? new Color32(255, 255, 255, a) : clear;
            }
        }

        texture.SetPixels32(pixels);
        texture.Apply(false, false);
        return Sprite.Create(texture, new Rect(0f, 0f, width, height),
            new Vector2(0.5f, 0f), 100f);
    }

    /// <summary>A white diamond used for landmarks and the waypoint (tinted).</summary>
    private static Sprite CreatePinSprite()
    {
        const int size = 64;
        Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        texture.name = "MapPin";
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.filterMode = FilterMode.Bilinear;

        Color32 white = new Color32(255, 255, 255, 255);
        Color32 clear = new Color32(0, 0, 0, 0);
        Color32[] pixels = new Color32[size * size];

        float center = (size - 1) * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = Mathf.Abs(x - center);
                float dy = Mathf.Abs(y - center);
                float diamond = dx + dy;
                float alpha = Mathf.Clamp01(25f - diamond);
                pixels[y * size + x] = alpha > 0f
                    ? new Color32(white.r, white.g, white.b,
                        (byte)Mathf.RoundToInt(255f * alpha))
                    : clear;
            }
        }

        texture.SetPixels32(pixels);
        texture.Apply(false, false);
        return Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
    }
}
