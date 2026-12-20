using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// The second section of the inventory: a 2D side-view plan of the level with
/// a marker that follows the player, labels for the landmarks (shop, castle)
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
    private static readonly Color LandmarkShopColor = new Color(1f, 0.82f, 0.4f, 1f);
    private static readonly Color LandmarkHouseColor = new Color(0.55f, 0.9f, 0.72f, 1f);
    private static readonly Color LandmarkCastleColor = new Color(0.6f, 0.78f, 1f, 1f);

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
        public string label;
        public Color color;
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
    private readonly List<RectTransform> landmarkIcons = new List<RectTransform>();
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

        PlayerMap[] maps = Object.FindObjectsByType<PlayerMap>(FindObjectsInactive.Include, FindObjectsSortMode.None);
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
        if (!beaconOwned) hasWaypoint = false;
        RefreshMarker();
        RefreshWaypoint(true);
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
        RuntimeUI.AddImage(frame, FrameColor, true);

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
        line.sizeDelta = new Vector2(0f, 3f);
        Image lineImage = RuntimeUI.AddImage(line, new Color(WaypointColor.r, WaypointColor.g,
            WaypointColor.b, 0.55f));
        lineImage.raycastTarget = false;
        waypointLine = line;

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

    private void BuildLandmarkLabels()
    {
        for (int i = 0; i < landmarks.Count; i++)
        {
            Landmark landmark = landmarks[i];
            Vector2 normalized = Normalize(landmark.world);

            RectTransform icon = RuntimeUI.Rect(mapRect, "Landmark_" + landmark.label);
            icon.anchorMin = normalized;
            icon.anchorMax = normalized;
            icon.pivot = new Vector2(0.5f, 0.5f);
            icon.anchoredPosition = Vector2.zero;
            icon.sizeDelta = new Vector2(26f, 26f);
            Image iconImage = RuntimeUI.AddImage(icon, landmark.color);
            iconImage.sprite = pinSprite != null ? pinSprite : CreatePinSprite();
            iconImage.raycastTarget = false;
            landmarkIcons.Add(icon);

            RectTransform label = RuntimeUI.Rect(mapRect, "LandmarkLabel_" + landmark.label);
            label.anchorMin = normalized;
            label.anchorMax = normalized;
            label.pivot = new Vector2(0f, 0.5f);
            label.anchoredPosition = new Vector2(17f, 0f);
            label.sizeDelta = new Vector2(260f, 32f);
            TextMeshProUGUI text = RuntimeUI.AddText(label, landmark.label, 23f,
                TextAlignmentOptions.MidlineLeft, new Color(0.92f, 0.9f, 0.97f, 0.95f));
            text.raycastTarget = false;
        }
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
        inventoryTabImage = inventoryRect.GetComponent<Image>();
        inventoryTab.onClick.AddListener(() => { if (inventory != null) inventory.ShowSection(0); });

        RectTransform mapRectTab = RuntimeUI.Rect(bar, "MapTab");
        RuntimeUI.Place(mapRectTab, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(280f, 0f), new Vector2(260f, 64f));
        mapTab = RuntimeUI.AddButton(mapRectTab, Localization.T("Карта"), 34f,
            TabButtonColor, out _);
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
        waypointLine.gameObject.SetActive(show);
        RefreshWorldWaypoint(show);

        if (!show)
        {
            if (hintText != null && (forceHint || lastShownDistance != -1))
            {
                hintText.text = DefaultHint();
                lastShownDistance = -1;
            }
            return;
        }

        waypoint.anchorMin = waypointNormalized;
        waypoint.anchorMax = waypointNormalized;
        waypoint.anchoredPosition = Vector2.zero;

        // A gentle pulse makes the target easy to find at a glance.
        float pulse = 1f + 0.08f * Mathf.Sin(Time.unscaledTime * 5f);
        waypoint.localScale = new Vector3(pulse, pulse, 1f);

        Vector2 min = Normalize(player.position);
        Vector2 size = mapRect.rect.size;
        Vector3 from = new Vector3(min.x * size.x, min.y * size.y, 0f);
        Vector3 to = new Vector3(waypointNormalized.x * size.x, waypointNormalized.y * size.y, 0f);
        Vector3 delta = to - from;

        waypointLine.anchorMin = Vector2.zero;
        waypointLine.anchorMax = Vector2.zero;
        waypointLine.pivot = new Vector2(0f, 0.5f);
        waypointLine.anchoredPosition = from;
        waypointLine.sizeDelta = new Vector2(delta.magnitude, 3f);
        waypointLine.localRotation = Quaternion.Euler(0f, 0f,
            Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg);

        Vector3 world = Denormalize(waypointNormalized);
        int distance = Mathf.Max(0, Mathf.RoundToInt(Vector3.Distance(
            new Vector3(player.position.x, player.position.y, 0f),
            new Vector3(world.x, world.y, 0f))));

        if (hintText != null && (forceHint || distance != lastShownDistance))
        {
            hintText.text = string.Format(Localization.T("До метки: {0} м · ПКМ — убрать"), distance);
            lastShownDistance = distance;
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
        AddLandmark("Building", Localization.T("Магазин"), LandmarkShopColor);
        AddLandmark("Building (1)", Localization.T("Дом"), LandmarkHouseColor);
        AddLandmark("Castle", Localization.T("Замок"), LandmarkCastleColor);
    }

    private void AddLandmark(string rootName, string label, Color color)
    {
        GameObject root = GameObject.Find(rootName);
        if (root == null) return;

        Vector3 center = root.transform.position;
        Bounds bounds = new Bounds(center, Vector3.zero);
        bool has = false;
        Collider[] colliders = root.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
        {
            if (!colliders[i].enabled) continue;
            if (!has) { bounds = colliders[i].bounds; has = true; }
            else bounds.Encapsulate(colliders[i].bounds);
        }
        if (has) center = bounds.center;
        else
        {
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            bounds.center = center;
            for (int i = 0; i < renderers.Length; i++)
            {
                if (!has) { bounds = renderers[i].bounds; has = true; }
                else bounds.Encapsulate(renderers[i].bounds);
            }
            if (has) center = bounds.center;
        }

        landmarks.Add(new Landmark { world = center, label = label, color = color });
    }

    // ------------------------------------------------------------- world map --

    private void BuildMapTexture()
    {
        List<Rect> rectangles = new List<Rect>(512);
        List<Rect> structures = new List<Rect>(64);
        Bounds bounds = new Bounds();
        bool hasBounds = false;

        Collider[] colliders = FindObjectsByType<Collider>(FindObjectsInactive.Exclude,
            FindObjectsSortMode.None);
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
