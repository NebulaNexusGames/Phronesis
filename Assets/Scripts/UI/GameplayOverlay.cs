using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Persistent, scene-independent debug/gameplay readouts. F3 toggles the FPS
/// counter in every scene. The game-time label follows the gameplay HUD's
/// visibility and is controlled by the Gameplay setting.
/// </summary>
[DefaultExecutionOrder(1000)]
public sealed class GameplayOverlay : MonoBehaviour
{
    private const int CanvasOrder = 1000;
    private static GameplayOverlay instance;

    private TextMeshProUGUI fpsLabel;
    private TextMeshProUGUI gameTimeLabel;
    private bool built;
    private bool fpsVisible;
    private bool legacyInputBroken;
    private float fpsAccumulator;
    private int fpsFrames;
    private float displayedFps;

    public static bool FpsCounterVisible => instance != null && instance.fpsVisible;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        // With domain reload disabled, the old persistent host can survive a
        // play-session boundary. Reuse and reset it during the next bootstrap.
        instance = null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        EnsureInstance();
    }

    private static void EnsureInstance()
    {
        if (instance != null) return;

        GameplayOverlay[] existingHosts = Object.FindObjectsByType<GameplayOverlay>(
            FindObjectsInactive.Include);
        if (existingHosts.Length > 0)
        {
            instance = existingHosts[0];
            if (instance.transform.parent == null) Object.DontDestroyOnLoad(instance.gameObject);
            instance.gameObject.SetActive(true);
            for (int i = 1; i < existingHosts.Length; i++)
                if (existingHosts[i] != null) Object.Destroy(existingHosts[i].gameObject);
            instance.ResetForNewSession();
            return;
        }

        GameObject host = RuntimeUI.CreateCanvas("[GameplayOverlay]", CanvasOrder);
        Object.DontDestroyOnLoad(host);
        host.AddComponent<GameplayOverlay>();
    }

    private void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }

        instance = this;
        Build();
        GameSettings.EnsureLoaded();
    }

    private void Build()
    {
        ConfigureCanvas();
        if (built) return;
        built = true;

        fpsLabel = CreateLabel("FPS", new Vector2(24f, -24f));
        gameTimeLabel = CreateLabel("GameTime", new Vector2(24f, -76f));
        fpsLabel.gameObject.SetActive(false);
        gameTimeLabel.gameObject.SetActive(false);
    }

    private void ConfigureCanvas()
    {
        Canvas canvas = GetComponent<Canvas>();
        if (canvas != null)
        {
            canvas.enabled = true;
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = CanvasOrder;
        }
        // This is a readout, never an input surface. In particular, do not let
        // its GraphicRaycaster steal clicks from the authored HUD or menus.
        GraphicRaycaster raycaster = GetComponent<GraphicRaycaster>();
        if (raycaster != null) raycaster.enabled = false;
    }

    private TextMeshProUGUI CreateLabel(string name, Vector2 position)
    {
        RectTransform rect = RuntimeUI.Rect(transform, name);
        RuntimeUI.Place(rect, new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 1f), position, new Vector2(720f, 44f));

        TextMeshProUGUI label = RuntimeUI.AddText(rect, string.Empty, 28f,
            TextAlignmentOptions.Left, Color.white);
        label.fontStyle = FontStyles.Bold;
        label.outlineColor = new Color(0f, 0f, 0f, 0.85f);
        label.outlineWidth = 0.15f;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        return label;
    }

    private void ResetForNewSession()
    {
        ConfigureCanvas();
        Build();
        fpsVisible = false;
        legacyInputBroken = false;
        fpsAccumulator = 0f;
        fpsFrames = 0;
        displayedFps = 0f;
        if (fpsLabel != null) fpsLabel.gameObject.SetActive(false);
        if (gameTimeLabel != null) gameTimeLabel.gameObject.SetActive(false);
        GameRunTimer.ResetSession();
    }

    private void Update()
    {
        if (!built) Build();

        // This is intentionally independent of PlayerInput's gameplay gates:
        // F3 must work in menus, pause, photo mode and the ending scenes too.
        if (F3Pressed()) ToggleFpsCounter();

        bool replayOwnsClock = ReplayManager.IsPlaying || ACEReplayIntegration.BlocksPauseMenu;
        if (IsGameplayScene() && !replayOwnsClock) GameRunTimer.Tick();
        UpdateFps(Time.unscaledDeltaTime);
        UpdateGameTimeLabel();
    }

    private bool F3Pressed()
    {
        bool pressed = false;
        if (!legacyInputBroken)
        {
            try { pressed = Input.GetKeyDown(KeyCode.F3); }
            catch (System.InvalidOperationException) { legacyInputBroken = true; }
        }

#if ENABLE_INPUT_SYSTEM
        if (!pressed && Keyboard.current != null)
        {
            KeyControl control = Keyboard.current[Key.F3];
            pressed = control != null && control.wasPressedThisFrame;
        }
#endif
        return pressed;
    }

    /// <summary>Public entry point for tests and other debug tools.</summary>
    public static void ToggleFpsCounter()
    {
        EnsureInstance();
        if (instance == null) return;
        instance.fpsVisible = !instance.fpsVisible;
        if (instance.fpsLabel != null)
            instance.fpsLabel.gameObject.SetActive(instance.fpsVisible);
    }

    private void UpdateFps(float deltaTime)
    {
        fpsAccumulator += Mathf.Max(0f, deltaTime);
        fpsFrames++;
        if (fpsAccumulator >= 0.5f)
        {
            displayedFps = fpsFrames / fpsAccumulator;
            fpsAccumulator = 0f;
            fpsFrames = 0;
        }

        if (fpsLabel != null && fpsVisible)
        {
            fpsLabel.text = displayedFps > 0f
                ? "FPS: " + Mathf.RoundToInt(displayedFps)
                : "FPS: --";
        }
    }

    private void UpdateGameTimeLabel()
    {
        if (gameTimeLabel == null) return;
        bool visible = GameSettings.GameTimeEnabled && HudPresence.GameplayHudVisible;
        if (gameTimeLabel.gameObject.activeSelf != visible)
            gameTimeLabel.gameObject.SetActive(visible);
        if (!visible) return;

        gameTimeLabel.text = Localization.T("Игровое время") + ": " +
            GameRunTimer.FormatElapsed(GameRunTimer.Elapsed);
    }

    private static bool IsGameplayScene()
    {
        string sceneName = SceneManager.GetActiveScene().name;
        return sceneName != "Menu" && sceneName != "AlphaIntro" &&
            sceneName != "AlphaEnd" && sceneName != DeathFlow.DeathScene;
    }

    private void OnDestroy()
    {
        if (instance == this) instance = null;
    }
}
