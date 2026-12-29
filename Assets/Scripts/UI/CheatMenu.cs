using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Global cheat switches used by the developer menu. Mob scripts read these
/// flags every frame, so toggling them here takes effect immediately for every
/// mob in the scene without touching the authored prefabs.
/// </summary>
public static class CheatState
{
    public static bool MobsAiDisabled { get; private set; }
    public static bool MobsIgnorePlayer { get; private set; }

    public static void SetMobsAiDisabled(bool value) => MobsAiDisabled = value;
    public static void SetMobsIgnorePlayer(bool value) => MobsIgnorePlayer = value;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        MobsAiDisabled = false;
        MobsIgnorePlayer = false;
    }
}

/// <summary>
/// Developer menu. Put this component on its own Empty GameObject: the unlock
/// sequence and the teleport points are configured there, in the Inspector, so
/// they survive scene reloads together with the rest of the scene.
///
/// Unlock word is typed directly on the keyboard like a GTA cheat code, with no
/// text field. It is read by physical key position, so a Russian keyboard layout
/// works exactly like an English one. When unlocked, the tilde key (~) opens and
/// closes the panel.
///
/// The panel is generated at runtime:
///   * give any item from an icon list;
///   * type a number to give exactly that many Love shards;
///   * teleport to the authored points (safe placement, never inside a wall);
///   * kill every mob;
///   * toggle mob AI;
///   * toggle mob reaction to the player.
/// </summary>
[DisallowMultipleComponent]
public class CheatMenu : MonoBehaviour
{
    [System.Serializable]
    public class TeleportPoint
    {
        public string label = "Точка";

        [Tooltip("Объект в сцене. Имеет приоритет над position.")]
        public Transform target;

        [Tooltip("Запасная позиция на случай, если target пуст.")]
        public Vector3 position;
    }

    [Header("Код разработчика")]
    [Tooltip("Порядок клавиш для разблокировки. Регистр и раскладка клавиатуры не важны.")]
    [SerializeField] private string unlockSequence = "devmode";

    [Header("Телепорт")]
    [Tooltip("Точки, между которыми можно телепортироваться. Точки внутри зданий не нужны.")]
    [SerializeField] private TeleportPoint[] teleportPoints = System.Array.Empty<TeleportPoint>();

    [Header("Панель")]
    [SerializeField] private int canvasSortingOrder = 960;

    public static CheatMenu Instance { get; private set; }
    public static bool IsOpen => Instance != null && Instance.open;
    public static bool Unlocked => Instance != null && Instance.unlocked;

    /// <summary>
    /// Frame on which Escape closed this panel. The pause menu reads it so the
    /// same Escape does not immediately open the pause screen afterwards.
    /// </summary>
    public static int EscapeConsumedFrame { get; private set; } = -1;

    private const string DefaultUnlock = "devmode";
    private static readonly Collider[] OverlapBuffer = new Collider[96];

    // Shared palette with the Saves window and the pause settings.
    private static readonly Color ChildAccent = new Color(0.52f, 0.30f, 0.56f, 0.98f);
    private static readonly Color ChildButton = new Color(0.21f, 0.21f, 0.21f, 0.96f);
    private static readonly Color ChildRow = new Color(0f, 0f, 0f, 0.39f);
    private static readonly Color ChildText = new Color(0.95f, 0.96f, 1f, 1f);

#if ENABLE_INPUT_SYSTEM
    private static readonly Key[] LetterKeys =
    {
        Key.A, Key.B, Key.C, Key.D, Key.E, Key.F, Key.G, Key.H, Key.I, Key.J,
        Key.K, Key.L, Key.M, Key.N, Key.O, Key.P, Key.Q, Key.R, Key.S, Key.T,
        Key.U, Key.V, Key.W, Key.X, Key.Y, Key.Z
    };
#endif

    private string unlockCode;
    private bool unlocked;
    private bool open;
    private bool built;
    private bool itemBuilt;
    private bool itemPanelOpen;

    private GameObject root;
    private Canvas canvas;
    private RectTransform itemPanel;
    private TMP_Text aiLabel;
    private TMP_Text reactLabel;
    private TMP_InputField shardInput;

    private GameObject toastRoot;
    private Coroutine toastRoutine;

    private readonly StringBuilder typed = new StringBuilder(32);
    private bool previousInputBlocked;
    private bool previousCursorVisible;
    private CursorLockMode previousCursorLock;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        // The scene owns the real instance (an Empty with this component). This
        // fallback only helps scenes that do not have one yet.
        if (FindAnyObjectByType<CheatMenu>() != null) return;
        GameObject host = new GameObject("[CheatMenu]");
        host.AddComponent<CheatMenu>();
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        unlockCode = NormalizeSequence(string.IsNullOrEmpty(unlockSequence) ? DefaultUnlock : unlockSequence);
    }

    private void OnDestroy()
    {
        if (toastRoot != null) Destroy(toastRoot);
        if (root != null) Destroy(root);
        if (Instance == this) Instance = null;
    }

    private void Update()
    {
        // The replay UI owns playback input; never let live developer hotkeys
        // alter the simulated scene or open a second modal panel.
        if (ReplayManager.IsPlaying)
        {
            if (open) Close();
            return;
        }

        // The unlock code is polled before anything else: the player may type it
        // on the pause screen, and a modal (pause / photo mode) must not swallow
        // the letters. The panel itself is still only drawn during normal play.
        if (!unlocked)
        {
            PollUnlockSequence();
            if (!unlocked) return;
        }

        // Pause and photo mode own the screen; never draw the cheat panel over them.
        if (GameFlow.Paused || GameFlow.PhotoMode)
        {
            if (open) Close();
            return;
        }

        if (EscapePressed())
        {
            if (itemPanelOpen)
            {
                EscapeConsumedFrame = Time.frameCount;
                CloseItemPanel();
                return;
            }

            if (open)
            {
                EscapeConsumedFrame = Time.frameCount;
                Close();
            }
            return;
        }

        if (TildePressed())
        {
            if (open) Close();
            else Open();
        }
    }

    private static string NormalizeSequence(string sequence)
    {
        if (string.IsNullOrEmpty(sequence)) return null;

        StringBuilder clean = new StringBuilder(sequence.Length);
        for (int i = 0; i < sequence.Length; i++)
        {
            char c = sequence[i];
            if (char.IsLetter(c)) clean.Append(char.ToLowerInvariant(c));
        }
        return clean.Length > 0 ? clean.ToString() : null;
    }

    private void PollUnlockSequence()
    {
        if (string.IsNullOrEmpty(unlockCode)) return;

#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
        {
            // Physical keys: Key.D is the same key in every keyboard layout.
            for (int i = 0; i < LetterKeys.Length; i++)
            {
                if (keyboard[LetterKeys[i]].wasPressedThisFrame)
                    AppendUnlockLetter((char)('a' + i));
            }
            return;
        }
#endif

        bool sawLetter = false;
        for (int i = 0; i < 26; i++)
        {
            try
            {
                if (Input.GetKeyDown((KeyCode)((int)KeyCode.A + i)))
                {
                    AppendUnlockLetter((char)('a' + i));
                    sawLetter = true;
                }
            }
            catch (System.InvalidOperationException)
            {
                sawLetter = false;
                break;
            }
        }

        // Fallback for layouts/backends where the physical key code does not
        // arrive: read the characters the OS produced. Only used when the
        // key-code pass saw nothing, so no letter is appended twice.
        if (sawLetter) return;

        string buffer = Input.inputString;
        if (string.IsNullOrEmpty(buffer)) return;
        for (int i = 0; i < buffer.Length; i++)
        {
            char c = buffer[i];
            if (char.IsLetter(c)) AppendUnlockLetter(char.ToLowerInvariant(c));
        }
    }

    private void AppendUnlockLetter(char c)
    {
        if (string.IsNullOrEmpty(unlockCode)) return;

        c = ToPhysicalKey(c);

        typed.Append(c);
        int keep = Mathf.Max(8, unlockCode.Length * 3);
        if (typed.Length > keep) typed.Remove(0, typed.Length - keep);

        // Short and rare (only while a code is being typed), and the fastest way
        // to tell "keys are not reaching the game" from "the code is wrong".
        Debug.Log("[CheatMenu] typed: " + typed);

        if (typed.Length < unlockCode.Length) return;
        if (string.CompareOrdinal(typed.ToString(), typed.Length - unlockCode.Length,
                unlockCode, 0, unlockCode.Length) != 0) return;

        Unlock();
    }

    /// <summary>
    /// Maps a character produced by the OS layout to the key it was typed on.
    /// With a Russian layout the key that prints "в" is the physical D key, so
    /// the same "devmode" typed there reads "вумьщву" and would never match.
    /// </summary>
    private static char ToPhysicalKey(char c)
    {
        char lower = char.ToLowerInvariant(c);
        if (lower >= 'a' && lower <= 'z') return lower;

        const string cyrillic = "йцукенгшщзфывапролдячсмить";
        const string latin = "qwertyuiopasdfghjklzxcvbnm";

        int index = cyrillic.IndexOf(lower);
        return index >= 0 ? latin[index] : lower;
    }

    private void Unlock()
    {
        unlocked = true;
        typed.Clear();

        // Make unlocking noticeable: a chime plus a banner on screen.
        GameSfx.Play("UIHover", 0.65f);
        GameSfx.Play("ShopBell", 0.55f);
        ShowToast("РЕЖИМ РАЗРАБОТЧИКА АКТИВИРОВАН  •  Нажмите ~");
        Debug.Log("[CheatMenu] Developer mode unlocked. Press ~ to open.");
    }

    private void Open()
    {
        if (open) return;
        open = true;

        BuildOnce();
        if (root == null) return;

        previousInputBlocked = GameFlow.InputBlockedWithoutTransition;
        GameFlow.InputBlocked = true;

        previousCursorVisible = Cursor.visible;
        previousCursorLock = Cursor.lockState;
        Cursor.visible = true;
        Cursor.lockState = CursorLockMode.None;

        root.SetActive(true);
        RefreshToggleLabels();
    }

    private void Close()
    {
        if (!open) return;
        open = false;
        CloseItemPanel();
        if (root != null) root.SetActive(false);

        // A pause/photo mode or a dialogue owns the input now; do not clear its gate.
        if (!GameFlow.Paused && !GameFlow.PhotoMode)
            GameFlow.InputBlocked = previousInputBlocked;

        if (!GameFlow.Paused && !GameFlow.PhotoMode)
        {
            Cursor.visible = previousCursorVisible;
            Cursor.lockState = previousCursorLock;
        }
    }

    /// <summary>Called by the pause menu if it ever opens while this panel is visible.</summary>
    public static void CloseIfOpen()
    {
        if (Instance != null) Instance.Close();
    }

    private static bool TildePressed()
    {
#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null)
            return Keyboard.current[Key.Backquote].wasPressedThisFrame;
#endif
        try { return Input.GetKeyDown(KeyCode.BackQuote); }
        catch (System.InvalidOperationException) { return false; }
    }

    private static bool EscapePressed()
    {
#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null)
            return Keyboard.current.escapeKey.wasPressedThisFrame;
#endif
        try { return Input.GetKeyDown(KeyCode.Escape); }
        catch (System.InvalidOperationException) { return false; }
    }

    // ---------------------------------------------------------------- UI ----

    private void BuildOnce()
    {
        if (built) return;
        built = true;

        root = RuntimeUI.CreateCanvas("[CheatMenu]", canvasSortingOrder);
        canvas = root.GetComponent<Canvas>();

        // Same window as Saves and Settings: opaque dark panel, left-aligned
        // display-font title, translucent black rows and neutral buttons.
        RectTransform panel = RuntimeUI.Rect(root.transform, "Panel");
        RuntimeUI.Place(panel, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1500f, 1000f));
        RuntimeUI.AddLavaPanel(panel, new Color(0.05f, 0.06f, 0.11f, 0.97f), true);

        RectTransform titleRect = RuntimeUI.Rect(panel, "Title");
        RuntimeUI.Place(titleRect, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(40f, -24f), new Vector2(1300f, 88f));
        RuntimeUI.AddText(titleRect, "ЧИТ-МЕНЮ  •  " + (unlockCode ?? "—"), 58f,
            TextAlignmentOptions.Left, new Color(1f, 0f, 1f, 1f));

        RectTransform hintRect = RuntimeUI.Rect(panel, "Hint");
        RuntimeUI.Place(hintRect, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0f, 20f), new Vector2(-80f, 40f));
        RuntimeUI.AddText(hintRect, "~ или Esc — закрыть", 28f,
            TextAlignmentOptions.Center, new Color(0.84f, 0.86f, 0.9f, 0.9f));

        BuildItemColumn(panel);
        BuildActionColumn(panel);
        BuildTeleportColumn(panel);
    }

    private void BuildItemColumn(RectTransform panel)
    {
        RectTransform column = RuntimeUI.Rect(panel, "Items");
        RuntimeUI.Place(column, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(44f, -124f), new Vector2(430f, 800f));

        AddSectionTitle(column, "Предметы", 0f);
        AddButtonFull(column, "Выдать предмет", -70f, ChildAccent, OpenItemPanel, "inventory");

        AddSectionTitle(column, "Валюта", -172f);

        RectTransform inputRect = RuntimeUI.Rect(column, "ShardInput");
        RuntimeUI.Place(inputRect, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, -236f), new Vector2(236f, 64f));
        shardInput = RuntimeUI.AddInputField(inputRect, "Сколько?", 7, out var inputText, out var placeholderText);
        if (inputText != null) inputText.fontSize = 24f;
        if (placeholderText != null) placeholderText.fontSize = 22f;
        shardInput.onSubmit.AddListener(_ => GiveShardsFromInput());

        RectTransform giveRect = RuntimeUI.Rect(column, "GiveShards");
        RuntimeUI.Place(giveRect, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(250f, -236f), new Vector2(180f, 64f));
        Button give = RuntimeUI.AddButton(giveRect, "Выдать", 28f, ChildAccent, out _);
        MenuButtonHover.Ensure(give, "check");
        give.onClick.AddListener(GiveShardsFromInput);
        give.onClick.AddListener(() => GameSfx.Play("UIClick", 0.4f, 0.02f));

        AddInfo(column, "Введите число и нажмите «Выдать».", -316f);
    }

    private void BuildActionColumn(RectTransform panel)
    {
        RectTransform column = RuntimeUI.Rect(panel, "Actions");
        RuntimeUI.Place(column, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0f, -124f), new Vector2(430f, 800f));

        AddSectionTitle(column, "Мобы", 0f);
        float y = -70f;

        AddButtonFull(column, "Убить всех мобов", y, new Color(0.62f, 0.14f, 0.20f, 1f), KillAllMobs, "cross");
        y -= 74f;

        aiLabel = AddToggle(column, y, "ИИ мобов", () =>
        {
            CheatState.SetMobsAiDisabled(!CheatState.MobsAiDisabled);
            RefreshToggleLabels();
        });
        y -= 68f;

        reactLabel = AddToggle(column, y, "Реакция на игрока", () =>
        {
            CheatState.SetMobsIgnorePlayer(!CheatState.MobsIgnorePlayer);
            RefreshToggleLabels();
        });
    }

    private void BuildTeleportColumn(RectTransform panel)
    {
        RectTransform column = RuntimeUI.Rect(panel, "Teleports");
        RuntimeUI.Place(column, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f),
            new Vector2(-44f, -124f), new Vector2(430f, 800f));

        AddSectionTitle(column, "Телепорт", 0f);
        float y = -70f;

        if (teleportPoints != null && teleportPoints.Length > 0)
        {
            for (int i = 0; i < teleportPoints.Length; i++)
            {
                TeleportPoint point = teleportPoints[i];
                if (point == null) continue;
                TeleportPoint captured = point;
                string label = string.IsNullOrEmpty(point.label) ? "Точка" : point.label;
                AddButton(column, label, y, () => TeleportTo(captured), "chevron_right");
                y -= 68f;
            }
            return;
        }

        // Sensible outdoor defaults if the array was cleared in the Inspector.
        AddNamedTeleport(column, "Арена лягушек", "CrystalFrog", ref y);
        AddNamedTeleport(column, "Мать лягушек", "CrystalFrogMother", ref y);
        AddNamedTeleport(column, "Город", "Сity", ref y);
        AddButton(column, "Старт", y, () => TeleportToAnchor(new Vector3(-144.4f, 235.8f, 0f)),
            "chevron_right");
    }

    private static void AddNamedTeleport(RectTransform column, string label, string objectName, ref float y)
    {
        GameObject target = GameObject.Find(objectName);
        if (target == null) return;
        Vector3 position = target.transform.position;
        AddButton(column, label, y, () => TeleportToAnchor(position), "chevron_right");
        y -= 54f;
    }

    private static string DisplayName(WeaponDefinition weapon)
    {
        if (weapon == null) return "?";
        string name = weapon.weaponName;
        return string.IsNullOrEmpty(name) ? weapon.name : name;
    }

    private static void AddSectionTitle(RectTransform column, string text, float y)
    {
        RectTransform rect = RuntimeUI.Rect(column, "Section");
        RuntimeUI.Place(rect, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0f, y), new Vector2(0f, 50f));
        RuntimeUI.AddText(rect, text, 42f, TextAlignmentOptions.Left,
            new Color(1f, 0f, 1f, 1f));
    }

    private static void AddInfo(RectTransform column, string text, float y)
    {
        RectTransform rect = RuntimeUI.Rect(column, "Info");
        RuntimeUI.Place(rect, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0f, y), new Vector2(0f, 40f));
        RuntimeUI.AddText(rect, text, 24f, TextAlignmentOptions.Left,
            new Color(0.84f, 0.86f, 0.9f, 0.72f));
    }

    private static Button AddButton(RectTransform column, string label, float y,
        UnityEngine.Events.UnityAction action, string iconName = null)
    {
        RectTransform rect = RuntimeUI.Rect(column, "Button");
        RuntimeUI.Place(rect, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0f, y), new Vector2(0f, 60f));
        Button button = RuntimeUI.AddButton(rect, label, 28f, ChildButton, out _);
        MenuButtonHover.Ensure(button, iconName);
        button.onClick.AddListener(action);
        button.onClick.AddListener(() => GameSfx.Play("UIClick", 0.4f, 0.02f));
        return button;
    }

    private static RectTransform AddButtonFull(RectTransform column, string label, float y,
        Color color, UnityEngine.Events.UnityAction action, string iconName = null)
    {
        RectTransform rect = RuntimeUI.Rect(column, "Button");
        RuntimeUI.Place(rect, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0f, y), new Vector2(0f, 64f));
        Button button = RuntimeUI.AddButton(rect, label, 30f, color, out _);
        MenuButtonHover.Ensure(button, iconName);
        button.onClick.AddListener(action);
        button.onClick.AddListener(() => GameSfx.Play("UIClick", 0.4f, 0.02f));
        return rect;
    }

    private static TMP_Text AddToggle(RectTransform column, float y, string label,
        UnityEngine.Events.UnityAction action)
    {
        RectTransform rect = RuntimeUI.Rect(column, "Toggle");
        RuntimeUI.Place(rect, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0f, y), new Vector2(0f, 64f));
        Button button = RuntimeUI.AddButton(rect, label, 30f, ChildButton, out TextMeshProUGUI text);
        MenuButtonHover.Ensure(button);
        button.onClick.AddListener(action);
        button.onClick.AddListener(() => GameSfx.Play("UIClick", 0.4f, 0.02f));
        return text;
    }

    private void RefreshToggleLabels()
    {
        if (aiLabel != null)
            aiLabel.text = "ИИ мобов: " + (CheatState.MobsAiDisabled ? "ВЫКЛ" : "ВКЛ");
        if (reactLabel != null)
            reactLabel.text = "Реакция на игрока: " + (CheatState.MobsIgnorePlayer ? "ВЫКЛ" : "ВКЛ");
    }

    // ------------------------------------------------------- item picker ----

    private void BuildItemPanel()
    {
        if (itemBuilt) return;
        itemBuilt = true;

        itemPanel = RuntimeUI.Rect(root.transform, "ItemPanel");
        RuntimeUI.Place(itemPanel, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1300f, 820f));
        RuntimeUI.AddLavaPanel(itemPanel, new Color(0.05f, 0.06f, 0.11f, 0.97f), true);

        RectTransform closeRect = RuntimeUI.Rect(itemPanel, "Close");
        RuntimeUI.Place(closeRect, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(24f, -20f), new Vector2(96f, 96f));
        Button close = RuntimeUI.AddButton(closeRect, string.Empty, 34f, ChildButton, out _);
        MenuButtonHover.Ensure(close, "back", true, 64f);
        close.onClick.AddListener(CloseItemPanel);
        close.onClick.AddListener(() => GameSfx.Play("UIClick", 0.4f, 0.02f));

        RectTransform titleRect = RuntimeUI.Rect(itemPanel, "Title");
        RuntimeUI.Place(titleRect, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(148f, -22f), new Vector2(900f, 74f));
        RuntimeUI.AddText(titleRect, "Выдать предмет", 58f,
            TextAlignmentOptions.Left, new Color(1f, 0f, 1f, 1f));

        WeaponDefinition[] weapons = CollectWeapons();
        WeaponPreviewRig rig = FindAnyObjectByType<WeaponPreviewRig>(FindObjectsInactive.Include);

        for (int i = 0; i < weapons.Length; i++)
        {
            WeaponDefinition weapon = weapons[i];
            int column = i % 2;
            int row = i / 2;

            RectTransform cell = RuntimeUI.Rect(itemPanel, "Item_" + DisplayName(weapon));
            RuntimeUI.Place(cell, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(36f + column * 630f, -108f - row * 236f), new Vector2(600f, 210f));
            RuntimeUI.AddRoundedPanel(cell, ChildRow, true);

            RectTransform iconRect = RuntimeUI.Rect(cell, "Icon");
            RuntimeUI.Place(iconRect, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(18f, -20f), new Vector2(170f, 170f));
            RuntimeUI.AddRoundedPanel(iconRect, new Color(0.02f, 0.03f, 0.06f, 0.55f), false);

            RectTransform rawRect = RuntimeUI.Rect(iconRect, "Preview");
            RuntimeUI.Stretch(rawRect, 6f, 6f, 6f, 6f);
            RawImage raw = RuntimeUI.AddRawImage(rawRect, Color.white);
            if (rig != null) rig.Apply(raw, weapon);
            else raw.enabled = false;

            RectTransform nameRect = RuntimeUI.Rect(cell, "Name");
            RuntimeUI.Place(nameRect, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(206f, -24f), new Vector2(370f, 50f));
            RuntimeUI.AddText(nameRect, DisplayName(weapon), 36f,
                TextAlignmentOptions.Left, ChildText);

            RectTransform giveRect = RuntimeUI.Rect(cell, "Give");
            RuntimeUI.Place(giveRect, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(206f, -92f), new Vector2(220f, 62f));
            Button give = RuntimeUI.AddButton(giveRect, "Выдать", 28f, ChildAccent, out _);
            MenuButtonHover.Ensure(give, "check");
            WeaponDefinition captured = weapon;
            give.onClick.AddListener(() => GiveWeapon(captured));
            give.onClick.AddListener(() => GameSfx.Play("UIClick", 0.4f, 0.02f));
        }

        if (weapons.Length == 0)
        {
            RectTransform empty = RuntimeUI.Rect(itemPanel, "Empty");
            RuntimeUI.Place(empty, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(700f, 60f));
            RuntimeUI.AddText(empty, "Предметы не загружены", 30f,
                TextAlignmentOptions.Center, new Color(0.84f, 0.86f, 0.9f, 0.8f));
        }

        itemPanel.gameObject.SetActive(false);
    }

    private void OpenItemPanel()
    {
        if (!built) BuildOnce();
        if (!itemBuilt) BuildItemPanel();
        if (itemPanel == null) return;
        itemPanelOpen = true;
        itemPanel.gameObject.SetActive(true);

        // The picker is built while its panel may still be inactive. Install the
        // mask after activation without changing any preview RectTransform.
        RawImage[] previews = itemPanel.GetComponentsInChildren<RawImage>(true);
        for (int i = 0; i < previews.Length; i++)
            if (previews[i] != null) WeaponPreviewRig.ClipToFrame(previews[i]);
    }

    private void CloseItemPanel()
    {
        itemPanelOpen = false;
        if (itemPanel != null) itemPanel.gameObject.SetActive(false);
    }

    private static WeaponDefinition[] CollectWeapons()
    {
        WeaponDefinition[] all = Resources.FindObjectsOfTypeAll<WeaponDefinition>();
        List<WeaponDefinition> unique = new List<WeaponDefinition>(all.Length);
        for (int i = 0; i < all.Length; i++)
        {
            WeaponDefinition weapon = all[i];
            if (weapon == null || unique.Contains(weapon)) continue;
            unique.Add(weapon);
        }
        unique.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        return unique.ToArray();
    }

    // ------------------------------------------------------------ actions ----

    private void GiveShardsFromInput()
    {
        if (shardInput == null) return;

        if (!int.TryParse(shardInput.text, out int amount) || amount <= 0)
        {
            GameSfx.Play("UIError", 0.6f);
            ShowToast("Введите положительное число");
            return;
        }

        amount = Mathf.Clamp(amount, 1, 9999999);
        LoveShardCurrency.Add(amount);
        shardInput.text = string.Empty;
        GameSfx.Play("PickupShard", 0.6f);
        ShowToast("Выдано осколков: " + amount);
    }

    private void GiveWeapon(WeaponDefinition weapon)
    {
        if (weapon == null) return;

        PlayerInventory inventory = FindAnyObjectByType<PlayerInventory>();
        if (inventory == null)
        {
            ShowToast("Инвентарь не найден");
            return;
        }

        inventory.AddWeapon(weapon);
        GameSfx.Play("PickupWeapon", 0.55f);
        ShowToast("Выдан предмет: " + DisplayName(weapon));
    }

    private static void KillAllMobs()
    {
        MobHealth[] mobs = FindObjectsByType<MobHealth>(FindObjectsInactive.Exclude);
        for (int i = 0; i < mobs.Length; i++)
        {
            if (mobs[i] == null || mobs[i].IsDead) continue;
            mobs[i].TakeDamage(999999, "MobHit");
        }
    }

    private void TeleportTo(TeleportPoint point)
    {
        if (point == null) return;
        Vector3 anchor = point.target != null ? point.target.position : point.position;
        TeleportToAnchor(anchor);
    }

    private static void TeleportToAnchor(Vector3 anchor)
    {
        MergeController merge = MergeController.Instance;
        CharacterBody primary = null;
        if (merge != null)
            primary = merge.IsMerged ? merge.Love : merge.Blu;
        if (primary == null) primary = FindAnyObjectByType<CharacterBody>();
        if (primary == null) return;

        if (!TryFindSafeRoot(anchor, primary, out Vector3 safe))
        {
            if (CheatMenu.Instance != null)
                CheatMenu.Instance.WarnNoSafePoint();
            return;
        }

        if (merge == null || merge.IsMerged || merge.Rose == null)
        {
            primary.Teleport(safe);
            return;
        }

        // Split form: find a second free spot beside the first one.
        Vector3 roseSpot;
        if (!TryFindSafeRoot(safe + Vector3.right * 1.8f, merge.Rose, out roseSpot))
            roseSpot = safe + Vector3.right * 1.8f;

        merge.Blu.Teleport(safe);
        merge.Rose.Teleport(roseSpot);
    }

    private void WarnNoSafePoint()
    {
        GameSfx.Play("UIError", 0.6f);
        ShowToast("Рядом с точкой нет безопасного места");
    }

    /// <summary>
    /// Finds a placement for <paramref name="body"/> near <paramref name="anchor"/>
    /// that does not overlap walls, floors or mobs. If the marker is behind a wall
    /// or below the player, the old code dropped the body straight onto the floor
    /// point and the crush check killed it; this searches for a free spot instead.
    /// </summary>
    private static bool TryFindSafeRoot(Vector3 anchor, CharacterBody body, out Vector3 root)
    {
        root = anchor;
        if (body == null) return false;

        if (!TryGetBodyVolume(body, out Vector3 size, out Vector3 offset)) return false;
        Vector3 extents = new Vector3(
            Mathf.Max(0.2f, size.x * 0.5f - 0.05f),
            Mathf.Max(0.2f, size.y * 0.5f - 0.05f),
            Mathf.Max(0.2f, size.z * 0.5f - 0.05f));

        // Search outwardly in rings: the marker itself is tried first, so a good
        // point is used exactly. When the marker is buried in a roof, a wall or a
        // solid prop, the rings walk out of it and land on the nearest free ground
        // instead of dropping the body inside geometry (which the crush check
        // killed the player for).
        const float step = 1.1f;
        const float maxRadius = 14f;

        for (float radius = 0f; radius <= maxRadius; radius += step)
        {
            int count = radius < 0.01f ? 1 : Mathf.Max(8, Mathf.RoundToInt(radius * 5f));
            for (int i = 0; i < count; i++)
            {
                float angle = i * Mathf.PI * 2f / count;
                Vector3 flat = new Vector3(
                    anchor.x + Mathf.Cos(angle) * radius,
                    0f,
                    anchor.z + Mathf.Sin(angle) * radius);

                if (TryPlaceOnFloor(flat, anchor.y, extents, offset, body, out root)) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Drops a body on the ground below one horizontal position. Two heights are
    /// tried: the marker's own height and a high sweep, so a spot under an arch
    /// prefers the floor beneath it while a marker stuck on a roof resolves to the
    /// nearest lower ground.
    /// </summary>
    private static bool TryPlaceOnFloor(Vector3 flat, float anchorY, Vector3 extents, Vector3 offset,
        CharacterBody body, out Vector3 root)
    {
        root = flat;

        Vector3 floor;
        if (!TryFindFloorAt(flat, anchorY, out floor)) return false;

        // The root sits above the collider bottom; keep a small gap to the floor.
        float rootY = floor.y + 0.06f + extents.y - offset.y;
        Vector3 center = new Vector3(flat.x, rootY + offset.y, flat.z);
        if (IsFree(center, extents, body))
        {
            root = new Vector3(flat.x, rootY, flat.z);
            return true;
        }

        // Something low occupies the ground (a crate, a step, a ledge): stand on it.
        for (float lift = 0.35f; lift <= 3.2f; lift += 0.35f)
        {
            Vector3 lifted = new Vector3(flat.x, rootY + lift, flat.z);
            Vector3 liftedCenter = new Vector3(flat.x, lifted.y + offset.y, flat.z);
            if (!IsFree(liftedCenter, extents, body)) continue;
            if (!HasGround(lifted, offset.y - extents.y)) continue;
            root = lifted;
            return true;
        }

        return false;
    }

    private static bool TryFindFloorAt(Vector3 flat, float anchorY, out Vector3 floor)
    {
        floor = flat;

        // Straight under the marker first: this is what the authored point means.
        if (TryFindFloorCast(new Vector3(flat.x, anchorY + 2.5f, flat.z), 18f, out floor)) return true;

        // The marker may be inside a roof or a solid block; sweep from higher up.
        return TryFindFloorCast(new Vector3(flat.x, anchorY + 34f, flat.z), 96f, out floor);
    }

    private static bool TryGetBodyVolume(CharacterBody body, out Vector3 size, out Vector3 offset)
    {
        size = Vector3.zero;
        offset = Vector3.zero;

        Collider active = body.ActiveCollider;
        if (active != null && active.enabled && active.bounds.size.sqrMagnitude > 0.04f)
        {
            size = active.bounds.size;
            offset = active.bounds.center - body.transform.position;
            return true;
        }

        // Split bodies are inactive right after merging; reuse Love's collider.
        MergeController merge = MergeController.Instance;
        CharacterBody template = merge != null ? merge.Love : null;
        Collider source = template != null ? template.ActiveCollider : null;
        if (source != null && source.bounds.size.sqrMagnitude > 0.04f)
        {
            size = source.bounds.size;
            offset = source.bounds.center - template.transform.position;
            return true;
        }

        size = new Vector3(1.2f, 4.4f, 1.4f);
        offset = new Vector3(0f, -1.2f, 0f);
        return true;
    }

    private static bool TryFindFloorCast(Vector3 origin, float distance, out Vector3 floor)
    {
        floor = origin;
        RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, distance, ~0, QueryTriggerInteraction.Ignore);
        float best = float.MaxValue;
        bool found = false;

        for (int i = 0; i < hits.Length; i++)
        {
            Collider collider = hits[i].collider;
            if (collider == null || collider.isTrigger) continue;
            if (collider.GetComponentInParent<MobHealth>() != null) continue;
            if (collider.GetComponentInParent<CrystalFrog>() != null) continue;
            if (collider.GetComponentInParent<CharacterBody>() != null) continue;
            if (hits[i].distance >= best) continue;

            best = hits[i].distance;
            floor = hits[i].point;
            found = true;
        }
        return found;
    }

    private static bool IsFree(Vector3 center, Vector3 extents, CharacterBody body)
    {
        int count = Physics.OverlapBoxNonAlloc(center, extents, OverlapBuffer,
            Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            Collider collider = OverlapBuffer[i];
            if (collider == null || collider.isTrigger) continue;
            if (collider.transform == body.transform || collider.transform.IsChildOf(body.transform))
                continue;
            if (collider.GetComponentInParent<CharacterBody>() != null) continue;
            // Mobs are pushed aside by physics; they must not veto an otherwise
            // free spot next to the arena.
            if (collider.GetComponentInParent<MobHealth>() != null) continue;
            if (collider.GetComponentInParent<CrystalFrog>() != null) continue;
            return false;
        }
        return true;
    }

    private static bool HasGround(Vector3 root, float colliderBottomOffset)
    {
        // colliderBottomOffset is negative (root -> collider bottom).
        float distance = Mathf.Max(0.5f, -colliderBottomOffset + 0.7f);
        return Physics.Raycast(root + Vector3.up * 0.2f, Vector3.down, distance,
            ~0, QueryTriggerInteraction.Ignore);
    }

    // -------------------------------------------------------------- toast ----

    private void ShowToast(string message, float duration = 2.6f)
    {
        if (toastRoutine != null) StopCoroutine(toastRoutine);
        if (toastRoot != null) Destroy(toastRoot);

        toastRoot = RuntimeUI.CreateCanvas("[CheatToast]", canvasSortingOrder + 10);
        CanvasGroup group = toastRoot.AddComponent<CanvasGroup>();
        group.alpha = 0f;

        RectTransform panel = RuntimeUI.Rect(toastRoot.transform, "Toast");
        RuntimeUI.Place(panel, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0f, -64f), new Vector2(960f, 76f));
        RuntimeUI.AddLavaPanel(panel, new Color(0.04f, 0.05f, 0.10f, 0.94f), false);

        RectTransform accent = RuntimeUI.Rect(panel, "Accent");
        RuntimeUI.Place(accent, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0f, 8f), new Vector2(-40f, 5f));
        RuntimeUI.AddLavaAccent(accent, new Color(0.96f, 0.32f, 0.94f, 0.95f));

        RectTransform textRect = RuntimeUI.Rect(panel, "Text");
        RuntimeUI.Stretch(textRect, 20f, 20f, 20f, 18f);
        RuntimeUI.AddText(textRect, message, 24f,
            TextAlignmentOptions.Center, ChildText);

        toastRoutine = StartCoroutine(ToastRoutine(group, duration));
    }

    private System.Collections.IEnumerator ToastRoutine(CanvasGroup group, float duration)
    {
        float time = 0f;
        while (time < 0.15f)
        {
            time += Time.unscaledDeltaTime;
            group.alpha = Mathf.Clamp01(time / 0.15f);
            yield return null;
        }

        group.alpha = 1f;
        yield return new WaitForSecondsRealtime(duration);

        time = 0f;
        while (time < 0.4f)
        {
            time += Time.unscaledDeltaTime;
            group.alpha = 1f - Mathf.Clamp01(time / 0.4f);
            yield return null;
        }

        if (toastRoot != null) Destroy(toastRoot);
        toastRoot = null;
        toastRoutine = null;
    }
}
