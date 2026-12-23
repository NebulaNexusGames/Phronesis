using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Main menu controller for the authored Menu scene: Play opens the Saves
/// window, Settings shows the exact pause-menu settings panel, Exit quits.
/// Button labels light up with a blue-pink gradient on hover, the logo spins,
/// the camera follows the cursor slightly, and the three save slots are driven
/// by <see cref="SaveSystem"/>.
/// </summary>
[DisallowMultipleComponent]
public sealed class MainMenu : MonoBehaviour
{
    private const string GameScene = "Prototype";

    private static readonly Color PanelColor = new Color(0.05f, 0.06f, 0.11f, 0.94f);
    private static readonly Color ButtonColor = new Color(0.22f, 0.27f, 0.48f, 0.96f);
    private static readonly Color ButtonAccent = new Color(0.44f, 0.36f, 0.76f, 0.96f);
    private static readonly Color HeaderColor = new Color(1f, 0f, 1f, 1f);
    private static readonly Color TextColor = new Color(0.95f, 0.96f, 1f, 1f);
    private static readonly Color BrokenColor = new Color(1f, 0.22f, 0.22f, 1f);

    [Header("Сцена")]
    [SerializeField] private string gameScene = GameScene;

    [Header("Камера")]
    [SerializeField, Min(0f)] private float parallaxAmount = 0.45f;
    [SerializeField, Min(0f)] private float parallaxSmoothness = 6f;

    [Header("Логотип")]
    [SerializeField] private float logoDegreesPerSecond = 26f;

    [Header("Прогресс")]
    [Tooltip("Фон до прохождения вступления. Ищется в корне сцены, если пусто.")]
    [SerializeField] private GameObject noProgressBackground;
    [Tooltip("Фон после прохождения вступления. Ищется в корне сцены, если пусто.")]
    [SerializeField] private GameObject chapterOneBackground;
    [Tooltip("Фон после завершения игры. Ищется в корне сцены, если пусто.")]
    [SerializeField] private GameObject completedBackground;

    private Transform mainRoot;
    private Transform savesRoot;
    private Transform logo;
    private Button playButton;
    private Button settingsButton;
    private Button exitButton;

    private readonly SaveSlotView[] slots = new SaveSlotView[SaveSystem.SlotCount];
    private GameObject confirmRoot;
    private TMP_Text confirmText;
    private Button confirmYesButton;
    private int confirmSlot = -1;

    private Camera menuCamera;
    private Vector3 cameraBasePosition;
    private Quaternion cameraBaseRotation;

    private void Awake()
    {
        // The Menu scene also contains the level: block gameplay input so keys
        // pressed behind the menu cannot move the character.
        GameFlow.InputBlocked = true;

        ResolveUI();
        WireButtons();
        BuildSavesBackButton();
        BuildConfirmDialog();
        ApplyLavaBackgrounds();
        ApplyProgressBackground();
        CaptureCamera();
    }

    private void Start()
    {
        ShowMain();
        RefreshSlots();
    }

    private void OnEnable()
    {
        Localization.LanguageChanged += OnLanguageChanged;
        SaveSlotView.SlotsChanged += ApplyProgressBackground;
    }

    private void OnDisable()
    {
        Localization.LanguageChanged -= OnLanguageChanged;
        SaveSlotView.SlotsChanged -= ApplyProgressBackground;
    }

    private void OnLanguageChanged()
    {
        ApplyButtonLanguage();
        if (confirmRoot != null && confirmRoot.activeSelf) UpdateConfirmText();
    }

    private void ResolveUI()
    {
        GameObject canvas = GameObject.Find("Canvas");
        if (canvas == null)
        {
            Debug.LogWarning("[MainMenu] Canvas not found in the Menu scene.");
            return;
        }

        mainRoot = canvas.transform.Find("Main");
        savesRoot = canvas.transform.Find("Saves");

        if (mainRoot != null)
        {
            Transform buttons = mainRoot.Find("Buttons");
            if (buttons != null)
            {
                playButton = FindButton(buttons, "Play");
                settingsButton = FindButton(buttons, "Settings");
                exitButton = FindButton(buttons, "Exit");
            }

            Transform title = mainRoot.Find("Title");
            if (title != null) logo = title.Find("Logo");
        }

        Transform saveButtons = savesRoot != null ? savesRoot.Find("SaveButtons") : null;
        if (saveButtons == null) return;

        for (int i = 0; i < slots.Length; i++)
        {
            Transform row = saveButtons.Find("SaveFile" + (i + 1));
            if (row == null) continue;

            Button button = row.GetComponent<Button>();
            TMP_Text name = FindText(row, "Name");
            TMP_Text lastLoad = FindText(row, "LastLoad");
            Transform icon = row.Find("SaveIcon");
            RectTransform iconRect = icon as RectTransform;

            GameObject launched = icon != null && icon.Find("Launched") != null ? icon.Find("Launched").gameObject : null;
            GameObject empty = icon != null && icon.Find("Empty") != null ? icon.Find("Empty").gameObject : null;
            GameObject broken = icon != null && icon.Find("Broken") != null ? icon.Find("Broken").gameObject : null;
            GameObject completed = icon != null && icon.Find("Complited") != null ? icon.Find("Complited").gameObject : null;

            SaveSlotView view = row.GetComponent<SaveSlotView>();
            if (view == null) view = row.gameObject.AddComponent<SaveSlotView>();
            view.Configure(i, button, name, lastLoad, iconRect, launched, empty, broken, completed);
            slots[i] = view;

            int captured = i;
            if (button != null)
            {
                button.onClick.RemoveAllListeners();
                button.onClick.AddListener(() => OnSlotClicked(captured));
            }
        }
    }

    /// <summary>
    /// The authored windows keep their layout and content, but their flat dark
    /// background is replaced with the same lava-lamp material the pause menu
    /// uses. Buttons get it on hover through <see cref="MenuButtonHover"/>.
    /// </summary>
    private void ApplyLavaBackgrounds()
    {
        if (savesRoot != null)
        {
            Transform window = savesRoot.Find("Window");
            if (window != null) LavaLampMaterial.TryApplyBackground(window.GetComponent<Image>());
        }

        if (confirmRoot != null)
        {
            Transform window = confirmRoot.transform.Find("Window");
            if (window != null) LavaLampMaterial.TryApplyBackground(window.GetComponent<Image>());
        }
    }

    /// <summary>
    /// Chooses the menu backdrop from the saved progress. A completed run wins
    /// over everything; otherwise the intro flag picks between the starting and
    /// chapter one backdrops.
    /// </summary>
    private void ApplyProgressBackground()
    {
        if (noProgressBackground == null)
            noProgressBackground = FindSceneRoot("NoProgressBackGround");
        if (chapterOneBackground == null)
            chapterOneBackground = FindSceneRoot("ChapterOneBackGround");
        if (completedBackground == null)
            completedBackground = FindSceneRoot("ComplitedGameBackGround");

        // A finished playthrough owns the backdrop: the menu keeps the ending
        // art until that completed save is deleted from the (optionally) other slots.
        bool completed = SaveSystem.AnySlotCompleted();
        bool progressed = SaveSystem.AnySlotIntroCompleted();

        if (completedBackground != null) completedBackground.SetActive(completed);
        if (chapterOneBackground != null) chapterOneBackground.SetActive(!completed && progressed);
        if (noProgressBackground != null) noProgressBackground.SetActive(!completed && !progressed);
    }

    /// <summary>Finds an inactive root too: GameObject.Find skips inactive objects.</summary>
    private static GameObject FindSceneRoot(string name)
    {
        Scene scene = SceneManager.GetActiveScene();
        GameObject[] roots = scene.GetRootGameObjects();
        for (int i = 0; i < roots.Length; i++)
        {
            if (roots[i] != null && roots[i].name == name) return roots[i];
        }
        return null;
    }

    private static Button FindButton(Transform parent, string name)
    {
        Transform child = parent.Find(name);
        return child != null ? child.GetComponent<Button>() : null;
    }

    private static TMP_Text FindText(Transform parent, string name)
    {
        Transform child = parent.Find(name);
        return child != null ? child.GetComponent<TMP_Text>() : null;
    }

    private void WireButtons()
    {
        ApplyButtonLanguage();

        if (playButton != null)
        {
            AddHover(playButton);
            playButton.onClick.RemoveAllListeners();
            playButton.onClick.AddListener(() => { PlayClick(); ShowSaves(); });
        }

        if (settingsButton != null)
        {
            AddHover(settingsButton);
            settingsButton.onClick.RemoveAllListeners();
            settingsButton.onClick.AddListener(() => { PlayClick(); OpenSettings(); });
        }

        if (exitButton != null)
        {
            AddHover(exitButton);
            exitButton.onClick.RemoveAllListeners();
            exitButton.onClick.AddListener(() => { PlayClick(); Quit(); });
        }
    }

    private static void AddHover(Button button)
    {
        if (button == null) return;
        if (button.GetComponent<MenuButtonHover>() == null)
            button.gameObject.AddComponent<MenuButtonHover>();
    }

    private static MenuButtonHover AddHover(Button button, bool lavaLamp)
    {
        if (button == null) return null;
        MenuButtonHover hover = button.GetComponent<MenuButtonHover>();
        if (hover == null) hover = button.gameObject.AddComponent<MenuButtonHover>();
        hover.LavaLamp = lavaLamp;
        return hover;
    }

    private void ApplyButtonLanguage()
    {
        SetLabel(playButton, Localization.T("Играть"));
        SetLabel(settingsButton, Localization.T("Настройки"));
        SetLabel(exitButton, Localization.T("Выход"));
    }

    private static void SetLabel(Button button, string text)
    {
        if (button == null) return;
        TMP_Text label = button.GetComponentInChildren<TMP_Text>(true);
        if (label != null) label.text = text;
    }

    private GameObject savesBackButton;

    private void BuildSavesBackButton()
    {
        GameObject canvas = GameObject.Find("Canvas");
        if (canvas == null || canvas.transform.Find("SavesBack") != null) return;

        // Outside the save window, in the top-right corner of the screen: the
        // authored window nearly fills the canvas, so this is the only free spot
        // that keeps the button clear of the panel.
        RectTransform rect = RuntimeUI.Rect(canvas.transform, "SavesBack");
        RuntimeUI.Place(rect, new Vector2(1f, 1f), new Vector2(1f, 1f),
            new Vector2(1f, 1f), new Vector2(-18f, -18f), new Vector2(190f, 64f));
        TextMeshProUGUI label;
        Button button = RuntimeUI.AddButton(rect, Localization.T("Назад"), 30f, ButtonColor, out label);
        AddHover(button, false);
        button.onClick.AddListener(() => { PlayClick(); ShowMain(); });
        rect.gameObject.SetActive(false);
        savesBackButton = rect.gameObject;
    }

    private void ShowMain()
    {
        if (mainRoot != null) mainRoot.gameObject.SetActive(true);
        if (savesRoot != null) savesRoot.gameObject.SetActive(false);
        if (savesBackButton != null) savesBackButton.SetActive(false);
        CloseConfirm();
        UiNavigation.Select(playButton != null ? playButton.gameObject : null);
    }

    private void ShowSaves()
    {
        if (mainRoot != null) mainRoot.gameObject.SetActive(false);
        if (savesRoot != null) savesRoot.gameObject.SetActive(true);
        if (savesBackButton != null) savesBackButton.SetActive(true);
        RefreshSlots();
        if (savesRoot != null) UiNavigation.SelectFirstIn(savesRoot.gameObject);
    }

    private void RefreshSlots()
    {
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i] != null) slots[i].Refresh();
        }
    }

    private void OnSlotClicked(int index)
    {
        SaveSlotView view = slots[index];
        if (view == null) return;

        PlayClick();

        SaveSlotInfo info = SaveSystem.Inspect(index);
        switch (info.Status)
        {
            case SaveSlotStatus.Broken:
                ShowConfirm(index);
                break;
            case SaveSlotStatus.Completed:
                // Finished runs stay in the list as a record, but are not playable.
                SaveToast.Show(Localization.T("Завершённое прохождение нельзя загрузить"));
                break;
            case SaveSlotStatus.Empty:
                DeathFlow.DeathScenePending = false;
                if (SaveSystem.CreateNew(index)) Launch();
                break;
            default:
                if (SaveSystem.Load(index))
                {
                    if (SaveSystem.Current != null && SaveSystem.Current.pendingDeathScene)
                        DeathFlow.DeathScenePending = true;
                    Launch();
                }
                break;
        }
    }

    private void Launch()
    {
        GameFlow.InputBlocked = false;
        // If the player left the death screen for the menu, continuing the run
        // must reopen the death walk from its beginning, not the gameplay level.
        string scene = DeathFlow.DeathScenePending ? DeathFlow.DeathScene : gameScene;
        SceneFade.LoadScene(scene);
    }

    private void OpenSettings()
    {
        PauseMenu menu = PauseMenu.Instance;
        if (menu == null) menu = FindAnyObjectByType<PauseMenu>();
        if (menu == null) return;

        menu.OpenSettingsFromMenu(() =>
        {
            // The level behind the menu must stay frozen after settings close.
            GameFlow.InputBlocked = true;
            ShowMain();
        });
    }

    private void Quit()
    {
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }

    private static void PlayClick()
    {
        // The project already ships this click clip; nothing about audio changes.
        GameSfx.Play("UIClick", 0.8f);
    }

    // --------------------------------------------------------------- camera

    private void CaptureCamera()
    {
        menuCamera = Camera.main;
        if (menuCamera == null) return;
        cameraBasePosition = menuCamera.transform.position;
        cameraBaseRotation = menuCamera.transform.rotation;
    }

    private void Update()
    {
        if (F5Pressed() && (PauseMenu.Instance == null || !PauseMenu.Instance.IsOpen))
            ACEReplayBrowser.Toggle();
    }

    private void LateUpdate()
    {
        if (ACEReplayBrowser.IsOpen)
        {
            if (EscapePressed()) ACEReplayBrowser.CloseIfOpen();
            return;
        }

        // Slow logo spin.
        if (logo != null)
            logo.Rotate(0f, 0f, -logoDegreesPerSecond * Time.unscaledDeltaTime, Space.Self);

        if (EscapePressed())
        {
            if (confirmRoot != null && confirmRoot.activeSelf) CloseConfirm();
            else if (savesRoot != null && savesRoot.gameObject.activeSelf && !SettingsVisible()) ShowMain();
            return;
        }

        // Light camera drift behind the cursor.
        if (menuCamera == null) return;

        Vector2 pointer = PointerPosition();
        Vector2 normalized = new Vector2(pointer.x / Mathf.Max(1f, Screen.width),
            pointer.y / Mathf.Max(1f, Screen.height));
        Vector2 offset = (normalized - new Vector2(0.5f, 0.5f)) * 2f;

        Vector3 target = cameraBasePosition
                         + menuCamera.transform.right * (offset.x * parallaxAmount)
                         + menuCamera.transform.up * (offset.y * parallaxAmount);

        float t = 1f - Mathf.Exp(-parallaxSmoothness * Time.unscaledDeltaTime);
        menuCamera.transform.position = Vector3.Lerp(menuCamera.transform.position, target, t);
    }

    private static bool SettingsVisible()
    {
        PauseMenu menu = PauseMenu.Instance;
        return menu != null && menu.IsOpen;
    }

    private static Vector2 PointerPosition()
    {
#if ENABLE_INPUT_SYSTEM
        UnityEngine.InputSystem.Mouse mouse = UnityEngine.InputSystem.Mouse.current;
        if (mouse != null) return mouse.position.ReadValue();
#endif
        try { return Input.mousePosition; }
        catch (System.InvalidOperationException)
        {
            return new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
        }
    }

    private static bool F5Pressed()
    {
#if ENABLE_INPUT_SYSTEM
        UnityEngine.InputSystem.Keyboard keyboard = UnityEngine.InputSystem.Keyboard.current;
        if (keyboard != null && keyboard.f5Key.wasPressedThisFrame) return true;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        try { return Input.GetKeyDown(KeyCode.F5); }
        catch (System.InvalidOperationException) { return false; }
#endif
        return false;
    }

    private static bool EscapePressed()
    {
#if ENABLE_INPUT_SYSTEM
        UnityEngine.InputSystem.Keyboard keyboard = UnityEngine.InputSystem.Keyboard.current;
        if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame) return true;
#endif
        try { return Input.GetKeyDown(KeyCode.Escape); }
        catch (System.InvalidOperationException) { return false; }
    }

    // -------------------------------------------------------------- confirm

    private void BuildConfirmDialog()
    {
        GameObject canvas = GameObject.Find("Canvas");
        if (canvas == null) return;

        RectTransform root = RuntimeUI.Rect(canvas.transform, "ConfirmDialog");
        RuntimeUI.Stretch(root);
        RuntimeUI.AddImage(root, new Color(0f, 0f, 0f, 0.55f), true);

        RectTransform panel = RuntimeUI.Rect(root, "Window");
        RuntimeUI.Place(panel, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(700f, 320f));
        RuntimeUI.AddImage(panel, PanelColor, true);

        RectTransform header = RuntimeUI.Rect(panel, "Header");
        RuntimeUI.Place(header, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0.5f, 1f), new Vector2(0f, -34f), new Vector2(620f, 64f));
        RuntimeUI.AddText(header, Localization.T("Удалить ли файл?"), 40f, TextAlignmentOptions.Center, HeaderColor);

        RectTransform text = RuntimeUI.Rect(panel, "Message");
        RuntimeUI.Place(text, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), new Vector2(0f, -6f), new Vector2(620f, 70f));
        confirmText = RuntimeUI.AddText(text, string.Empty, 30f, TextAlignmentOptions.Center, BrokenColor);

        RectTransform yesRect = RuntimeUI.Rect(panel, "Yes");
        RuntimeUI.Place(yesRect, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0.5f, 0f), new Vector2(-170f, 40f), new Vector2(260f, 68f));
        TextMeshProUGUI yesLabel;
        Button yes = RuntimeUI.AddButton(yesRect, Localization.T("Да"), 34f, ButtonAccent, out yesLabel);
        AddHover(yes);
        confirmYesButton = yes;
        yes.onClick.AddListener(() =>
        {
            PlayClick();
            if (confirmSlot >= 0) SaveSystem.Delete(confirmSlot);
            CloseConfirm();
            RefreshSlots();
        });

        RectTransform noRect = RuntimeUI.Rect(panel, "No");
        RuntimeUI.Place(noRect, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0.5f, 0f), new Vector2(170f, 40f), new Vector2(260f, 68f));
        TextMeshProUGUI noLabel;
        Button no = RuntimeUI.AddButton(noRect, Localization.T("Нет"), 34f, ButtonColor, out noLabel);
        AddHover(no);
        no.onClick.AddListener(() => { PlayClick(); CloseConfirm(); });

        confirmRoot = root.gameObject;
        confirmRoot.SetActive(false);
    }

    private void ShowConfirm(int slot)
    {
        confirmSlot = slot;
        UpdateConfirmText();
        if (confirmRoot == null) return;
        confirmRoot.SetActive(true);
        confirmRoot.transform.SetAsLastSibling();
        UiNavigation.Select(confirmYesButton != null ? confirmYesButton.gameObject : null);
    }

    private void UpdateConfirmText()
    {
        if (confirmText == null) return;
        confirmText.text = Localization.T("Corrupted Save File") + " · " + SaveSystem.SlotName(confirmSlot);
    }

    private void CloseConfirm()
    {
        confirmSlot = -1;
        if (confirmRoot != null) confirmRoot.SetActive(false);
        if (savesRoot != null && savesRoot.gameObject.activeSelf)
            UiNavigation.SelectFirstIn(savesRoot.gameObject);
        else
            UiNavigation.Select(playButton != null ? playButton.gameObject : null);
    }
}
