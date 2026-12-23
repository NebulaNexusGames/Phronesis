using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Black screen wipe between scenes, with an asynchronous loading screen.
///
/// The persistent canvas covers the old scene with black, then shows a dark
/// lava-lamp backdrop and the main menu's emblem (the authored
/// Canvas/Main/Title/Logo object, copied once into
/// Resources/UI/LoadingLogo.prefab) while the next scene is streamed in the
/// background. The emblem spins and fades out and back in until the scene
/// actually finishes loading; at that point the loader disappears and the new
/// scene fades in from black.
///
/// Scene changes should call <see cref="LoadScene(string)"/> or
/// <see cref="LoadScene(int)"/> instead of SceneManager directly; a direct load
/// still reveals from black, it simply has no loading screen.
/// </summary>
public static class SceneFade
{
    private const float FadeOutSeconds = 0.45f;
    private const float FadeInSeconds = 0.45f;
    private const int SortingOrder = 32760;
    private const string LogoResourcePath = "UI/LoadingLogo";
    private const float LoadingLogoScale = 1.6f;

    private static CanvasGroup overlay;
    private static SceneFadeRunner runner;
    private static bool loading;
    private static int fadeToken;

    private static GameObject loadingRoot;
    private static GameObject loadingLogo;
    private static CanvasGroup loadingGroup;
    private static LoadingLogoSpinner loadingSpinner;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        overlay = null;
        runner = null;
        loading = false;
        fadeToken = 0;
        loadingRoot = null;
        loadingLogo = null;
        loadingGroup = null;
        loadingSpinner = null;
        SceneManager.sceneLoaded -= OnSceneLoaded;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        EnsureOverlay();
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;

        // The very first scene also enters through black: a soft reveal instead
        // of a hard cut when the game starts.
        overlay.alpha = 1f;
        StartFade(0f, FadeInSeconds);
    }

    public static void LoadScene(string sceneName)
    {
        LoadScene(sceneName, FadeOutSeconds);
    }

    /// <summary>Loads a scene with a custom fade-out length (slow ending fades).</summary>
    public static void LoadScene(string sceneName, float fadeOutSeconds)
    {
        BeginLoad(
            () => SceneManager.LoadSceneAsync(sceneName),
            () => SceneManager.LoadScene(sceneName),
            fadeOutSeconds, sceneName);
    }

    public static void LoadScene(int buildIndex)
    {
        LoadScene(buildIndex, FadeOutSeconds);
    }

    /// <summary>
    /// Covers the screen with black without loading anything. Used by in-scene
    /// cutscenes (the bridge collapse) that need a quick hide-and-reveal.
    /// </summary>
    public static void FadeToBlack(float duration)
    {
        EnsureOverlay();
        StartFade(1f, Mathf.Max(0.01f, duration));
    }

    /// <summary>Reveals the scene again after <see cref="FadeToBlack"/>.</summary>
    public static void FadeFromBlack(float duration)
    {
        EnsureOverlay();
        StartFade(0f, Mathf.Max(0.01f, duration));
    }

    /// <summary>Snaps the overlay to fully black or fully clear, cancelling any fade.</summary>
    public static void SetBlack(bool black)
    {
        EnsureOverlay();
        fadeToken++;
        overlay.alpha = black ? 1f : 0f;
    }

    /// <summary>0 = fully visible, 1 = fully black.</summary>
    public static float OverlayAlpha
    {
        get { return overlay != null ? overlay.alpha : 0f; }
    }

    /// <summary>Loads a build-indexed scene with a custom fade-out length.</summary>
    public static void LoadScene(int buildIndex, float fadeOutSeconds)
    {
        string scenePath = SceneUtility.GetScenePathByBuildIndex(buildIndex);
        string sceneName = string.IsNullOrEmpty(scenePath)
            ? string.Empty : System.IO.Path.GetFileNameWithoutExtension(scenePath);
        BeginLoad(
            () => SceneManager.LoadSceneAsync(buildIndex),
            () => SceneManager.LoadScene(buildIndex),
            fadeOutSeconds, sceneName);
    }

    private static void BeginLoad(System.Func<AsyncOperation> asyncLoad, System.Action syncLoad,
        float fadeOutSeconds, string nextSceneName)
    {
        EnsureOverlay();
        if (loading) return;

        loading = true;
        runner.StartCoroutine(LoadRoutine(asyncLoad, syncLoad,
            Mathf.Max(0.01f, fadeOutSeconds), nextSceneName));
    }

    private static IEnumerator LoadRoutine(System.Func<AsyncOperation> asyncLoad,
        System.Action syncLoad, float fadeOutSeconds, string nextSceneName)
    {
        // Darken the old scene first; the lava loader appears once the screen is
        // covered, so the previous scene is what fades out.
        yield return StartFade(1f, fadeOutSeconds);

        ShowLoading();
        float loadingShownAt = Time.unscaledTime;

        // Give the loader one frame to render before the actual scene work.
        yield return null;

        // Let ACE finish its current actor tracks while the gameplay scene is
        // still loaded; sceneLoaded is too late because Unity has already
        // destroyed the previous scene's Record components by then.
        ACEReplayIntegration.BeforeSceneTransition(nextSceneName);

        AsyncOperation operation = null;
        try
        {
            operation = asyncLoad();
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("[SceneFade] Async load failed, falling back to a direct load: " + exception.Message);
        }

        if (operation == null)
        {
            // Scene is not in the build list or the async request was rejected.
            syncLoad();
            yield break;
        }

        operation.allowSceneActivation = false;
        while (operation.progress < 0.9f)
            yield return null;

        // The spinning logo should actually be seen: hold the loader briefly
        // even for tiny scenes that stream in a couple of frames.
        while (Time.unscaledTime - loadingShownAt < 0.5f)
            yield return null;

        // Fade the loader out to black before activating the scene; combined
        // with the fade-in in ShowLoading this is the reverse variation of the
        // same animation.
        yield return FadeLoadingGroup(0f, 0.3f);

        operation.allowSceneActivation = true;
        while (!operation.isDone)
            yield return null;

        // OnSceneLoaded stops the spinner as soon as the new scene is live.
    }

    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (overlay == null) return;
        loading = false;
        HideLoading();

        // Snap to full black first. A scene loaded without our fade-out (or a
        // fade that was interrupted by an immediate load) would otherwise start
        // revealing from alpha 0 and look like a hard cut.
        overlay.alpha = 1f;
        StartFade(0f, FadeInSeconds);
    }

    private static Coroutine StartFade(float target, float duration)
    {
        fadeToken++;
        return runner.StartCoroutine(FadeTo(target, duration, fadeToken));
    }

    private static IEnumerator FadeTo(float target, float duration, int token)
    {
        if (overlay == null) yield break;

        float start = overlay.alpha;
        float time = 0f;
        while (time < duration)
        {
            // A newer fade (for example an immediate next scene load) owns the
            // overlay now; stop writing so two fades cannot fight each frame.
            if (token != fadeToken) yield break;

            // Loading a scene synchronously produces one very long frame. Without
            // the clamp that single delta would consume the whole fade and the
            // new scene would pop in instead of fading.
            time += Mathf.Min(Time.unscaledDeltaTime, 1f / 30f);
            overlay.alpha = Mathf.Lerp(start, target, Mathf.Clamp01(time / duration));
            yield return null;
        }
        if (token == fadeToken) overlay.alpha = target;
    }

    /// <summary>Fades the whole loading screen in or out (unscaled time).</summary>
    private static IEnumerator FadeLoadingGroup(float target, float duration)
    {
        if (loadingGroup == null || duration <= 0f) yield break;

        float start = loadingGroup.alpha;
        float time = 0f;
        while (time < duration)
        {
            time += Mathf.Min(Time.unscaledDeltaTime, 1f / 30f);
            loadingGroup.alpha = Mathf.Lerp(start, target, Mathf.Clamp01(time / duration));
            yield return null;
        }
        loadingGroup.alpha = target;
    }

    private static void ShowLoading()
    {
        EnsureLoadingUI();
        if (loadingRoot == null) return;
        loadingRoot.SetActive(true);

        if (loadingGroup != null)
        {
            loadingGroup.alpha = 0f;
            if (runner != null) runner.StartCoroutine(FadeLoadingGroup(1f, 0.35f));
        }

        if (loadingSpinner != null)
        {
            loadingSpinner.Spinning = true;
            loadingSpinner.Restart();
        }

        // Swallow clicks aimed at the outgoing scene while the loader is up.
        if (overlay != null) overlay.blocksRaycasts = true;
    }

    private static void HideLoading()
    {
        if (loadingSpinner != null) loadingSpinner.Spinning = false;
        if (loadingGroup != null) loadingGroup.alpha = 1f;
        if (loadingRoot != null) loadingRoot.SetActive(false);
        if (overlay != null) overlay.blocksRaycasts = false;
    }

    private static void EnsureLoadingUI()
    {
        if (loadingRoot != null || overlay == null) return;

        RectTransform loadingRect = RuntimeUI.Rect(overlay.transform, "Loading");
        RuntimeUI.Stretch(loadingRect);
        loadingGroup = loadingRect.gameObject.AddComponent<CanvasGroup>();
        loadingGroup.alpha = 0f;
        loadingGroup.interactable = false;
        Image background = RuntimeUI.AddImage(loadingRect, Color.black);
        background.raycastTarget = true;
        if (!LavaLampMaterial.TryApplyBackground(background))
            background.color = Color.black;

        RectTransform logoRect = RuntimeUI.Rect(loadingRect, "Logo");
        RuntimeUI.Place(logoRect, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), new Vector2(0f, 0f), new Vector2(1200f, 420f));

        CanvasGroup logoGroup = logoRect.gameObject.AddComponent<CanvasGroup>();
        logoGroup.alpha = 1f;
        logoGroup.interactable = false;
        logoGroup.blocksRaycasts = false;

        // The loading logo is the main menu's own emblem (Title/Logo), copied
        // from Canvas/Main/Title into Resources so every scene (including a
        // direct play of Prototype) shows the authored mark without its text.
        loadingLogo = CreateAuthoredLogo(logoRect);
        if (loadingLogo == null)
            loadingLogo = CreateFallbackLogo(logoRect);

        loadingSpinner = logoRect.gameObject.AddComponent<LoadingLogoSpinner>();
        loadingSpinner.Spinning = false;

        loadingRoot = loadingRect.gameObject;
        loadingRoot.SetActive(false);
    }

    /// <summary>
    /// Instantiates the copy of the menu's <c>Canvas/Main/Title/Logo</c> emblem.
    /// Its children keep the authored colours and logo-part images, so the
    /// loader shows exactly the same mark as the main menu, without the title
    /// text.
    /// </summary>
    private static GameObject CreateAuthoredLogo(RectTransform parent)
    {
        GameObject prefab = Resources.Load<GameObject>(LogoResourcePath);
        if (prefab == null) return null;

        GameObject logo = Object.Instantiate(prefab, parent, false);
        logo.name = "MenuLogo";
        Centre(logo.transform as RectTransform);
        return logo;
    }

    /// <summary>
    /// Safety net for a deleted prefab: clone the emblem from the scene that is
    /// still alive during this load. The clone is reparented under the
    /// persistent loader canvas, so it also serves later scene loads.
    /// </summary>
    private static GameObject CreateFallbackLogo(RectTransform parent)
    {
        Transform logoSource = FindAuthoredLogo();
        if (logoSource == null) return null;

        GameObject logo = Object.Instantiate(logoSource.gameObject, parent, false);
        logo.name = "MenuLogo";
        Centre(logo.transform as RectTransform);
        return logo;
    }

    private static Transform FindAuthoredLogo()
    {
        GameObject canvas = GameObject.Find("Canvas");
        if (canvas != null)
        {
            Transform title = canvas.transform.Find("Main/Title");
            if (title != null)
            {
                Transform logo = title.Find("Logo");
                if (logo != null) return logo;
            }
        }

        Scene scene = SceneManager.GetActiveScene();
        GameObject[] roots = scene.GetRootGameObjects();
        for (int i = 0; i < roots.Length; i++)
        {
            Transform title = FindNamed(roots[i].transform, "Title");
            if (title == null) continue;
            Transform logo = title.Find("Logo");
            if (logo != null) return logo;
        }
        return null;
    }

    private static Transform FindNamed(Transform root, string name)
    {
        if (root == null) return null;
        if (root.name == name) return root;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform found = FindNamed(root.GetChild(i), name);
            if (found != null) return found;
        }
        return null;
    }

    private static void Centre(RectTransform rect)
    {
        if (rect == null) return;
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = Vector2.zero;
        rect.localScale = Vector3.one * LoadingLogoScale;
    }

    private static void EnsureOverlay()
    {
        if (overlay != null) return;

        GameObject host = new GameObject("[SceneFade]");
        Object.DontDestroyOnLoad(host);

        Canvas canvas = host.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = SortingOrder;

        CanvasScaler scaler = host.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);

        overlay = host.AddComponent<CanvasGroup>();
        overlay.alpha = 0f;
        overlay.blocksRaycasts = false;
        overlay.interactable = false;

        GameObject black = new GameObject("Black", typeof(RectTransform),
            typeof(CanvasRenderer), typeof(Image));
        RectTransform rect = (RectTransform)black.transform;
        rect.SetParent(host.transform, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;

        Image image = black.GetComponent<Image>();
        image.color = Color.black;
        image.raycastTarget = false;

        runner = host.AddComponent<SceneFadeRunner>();
    }
}

/// <summary>Coroutine host for <see cref="SceneFade"/>.</summary>
public sealed class SceneFadeRunner : MonoBehaviour
{
    private void Update()
    {
        // Keep the lava moving while the game is paused (unscaled time).
        LavaLampMaterial.Tick();
    }
}

/// <summary>
/// Spins the loading logo while a scene is being streamed and fades it out and
/// back in (the reverse variation) so the loader reads as alive.
/// </summary>
public sealed class LoadingLogoSpinner : MonoBehaviour
{
    [SerializeField] private float degreesPerSecond = 30f;
    [SerializeField] private float fadePeriod = 2.8f;
    [SerializeField] private float minAlpha = 0f;

    /// <summary>True while the scene load is still in progress.</summary>
    public bool Spinning { get; set; }

    private CanvasGroup group;
    private float pulseStartedAt;

    private void Awake()
    {
        group = GetComponent<CanvasGroup>();
        pulseStartedAt = Time.unscaledTime;
    }

    /// <summary>Starts a fresh rotation/fade cycle, fully visible.</summary>
    public void Restart()
    {
        pulseStartedAt = Time.unscaledTime;
        if (group != null) group.alpha = 1f;
    }

    private void Update()
    {
        if (!Spinning) return;
        transform.Rotate(0f, 0f, -degreesPerSecond * Time.unscaledDeltaTime, Space.Self);

        if (group == null) group = GetComponent<CanvasGroup>();
        if (group == null) return;

        float period = Mathf.Max(0.1f, fadePeriod);
        float phase = Mathf.Repeat(Time.unscaledTime - pulseStartedAt, period) / period;

        // First half: fade out. Second half: the same fade in reverse.
        float fade = phase < 0.5f ? 1f - phase * 2f : (phase - 0.5f) * 2f;
        group.alpha = Mathf.SmoothStep(minAlpha, 1f, fade);
    }
}
