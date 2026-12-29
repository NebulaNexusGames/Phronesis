using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Love-only inventory. Tab opens the panel on the Weapons section.
/// Three quick slots are switched with Q or digits 1/2/3.
/// Cells and quick slots show the weapon's own 3D render from WeaponPreviewRig.
/// </summary>
[DisallowMultipleComponent]
public class PlayerInventory : MonoBehaviour
{
    [System.Serializable]
    public class SlotView
    {
        [SerializeField] private RawImage preview;
        [SerializeField] private Component label;
        [SerializeField] private Image frame;

        private bool roundedStyle;
        private Image runtimeSurface;
        private System.Type labelType;
        private System.Reflection.PropertyInfo labelTextProperty;

        public RawImage Preview => preview;
        public Image Frame => frame;

        private static readonly Color BorderColor = new Color(0.56f, 0.46f, 0.82f, 0.55f);
        private static readonly Color SelectedFallbackColor = new Color(0.96f, 0.35f, 0.94f, 1f);

        /// <summary>
        /// Applies the inventory card style without replacing authored frame art.
        /// The fallback dark-lava Surface is created only when no frame sprite
        /// exists; an authored frame is also the alpha mask for the preview.
        /// HP cells and the tactility HUD keep their gameplay style.
        /// </summary>
        public void ApplyRoundedStyle()
        {
            if (roundedStyle || frame == null) return;
            roundedStyle = true;

            RectTransform root = frame.rectTransform;
            // Scenes authored with Slot/SelectedSlot keep those sprites. The
            // rounded sprite is only a fallback for a scene without frame art.
            bool hasAuthoredFrame = frame.sprite != null;
            if (!hasAuthoredFrame) frame.sprite = RuntimeUI.RoundedRectSprite;
            frame.type = Image.Type.Simple;
            frame.color = Color.white;
            frame.material = null;
            frame.raycastTarget = true;

            // A child Surface is rendered over the parent's Image in uGUI. With
            // an authored frame it would hide the centre of Slot/SelectedSlot,
            // so only use that fallback surface when there is no frame art.
            if (hasAuthoredFrame) return;

            Transform existing = root.Find("Surface");
            RectTransform surfaceRect = existing as RectTransform;
            if (surfaceRect == null)
            {
                surfaceRect = RuntimeUI.Rect(root, "Surface");
                surfaceRect.SetAsFirstSibling();
            }
            RuntimeUI.Stretch(surfaceRect, 4f, 4f, 4f, 4f);
            Image surface = surfaceRect.GetComponent<Image>();
            if (surface == null) surface = RuntimeUI.AddImage(surfaceRect, Color.white);
            surface.sprite = RuntimeUI.RoundedRectSprite;
            surface.type = Image.Type.Simple;
            surface.color = new Color(0.045f, 0.05f, 0.10f, 0.88f);
            surface.raycastTarget = false;
            LavaLampMaterial.TryApplyBackground(surface);
            runtimeSurface = surface;
        }

        public void Set(string text, Sprite frameSprite, Color fallbackColor,
            Texture texture, Rect uv, bool hasRender, bool selected = false)
        {
            if (preview != null)
            {
                // RefreshSlots runs from Update while the HUD is visible. Avoid
                // dirtying the canvas when the same texture and selection are
                // already applied; this keeps UI work out of the gameplay frame.
                if (preview.enabled != hasRender) preview.enabled = hasRender;
                if (hasRender)
                {
                    if (preview.texture != texture) preview.texture = texture;
                    if (preview.uvRect != uv) preview.uvRect = uv;
                }
            }

            if (label != null)
            {
                // Item names are deliberately hidden on icons. Resolve the
                // reflection fallback once per component type instead of doing
                // it for every cell on every Update.
                if (label is Text textLabel)
                {
                    if (!string.IsNullOrEmpty(textLabel.text)) textLabel.text = string.Empty;
                }
                else if (label is TMPro.TMP_Text tmpLabel)
                {
                    if (!string.IsNullOrEmpty(tmpLabel.text)) tmpLabel.text = string.Empty;
                }
                else
                {
                    if (labelType != label.GetType())
                    {
                        labelType = label.GetType();
                        labelTextProperty = labelType.GetProperty("text");
                    }
                    if (labelTextProperty != null && labelTextProperty.CanRead && labelTextProperty.CanWrite)
                    {
                        object value = labelTextProperty.GetValue(label, null);
                        if (value is string labelText && !string.IsNullOrEmpty(labelText))
                            labelTextProperty.SetValue(label, string.Empty, null);
                    }
                }
            }

            if (frame != null)
            {
                // Authored slot art always wins over the runtime fallback. In
                // particular, selected slots use SelectedSlot.png rather than
                // a tinted rounded rectangle.
                if (frameSprite != null)
                {
                    if (frame.sprite != frameSprite) frame.sprite = frameSprite;
                    if (frame.type != Image.Type.Simple) frame.type = Image.Type.Simple;
                    if (frame.material != null) frame.material = null;
                    if (frame.color != Color.white) frame.color = Color.white;
                    // If this view started without art and acquired a fallback
                    // Surface, do not let that child cover the authored frame.
                    if (runtimeSurface != null && runtimeSurface.gameObject.activeSelf)
                        runtimeSurface.gameObject.SetActive(false);
                }
                else if (roundedStyle)
                {
                    // Fallback only for scenes that have no authored frame.
                    if (frame.sprite != RuntimeUI.RoundedRectSprite)
                        frame.sprite = RuntimeUI.RoundedRectSprite;
                    if (runtimeSurface != null && !runtimeSurface.gameObject.activeSelf)
                        runtimeSurface.gameObject.SetActive(true);
                    if (selected)
                    {
                        Material pink = LavaLampMaterial.PinkBlue;
                        if (pink == null)
                        {
                            if (frame.material != null || frame.color != SelectedFallbackColor)
                            {
                                frame.material = null;
                                frame.color = SelectedFallbackColor;
                            }
                        }
                        else if (frame.material != pink || frame.color != Color.white)
                        {
                            frame.color = Color.white;
                            LavaLampMaterial.TryApplyPinkBlue(frame);
                        }
                    }
                    else if (frame.material != null || frame.color != BorderColor)
                    {
                        frame.material = null;
                        frame.color = BorderColor;
                    }
                }
                else if (frame.color != fallbackColor)
                {
                    frame.color = fallbackColor;
                }
            }

            // Mask after selecting the frame sprite. No anchor, pivot, position,
            // or size is written here: the preview keeps its authored size.
            if (preview != null && frame != null)
                WeaponPreviewRig.ClipToFrame(preview, frame);
        }
    }

    [Header("References")]
    [SerializeField] private PlayerCombat combat;
    [SerializeField] private MergeController merge;

    [Header("UI")]
    [SerializeField] private GameObject inventoryPanel;
    [SerializeField] private GameObject weaponsSection;
    [SerializeField] private GameObject hudQuickSlotsRoot;
    [SerializeField] private Sprite slotFrame;
    [SerializeField] private Sprite selectedSlotFrame;
    [SerializeField] private Button[] sectionButtons = System.Array.Empty<Button>();
    [SerializeField] private SlotView[] cells = System.Array.Empty<SlotView>();
    [SerializeField] private SlotView[] quickSlots = System.Array.Empty<SlotView>();
    [SerializeField] private SlotView[] inventoryQuickSlots = System.Array.Empty<SlotView>();

    [Header("3D preview")]
    [SerializeField] private WeaponPreviewRig previewRig;

    [Header("Contents")]
    [SerializeField] private WeaponDefinition[] startingWeapons = System.Array.Empty<WeaponDefinition>();

    private WeaponDefinition[] slots = new WeaponDefinition[3];
    private readonly List<WeaponDefinition> ownedWeapons = new List<WeaponDefinition>();
    private int activeSlot;
    public bool IsOpen { get; private set; }

    /// <summary>The inventory belongs to the merged Love form only.</summary>
    private bool CanUseInventory => merge == null || merge.IsMerged;

    private readonly List<GameObject> hiddenUIRoots = new List<GameObject>();
    private readonly List<bool> hiddenUIStates = new List<bool>();
    private PlayerMap map;
    private int draggedCell = -1;
    private GameObject dragGhost;

    private static readonly Color EmptyColor = new Color(0.15f, 0.16f, 0.2f, 1f);
    private static readonly Color FilledColor = new Color(0.3f, 0.38f, 0.5f, 1f);
    private static readonly Color ActiveColor = new Color(0.95f, 0.72f, 0.2f, 1f);

    private void Awake()
    {
        DialogueTrigger.ResetApproaches();
        if (combat == null) combat = GetComponent<PlayerCombat>();
        if (merge == null) merge = FindAnyObjectByType<MergeController>();
        if (previewRig == null) previewRig = FindAnyObjectByType<WeaponPreviewRig>();
        if (inventoryPanel == null) inventoryPanel = GameObject.Find("InventoryPanel");
        if (weaponsSection == null) weaponsSection = GameObject.Find("WeaponsSection");
        if (hudQuickSlotsRoot == null) hudQuickSlotsRoot = ResolveHudQuickSlots();

        ownedWeapons.Clear();
        for (int i = 0; i < startingWeapons.Length; i++)
        {
            if (startingWeapons[i] != null && !ownedWeapons.Contains(startingWeapons[i]))
                ownedWeapons.Add(startingWeapons[i]);
        }

        for (int i = 0; i < slots.Length && i < ownedWeapons.Count; i++)
            slots[i] = ownedWeapons[i];

        ConfigureInventoryUI();
        ConfigureMap();

        if (weaponsSection != null) weaponsSection.SetActive(true);
        for (int i = 0; i < sectionButtons.Length; i++)
        {
            int captured = i;
            if (sectionButtons[i] != null)
                sectionButtons[i].onClick.AddListener(() => ShowSection(captured));
        }

        if (inventoryPanel != null) inventoryPanel.SetActive(false);
        RefreshSlots();
        EquipActive();
        UpdateHudQuickSlots();
    }

    private GameObject ResolveHudQuickSlots()
    {
        GameObject slotRoot = quickSlots != null && quickSlots.Length > 0 ? SlotRoot(quickSlots[0]) : null;
        while (slotRoot != null && slotRoot.name != "HUDQuickSlots")
        {
            Transform parent = slotRoot.transform.parent;
            slotRoot = parent != null ? parent.gameObject : null;
        }
        if (slotRoot != null) return slotRoot;
        return GameObject.Find("HUDQuickSlots");
    }

    private void Update()
    {
        bool scripted = DeathRunMode.Active ||
                        (MergeController.Instance != null && MergeController.Instance.AnyScripted());
        if (CheatMenu.IsOpen)
        {
            if (IsOpen) SetOpen(false);
            else UpdateHudQuickSlots();
            return;
        }
        if (DialogueUI.IsDialogueBlockingInput || !CanUseInventory || scripted)
        {
            if (IsOpen) SetOpen(false);
            else UpdateHudQuickSlots();
            return;
        }

        if (PlayerInput.InventoryTogglePressed())
            SetOpen(!IsOpen);

        int num = PlayerInput.QuickSlotNumberPressed();
        if (num == 1) SelectSlot(0);
        else if (num == 2) SelectSlot(1);
        else if (num == 3) SelectSlot(2);
        else if (PlayerInput.QuickSlotNextPressed()) SelectSlot((activeSlot + 1) % slots.Length);

        RefreshSlots();
        UpdateHudQuickSlots();
    }

    /// <summary>HUD quick slots exist only in the merged Love form.</summary>
    private void UpdateHudQuickSlots()
    {
        if (hudQuickSlotsRoot != null)
        {
            bool visible = !IsOpen && CanUseInventory;
            if (hudQuickSlotsRoot.activeSelf != visible)
                hudQuickSlotsRoot.SetActive(visible);
        }
    }

    private void SetOpen(bool open)
    {
        if (open && !CanUseInventory) return;
        if (open == IsOpen) return;

        IsOpen = open;
        if (open) HideOtherUI();
        else RestoreOtherUI();

        if (inventoryPanel != null) inventoryPanel.SetActive(open);
        if (open)
        {
            LoveShardCurrencyUI counter = FindAnyObjectByType<LoveShardCurrencyUI>();
            if (counter != null) counter.transform.SetAsLastSibling();
            ShowSection(0);
        }
        else CancelDrag();
        UpdateHudQuickSlots();
    }

    /// <summary>True while any inventory panel is open, without needing an instance.</summary>
    public static bool AnyOpen()
    {
        PlayerInventory inventory = FindAnyObjectByType<PlayerInventory>();
        return inventory != null && inventory.IsOpen;
    }

    /// <summary>Closes the panel without toggling it. Used by Escape handling.</summary>
    public void CloseInventory() => SetOpen(false);

    /// <summary>
    /// Closes any open inventory and returns true when one was open. The pause
    /// menu uses this so the first Escape only dismisses the inventory.
    /// </summary>
    public static bool CloseAnyOpen()
    {
        PlayerInventory inventory = FindAnyObjectByType<PlayerInventory>();
        if (inventory == null || !inventory.IsOpen) return false;
        inventory.SetOpen(false);
        return true;
    }

    /// <summary>While the inventory is open nothing else in the canvas is visible.</summary>
    private void HideOtherUI()
    {
        hiddenUIRoots.Clear();
        hiddenUIStates.Clear();
        if (inventoryPanel == null || inventoryPanel.transform.parent == null) return;

        Transform parent = inventoryPanel.transform.parent;
        for (int i = 0; i < parent.childCount; i++)
        {
            GameObject child = parent.GetChild(i).gameObject;
            if (child == inventoryPanel) continue;
            // The shard wallet is a HUD indicator that stays visible in the shop later.
            if (child.GetComponent<LoveShardCurrencyUI>() != null) continue;
            hiddenUIRoots.Add(child);
            hiddenUIStates.Add(child.activeSelf);
            child.SetActive(false);
        }
    }

    private void RestoreOtherUI()
    {
        for (int i = 0; i < hiddenUIRoots.Count; i++)
            if (hiddenUIRoots[i] != null) hiddenUIRoots[i].SetActive(hiddenUIStates[i]);
        hiddenUIRoots.Clear();
        hiddenUIStates.Clear();
    }

    /// <summary>Full-screen panel, drag sources on cells and drop targets on quick slots.</summary>
    private void ConfigureInventoryUI()
    {
        if (inventoryPanel != null)
        {
            RectTransform rect = inventoryPanel.GetComponent<RectTransform>();
            if (rect != null)
            {
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.offsetMin = Vector2.zero;
                rect.offsetMax = Vector2.zero;
                rect.pivot = new Vector2(0.5f, 0.5f);
            }

            // Rounded dark-lava backdrop matching the other windows.
            Image panelImage = inventoryPanel.GetComponent<Image>();
            if (panelImage != null)
            {
                RuntimeUI.ApplyRoundedPanel(panelImage);
                LavaLampMaterial.TryApplyBackground(panelImage);
            }
        }

        StyleInventorySlots(cells);
        StyleInventorySlots(quickSlots);
        StyleInventorySlots(inventoryQuickSlots);

        if (cells != null)
        {
            for (int i = 0; i < cells.Length; i++)
            {
                GameObject root = SlotRoot(cells[i]);
                if (root == null) continue;

                // Cells are equipped by dragging, not by the old click binding.
                Button button = root.GetComponent<Button>();
                if (button != null)
                {
                    button.onClick.RemoveAllListeners();
                    button.transition = Selectable.Transition.None;
                }

                InventoryDragSource source = root.GetComponent<InventoryDragSource>();
                if (source == null) source = root.AddComponent<InventoryDragSource>();
                source.Configure(this, i);
            }
        }

        AddDropTargets(quickSlots);
        AddDropTargets(inventoryQuickSlots);
        ConfigureWeaponTooltips();
    }

    /// <summary>
    /// Applies the rounded lava card look to the inventory cells and quick
    /// slots (both the inventory set and the HUD hotbar). Health HUD cells and
    /// the tactility bar stay in the gameplay HUD style.
    /// </summary>
    private static void StyleInventorySlots(SlotView[] views)
    {
        if (views == null) return;
        for (int i = 0; i < views.Length; i++)
        {
            SlotView view = views[i];
            if (view == null) continue;
            view.ApplyRoundedStyle();
            GameObject root = SlotRoot(view);
            Button button = root != null ? root.GetComponent<Button>() : null;
            if (button != null) button.transition = Selectable.Transition.None;
        }
    }

    /// <summary>Hover cards with name, description and spec stats for weapons.</summary>
    private void ConfigureWeaponTooltips()
    {
        if (inventoryPanel == null) return;
        RectTransform panelRect = inventoryPanel.GetComponent<RectTransform>();
        if (panelRect == null) return;

        WeaponTooltipUI tooltip = panelRect.GetComponentInChildren<WeaponTooltipUI>(true);
        if (tooltip == null)
            tooltip = WeaponTooltipUI.Create(this, panelRect);
        if (tooltip == null) return;

        HookWeaponTooltipHover(cells, false, tooltip);
        HookWeaponTooltipHover(inventoryQuickSlots, true, tooltip);
    }

    private void HookWeaponTooltipHover(SlotView[] views, bool isQuickSlot, WeaponTooltipUI tooltip)
    {
        if (views == null) return;
        for (int i = 0; i < views.Length; i++)
        {
            GameObject root = SlotRoot(views[i]);
            if (root == null) continue;

            InventoryWeaponHover hover = root.GetComponent<InventoryWeaponHover>();
            if (hover == null) hover = root.AddComponent<InventoryWeaponHover>();
            hover.Configure(this, tooltip, weaponsSection, i, isQuickSlot);
        }
    }

    /// <summary>Builds the "Инвентарь / Карта" tabs and the level plan.</summary>
    private void ConfigureMap()
    {
        if (inventoryPanel == null) return;

        map = GetComponent<PlayerMap>();
        if (map == null) map = gameObject.AddComponent<PlayerMap>();
        map.Build(this, inventoryPanel, weaponsSection);
    }

    private void AddDropTargets(SlotView[] views)
    {
        if (views == null) return;
        for (int i = 0; i < views.Length; i++)
        {
            GameObject root = SlotRoot(views[i]);
            if (root == null) continue;

            Image frame = root.GetComponent<Image>();
            if (frame != null) frame.raycastTarget = true;

            // Quick slots are clicked to equip them. Rebind at runtime so a
            // duplicated authored slot cannot keep a stale index.
            Button button = root.GetComponent<Button>();
            if (button != null)
            {
                int index = i;
                button.onClick.RemoveAllListeners();
                button.onClick.AddListener(() => SelectSlot(index));
            }

            InventoryDropSlot target = root.GetComponent<InventoryDropSlot>();
            if (target == null) target = root.AddComponent<InventoryDropSlot>();
            target.Configure(this, i);
        }
    }

    private static GameObject SlotRoot(SlotView view)
    {
        if (view == null) return null;
        if (view.Frame != null) return view.Frame.gameObject;
        if (view.Preview != null) return view.Preview.gameObject;
        return null;
    }

    public void BeginCellDrag(int cellIndex, PointerEventData eventData)
    {
        if (!IsOpen || cellIndex < 0 || cellIndex >= ownedWeapons.Count)
        {
            draggedCell = -1;
            return;
        }

        draggedCell = cellIndex;
        SlotView view = cells != null && cellIndex < cells.Length ? cells[cellIndex] : null;
        RawImage source = view != null ? view.Preview : null;
        RectTransform canvas = CanvasRect();
        if (source == null || source.texture == null || canvas == null) return;

        if (dragGhost != null) Destroy(dragGhost);
        GameObject ghost = new GameObject("InventoryDragGhost",
            typeof(RectTransform), typeof(CanvasRenderer), typeof(RawImage), typeof(CanvasGroup));
        ghost.transform.SetParent(canvas, false);

        RectTransform rect = ghost.GetComponent<RectTransform>();
        rect.sizeDelta = new Vector2(96f, 96f);

        RawImage image = ghost.GetComponent<RawImage>();
        image.texture = source.texture;
        image.uvRect = source.uvRect;
        image.raycastTarget = false;

        CanvasGroup group = ghost.GetComponent<CanvasGroup>();
        group.blocksRaycasts = false;
        group.interactable = false;

        dragGhost = ghost;
        MoveGhost(eventData);
    }

    public void DragCell(PointerEventData eventData)
    {
        MoveGhost(eventData);
    }

    public void EndCellDrag(PointerEventData eventData)
    {
        CancelDrag();
    }

    public void DropCellToSlot(int slotIndex, PointerEventData eventData)
    {
        if (!IsOpen || slotIndex < 0 || slotIndex >= slots.Length) return;

        InventoryDragSource source = eventData != null && eventData.pointerDrag != null
            ? eventData.pointerDrag.GetComponentInParent<InventoryDragSource>()
            : null;
        int cellIndex = source != null ? source.CellIndex : draggedCell;
        if (cellIndex < 0 || cellIndex >= ownedWeapons.Count) return;

        WeaponDefinition weapon = ownedWeapons[cellIndex];
        if (weapon == null) return;

        slots[slotIndex] = weapon;
        activeSlot = slotIndex;
        EquipActive();
        RefreshSlots();
        CancelDrag();
    }

    private void CancelDrag()
    {
        draggedCell = -1;
        if (dragGhost != null)
        {
            Destroy(dragGhost);
            dragGhost = null;
        }
    }

    private RectTransform CanvasRect()
    {
        Canvas canvas = inventoryPanel != null ? inventoryPanel.GetComponentInParent<Canvas>() : null;
        return canvas != null ? canvas.GetComponent<RectTransform>() : null;
    }

    private void MoveGhost(PointerEventData eventData)
    {
        if (dragGhost == null || eventData == null) return;
        RectTransform canvas = CanvasRect();
        RectTransform rect = dragGhost.GetComponent<RectTransform>();
        if (canvas == null || rect == null) return;

        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(
                canvas, eventData.position, eventData.pressEventCamera, out Vector2 local))
            rect.anchoredPosition = local;
    }

    /// <summary>0 is the item grid and quick slots, 1 is the world map.</summary>
    public void ShowSection(int index)
    {
        // The map tab only exists after the cartographer sells the map.
        if (index == 1 && !PlayerMap.MapOwned) index = 0;
        if (weaponsSection != null) weaponsSection.SetActive(index == 0);
        if (map != null) map.SetVisible(index == 1);
    }

    public void SelectSlot(int index)
    {
        if (index < 0 || index >= slots.Length || index == activeSlot) return;
        activeSlot = index;
        EquipActive();
    }

    private void EquipActive()
    {
        if (combat != null) combat.Equip(slots[activeSlot]);
    }

    public void AddWeapon(WeaponDefinition definition, int slot = -1)
    {
        if (definition == null) return;
        if (!ownedWeapons.Contains(definition)) ownedWeapons.Add(definition);

        int target = slot;
        if (target < 0 || target >= slots.Length)
        {
            target = -1;
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i] == null) { target = i; break; }
            }
        }

        // A pickup only fills an empty quick slot; it never silently replaces the equipped weapon.
        if (target >= 0 && slots[target] == null)
        {
            slots[target] = definition;
            if (target == activeSlot) EquipActive();
        }
        RefreshSlots();
    }

    /// <summary>Called by inventory cell Buttons in the editor to assign an owned weapon to a quick slot.</summary>
    public void AssignCellToActiveQuickSlot(int cellIndex)
    {
        if (cellIndex < 0 || cellIndex >= ownedWeapons.Count) return;
        WeaponDefinition weapon = ownedWeapons[cellIndex];
        if (weapon == null) return;
        slots[activeSlot] = weapon;
        EquipActive();
        RefreshSlots();
    }

    // ---- Save system access ----

    /// <summary>Everything the player owns, in inventory cell order.</summary>
    public IReadOnlyList<WeaponDefinition> OwnedWeapons => ownedWeapons;

    public int ActiveQuickSlot => activeSlot;

    public WeaponDefinition EquippedWeapon => slots[activeSlot];

    public WeaponDefinition QuickSlotWeapon(int index)
    {
        return index >= 0 && index < slots.Length ? slots[index] : null;
    }

    public void SelectWeapon(WeaponDefinition weapon)
    {
        if (weapon == null) return;
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i] != weapon) continue;
            SelectSlot(i);
            return;
        }
    }

    /// <summary>Replaces the whole inventory after a save was loaded.</summary>
    public void RestoreContent(IList<WeaponDefinition> owned, WeaponDefinition quick0,
        WeaponDefinition quick1, WeaponDefinition quick2, int active)
    {
        ownedWeapons.Clear();
        if (owned != null)
        {
            for (int i = 0; i < owned.Count; i++)
            {
                WeaponDefinition weapon = owned[i];
                if (weapon != null && !ownedWeapons.Contains(weapon)) ownedWeapons.Add(weapon);
            }
        }

        slots[0] = quick0;
        slots[1] = quick1;
        slots[2] = quick2;
        activeSlot = Mathf.Clamp(active, 0, slots.Length - 1);
        if (slots[activeSlot] == null)
        {
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i] == null) continue;
                activeSlot = i;
                break;
            }
        }

        RefreshSlots();
        EquipActive();
        UpdateHudQuickSlots();
    }

    public void RefreshSlots()
    {
        RefreshCells();
        RefreshQuickArray(quickSlots);
        RefreshQuickArray(inventoryQuickSlots);
    }

    private void RefreshCells()
    {
        if (cells == null) return;

        for (int i = 0; i < cells.Length; i++)
        {
            WeaponDefinition weapon = i < ownedWeapons.Count ? ownedWeapons[i] : null;
            int previewIndex = weapon != null && previewRig != null ? previewRig.FindIndex(weapon) : -1;
            Texture texture = previewIndex >= 0 && previewRig.HasModel(previewIndex)
                ? previewRig.TextureAt(previewIndex)
                : null;
            bool hasRender = texture != null;
            cells[i].Set(
                Localization.T(weapon != null ? weapon.weaponName : "Empty"),
                slotFrame,
                weapon != null ? FilledColor : EmptyColor,
                texture,
                hasRender ? previewRig.GetUVRect(previewIndex) : default(Rect),
                hasRender, false);
        }
    }

    private void RefreshQuickArray(SlotView[] views)
    {
        if (views == null) return;

        for (int i = 0; i < views.Length; i++)
        {
            WeaponDefinition weapon = i < slots.Length ? slots[i] : null;
            int previewIndex = weapon != null && previewRig != null ? previewRig.FindIndex(weapon) : -1;
            Texture texture = previewRig != null && previewIndex >= 0 && previewRig.HasModel(previewIndex)
                ? previewRig.TextureAt(previewIndex)
                : null;
            bool hasRender = texture != null;
            Rect uv = hasRender ? previewRig.GetUVRect(previewIndex) : default(Rect);
            // The active quick slot is always marked, even when it is empty:
            // the player still needs to see which slot the next pickup uses.
            bool selected = i == activeSlot;
            views[i].Set(
                Localization.T(weapon != null ? weapon.weaponName : "Empty"),
                selected && selectedSlotFrame != null ? selectedSlotFrame : slotFrame,
                selected ? ActiveColor : (weapon != null ? FilledColor : EmptyColor),
                texture, uv, hasRender, selected);
        }
    }
}
