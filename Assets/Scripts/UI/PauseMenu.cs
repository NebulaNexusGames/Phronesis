using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Runtime pause menu: full scene freeze, muted/underwater audio, blue-pink
/// blurred backdrop, rebindable controls, language and volume settings, and the
/// entry point into photo mode.
/// </summary>
public sealed class PauseMenu : MonoBehaviour
{
    private enum MenuState
    {
        Closed,
        Main,
        Settings
    }

    private sealed class LocalizedLabel
    {
        public TMP_Text Text;
        public System.Func<string> Source;
    }

    private sealed class BindRow
    {
        public ControlLayout Layout;
        public PlayerAction Action;
        public TMP_Text KeyText;
        public Button Button;
        public Image Background;
    }

    private sealed class ChoiceRow
    {
        public TMP_Text ValueText;
        public System.Func<string> Describe;
    }

    private sealed class ToggleRow
    {
        public TMP_Text StateText;
        public Image Track;
        public RectTransform Knob;
        public System.Func<int> Get;
        public System.Func<string> Describe;
        public float Amount;
        public float Target;
    }

    public static PauseMenu Instance { get; private set; }

    private const int CanvasOrder = 900;

    private static readonly Color PanelColor = new Color(0.15f, 0.15f, 0.15f, 1f);
    private static readonly Color RowColor = new Color(0f, 0f, 0f, 0.39f);
    private static readonly Color ButtonColor = new Color(0.21f, 0.21f, 0.21f, 0.96f);
    private static readonly Color ButtonAccent = new Color(0.52f, 0.30f, 0.56f, 0.98f);
    private static readonly Color TextColor = new Color(0.95f, 0.96f, 1f, 1f);
    private static readonly Color HeaderColor = new Color(1f, 0f, 1f, 1f);
    private static readonly Color MutedColor = new Color(0.85f, 0.87f, 0.98f, 0.8f);

    // Settings follow the authored Saves window: an opaque dark window,
    // translucent black rows and the same display font, in both scenes.
    private static readonly Color SettingsPanelColor = new Color(0.15f, 0.15f, 0.15f, 1f);
    private static readonly Color SettingsRowColor = new Color(0f, 0f, 0f, 0.39f);
    private static readonly Color SettingsButtonColor = new Color(0.21f, 0.21f, 0.21f, 0.96f);
    private static readonly Color SettingsButtonAccent = new Color(0.52f, 0.30f, 0.56f, 0.98f);
    private static readonly Color ToggleOffColor = new Color(0.08f, 0.09f, 0.14f, 1f);
    private static readonly Color ToggleOnColor = new Color(0.62f, 0.32f, 0.88f, 1f);

    private MenuState state = MenuState.Closed;

    private GameObject root;
    private Canvas canvas;
    private RawImage backdrop;
    private RawImage tint;
    private Image dim;
    private RenderTexture backdropRt;
    private RenderTexture blurTemp;
    private Material blurMaterial;
    private Texture2D gradient;
    private Coroutine captureRoutine;

    private Canvas gameCanvas;
    private GraphicRaycaster gameRaycaster;

    private GameObject mainPanel;
    private GameObject settingsPanel;
    private RectTransform settingsPanelRect;
    private Vector2 settingsPanelBasePosition;
    private CanvasGroup settingsPanelGroup;
    private Coroutine externalSettingsAnimRoutine;
    private bool closingExternalSettings;
    private RectTransform settingsContent;
    private Button resumeButton;

    private Image languageRuImage;
    private Image languageEnImage;

    private readonly List<LocalizedLabel> localized = new List<LocalizedLabel>();
    private readonly List<BindRow> bindRows = new List<BindRow>();
    private readonly List<ChoiceRow> choiceRows = new List<ChoiceRow>();
    private readonly List<ToggleRow> toggleRows = new List<ToggleRow>();
    private Slider renderScaleSlider;
    private TextMeshProUGUI renderScaleLabel;

    private bool capturing;
    private BindRow captureRow;
    private float previousTimeScale = 1f;
    private int suppressEscapeFrame = -1;

    private PhotoMode photoMode;

    /// <summary>Set while the settings panel was opened from the main menu.</summary>
    private System.Action externalBack;

    /// <summary>Input blocking as it was when the external settings opened.</summary>
    private bool externalPreviousInputBlocked;

    /// <summary>True while the pause/settings UI is on screen.</summary>
    public bool IsOpen => state != MenuState.Closed;

    private static bool ReplayOwnsFlow =>
        ReplayManager.IsPlaying || ACEReplayIntegration.IsPlaying ||
        ACEReplayIntegration.BlocksPauseMenu;

    /// <summary>True while the external (main-menu) settings close animation runs.</summary>
    public bool ClosingExternalSettings => closingExternalSettings;

    /// <summary>
    /// Opens the very same settings panel the pause menu uses, but from the main
    /// menu: no time freeze and Back returns to the caller instead of the pause
    /// main panel.
    /// </summary>
    public void OpenSettingsFromMenu(System.Action onBack)
    {
        if (state != MenuState.Closed || closingExternalSettings) return;

        externalBack = onBack;
        externalPreviousInputBlocked = GameFlow.InputBlockedWithoutTransition;
        GameFlow.Paused = true;
        GameFlow.InputBlocked = true;
        EntityAnimationGroup.SyncFlowFrozen();

        for (int i = 0; i < localized.Count; i++)
            if (localized[i].Text != null) localized[i].Text.text = localized[i].Source();

        ShowSettings();

        if (root != null)
        {
            root.SetActive(true);
            RefreshToggleVisuals();
        }
        SetGameCanvasVisible(false);

        // The main menu keeps its real background: no screenshot, no blur and
        // no blue-pink tint behind the settings window.
        if (captureRoutine != null)
        {
            StopCoroutine(captureRoutine);
            captureRoutine = null;
        }
        ClearBackdrop();
        ApplyMenuBackdropStyle();
        if (canvas != null) canvas.enabled = true;

        FocusSettingsPanel();
        PlayExternalSettingsEntrance();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        if (Instance != null) return;
        GameObject host = new GameObject("[PauseMenu]");
        Object.DontDestroyOnLoad(host);
        host.AddComponent<PauseMenu>();
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        GameSettings.EnsureLoaded();
        GameAudio.EnsureInitialized();
        BuildUI();
        SceneTextLocalization.Apply();

        Localization.LanguageChanged += OnLanguageChanged;
        SceneManager.sceneLoaded += OnSceneLoaded;

        if (root != null) root.SetActive(false);
    }

    private void OnDestroy()
    {
        Localization.LanguageChanged -= OnLanguageChanged;
        SceneManager.sceneLoaded -= OnSceneLoaded;
        if (Instance == this) Instance = null;
        ClearBackdrop();
        if (gradient != null) Destroy(gradient);
        if (blurMaterial != null) Destroy(blurMaterial);
    }

    private void Update()
    {
        GameAudio.Tick(Time.unscaledTime);
        // The component host survives scene loads while its canvas is closed.
        // Advance toggle state while hidden, but do not dirty inactive graphics.
        bool uiActive = root != null && root.activeInHierarchy;
        UpdateToggleAnimations(Time.unscaledDeltaTime, uiActive);
        if (ReplayManager.IsPlaying || LoadingProgressUI.IsVisible ||
            SceneFade.IsTransitioning || ACEReplayIntegration.BlocksPauseMenu ||
            ACEReplayIntegration.EscapeConsumedFrame == Time.frameCount) return;

        // Safety net for scenes without a running FollowCamera/BuildingArea: the
        // shared zoom must always be able to return to its authored baseline.
        BuildingCameraZoom.Step(Time.deltaTime);

        if (photoMode != null && photoMode.Active) return;

        // The cheat panel is modal: the pause key must never open the pause
        // screen over it. The EscapeConsumedFrame guard is kept for the
        // legacy Escape flow in CheatMenu.
        if (CheatMenu.IsOpen || CheatMenu.EscapeConsumedFrame == Time.frameCount) return;

        if (suppressEscapeFrame == Time.frameCount) return;

        if (capturing)
        {
            HandleCaptureInput();
            return;
        }

        if (!PauseKeyPressed()) return;

        switch (state)
        {
            case MenuState.Settings:
                ShowMainMenu();
                break;
            case MenuState.Main:
                Resume();
                break;
            case MenuState.Closed:
                // With the inventory open the first pause-key press only
                // closes it; a second press then opens the pause menu.
                if (PlayerInventory.CloseAnyOpen()) break;
                if (CanPause()) Pause();
                break;
        }
    }

    private bool CanPause()
    {
        // Interface-only scenes (intro and main menu) have no gameplay to freeze;
        // their own UI owns Escape. SceneFade and scripted transitions also own
        // Escape until the new scene has finished revealing.
        if (SceneFade.IsTransitioning || GameFlow.InputBlocked) return false;
        string sceneName = SceneManager.GetActiveScene().name;
        if (sceneName == "Menu" || sceneName == "AlphaIntro" || sceneName == "AlphaEnd") return false;
        if (CheatMenu.IsOpen) return false;
        if (DialogueUI.IsDialogueBlockingInput) return false;
        if (DialogueUI.Instance != null && DialogueUI.Instance.IsOpen) return false;
        return true;
    }

    private void Pause()
    {
        if (state != MenuState.Closed) return;

        CheatMenu.CloseIfOpen();

        // Preserve the exact gameplay clock, including a deliberate zero scale
        // owned by another system. Coercing it to 1 changes that state on Resume.
        previousTimeScale = Time.timeScale;
        Time.timeScale = 0f;
        GameAudio.SetPitchMultiplier(1f);

        GameFlow.Paused = true;
        GameFlow.InputBlocked = true;
        EntityAnimationGroup.SyncFlowFrozen();
        GameAudio.SetMuffled(true);

        for (int i = 0; i < localized.Count; i++)
        {
            if (localized[i].Text != null) localized[i].Text.text = localized[i].Source();
        }
        RefreshBindRows();
        RefreshLanguageSelection();
        RefreshGraphicsRows();

        PresentPauseMenu();
    }

    private void PresentPauseMenu()
    {
        state = MenuState.Main;
        ShowMainPanels();
        if (root != null)
        {
            root.SetActive(true);
            RefreshToggleVisuals();
        }
        SetGameCanvasVisible(false);
        EntityAnimationGroup.SyncFlowFrozen();

        if (captureRoutine != null) StopCoroutine(captureRoutine);
        if (canvas != null) canvas.enabled = false;
        captureRoutine = StartCoroutine(CaptureBackdrop());

        UiNavigation.Select(resumeButton != null ? resumeButton.gameObject : null);
    }

    private void Resume()
    {
        if (state == MenuState.Closed || ReplayOwnsFlow) return;

        state = MenuState.Closed;
        capturing = false;
        captureRow = null;

        if (captureRoutine != null)
        {
            StopCoroutine(captureRoutine);
            captureRoutine = null;
        }

        if (root != null) root.SetActive(false);
        if (canvas != null) canvas.enabled = true;
        SetGameCanvasVisible(true);

        GameFlow.Paused = false;
        GameFlow.PhotoMode = false;
        GameFlow.PhotoModePaused = false;
        GameFlow.InputBlocked = false;
        HudPresence.SetPhotoModeHidden(false);
        EntityAnimationGroup.SyncFlowFrozen();
        PlayerShield.RestoreDeferredCameraAfterFlow();

        // A parry still owns the freeze: keep time stopped and let the parry
        // restart the world when its (suspended) sequence finishes. If the
        // shield was disabled during the interruption, its deferred value is
        // the one that must win over the pause menu's saved zero scale.
        bool deferredRestored = PlayerShield.RestoreDeferredGameplayTimeAfterFlow();
        if (!deferredRestored && !PlayerShield.WorldFrozen && !DeathRunMode.Active)
            Time.timeScale = previousTimeScale;
        GameAudio.SetPitchMultiplier(1f);
        GameAudio.SetMuffled(false);
        ClearBackdrop();
        RestoreBackdropStyle();
    }

    private void ShowMainMenu()
    {
        if (closingExternalSettings) return;
        if (externalBack != null)
        {
            System.Action callback = externalBack;
            externalBack = null;
            CloseExternalSettings(callback);
            return;
        }

        state = MenuState.Main;
        ShowMainPanels();
        UiNavigation.Select(resumeButton != null ? resumeButton.gameObject : null);
    }

    private void CloseExternalSettings(System.Action callback)
    {
        state = MenuState.Closed;
        capturing = false;
        captureRow = null;

        if (captureRoutine != null)
        {
            StopCoroutine(captureRoutine);
            captureRoutine = null;
        }

        bool canAnimate = settingsPanelRect != null && settingsPanelRect.gameObject.activeInHierarchy &&
                          root != null && root.activeInHierarchy;
        if (canAnimate)
        {
            closingExternalSettings = true;
            if (externalSettingsAnimRoutine != null)
            {
                StopCoroutine(externalSettingsAnimRoutine);
                externalSettingsAnimRoutine = null;
            }
            if (settingsPanelGroup != null)
            {
                settingsPanelGroup.blocksRaycasts = false;
                settingsPanelGroup.interactable = false;
            }
            externalSettingsAnimRoutine = StartCoroutine(CloseExternalSettingsRoutine(callback));
            return;
        }

        FinishCloseExternalSettings(callback);
    }

    private void PlayExternalSettingsEntrance()
    {
        if (settingsPanelRect == null) return;
        if (externalSettingsAnimRoutine != null)
        {
            StopCoroutine(externalSettingsAnimRoutine);
            externalSettingsAnimRoutine = null;
        }

        Vector2 offset = new Vector2(90f, 0f);
        settingsPanelRect.anchoredPosition = settingsPanelBasePosition + offset;
        if (settingsPanelGroup != null)
        {
            settingsPanelGroup.alpha = 0f;
            settingsPanelGroup.blocksRaycasts = false;
            settingsPanelGroup.interactable = false;
        }
        externalSettingsAnimRoutine = StartCoroutine(OpenExternalSettingsRoutine());
    }

    private IEnumerator OpenExternalSettingsRoutine()
    {
        const float duration = 0.30f;
        Vector2 start = settingsPanelBasePosition + new Vector2(90f, 0f);
        float elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            float eased = 1f - Mathf.Pow(1f - t, 3f);
            if (settingsPanelRect != null)
                settingsPanelRect.anchoredPosition = Vector2.LerpUnclamped(start, settingsPanelBasePosition, eased);
            if (settingsPanelGroup != null)
            {
                settingsPanelGroup.alpha = Mathf.SmoothStep(0f, 1f, t);
                bool ready = t >= 0.65f;
                settingsPanelGroup.blocksRaycasts = ready;
                settingsPanelGroup.interactable = ready;
            }
            yield return null;
        }

        if (settingsPanelRect != null) settingsPanelRect.anchoredPosition = settingsPanelBasePosition;
        if (settingsPanelGroup != null)
        {
            settingsPanelGroup.alpha = 1f;
            settingsPanelGroup.blocksRaycasts = true;
            settingsPanelGroup.interactable = true;
        }
        externalSettingsAnimRoutine = null;
    }

    private IEnumerator CloseExternalSettingsRoutine(System.Action callback)
    {
        const float duration = 0.18f;
        Vector2 start = settingsPanelRect != null ? settingsPanelRect.anchoredPosition : settingsPanelBasePosition;
        Vector2 end = settingsPanelBasePosition + new Vector2(90f, 0f);
        float startAlpha = settingsPanelGroup != null ? settingsPanelGroup.alpha : 1f;
        float elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            float eased = t * t;
            if (settingsPanelRect != null)
                settingsPanelRect.anchoredPosition = Vector2.LerpUnclamped(start, end, eased);
            if (settingsPanelGroup != null)
                settingsPanelGroup.alpha = Mathf.Lerp(startAlpha, 0f, eased);
            yield return null;
        }

        externalSettingsAnimRoutine = null;
        FinishCloseExternalSettings(callback);
    }

    private void FinishCloseExternalSettings(System.Action callback)
    {
        closingExternalSettings = false;
        if (settingsPanelRect != null) settingsPanelRect.anchoredPosition = settingsPanelBasePosition;
        if (settingsPanelGroup != null)
        {
            settingsPanelGroup.alpha = 1f;
            settingsPanelGroup.blocksRaycasts = true;
            settingsPanelGroup.interactable = true;
        }
        if (root != null) root.SetActive(false);
        if (canvas != null) canvas.enabled = true;
        SetGameCanvasVisible(true);
        ClearBackdrop();
        RestoreBackdropStyle();

        GameFlow.Paused = false;
        EntityAnimationGroup.SyncFlowFrozen();
        // Restore what the caller had: in the main menu gameplay stays blocked.
        GameFlow.InputBlocked = externalPreviousInputBlocked;
        if (callback != null) callback();
    }

    private void ShowMainPanels()
    {
        if (mainPanel != null) mainPanel.SetActive(true);
        if (settingsPanel != null) settingsPanel.SetActive(false);
    }

    private void ShowSettings()
    {
        state = MenuState.Settings;
        if (mainPanel != null) mainPanel.SetActive(false);
        if (settingsPanel != null) settingsPanel.SetActive(true);
        RefreshBindRows();
        RefreshLanguageSelection();
        RefreshGraphicsRows();
        if (root != null && root.activeInHierarchy) FocusSettingsPanel();
    }

    private void FocusSettingsPanel()
    {
        Button target = bindRows.Count > 0 ? bindRows[0].Button : null;
        if (target != null) UiNavigation.Select(target.gameObject);
        else UiNavigation.SelectFirstIn(settingsPanel);
    }

    private void EnterPhotoMode()
    {
        if (state == MenuState.Closed || ReplayOwnsFlow ||
            (photoMode != null && photoMode.Active)) return;

        if (captureRoutine != null)
        {
            StopCoroutine(captureRoutine);
            captureRoutine = null;
        }

        state = MenuState.Closed;
        if (root != null) root.SetActive(false);
        if (canvas != null) canvas.enabled = true;
        SetGameCanvasVisible(false);

        GameFlow.Paused = false;
        GameFlow.InputBlocked = true;
        Time.timeScale = 0f;
        GameAudio.SetPitchMultiplier(1f);
        GameAudio.SetMuffled(false);

        if (photoMode == null)
        {
            photoMode = gameObject.GetComponent<PhotoMode>();
            if (photoMode == null) photoMode = gameObject.AddComponent<PhotoMode>();
        }
        photoMode.Begin(this, previousTimeScale);
    }

    /// <summary>Called by <see cref="PhotoMode"/> when the user leaves photo mode.</summary>
    internal void OnPhotoModeExited()
    {
        if (ReplayOwnsFlow) return;
        // The Escape that closed photo mode must not immediately resume the
        // pause menu when this Update runs later in the same frame.
        suppressEscapeFrame = Time.frameCount;
        GameFlow.PhotoMode = false;
        GameFlow.PhotoModePaused = false;
        GameFlow.Paused = true;
        GameFlow.InputBlocked = true;
        Time.timeScale = 0f;
        GameAudio.SetPitchMultiplier(1f);
        GameAudio.SetMuffled(true);
        PresentPauseMenu();
    }

    private void OnLanguageChanged()
    {
        for (int i = 0; i < localized.Count; i++)
        {
            if (localized[i].Text != null) localized[i].Text.text = localized[i].Source();
        }
        RefreshBindRows();
        RefreshLanguageSelection();
        RefreshGraphicsRows();
        SceneTextLocalization.Apply();
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (mode == LoadSceneMode.Additive) return;
        // Do not let the generic scene reset erase a clock owned by a live
        // parry/death transition. A parry only counts when its component belongs
        // to the newly loaded scene; ACE has its own scene-handle-aware restore.
        bool preserveGameplayClock = DeathRunMode.Active || PlayerShield.IsParryInScene(scene);
        if (photoMode != null && photoMode.Active) photoMode.AbortFromSceneLoad();
        HudPresence.SetPhotoModeHidden(false);
        state = MenuState.Closed;
        capturing = false;
        captureRow = null;

        if (captureRoutine != null)
        {
            StopCoroutine(captureRoutine);
            captureRoutine = null;
        }

        if (root != null) root.SetActive(false);
        if (canvas != null) canvas.enabled = true;
        ClearBackdrop();
        RestoreBackdropStyle();

        gameCanvas = null;
        gameRaycaster = null;

        // Shared camera/focus state is static and would otherwise keep pointing
        // at objects destroyed with the old scene.
        BuildingCameraZoom.ResetForSceneLoad();
        FollowCamera.ResetSharedFocus();

        // ACE owns flow while a replay is loading or playing. Do not overwrite
        // that state here: sceneLoaded handlers can run in either order.
        bool replayOwnsFlow = ReplayManager.IsPlaying || ACEReplayIntegration.IsPlaying ||
                              ACEReplayArchive.HasPendingReplayFor(scene.name) ||
                              ACEReplayIntegration.BlocksPauseMenu;
        if (!replayOwnsFlow)
        {
            GameFlow.Paused = false;
            GameFlow.PhotoMode = false;
            GameFlow.PhotoModePaused = false;
            GameFlow.InputBlocked = scene.name == "Menu" || scene.name == "AlphaIntro" ||
                                    scene.name == "AlphaEnd";
            if (!preserveGameplayClock) Time.timeScale = 1f;
            EntityAnimationGroup.SyncFlowFrozen();
        }
        else if (EntityAnimationGroup.IsReplayActive)
        {
            // ACE retains the flow flags and component ownership during a
            // replay. Drop only stale pause/photo owners from the old scene.
            // A pending-but-not-started replay must keep the existing freeze.
            EntityAnimationGroup.ClearFlowFrozen();
        }
        PlayerShield.RestoreDeferredCameraAfterFlow();
        GameAudio.ResetForSceneLoad();
        GameAudio.SetMuffled(false);
        SceneTextLocalization.Apply();
    }

    private void ResolveGameCanvas()
    {
        if (gameCanvas != null) return;

        Canvas[] canvases = Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include);
        for (int i = 0; i < canvases.Length; i++)
        {
            Canvas candidate = canvases[i];
            if (candidate == null || candidate.renderMode != RenderMode.ScreenSpaceOverlay) continue;
            if (root != null && candidate.gameObject == root) continue;
            if (candidate.name.StartsWith("[")) continue;
            if (candidate.name != "Canvas" && gameCanvas == null) gameCanvas = candidate;
            if (candidate.name == "Canvas") { gameCanvas = candidate; break; }
        }

        if (gameCanvas != null) gameRaycaster = gameCanvas.GetComponent<GraphicRaycaster>();
    }

    private void SetGameCanvasVisible(bool visible)
    {
        ResolveGameCanvas();
        if (gameCanvas != null) gameCanvas.enabled = visible;
        if (gameRaycaster != null) gameRaycaster.enabled = visible;
    }

    private static readonly int BlurSizeId = Shader.PropertyToID("_BlurSize");

    private Material BlurMaterial
    {
        get
        {
            if (blurMaterial != null) return blurMaterial;

            Shader shader = Resources.Load<Shader>("Shaders/UiBackdropBlur");
            if (shader == null || !shader.isSupported)
            {
                Debug.LogWarning("[PauseMenu] Backdrop blur shader is unavailable.");
                return null;
            }

            blurMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            return blurMaterial;
        }
    }

    private IEnumerator CaptureBackdrop()
    {
        yield return new WaitForEndOfFrame();

        Texture2D shot = null;
        try { shot = ScreenCapture.CaptureScreenshotAsTexture(); }
        catch (System.Exception) { shot = null; }

        if (shot == null)
        {
            if (backdrop != null) backdrop.color = new Color(0.10f, 0.12f, 0.25f, 1f);
            if (canvas != null) canvas.enabled = true;
            captureRoutine = null;
            yield break;
        }

        ClearBackdrop();

        // Half resolution is enough for a heavily blurred backdrop, but the blur
        // itself runs at that resolution on every pixel instead of the old 1/24
        // downscale, which is what removed the blocky pixelation.
        int width = Mathf.Max(2, Screen.width / 2);
        int height = Mathf.Max(2, Screen.height / 2);

        backdropRt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
        {
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };
        backdropRt.Create();

        Material material = BlurMaterial;
        if (material != null)
        {
            blurTemp = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            blurTemp.Create();

            Graphics.Blit(shot, backdropRt);

            // Two separable Gaussian passes with a growing radius give a smooth,
            // wide blur without the repeating-box artifacts of a single pass.
            for (int i = 0; i < 2; i++)
            {
                material.SetFloat(BlurSizeId, i == 0 ? 1.6f : 2.8f);
                Graphics.Blit(backdropRt, blurTemp, material, 0);
                Graphics.Blit(blurTemp, backdropRt, material, 1);
            }

            blurTemp.Release();
            Destroy(blurTemp);
            blurTemp = null;
        }
        else
        {
            Graphics.Blit(shot, backdropRt);
        }

        Destroy(shot);

        if (backdrop != null)
        {
            backdrop.texture = backdropRt;
            backdrop.color = Color.white;
        }

        if (canvas != null) canvas.enabled = true;
        captureRoutine = null;
    }

    private void ClearBackdrop()
    {
        if (backdrop != null) backdrop.texture = null;
        if (blurTemp != null)
        {
            blurTemp.Release();
            Destroy(blurTemp);
            blurTemp = null;
        }
        if (backdropRt != null)
        {
            backdropRt.Release();
            Destroy(backdropRt);
            backdropRt = null;
        }
    }

    /// <summary>Main-menu settings: show the scene as-is, without a blur layer.</summary>
    private void ApplyMenuBackdropStyle()
    {
        if (backdrop != null)
        {
            backdrop.texture = null;
            backdrop.enabled = false;
        }
        if (tint != null) tint.enabled = false;
        if (dim != null) dim.enabled = false;
    }

    /// <summary>Restores the gameplay pause backdrop layers after menu settings.</summary>
    private void RestoreBackdropStyle()
    {
        if (backdrop != null) backdrop.enabled = true;
        if (tint != null) tint.enabled = true;
        if (dim != null) dim.enabled = true;
    }

    // ------------------------------------------------------------------ UI ---

    private void BuildUI()
    {
        root = RuntimeUI.CreateCanvas("[PauseMenu]", CanvasOrder);
        Object.DontDestroyOnLoad(root);
        canvas = root.GetComponent<Canvas>();

        RectTransform backdropRect = RuntimeUI.Rect(root.transform, "Backdrop");
        RuntimeUI.Stretch(backdropRect);
        backdrop = RuntimeUI.AddRawImage(backdropRect, Color.white);

        RectTransform tintRect = RuntimeUI.Rect(root.transform, "BluePinkTint");
        RuntimeUI.Stretch(tintRect);
        tint = RuntimeUI.AddRawImage(tintRect, Color.white);
        gradient = RuntimeUI.CreateVerticalGradient(
            new Color(0f, 0f, 1f, 0.62f),
            new Color(1f, 0f, 1f, 0.62f));
        tint.texture = gradient;

        RectTransform dimRect = RuntimeUI.Rect(root.transform, "Dim");
        RuntimeUI.Stretch(dimRect);
        dim = RuntimeUI.AddImage(dimRect, new Color(0.02f, 0.02f, 0.06f, 0.18f));

        BuildMainPanel(root.transform);
        BuildSettingsPanel(root.transform);
        AttachUiSounds(root.transform);
    }

    private TMP_Text Bind(TMP_Text text, System.Func<string> source)
    {
        localized.Add(new LocalizedLabel { Text = text, Source = source });
        text.text = source();
        return text;
    }

    private void BuildMainPanel(Transform parent)
    {
        // Same window as Saves and Settings: an opaque dark panel with a
        // left-aligned display-font title and full-width rows underneath.
        RectTransform panel = RuntimeUI.Rect(parent, "MainPanel");
        RuntimeUI.Place(panel, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1500f, 1000f));
        Image mainPanelImage = RuntimeUI.AddImage(panel, PanelColor, true);
        mainPanelImage.sprite = RuntimeUI.RoundedPanelSprite;
        mainPanelImage.type = Image.Type.Sliced;
        LavaLampMaterial.TryApplyBackground(mainPanelImage);
        mainPanel = panel.gameObject;

        RectTransform titleRect = RuntimeUI.Rect(panel, "Title");
        RuntimeUI.Place(titleRect, new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 1f), new Vector2(40f, -26f), new Vector2(900f, 92f));
        TMP_Text title = RuntimeUI.AddText(titleRect, string.Empty, 76f, TextAlignmentOptions.Left, HeaderColor);
        title.margin = new Vector4(8f, 0f, 0f, 0f);
        Bind(title, () => Localization.T("Пауза"));

        RectTransform buttons = RuntimeUI.Rect(panel, "Buttons");
        RuntimeUI.Place(buttons, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), new Vector2(0f, -70f), new Vector2(1300f, 800f));
        VerticalLayoutGroup layout = buttons.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.spacing = 18f;
        layout.padding = new RectOffset(0, 0, 0, 0);
        layout.childAlignment = TextAnchor.MiddleCenter;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        TextMeshProUGUI label;
        Button resume = MakeMenuButton(buttons, "Продолжить", 52f, ButtonAccent, out label);
        MenuButtonHover.Ensure(resume, "play");
        resumeButton = resume;
        Bind(label, () => Localization.T("Продолжить"));
        resume.onClick.AddListener(Resume);

        Button settings = MakeMenuButton(buttons, "Настройки", 52f, ButtonColor, out label);
        MenuButtonHover.Ensure(settings, "settings");
        Bind(label, () => Localization.T("Настройки"));
        settings.onClick.AddListener(ShowSettings);

        Button photo = MakeMenuButton(buttons, "Фото режим", 52f, ButtonColor, out label);
        MenuButtonHover.Ensure(photo, "photo");
        Bind(label, () => Localization.T("Фото режим"));
        photo.onClick.AddListener(EnterPhotoMode);

        Button exit = MakeMenuButton(buttons, "Выход в главное меню", 46f, ButtonColor, out label);
        MenuButtonHover.Ensure(exit, "exit");
        Bind(label, () => Localization.T("Выход в главное меню"));
        exit.onClick.AddListener(ExitToMainMenu);
    }

    /// <summary>
    /// Leaves the paused game and returns to the main menu scene. The pause
    /// screen closes exactly like Resume, so time, audio and input are restored
    /// before the scene loads.
    /// </summary>
    private void ExitToMainMenu()
    {
        if (state == MenuState.Closed) return;
        Resume();
        SceneFade.LoadScene("Menu");
    }

    private Button MakeMenuButton(Transform parent, string text, float fontSize, Color color,
        out TextMeshProUGUI label, float preferredHeight = 150f)
    {
        RectTransform rect = RuntimeUI.Rect(parent, "Button");
        LayoutElement element = rect.gameObject.AddComponent<LayoutElement>();
        element.preferredHeight = preferredHeight;
        element.minHeight = preferredHeight;
        element.flexibleHeight = 0f;
        label = null;
        return RuntimeUI.AddButton(rect, text, fontSize, color, out label);
    }

    private void BuildSettingsPanel(Transform parent)
    {
        RectTransform panel = RuntimeUI.Rect(parent, "SettingsPanel");
        RuntimeUI.Place(panel, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1500f, 1000f));
        Image settingsPanelImage = RuntimeUI.AddImage(panel, SettingsPanelColor, true);
        settingsPanelImage.sprite = RuntimeUI.RoundedPanelSprite;
        settingsPanelImage.type = Image.Type.Sliced;
        LavaLampMaterial.TryApplyBackground(settingsPanelImage);
        settingsPanel = panel.gameObject;
        settingsPanelRect = panel;
        settingsPanelBasePosition = panel.anchoredPosition;
        settingsPanelGroup = panel.gameObject.AddComponent<CanvasGroup>();

        RectTransform titleRect = RuntimeUI.Rect(panel, "Title");
        RuntimeUI.Place(titleRect, new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 1f), new Vector2(154f, -26f), new Vector2(780f, 96f));
        TMP_Text title = RuntimeUI.AddText(titleRect, string.Empty, 76f, TextAlignmentOptions.Left, TextColor);
        title.margin = new Vector4(8f, 0f, 0f, 0f);
        Bind(title, () => Localization.T("Настройки"));

        RectTransform backRect = RuntimeUI.Rect(panel, "Back");
        RuntimeUI.Place(backRect, new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 1f), new Vector2(30f, -24f), new Vector2(98f, 98f));
        Button back = RuntimeUI.AddButton(backRect, string.Empty, 34f, SettingsButtonColor, out _);
        MenuButtonHover.Ensure(back, "back", true, 64f);
        back.onClick.AddListener(ShowMainMenu);

        RectTransform scrollArea = RuntimeUI.Rect(panel, "ScrollArea");
        RuntimeUI.Stretch(scrollArea, 25f, 25f, 25f, 138f);
        ScrollRect scroll = scrollArea.gameObject.AddComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 52f;
        scroll.inertia = true;

        RectTransform viewport = RuntimeUI.Rect(scrollArea, "Viewport");
        RuntimeUI.Stretch(viewport);
        RuntimeUI.AddImage(viewport, new Color(0f, 0f, 0f, 0.10f), true);
        viewport.gameObject.AddComponent<RectMask2D>();
        ScrollWheelRelay wheelRelay = viewport.gameObject.AddComponent<ScrollWheelRelay>();
        wheelRelay.Configure(scroll);

        settingsContent = RuntimeUI.Rect(viewport, "Content");
        settingsContent.anchorMin = new Vector2(0f, 1f);
        settingsContent.anchorMax = new Vector2(1f, 1f);
        settingsContent.pivot = new Vector2(0.5f, 1f);
        settingsContent.anchoredPosition = Vector2.zero;
        settingsContent.sizeDelta = Vector2.zero;

        VerticalLayoutGroup contentLayout = settingsContent.gameObject.AddComponent<VerticalLayoutGroup>();
        contentLayout.padding = new RectOffset(0, 0, 8, 16);
        contentLayout.spacing = 16f;
        contentLayout.childAlignment = TextAnchor.UpperLeft;
        contentLayout.childControlWidth = true;
        contentLayout.childControlHeight = true;
        contentLayout.childForceExpandWidth = true;
        contentLayout.childForceExpandHeight = false;

        ContentSizeFitter fitter = settingsContent.gameObject.AddComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        scroll.viewport = viewport;
        scroll.content = settingsContent;
        ScrollSelectionIntoView follower = scrollArea.gameObject.AddComponent<ScrollSelectionIntoView>();
        follower.Configure(scroll, viewport, settingsContent);

        AddHeader("Управление", 58f, "controls");
        AddHeader("Игрок 1 (Blu/Love)", 42f);
        AddBindRow(ControlLayout.Player1Standard, PlayerAction.Right);
        AddBindRow(ControlLayout.Player1Standard, PlayerAction.Left);
        AddBindRow(ControlLayout.Player1Standard, PlayerAction.Jump);
        AddBindRow(ControlLayout.Player1Standard, PlayerAction.Dash);
        AddBindRow(ControlLayout.Player1Standard, PlayerAction.Crouch);
        AddBindRow(ControlLayout.Player1Standard, PlayerAction.Interact);
        AddBindRow(ControlLayout.Player1Standard, PlayerAction.Run);
        AddBindRow(ControlLayout.Player1Standard, PlayerAction.Heal);
        AddBindRow(ControlLayout.Player1Standard, PlayerAction.Merge);
        AddBindRow(ControlLayout.Player1Standard, PlayerAction.Attack);
        AddBindRow(ControlLayout.Player1Standard, PlayerAction.Shield);

        AddHeader("Игрок 2 (Rose)", 42f);
        AddBindRow(ControlLayout.Player2Arrows, PlayerAction.Right);
        AddBindRow(ControlLayout.Player2Arrows, PlayerAction.Left);
        AddBindRow(ControlLayout.Player2Arrows, PlayerAction.Jump);
        AddBindRow(ControlLayout.Player2Arrows, PlayerAction.Dash);
        AddBindRow(ControlLayout.Player2Arrows, PlayerAction.Crouch);
        AddBindRow(ControlLayout.Player2Arrows, PlayerAction.Interact);
        AddBindRow(ControlLayout.Player2Arrows, PlayerAction.Run);

        AddHeader("Язык", 58f, "language");
        AddLanguageRow();

        AddHeader("Звук", 58f, "sound");
        AddVolumeRow("Общая громкость", GameSettings.MasterVolume, GameSettings.SetMasterVolume);
        AddVolumeRow("Громкость музыки", GameSettings.MusicVolume, GameSettings.SetMusicVolume);
        AddVolumeRow("Громкость эффектов", GameSettings.SfxVolume, GameSettings.SetSfxVolume);

        AddHeader("Геймплей", 58f);
        AddToggleRow("Показатель урона",
            () => GameSettings.DamageNumbersEnabled ? 1 : 0,
            value => GameSettings.SetDamageNumbersEnabled(value == 1));
        AddToggleRow("Игровое время",
            () => GameSettings.GameTimeEnabled ? 1 : 0,
            value => GameSettings.SetGameTimeEnabled(value == 1));

        AddHeader("Графика", 58f, "graphics");
        AddChoiceRow("Качество графики", new[] { "Низкое", "Среднее", "Высокое", "Ультра" },
            () => (int)GameSettings.Quality,
            value => GameSettings.SetQuality((GraphicsQuality)value));
        AddRenderScaleRow();
        AddChoiceRow("Сглаживание", new[] { "Выкл", "2x", "4x", "8x" },
            () => AntiAliasingIndex(GameSettings.AntiAliasing),
            value => GameSettings.SetAntiAliasing(AntiAliasingSamples(value)));
        AddToggleRow("Тени",
            () => GameSettings.Shadows ? 1 : 0,
            value => GameSettings.SetShadows(value == 1));
        AddToggleRow("Вертикальная синхронизация",
            () => GameSettings.VSync ? 1 : 0,
            value => GameSettings.SetVSync(value == 1));
        AddToggleRow("Полноэкранный режим",
            () => GameSettings.Fullscreen ? 1 : 0,
            value => GameSettings.SetFullscreen(value == 1));
        AddChoiceRow("Ограничение FPS", new[] { "30", "60", "120", "144", "Без ограничения" },
            () => FpsLimitIndex(GameSettings.FpsLimit),
            value => GameSettings.SetFpsLimit(FpsLimitValue(value)));

        RefreshGraphicsRows();

        // Force the dynamic layout to settle before the first wheel event. The
        // content is much taller than the viewport, so a stale zero-height
        // bounds calculation would clamp scrolling before the final rows.
        Canvas.ForceUpdateCanvases();
        LayoutRebuilder.ForceRebuildLayoutImmediate(settingsContent);
        scroll.verticalNormalizedPosition = 1f;
        scroll.StopMovement();
    }

    private void AddHeader(string source, float size, string iconName = null)
    {
        RectTransform rect = RuntimeUI.Rect(settingsContent, "Header");
        LayoutElement element = rect.gameObject.AddComponent<LayoutElement>();
        element.preferredHeight = size + 26f;
        element.minHeight = size + 26f;
        element.flexibleHeight = 0f;

        float leftMargin = 12f;
        Sprite icon = string.IsNullOrEmpty(iconName) ? null : MenuButtonHover.LoadIconSprite(iconName);
        if (icon != null)
        {
            float iconSize = Mathf.Clamp(size * 0.86f, 34f, 52f);
            RectTransform iconRect = RuntimeUI.Rect(rect, "Icon");
            RuntimeUI.Place(iconRect, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0.5f, 0.5f), new Vector2(12f + iconSize * 0.5f, 0f),
                new Vector2(iconSize, iconSize));
            Image iconImage = RuntimeUI.AddImage(iconRect, Color.white);
            iconImage.sprite = icon;
            iconImage.preserveAspect = true;
            iconImage.raycastTarget = false;
            leftMargin = 12f + iconSize + 14f;
        }

        TMP_Text text = RuntimeUI.AddText(rect, string.Empty, size, TextAlignmentOptions.Left, HeaderColor);
        text.margin = new Vector4(leftMargin, 0f, 0f, 0f);
        Bind(text, () => Localization.T(source));
    }

    private RectTransform AddRow(float height, TextAnchor alignment = TextAnchor.MiddleLeft)
    {
        RectTransform row = RuntimeUI.Rect(settingsContent, "Row");
        LayoutElement element = row.gameObject.AddComponent<LayoutElement>();
        element.preferredHeight = height;
        element.minHeight = height;
        element.flexibleHeight = 0f;

        // Translucent dark rounded row matching the updated windows.
        RuntimeUI.AddRoundedPanel(row, SettingsRowColor, false);

        HorizontalLayoutGroup layout = row.gameObject.AddComponent<HorizontalLayoutGroup>();
        layout.spacing = 20f;
        layout.padding = new RectOffset(28, 28, 8, 8);
        layout.childAlignment = alignment;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;
        return row;
    }

    private void AddBindRow(ControlLayout layout, PlayerAction action)
    {
        RectTransform row = AddRow(104f);

        RectTransform labelRect = RuntimeUI.Rect(row, "Action");
        LayoutElement labelElement = labelRect.gameObject.AddComponent<LayoutElement>();
        labelElement.flexibleWidth = 1f;
        labelElement.minWidth = 500f;
        labelElement.preferredHeight = 88f;
        labelElement.minHeight = 88f;
        labelElement.flexibleHeight = 0f;
        TMP_Text label = RuntimeUI.AddText(labelRect, string.Empty, 42f, TextAlignmentOptions.Left, TextColor);
        label.margin = new Vector4(14f, 0f, 0f, 0f);
        Bind(label, () => Localization.ActionLabel(action));

        RectTransform keyRect = RuntimeUI.Rect(row, "Key");
        LayoutElement keyElement = keyRect.gameObject.AddComponent<LayoutElement>();
        keyElement.preferredWidth = 390f;
        keyElement.minWidth = 300f;
        keyElement.flexibleWidth = 0f;
        keyElement.preferredHeight = 78f;
        keyElement.minHeight = 78f;
        keyElement.flexibleHeight = 0f;

        TextMeshProUGUI keyLabel;
        Button button = RuntimeUI.AddButton(keyRect, string.Empty, 38f, SettingsButtonColor, out keyLabel);
        MenuButtonHover.Ensure(button);

        BindRow bindRow = new BindRow
        {
            Layout = layout,
            Action = action,
            KeyText = keyLabel,
            Button = button,
            Background = keyRect.GetComponent<Image>()
        };
        bindRows.Add(bindRow);
        button.onClick.AddListener(() => BeginCapture(bindRow));
    }

    private void AddLanguageRow()
    {
        RectTransform row = AddRow(112f, TextAnchor.MiddleCenter);

        RectTransform ruRect = RuntimeUI.Rect(row, "Russian");
        LayoutElement ruElement = ruRect.gameObject.AddComponent<LayoutElement>();
        ruElement.preferredWidth = 380f;
        ruElement.minWidth = 260f;
        ruElement.preferredHeight = 86f;
        ruElement.minHeight = 86f;
        ruElement.flexibleWidth = 0f;
        ruElement.flexibleHeight = 0f;
        TextMeshProUGUI ruLabel;
        Button ruButton = RuntimeUI.AddButton(ruRect, string.Empty, 42f, SettingsButtonColor, out ruLabel);
        MenuButtonHover.Ensure(ruButton);
        Bind(ruLabel, () => Localization.T("Русский"));
        ruButton.onClick.AddListener(() => SetLanguage(GameLanguage.Russian));
        languageRuImage = ruRect.GetComponent<Image>();

        RectTransform enRect = RuntimeUI.Rect(row, "English");
        LayoutElement enElement = enRect.gameObject.AddComponent<LayoutElement>();
        enElement.preferredWidth = 380f;
        enElement.minWidth = 260f;
        enElement.preferredHeight = 86f;
        enElement.minHeight = 86f;
        enElement.flexibleWidth = 0f;
        enElement.flexibleHeight = 0f;
        TextMeshProUGUI enLabel;
        Button enButton = RuntimeUI.AddButton(enRect, string.Empty, 42f, SettingsButtonColor, out enLabel);
        MenuButtonHover.Ensure(enButton);
        Bind(enLabel, () => Localization.T("Английский"));
        enButton.onClick.AddListener(() => SetLanguage(GameLanguage.English));
        languageEnImage = enRect.GetComponent<Image>();
    }

    private void AddVolumeRow(string source, float value, System.Action<float> setter)
    {
        RectTransform row = AddRow(110f);

        RectTransform labelRect = RuntimeUI.Rect(row, "Label");
        LayoutElement labelElement = labelRect.gameObject.AddComponent<LayoutElement>();
        labelElement.preferredWidth = 760f;
        labelElement.minWidth = 420f;
        labelElement.flexibleWidth = 0f;
        labelElement.preferredHeight = 88f;
        labelElement.minHeight = 88f;
        labelElement.flexibleHeight = 0f;
        TMP_Text label = RuntimeUI.AddText(labelRect, string.Empty, 42f, TextAlignmentOptions.Left, TextColor);
        label.margin = new Vector4(14f, 0f, 0f, 0f);
        Bind(label, () => Localization.T(source));

        RectTransform sliderRect = RuntimeUI.Rect(row, "Slider");
        LayoutElement sliderElement = sliderRect.gameObject.AddComponent<LayoutElement>();
        sliderElement.flexibleWidth = 1f;
        sliderElement.minWidth = 300f;
        sliderElement.preferredHeight = 56f;
        sliderElement.minHeight = 56f;
        sliderElement.flexibleHeight = 0f;

        TextMeshProUGUI valueLabel;
        Slider slider = RuntimeUI.AddSlider(sliderRect, value, out valueLabel, 34f, 92f);
        slider.onValueChanged.AddListener(v =>
        {
            setter(v);
            GameAudio.Apply();
            if (valueLabel != null) valueLabel.text = Mathf.RoundToInt(v * 100f) + "%";
        });
    }

    private void AddChoiceRow(string source, string[] options,
        System.Func<int> getIndex, System.Action<int> setIndex)
    {
        RectTransform row = AddRow(110f);

        RectTransform labelRect = RuntimeUI.Rect(row, "Label");
        LayoutElement labelElement = labelRect.gameObject.AddComponent<LayoutElement>();
        labelElement.preferredWidth = 760f;
        labelElement.minWidth = 420f;
        labelElement.flexibleWidth = 0f;
        labelElement.preferredHeight = 88f;
        labelElement.minHeight = 88f;
        labelElement.flexibleHeight = 0f;
        TMP_Text label = RuntimeUI.AddText(labelRect, string.Empty, 42f, TextAlignmentOptions.Left, TextColor);
        label.margin = new Vector4(14f, 0f, 0f, 0f);
        Bind(label, () => Localization.T(source));

        RectTransform valueRect = RuntimeUI.Rect(row, "Value");
        LayoutElement valueElement = valueRect.gameObject.AddComponent<LayoutElement>();
        valueElement.flexibleWidth = 1f;
        valueElement.minWidth = 300f;
        valueElement.preferredHeight = 78f;
        valueElement.minHeight = 78f;
        valueElement.flexibleHeight = 0f;

        TextMeshProUGUI valueLabel;
        Button button = RuntimeUI.AddButton(valueRect, string.Empty, 38f, SettingsButtonColor, out valueLabel);
        MenuButtonHover.Ensure(button, "chevron_right");
        button.onClick.AddListener(() =>
        {
            int current = Mathf.Clamp(getIndex(), 0, options.Length - 1);
            setIndex((current + 1) % options.Length);
            RefreshGraphicsRows();
        });

        ChoiceRow choiceRow = new ChoiceRow
        {
            ValueText = valueLabel,
            Describe = () => Localization.T(options[Mathf.Clamp(getIndex(), 0, options.Length - 1)])
        };
        choiceRows.Add(choiceRow);
        valueLabel.text = choiceRow.Describe();
    }

    private void AddToggleRow(string source, System.Func<int> getIndex, System.Action<int> setIndex)
    {
        RectTransform row = AddRow(110f);

        RectTransform labelRect = RuntimeUI.Rect(row, "Label");
        LayoutElement labelElement = labelRect.gameObject.AddComponent<LayoutElement>();
        labelElement.preferredWidth = 760f;
        labelElement.minWidth = 420f;
        labelElement.flexibleWidth = 0f;
        labelElement.preferredHeight = 88f;
        labelElement.minHeight = 88f;
        labelElement.flexibleHeight = 0f;
        TMP_Text label = RuntimeUI.AddText(labelRect, string.Empty, 42f, TextAlignmentOptions.Left, TextColor);
        label.margin = new Vector4(14f, 0f, 0f, 0f);
        Bind(label, () => Localization.T(source));

        RectTransform controlRect = RuntimeUI.Rect(row, "Toggle");
        LayoutElement controlElement = controlRect.gameObject.AddComponent<LayoutElement>();
        controlElement.flexibleWidth = 1f;
        controlElement.minWidth = 280f;
        controlElement.preferredWidth = 300f;
        controlElement.preferredHeight = 68f;
        controlElement.minHeight = 68f;
        controlElement.flexibleHeight = 0f;

        RectTransform stateRect = RuntimeUI.Rect(controlRect, "State");
        RuntimeUI.Place(stateRect, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
            new Vector2(1f, 0.5f), new Vector2(-(176f + 18f), 0f), new Vector2(190f, 60f));
        TMP_Text stateLabel = RuntimeUI.AddText(stateRect, string.Empty, 36f,
            TextAlignmentOptions.MidlineRight, new Color(0.86f, 0.88f, 1f, 0.92f));

        RectTransform trackRect = RuntimeUI.Rect(controlRect, "Track");
        RuntimeUI.Place(trackRect, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
            new Vector2(1f, 0.5f), Vector2.zero, new Vector2(176f, 68f));
        Image trackImage = RuntimeUI.AddImage(trackRect, ToggleOffColor, true);
        trackImage.sprite = RuntimeUI.PillSprite;

        Button button = trackRect.gameObject.AddComponent<Button>();
        button.targetGraphic = trackImage;
        ColorBlock colors = button.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(1.12f, 1.12f, 1.12f, 1f);
        colors.pressedColor = new Color(0.85f, 0.85f, 0.9f, 1f);
        colors.selectedColor = new Color(1.06f, 1.06f, 1.06f, 1f);
        colors.disabledColor = new Color(0.5f, 0.5f, 0.5f, 0.6f);
        colors.fadeDuration = 0.08f;
        button.colors = colors;

        RectTransform knob = RuntimeUI.Rect(trackRect, "Knob");
        RuntimeUI.Place(knob, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), new Vector2(-54f, 0f), new Vector2(52f, 52f));
        Image knobImage = RuntimeUI.AddImage(knob, Color.white);
        knobImage.sprite = RuntimeUI.CircleSprite;
        knobImage.raycastTarget = false;

        // Hovering the pill gets the same PinkBlue lava mask as every other
        // menu button; the knob stays visible above it.
        MenuButtonHover.Ensure(button);

        int initial = getIndex() != 0 ? 1 : 0;
        ToggleRow toggleRow = new ToggleRow
        {
            StateText = stateLabel,
            Track = trackImage,
            Knob = knob,
            Get = getIndex,
            Describe = () => Localization.T(getIndex() != 0 ? "Вкл" : "Выкл"),
            Amount = initial,
            Target = initial
        };
        toggleRows.Add(toggleRow);
        stateLabel.text = toggleRow.Describe();

        button.onClick.AddListener(() =>
        {
            int current = Mathf.Clamp(getIndex(), 0, 1);
            setIndex(current == 0 ? 1 : 0);
            RefreshGraphicsRows();
        });
        RefreshToggleVisual(toggleRow, toggleRow.Amount);
    }

    private void UpdateToggleAnimations(float deltaTime, bool updateVisuals)
    {
        if (toggleRows.Count == 0) return;
        float step = Mathf.Max(0.0001f, deltaTime) * 9f;
        for (int i = 0; i < toggleRows.Count; i++)
        {
            ToggleRow row = toggleRows[i];
            if (row == null || row.Track == null || row.Get == null) continue;
            float target = row.Get() != 0 ? 1f : 0f;
            row.Target = target;
            row.Amount = Mathf.MoveTowards(row.Amount, target, step);
            if (updateVisuals) RefreshToggleVisual(row, row.Amount);
        }
    }

    private void RefreshToggleVisuals()
    {
        for (int i = 0; i < toggleRows.Count; i++)
        {
            ToggleRow row = toggleRows[i];
            if (row != null && row.Track != null)
                RefreshToggleVisual(row, row.Amount);
        }
    }

    private static void RefreshToggleVisual(ToggleRow row, float amount)
    {
        if (row == null) return;
        float eased = amount * amount * (3f - 2f * amount);
        if (row.Track != null)
        {
            Color track = Color.Lerp(ToggleOffColor, ToggleOnColor, eased);
            track.a = 1f;
            if (!row.Track.color.Equals(track)) row.Track.color = track;
        }
        if (row.Knob != null)
        {
            Vector2 position = new Vector2(Mathf.Lerp(-54f, 54f, eased), 0f);
            if (!row.Knob.anchoredPosition.Equals(position)) row.Knob.anchoredPosition = position;
            Image knobImage = row.Knob.GetComponent<Image>();
            if (knobImage != null)
            {
                float tone = Mathf.Lerp(0.82f, 1f, eased);
                Color color = new Color(tone, tone, tone, 1f);
                if (!knobImage.color.Equals(color)) knobImage.color = color;
            }
        }
    }

    private void AddRenderScaleRow()
    {
        RectTransform row = AddRow(110f);

        RectTransform labelRect = RuntimeUI.Rect(row, "Label");
        LayoutElement labelElement = labelRect.gameObject.AddComponent<LayoutElement>();
        labelElement.preferredWidth = 760f;
        labelElement.minWidth = 420f;
        labelElement.flexibleWidth = 0f;
        labelElement.preferredHeight = 88f;
        labelElement.minHeight = 88f;
        labelElement.flexibleHeight = 0f;
        TMP_Text label = RuntimeUI.AddText(labelRect, string.Empty, 42f, TextAlignmentOptions.Left, TextColor);
        label.margin = new Vector4(14f, 0f, 0f, 0f);
        Bind(label, () => Localization.T("Масштаб рендера"));

        RectTransform sliderRect = RuntimeUI.Rect(row, "Slider");
        LayoutElement sliderElement = sliderRect.gameObject.AddComponent<LayoutElement>();
        sliderElement.flexibleWidth = 1f;
        sliderElement.minWidth = 300f;
        sliderElement.preferredHeight = 56f;
        sliderElement.minHeight = 56f;
        sliderElement.flexibleHeight = 0f;

        TextMeshProUGUI valueLabel;
        // Slider is authored 0..1; remap to the 0.5..1.5 render-scale range.
        Slider slider = RuntimeUI.AddSlider(sliderRect,
            Mathf.InverseLerp(0.5f, 1.5f, GameSettings.RenderScale), out valueLabel, 34f, 92f);
        renderScaleSlider = slider;
        renderScaleLabel = valueLabel;
        valueLabel.text = Mathf.RoundToInt(GameSettings.RenderScale * 100f) + "%";
        slider.onValueChanged.AddListener(v =>
        {
            float scale = Mathf.Lerp(0.5f, 1.5f, v);
            GameSettings.SetRenderScale(scale);
            if (valueLabel != null) valueLabel.text = Mathf.RoundToInt(scale * 100f) + "%";
            RefreshGraphicsRows();
        });
    }

    private void RefreshGraphicsRows()
    {
        for (int i = 0; i < choiceRows.Count; i++)
        {
            ChoiceRow row = choiceRows[i];
            if (row.ValueText != null && row.Describe != null)
                row.ValueText.text = row.Describe();
        }

        for (int i = 0; i < toggleRows.Count; i++)
        {
            ToggleRow row = toggleRows[i];
            if (row != null && row.StateText != null && row.Describe != null)
                row.StateText.text = row.Describe();
        }

        if (renderScaleSlider != null)
            renderScaleSlider.SetValueWithoutNotify(
                Mathf.InverseLerp(0.5f, 1.5f, GameSettings.RenderScale));
        if (renderScaleLabel != null)
            renderScaleLabel.text = Mathf.RoundToInt(GameSettings.RenderScale * 100f) + "%";
    }

    private static int AntiAliasingIndex(int samples)
    {
        switch (samples)
        {
            case 2: return 1;
            case 4: return 2;
            case 8: return 3;
            default: return 0;
        }
    }

    private static int AntiAliasingSamples(int index)
    {
        switch (index)
        {
            case 1: return 2;
            case 2: return 4;
            case 3: return 8;
            default: return 0;
        }
    }

    private static int FpsLimitIndex(int limit)
    {
        switch (limit)
        {
            case 30: return 0;
            case 60: return 1;
            case 120: return 2;
            case 144: return 3;
            default: return 4;
        }
    }

    private static int FpsLimitValue(int index)
    {
        switch (index)
        {
            case 0: return 30;
            case 1: return 60;
            case 2: return 120;
            case 3: return 144;
            default: return 0;
        }
    }

    private static void AttachUiSounds(Transform root)
    {
        if (root == null) return;
        Button[] buttons = root.GetComponentsInChildren<Button>(true);
        for (int i = 0; i < buttons.Length; i++)
        {
            Button button = buttons[i];
            if (button == null) continue;
            button.onClick.AddListener(() => GameSfx.Play("UIClick", 0.45f, 0.02f));
        }
    }

    private void SetLanguage(GameLanguage language)
    {
        GameSettings.SetLanguage(language);
        RefreshLanguageSelection();
    }

    private void RefreshLanguageSelection()
    {
        Color active = SettingsButtonAccent;
        Color inactive = SettingsButtonColor;
        if (languageRuImage != null)
            languageRuImage.color = GameSettings.Language == GameLanguage.Russian ? active : inactive;
        if (languageEnImage != null)
            languageEnImage.color = GameSettings.Language == GameLanguage.English ? active : inactive;
    }

    private void RefreshBindRows()
    {
        for (int i = 0; i < bindRows.Count; i++)
        {
            BindRow row = bindRows[i];
            if (row.KeyText == null) continue;
            if (capturing && captureRow == row)
            {
                row.KeyText.text = Localization.T("Нажмите клавишу...");
                continue;
            }
            row.KeyText.text = Localization.KeyLabel(GameSettings.GetKey(row.Layout, row.Action));
        }
    }

    private void BeginCapture(BindRow row)
    {
        if (row == null) return;
        capturing = true;
        captureRow = row;
        RefreshBindRows();
    }

    private void HandleCaptureInput()
    {
        if (EscapePressed())
        {
            capturing = false;
            captureRow = null;
            RefreshBindRows();
            return;
        }

        KeyCode key = ReadAnyKeyDown();
        if (key == KeyCode.None) return;

        if (captureRow != null)
            GameSettings.SetKey(captureRow.Layout, captureRow.Action, key);

        capturing = false;
        captureRow = null;
        RefreshBindRows();
    }

    // --------------------------------------------------------------- input ---

    private static bool PauseKeyPressed()
    {
        // Escape toggles the pause menu in gameplay. Modal panels (key capture,
        // photo mode, cheat menu, replay viewer, main menu) consume Escape in
        // their own Update before the pause screen sees it.
#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame) return true;
#endif
        try { return Input.GetKeyDown(KeyCode.Escape); }
        catch (System.InvalidOperationException) { return false; }
    }

    private static bool EscapePressed()
    {
#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame) return true;
#endif
        try { return Input.GetKeyDown(KeyCode.Escape); }
        catch (System.InvalidOperationException) { return false; }
    }

    private static KeyCode ReadAnyKeyDown()
    {
        try
        {
            System.Array values = System.Enum.GetValues(typeof(KeyCode));
            for (int i = 0; i < values.Length; i++)
            {
                KeyCode key = (KeyCode)values.GetValue(i);
                if (key == KeyCode.None || key == KeyCode.Escape) continue;
                if ((int)key >= (int)KeyCode.JoystickButton0) continue;
                if (Input.GetKeyDown(key)) return key;
            }
        }
        catch (System.InvalidOperationException) { }

#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse != null)
        {
            if (mouse.leftButton.wasPressedThisFrame) return KeyCode.Mouse0;
            if (mouse.rightButton.wasPressedThisFrame) return KeyCode.Mouse1;
            if (mouse.middleButton.wasPressedThisFrame) return KeyCode.Mouse2;
        }

        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
        {
            foreach (UnityEngine.InputSystem.Controls.KeyControl control in keyboard.allKeys)
            {
                if (control == null || !control.wasPressedThisFrame) continue;
                if (TryMapSystemKey(control.keyCode, out KeyCode mapped)) return mapped;
            }
        }
#endif
        return KeyCode.None;
    }

#if ENABLE_INPUT_SYSTEM
    private static bool TryMapSystemKey(Key key, out KeyCode mapped)
    {
        switch (key)
        {
            case Key.Enter: mapped = KeyCode.Return; return true;
            case Key.NumpadEnter: mapped = KeyCode.KeypadEnter; return true;
            case Key.LeftCtrl: mapped = KeyCode.LeftControl; return true;
            case Key.RightCtrl: mapped = KeyCode.RightControl; return true;
            case Key.LeftShift: mapped = KeyCode.LeftShift; return true;
            case Key.RightShift: mapped = KeyCode.RightShift; return true;
            case Key.LeftAlt: mapped = KeyCode.LeftAlt; return true;
            case Key.RightAlt: mapped = KeyCode.RightAlt; return true;
            case Key.Space: mapped = KeyCode.Space; return true;
        }

        string name = key.ToString();
        if (name.StartsWith("Digit") && int.TryParse(name.Substring(5), out int digit))
        {
            mapped = (KeyCode)((int)KeyCode.Alpha0 + digit);
            return true;
        }
        if (name.StartsWith("Numpad") && int.TryParse(name.Substring(6), out int numpad))
        {
            mapped = (KeyCode)((int)KeyCode.Keypad0 + numpad);
            return true;
        }

        return System.Enum.TryParse(name, out mapped);
    }
#endif
}
