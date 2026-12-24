using System.Collections;
using System.Collections.Generic;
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

    private sealed class MenuFlyItem
    {
        public RectTransform Rect;
        public CanvasGroup Group;
        public Vector2 BasePosition;
        public float Travel;
    }

    private const float FlyStagger = 0.065f;
    private const float FlyExitDuration = 0.38f;
    private const float FlyEnterDuration = 0.36f;
    private const float FlyTravel = 3200f;

    private Transform mainRoot;
    private Transform savesRoot;
    private Transform logo;
    private RectTransform titleTextRect;
    private RectTransform savesRect;
    private Vector2 savesBasePosition;
    private CanvasGroup savesGroup;
    private CanvasGroup savesBackGroup;
    private Button playButton;
    private Button settingsButton;
    private Button exitButton;

    private readonly List<MenuFlyItem> flyItems = new List<MenuFlyItem>();
    private bool flyItemsBuilt;
    private bool transitioning;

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
        EnsureFlyItems();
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

        if (savesRoot != null)
        {
            savesRect = savesRoot as RectTransform;
            if (savesRect != null)
            {
                savesBasePosition = savesRect.anchoredPosition;
                savesGroup = savesRect.GetComponent<CanvasGroup>();
                if (savesGroup == null) savesGroup = savesRect.gameObject.AddComponent<CanvasGroup>();
            }
        }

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
            if (title != null)
            {
                logo = title.Find("Logo");
                Transform titleText = title.Find("Text (TMP)");
                if (titleText == null)
                {
                    TMP_Text titleLabel = title.GetComponentInChildren<TMP_Text>(true);
                    if (titleLabel != null) titleText = titleLabel.transform;
                }
                titleTextRect = titleText as RectTransform;
            }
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
    /// uses. Buttons switch their label material to lava on hover through
    /// <see cref="MenuButtonHover"/>.
    /// </summary>
    private void ApplyLavaBackgrounds()
    {
        if (savesRoot != null)
        {
            Transform window = savesRoot.Find("Window");
            if (window != null) ApplyWindowPanel(window.GetComponent<Image>());
        }

        if (confirmRoot != null)
        {
            Transform window = confirmRoot.transform.Find("Window");
            if (window != null) ApplyWindowPanel(window.GetComponent<Image>());
        }
    }

    private static void ApplyWindowPanel(Image image)
    {
        if (image == null) return;
        image.sprite = RuntimeUI.RoundedPanelSprite;
        image.type = Image.Type.Sliced;
        LavaLampMaterial.TryApplyBackground(image);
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
            MenuButtonHover hover = AddHover(playButton);
            if (hover != null) hover.AttachIcon("play", 90f);
            playButton.onClick.RemoveAllListeners();
            playButton.onClick.AddListener(ShowSavesAnimated);
        }

        if (settingsButton != null)
        {
            MenuButtonHover hover = AddHover(settingsButton);
            if (hover != null) hover.AttachIcon("settings", 90f);
            settingsButton.onClick.RemoveAllListeners();
            settingsButton.onClick.AddListener(() => { if (transitioning) return; PlayClick(); OpenSettings(); });
        }

        if (exitButton != null)
        {
            MenuButtonHover hover = AddHover(exitButton);
            if (hover != null) hover.AttachIcon("exit", 90f);
            exitButton.onClick.RemoveAllListeners();
            exitButton.onClick.AddListener(() => { if (transitioning) return; PlayClick(); Quit(); });
        }
    }

    private static MenuButtonHover AddHover(Button button)
    {
        if (button == null) return null;
        MenuButtonHover hover = button.GetComponent<MenuButtonHover>();
        if (hover == null) hover = button.gameObject.AddComponent<MenuButtonHover>();
        return hover;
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

        // Big icon-only Back button on the left side: the authored window fills
        // the middle of the canvas, leaving the left strip free for navigation.
        RectTransform rect = RuntimeUI.Rect(canvas.transform, "SavesBack");
        RuntimeUI.Place(rect, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
            new Vector2(0f, 0.5f), new Vector2(34f, 0f), new Vector2(116f, 116f));
        Button button = RuntimeUI.AddButton(rect, string.Empty, 34f, ButtonColor, out _);
        MenuButtonHover.Ensure(button, "back", true, 76f);
        button.onClick.AddListener(() => { if (transitioning) return; PlayClick(); ShowMainAnimated(); });
        rect.gameObject.SetActive(false);
        savesBackButton = rect.gameObject;
        savesBackGroup = rect.gameObject.AddComponent<CanvasGroup>();
    }

    private void ShowMain()
    {
        EnsureFlyItems();
        ResetFlyItems();
        if (mainRoot != null) mainRoot.gameObject.SetActive(true);
        if (savesRoot != null) savesRoot.gameObject.SetActive(false);
        if (savesBackButton != null) savesBackButton.SetActive(false);
        if (savesRect != null) savesRect.anchoredPosition = savesBasePosition;
        if (savesGroup != null) savesGroup.alpha = 1f;
        if (savesBackGroup != null) savesBackGroup.alpha = 1f;
        CloseConfirm();
        UiNavigation.Select(playButton != null ? playButton.gameObject : null);
        transitioning = false;
    }

    private void ShowSaves()
    {
        if (mainRoot != null) mainRoot.gameObject.SetActive(false);
        if (savesRoot != null) savesRoot.gameObject.SetActive(true);
        if (savesBackButton != null) savesBackButton.SetActive(true);
        if (savesRect != null) savesRect.anchoredPosition = savesBasePosition;
        if (savesGroup != null) savesGroup.alpha = 1f;
        if (savesBackGroup != null) savesBackGroup.alpha = 1f;
        RefreshSlots();
        if (savesRoot != null) UiNavigation.SelectFirstIn(savesRoot.gameObject);
        transitioning = false;
    }

    // ---------------------------------------------------- menu transitions

    private void EnsureFlyItems()
    {
        if (flyItemsBuilt) return;
        flyItemsBuilt = true;
        flyItems.Clear();
        Canvas.ForceUpdateCanvases();

        AddFlyItem(titleTextRect ?? (logo != null ? logo.parent.Find("Text (TMP)") as RectTransform : null));
        AddFlyItem(logo as RectTransform);
        AddFlyItem(playButton != null ? playButton.transform as RectTransform : null);
        AddFlyItem(settingsButton != null ? settingsButton.transform as RectTransform : null);
        AddFlyItem(exitButton != null ? exitButton.transform as RectTransform : null);
    }

    private void AddFlyItem(RectTransform rect)
    {
        if (rect == null) return;
        for (int i = 0; i < flyItems.Count; i++)
            if (flyItems[i].Rect == rect) return;

        CanvasGroup group = rect.GetComponent<CanvasGroup>();
        if (group == null) group = rect.gameObject.AddComponent<CanvasGroup>();
        flyItems.Add(new MenuFlyItem
        {
            Rect = rect,
            Group = group,
            BasePosition = rect.anchoredPosition,
            // Wide enough for every aspect ratio: all main-menu items sit in
            // the left column, so this carries them past the left screen edge
            // and lets them enter again from off-screen.
            Travel = FlyTravel
        });
    }

    private void ResetFlyItems()
    {
        for (int i = 0; i < flyItems.Count; i++)
        {
            MenuFlyItem item = flyItems[i];
            if (item.Rect == null) continue;
            item.Rect.anchoredPosition = item.BasePosition;
            if (item.Group != null)
            {
                item.Group.alpha = 1f;
                item.Group.blocksRaycasts = true;
                item.Group.interactable = true;
            }
        }
    }

    private void SetFlyRaycasts(bool enabled)
    {
        for (int i = 0; i < flyItems.Count; i++)
        {
            CanvasGroup group = flyItems[i].Group;
            if (group == null) continue;
            group.blocksRaycasts = enabled;
            group.interactable = enabled;
        }
    }

    private IEnumerator AnimateMainExit()
    {
        EnsureFlyItems();
        if (mainRoot == null || flyItems.Count == 0) yield break;

        SetFlyRaycasts(false);
        float total = (flyItems.Count - 1) * FlyStagger + FlyExitDuration;
        float elapsed = 0f;
        while (elapsed < total)
        {
            elapsed += Time.unscaledDeltaTime;
            for (int i = 0; i < flyItems.Count; i++)
            {
                MenuFlyItem item = flyItems[i];
                float local = Mathf.Clamp01((elapsed - i * FlyStagger) / FlyExitDuration);
                float eased = local * local * local;
                item.Rect.anchoredPosition = item.BasePosition + Vector2.left * (item.Travel * eased);
                if (item.Group != null) item.Group.alpha = 1f;
            }
            yield return null;
        }
    }

    private IEnumerator AnimateMainEnter()
    {
        EnsureFlyItems();
        if (mainRoot != null) mainRoot.gameObject.SetActive(true);
        if (flyItems.Count == 0)
        {
            ResetFlyItems();
            yield break;
        }

        SetFlyRaycasts(false);
        for (int i = 0; i < flyItems.Count; i++)
        {
            MenuFlyItem item = flyItems[i];
            item.Rect.anchoredPosition = item.BasePosition + Vector2.left * item.Travel;
            if (item.Group != null) item.Group.alpha = 0f;
        }

        float total = (flyItems.Count - 1) * FlyStagger + FlyEnterDuration;
        float elapsed = 0f;
        while (elapsed < total)
        {
            elapsed += Time.unscaledDeltaTime;
            for (int i = 0; i < flyItems.Count; i++)
            {
                MenuFlyItem item = flyItems[i];
                float raw = (elapsed - i * FlyStagger) / FlyEnterDuration;
                float local = Mathf.Clamp01(raw);
                float eased = 1f - Mathf.Pow(1f - local, 3f);
                item.Rect.anchoredPosition = item.BasePosition + Vector2.left * (item.Travel * (1f - eased));
                if (item.Group != null)
                    item.Group.alpha = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(local * 2.2f));
            }
            yield return null;
        }

        ResetFlyItems();
    }

    private void ShowSavesAnimated()
    {
        if (transitioning) return;
        PlayClick();
        if (mainRoot == null || savesRoot == null)
        {
            ShowSaves();
            return;
        }
        StartCoroutine(TransitionMainToSaves());
    }

    private IEnumerator TransitionMainToSaves()
    {
        transitioning = true;
        CloseConfirm();
        yield return AnimateMainExit();

        if (mainRoot != null) mainRoot.gameObject.SetActive(false);
        ResetFlyItems();

        if (savesRoot != null) savesRoot.gameObject.SetActive(true);
        if (savesBackButton != null) savesBackButton.SetActive(true);
        RefreshSlots();
        yield return AnimateSavesIn();

        transitioning = false;
        if (savesRoot != null) UiNavigation.SelectFirstIn(savesRoot.gameObject);
    }

    private IEnumerator AnimateSavesIn()
    {
        const float duration = 0.28f;
        Vector2 offset = new Vector2(96f, 0f);
        if (savesRect != null) savesRect.anchoredPosition = savesBasePosition + offset;
        if (savesGroup != null)
        {
            savesGroup.alpha = 0f;
            savesGroup.blocksRaycasts = false;
            savesGroup.interactable = false;
        }
        if (savesBackGroup != null)
        {
            savesBackGroup.alpha = 0f;
            savesBackGroup.blocksRaycasts = false;
            savesBackGroup.interactable = false;
        }

        float elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            float eased = 1f - Mathf.Pow(1f - t, 3f);
            if (savesRect != null)
                savesRect.anchoredPosition = Vector2.LerpUnclamped(savesBasePosition + offset, savesBasePosition, eased);
            if (savesGroup != null) savesGroup.alpha = Mathf.SmoothStep(0f, 1f, t);
            if (savesBackGroup != null) savesBackGroup.alpha = Mathf.SmoothStep(0f, 1f, t);
            yield return null;
        }

        if (savesRect != null) savesRect.anchoredPosition = savesBasePosition;
        if (savesGroup != null)
        {
            savesGroup.alpha = 1f;
            savesGroup.blocksRaycasts = true;
            savesGroup.interactable = true;
        }
        if (savesBackGroup != null)
        {
            savesBackGroup.alpha = 1f;
            savesBackGroup.blocksRaycasts = true;
            savesBackGroup.interactable = true;
        }
    }

    private IEnumerator AnimateSavesOut()
    {
        const float duration = 0.18f;
        Vector2 offset = new Vector2(72f, 0f);
        if (savesGroup != null)
        {
            savesGroup.blocksRaycasts = false;
            savesGroup.interactable = false;
        }
        if (savesBackGroup != null)
        {
            savesBackGroup.blocksRaycasts = false;
            savesBackGroup.interactable = false;
        }

        Vector2 startPos = savesRect != null ? savesRect.anchoredPosition : savesBasePosition;
        float startAlpha = savesGroup != null ? savesGroup.alpha : 1f;
        float startBack = savesBackGroup != null ? savesBackGroup.alpha : 1f;
        float elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            float eased = t * t;
            if (savesRect != null)
                savesRect.anchoredPosition = Vector2.LerpUnclamped(startPos, savesBasePosition + offset, eased);
            if (savesGroup != null) savesGroup.alpha = Mathf.Lerp(startAlpha, 0f, eased);
            if (savesBackGroup != null) savesBackGroup.alpha = Mathf.Lerp(startBack, 0f, eased);
            yield return null;
        }

        if (savesRect != null) savesRect.anchoredPosition = savesBasePosition;
        if (savesGroup != null) savesGroup.alpha = 1f;
        if (savesBackGroup != null) savesBackGroup.alpha = 1f;
        if (savesRoot != null) savesRoot.gameObject.SetActive(false);
        if (savesBackButton != null) savesBackButton.SetActive(false);
    }

    private void ShowMainAnimated()
    {
        if (transitioning) return;
        StartCoroutine(TransitionToMain());
    }

    private IEnumerator TransitionToMain()
    {
        transitioning = true;
        CloseConfirm();
        bool hadSaves = savesRoot != null && savesRoot.gameObject.activeSelf;
        if (hadSaves)
        {
            yield return AnimateSavesOut();
        }
        else
        {
            if (savesRoot != null) savesRoot.gameObject.SetActive(false);
            if (savesBackButton != null) savesBackButton.SetActive(false);
        }

        yield return AnimateMainEnter();
        transitioning = false;
        UiNavigation.Select(playButton != null ? playButton.gameObject : null);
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
        if (transitioning) return;
        PauseMenu menu = PauseMenu.Instance;
        if (menu == null) menu = FindAnyObjectByType<PauseMenu>();
        if (menu == null || menu.IsOpen) return;

        StartCoroutine(TransitionMainToSettings(menu));
    }

    private IEnumerator TransitionMainToSettings(PauseMenu menu)
    {
        transitioning = true;
        CloseConfirm();
        yield return AnimateMainExit();

        if (mainRoot != null) mainRoot.gameObject.SetActive(false);
        ResetFlyItems();

        menu.OpenSettingsFromMenu(() =>
        {
            // The level behind the menu must stay frozen after settings close.
            GameFlow.InputBlocked = true;
            ShowMainAnimated();
        });

        if (!menu.IsOpen)
        {
            // Settings could not open (for example it was already busy):
            // bring the main menu back instead of leaving an empty canvas.
            yield return AnimateMainEnter();
            transitioning = false;
            UiNavigation.Select(playButton != null ? playButton.gameObject : null);
            yield break;
        }

        transitioning = false;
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
        if (LoadingProgressUI.IsVisible) return;
        if (!transitioning && ReplayBrowserKeyPressed() &&
            (PauseMenu.Instance == null || !PauseMenu.Instance.IsOpen))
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

        if (!transitioning && EscapePressed())
        {
            if (confirmRoot != null && confirmRoot.activeSelf) CloseConfirm();
            else if (savesRoot != null && savesRoot.gameObject.activeSelf && !SettingsVisible()) ShowMainAnimated();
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

    private static bool ReplayBrowserKeyPressed()
    {
        // F5 opens the replay browser in the main menu (the same key controls
        // recording and stop/save in gameplay).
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
        MenuButtonHover yesHover = AddHover(yes);
        if (yesHover != null) yesHover.AttachIcon("check");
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
        MenuButtonHover noHover = AddHover(no);
        if (noHover != null) noHover.AttachIcon("cross");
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
