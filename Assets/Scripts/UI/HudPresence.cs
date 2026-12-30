using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Owns the presence of the gameplay HUD.
///
///  - While the spawn stasis owns the player the HUD is completely invisible;
///    only the crystal hint (its own canvas) is shown.
///  - When the CRASH animation ends and control returns, the HUD fades in.
///  - After a long period without any input the HUD dims to a low but still
///    readable alpha; any key, mouse move or button press restores it quickly.
///
/// The controller lives on a persistent object and rebuilds its group list on
/// every scene load, so it keeps working across the Menu and gameplay scenes.
/// Menus, dialogue, inventory and the death screen are never dimmed.
/// </summary>
[DefaultExecutionOrder(500)]
public sealed class HudPresence : MonoBehaviour
{
    /// <summary>Seconds without input before the HUD starts fading down.</summary>
    public const float AfkDelay = 30f;

    /// <summary>Alpha reached while nothing happens for a long time.</summary>
    public const float AfkAlpha = 0.32f;

    // Alpha units per second. Showing is a bit slower than hiding, so the HUD
    // after the Crash animation has a soft reveal instead of popping in.
    private const float ShowSpeed = 0.9f;
    private const float DimSpeed = 0.45f;

    // Cutscenes fade the whole HUD away quickly and unconditionally: menus and
    // dialogue would otherwise keep it at full alpha (see IsInterfaceBlocked).
    private const float CutsceneFadeSpeed = 1.8f;

    private static HudPresence instance;
    private static bool resetPersistentInstance;

    private sealed class ReplayCanvasState
    {
        public Canvas Canvas;
        public CanvasGroup Group;
        public bool AddedGroup;
        public float OriginalAlpha;
        public bool OriginalBlocksRaycasts;
        public bool OriginalInteractable;
    }

    private sealed class PhotoCanvasState
    {
        public Canvas Canvas;
        public GraphicRaycaster Raycaster;
        public bool CanvasEnabled;
        public bool RaycasterEnabled;
    }

    private sealed class HiddenObjectState
    {
        public GameObject Object;
        public bool OriginalActive;
        public bool PhotoHidden;
        public bool ReplayHidden;
    }

    private readonly List<CanvasGroup> groups = new List<CanvasGroup>();
    private readonly List<Transform> groupRoots = new List<Transform>();
    private readonly List<ReplayCanvasState> replayCanvasStates = new List<ReplayCanvasState>();
    private readonly List<PhotoCanvasState> photoHiddenCanvases = new List<PhotoCanvasState>();
    // Photo and replay can hide the same world-space prompt. Keep one original
    // active value and independent owners so either restore is safe.
    private readonly List<HiddenObjectState> hiddenObjects = new List<HiddenObjectState>();
    private bool userHidden;
    private bool photoModeHidden;
    private float nextPhotoCanvasScan;

    private PlayerInventory inventory;
    private Transform mainCanvas;
    private Transform hudRoot;
    private bool hudRootHiddenByController;
    private bool hudRootActiveBeforeControllerHide = true;
    private Transform loveShardRoot;
    private Transform textRoot;
    private float nextMainCanvasSearch;
    private float alpha;
    private float lastActivity;
    private float nextReplayCanvasScan;
    private bool revealPending = true;
    private bool cutsceneHidden;
    private bool dialogueHidden;
    private bool replayHidden;
    private float appliedAlpha = float.NaN;
    private bool appliedInteractive;
    private bool applyDirty = true;

    /// <summary>Photo mode owns the gameplay HUD, independently of F1.</summary>
    public static void SetPhotoModeHidden(bool hidden)
    {
        EnsureInstance();
        if (instance == null) return;

        bool wasPhotoHidden = instance.photoModeHidden;
        instance.photoModeHidden = hidden;
        instance.lastActivity = Time.unscaledTime;
        if (hidden)
        {
            instance.alpha = 0f;
            instance.revealPending = true;
            instance.RefreshPhotoCanvasHiding(true);
        }
        else
        {
            instance.RestorePhotoCanvasStates();
            if (wasPhotoHidden && !instance.userHidden)
            {
                instance.alpha = 0f;
                instance.revealPending = true;
            }
        }

        instance.applyDirty = true;
        instance.Apply();
    }

    /// <summary>Toggles only the gameplay HUD. Other UI is unaffected.</summary>
    public static void ToggleGameplayHud()
    {
        EnsureInstance();
        if (instance == null) return;

        // F1 is also useful on the first frame after a scene load, before the
        // regular Update has had a chance to register a late HUD root.
        instance.RegisterLateGroups();
        instance.userHidden = !instance.userHidden;
        instance.lastActivity = Time.unscaledTime;
        instance.revealPending = false;
        bool forcedHidden = instance.photoModeHidden || instance.replayHidden ||
            instance.cutsceneHidden || instance.dialogueHidden || PlayerInput.StasisLocked;
        instance.alpha = instance.userHidden || forcedHidden ? 0f : 1f;
        instance.applyDirty = true;
        instance.Apply();
        Debug.Log("Gameplay HUD " + (instance.userHidden || forcedHidden ? "hidden (F1)." : "visible (F1)."));
    }

    public static bool GameplayHudHiddenByUser
    {
        get { return instance != null && instance.userHidden; }
    }

    /// <summary>
    /// True when the gameplay HUD is currently allowed to be seen. Auxiliary
    /// HUD readouts use this instead of maintaining a second visibility state.
    /// </summary>
    public static bool GameplayHudVisible
    {
        get
        {
            if (instance == null || instance.alpha <= 0.01f) return false;
            if (instance.userHidden || instance.photoModeHidden || instance.replayHidden ||
                instance.cutsceneHidden || instance.dialogueHidden || PlayerInput.StasisLocked)
                return false;
            if (GameFlow.Paused || GameFlow.PhotoMode || GameFlow.InputBlocked) return false;
            if (ReplayManager.IsPlaying || ACEReplayIntegration.BlocksPauseMenu) return false;
            string sceneName = SceneManager.GetActiveScene().name;
            return sceneName != "Menu" && sceneName != "AlphaIntro" &&
                sceneName != "AlphaEnd" && sceneName != DeathFlow.DeathScene;
        }
    }

    /// <summary>
    /// Dialogue owns a temporary HUD hide without changing the player's F1
    /// preference. The authored scene events still toggle the HUD object for
    /// older scenes; Apply enforces this owner-aware state immediately afterwards.
    /// </summary>
    public static void SetDialogueHidden(bool hidden)
    {
        EnsureInstance();
        if (instance == null) return;

        instance.dialogueHidden = hidden;
        instance.applyDirty = true;
        instance.lastActivity = Time.unscaledTime;
        if (hidden) instance.alpha = 0f;
        instance.revealPending = true;
        instance.Apply();
    }

    /// <summary>
    /// Forces the gameplay HUD to fade out for a cutscene (boss intro, bridge
    /// collapse) and back in when it ends. Unlike the idle dim this ignores the
    /// dialogue/menu block: a cutscene owns the screen even while a dialogue
    /// window is open.
    /// </summary>
    public static void SetCutsceneHidden(bool hidden)
    {
        EnsureInstance();
        if (instance == null) return;

        instance.cutsceneHidden = hidden;
        instance.applyDirty = true;
        if (hidden)
        {
            instance.lastActivity = Time.unscaledTime;
            instance.revealPending = true;
        }
    }

    /// <summary>
    /// Hides every gameplay HUD / overlay / menu canvas while a replay is shown,
    /// leaving only the replay controls and the scene fade overlay visible.
    /// </summary>
    public static void SetReplayHidden(bool hidden)
    {
        EnsureInstance();
        if (instance == null) return;

        if (hidden)
        {
            instance.replayHidden = true;
            instance.alpha = 0f;
            instance.revealPending = true;
            instance.lastActivity = Time.unscaledTime;
            instance.Apply();
            instance.RefreshReplayCanvasHiding(true);
            return;
        }

        if (!instance.replayHidden) return;
        instance.replayHidden = false;
        instance.RestoreReplayCanvasHiding();
        instance.alpha = 0f;
        instance.revealPending = true;
        instance.lastActivity = Time.unscaledTime;
        instance.Apply();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        instance = null;
        resetPersistentInstance = true;
        SceneManager.sceneLoaded -= OnSceneLoaded;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        EnsureInstance();
        RegisterSceneEvents();
        instance.CaptureScene();
    }

    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        // Additive content must not replace the active scene's HUD references
        // or restart its reveal while the main scene is still running.
        if (mode == LoadSceneMode.Additive) return;
        EnsureInstance();
        instance.CaptureScene();
    }

    private static void RegisterSceneEvents()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    private static void EnsureInstance()
    {
        if (instance != null) return;

        // Domain reload is disabled in this project. Reuse the persistent host
        // instead of creating a second controller whose Update would toggle F1
        // a second time on the same key press.
        HudPresence[] existingHosts = Object.FindObjectsByType<HudPresence>(FindObjectsInactive.Include);
        if (existingHosts.Length > 0)
        {
            instance = existingHosts[0];
            if (instance.transform.parent == null) Object.DontDestroyOnLoad(instance.gameObject);
            instance.gameObject.SetActive(true);
            for (int i = 1; i < existingHosts.Length; i++)
                if (existingHosts[i] != null) Object.Destroy(existingHosts[i].gameObject);
            if (resetPersistentInstance) instance.ResetForNewSession();
        }
        else
        {
            GameObject host = new GameObject("[HudPresence]");
            Object.DontDestroyOnLoad(host);
            instance = host.AddComponent<HudPresence>();
        }

        resetPersistentInstance = false;
        RegisterSceneEvents();
    }

    private void ResetForNewSession()
    {
        RestoreHudRoot();
        // Restore anything the previous play session hid before dropping its
        // ownership lists. Otherwise a stale photo/replay owner can keep the
        // next session's canvases disabled.
        RestorePhotoCanvasStates();
        RestoreReplayCanvasHiding();
        RestoreObjectOwners(photoOwner: true, replayOwner: true);
        PruneHiddenObjects();

        groups.Clear();
        groupRoots.Clear();
        inventory = null;
        mainCanvas = null;
        hudRoot = null;
        hudRootHiddenByController = false;
        hudRootActiveBeforeControllerHide = true;
        loveShardRoot = null;
        textRoot = null;
        userHidden = false;
        photoModeHidden = false;
        replayHidden = false;
        cutsceneHidden = false;
        dialogueHidden = false;
        alpha = 0f;
        revealPending = true;
        lastActivity = Time.unscaledTime;
        nextMainCanvasSearch = 0f;
        nextPhotoCanvasScan = 0f;
        nextReplayCanvasScan = 0f;
        appliedAlpha = float.NaN;
        appliedInteractive = false;
        applyDirty = true;
    }

    private void CaptureScene()
    {
        RestoreHudRoot();
        groups.Clear();
        groupRoots.Clear();
        inventory = Object.FindAnyObjectByType<PlayerInventory>();
        mainCanvas = null;
        hudRoot = null;
        hudRootHiddenByController = false;
        hudRootActiveBeforeControllerHide = true;
        loveShardRoot = null;
        textRoot = null;
        nextMainCanvasSearch = 0f;
        applyDirty = true;

        Canvas canvas = FindMainCanvas();
        if (canvas != null)
        {
            mainCanvas = canvas.transform;
            CacheHudRoots();
            AddGroup(hudRoot);
            AddGroup(loveShardRoot);
            AddGroup(textRoot);
        }

        // Start hidden and reveal over the first second; when the scene has the
        // stasis intro the reveal waits until PlayerInput.StasisLocked goes off.
        alpha = 0f;
        revealPending = true;
        cutsceneHidden = false;
        dialogueHidden = false;
        bool keepPhotoHidden = photoModeHidden;
        RestorePhotoCanvasStates();
        photoModeHidden = keepPhotoHidden;
        lastActivity = Time.unscaledTime;
        nextReplayCanvasScan = 0f;
        nextPhotoCanvasScan = 0f;
        PruneReplayCanvasHiding();
        if (photoModeHidden) RefreshPhotoCanvasHiding(true);
        if (replayHidden) RefreshReplayCanvasHiding(true);
        Apply();
    }

    // ---------------------------------------------------- photo HUD hiding

    private static bool IsPhotoModeOverlay(Canvas canvas)
    {
        if (canvas == null) return true;
        // Only controls that photo mode itself or another modal flow needs stay
        // visible. Other bracketed runtime UI (screen effects, zone titles,
        // cheats, toasts, death/end screens) is gameplay presentation and must
        // be hidden with the rest of the world HUD.
        string name = canvas.gameObject.name;
        return name == "[PhotoMode]" || name == "[PauseMenu]" ||
            name == "[GameplayOverlay]" || name == "[SceneFade]" ||
            name == "[Loading Progress]" || name == "[Phronesis ACE Replay Controls]" ||
            name == "[ACE Replay Browser Canvas]" ||
            name.StartsWith("[ACE Replay", System.StringComparison.Ordinal);
    }

    private PhotoCanvasState FindPhotoCanvasState(Canvas canvas)
    {
        for (int i = 0; i < photoHiddenCanvases.Count; i++)
            if (photoHiddenCanvases[i].Canvas == canvas) return photoHiddenCanvases[i];
        return null;
    }

    private HiddenObjectState FindHiddenObject(GameObject target)
    {
        for (int i = 0; i < hiddenObjects.Count; i++)
            if (hiddenObjects[i].Object == target) return hiddenObjects[i];
        return null;
    }

    private void SetObjectHidden(GameObject target, bool photoOwner, bool replayOwner)
    {
        if (target == null) return;
        HiddenObjectState state = FindHiddenObject(target);
        if (state == null)
        {
            state = new HiddenObjectState
            {
                Object = target,
                OriginalActive = target.activeSelf
            };
            hiddenObjects.Add(state);
        }
        if (photoOwner) state.PhotoHidden = true;
        if (replayOwner) state.ReplayHidden = true;
        if (target.activeSelf) target.SetActive(false);
    }

    private void RestoreObjectOwners(bool photoOwner, bool replayOwner)
    {
        for (int i = hiddenObjects.Count - 1; i >= 0; i--)
        {
            HiddenObjectState state = hiddenObjects[i];
            if (state == null || state.Object == null)
            {
                hiddenObjects.RemoveAt(i);
                continue;
            }
            if (photoOwner) state.PhotoHidden = false;
            if (replayOwner) state.ReplayHidden = false;
            if (state.PhotoHidden || state.ReplayHidden) continue;

            if (state.Object.activeSelf != state.OriginalActive)
                state.Object.SetActive(state.OriginalActive);
            hiddenObjects.RemoveAt(i);
        }
    }

    private void EnforceObjectOwners(bool photoOwner, bool replayOwner)
    {
        for (int i = hiddenObjects.Count - 1; i >= 0; i--)
        {
            HiddenObjectState state = hiddenObjects[i];
            if (state == null || state.Object == null)
            {
                hiddenObjects.RemoveAt(i);
                continue;
            }
            bool hidden = (photoOwner && state.PhotoHidden) ||
                          (replayOwner && state.ReplayHidden);
            if (hidden && state.Object.activeSelf) state.Object.SetActive(false);
        }
    }

    private void PruneHiddenObjects()
    {
        for (int i = hiddenObjects.Count - 1; i >= 0; i--)
            if (hiddenObjects[i] == null || hiddenObjects[i].Object == null)
                hiddenObjects.RemoveAt(i);
    }

    private static void HidePhotoCanvas(PhotoCanvasState state)
    {
        if (state == null || state.Canvas == null) return;
        state.Canvas.enabled = false;
        if (state.Raycaster != null) state.Raycaster.enabled = false;
    }

    private static GameObject FindInteractionPromptRoot()
    {
        // GameObject.Find misses an inactive runtime prompt root. Include the
        // manager component so photo/replay hiding can preserve its state.
        InteractionPromptManager[] managers = Object.FindObjectsByType<InteractionPromptManager>(
            FindObjectsInactive.Include);
        for (int i = 0; i < managers.Length; i++)
            if (managers[i] != null) return managers[i].gameObject;
        return GameObject.Find("[InteractionPrompts]");
    }

    private void RefreshPhotoCanvasHiding(bool force)
    {
        if (!photoModeHidden) return;
        if (!force && Time.unscaledTime < nextPhotoCanvasScan) return;
        nextPhotoCanvasScan = Time.unscaledTime + 0.2f;

        Canvas[] canvases = Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include);
        for (int i = 0; i < canvases.Length; i++)
        {
            Canvas canvas = canvases[i];
            if (canvas == null || IsPhotoModeOverlay(canvas)) continue;
            if (FindPhotoCanvasState(canvas) != null) continue;

            GraphicRaycaster raycaster = canvas.GetComponent<GraphicRaycaster>();
            PhotoCanvasState state = new PhotoCanvasState
            {
                Canvas = canvas,
                Raycaster = raycaster,
                CanvasEnabled = canvas.enabled,
                RaycasterEnabled = raycaster != null && raycaster.enabled
            };
            photoHiddenCanvases.Add(state);
            HidePhotoCanvas(state);
        }

        // Interaction prompts can be world-space rather than children of the
        // main Canvas, so hide them through the shared owner-aware object state.
        GameObject prompts = FindInteractionPromptRoot();
        SetObjectHidden(prompts, photoOwner: true, replayOwner: false);

        EnforcePhotoCanvasHiding();
    }

    private void EnforcePhotoCanvasHiding()
    {
        if (!photoModeHidden) return;
        for (int i = photoHiddenCanvases.Count - 1; i >= 0; i--)
        {
            PhotoCanvasState state = photoHiddenCanvases[i];
            if (state.Canvas == null)
            {
                photoHiddenCanvases.RemoveAt(i);
                continue;
            }
            HidePhotoCanvas(state);
        }
        EnforceObjectOwners(photoOwner: true, replayOwner: false);
    }

    private void RestorePhotoCanvasStates()
    {
        for (int i = 0; i < photoHiddenCanvases.Count; i++)
        {
            PhotoCanvasState state = photoHiddenCanvases[i];
            if (state.Canvas == null) continue;
            state.Canvas.enabled = state.CanvasEnabled;
            if (state.Raycaster != null) state.Raycaster.enabled = state.RaycasterEnabled;
        }
        photoHiddenCanvases.Clear();

        RestoreObjectOwners(photoOwner: true, replayOwner: false);
        nextPhotoCanvasScan = 0f;
    }

    // ---------------------------------------------------- replay HUD hiding

    private static bool IsReplayUiCanvas(Canvas canvas)
    {
        if (canvas == null) return true;
        string name = canvas.gameObject.name;
        // Keep the replay controls and the scene fade overlay visible.
        if (name == "[SceneFade]") return true;
        if (name == "[GameplayOverlay]") return true;
        if (name == "[Phronesis ACE Replay Controls]") return true;
        if (name == "[ACE Replay Browser Canvas]") return true;
        if (name.StartsWith("[ACE Replay", System.StringComparison.Ordinal)) return true;
        return false;
    }

    private void RefreshReplayCanvasHiding(bool force)
    {
        if (!replayHidden) return;
        if (!force && Time.unscaledTime < nextReplayCanvasScan) return;
        nextReplayCanvasScan = Time.unscaledTime + 0.2f;

        // Hide the authored world-space interaction prompts too. If photo mode
        // already hid the prompt, SetObjectHidden preserves the original active
        // value instead of mistaking the hidden state for the authored one.
        GameObject prompts = FindInteractionPromptRoot();
        SetObjectHidden(prompts, photoOwner: false, replayOwner: true);

        Canvas[] canvases = Object.FindObjectsByType<Canvas>(
            FindObjectsInactive.Include);
        for (int i = 0; i < canvases.Length; i++)
        {
            Canvas canvas = canvases[i];
            if (canvas == null || IsReplayUiCanvas(canvas)) continue;
            if (FindReplayCanvasState(canvas) != null) continue;

            CanvasGroup group = canvas.GetComponent<CanvasGroup>();
            bool added = false;
            if (group == null)
            {
                group = canvas.gameObject.AddComponent<CanvasGroup>();
                added = true;
            }

            ReplayCanvasState state = new ReplayCanvasState
            {
                Canvas = canvas,
                Group = group,
                AddedGroup = added,
                OriginalAlpha = group.alpha,
                OriginalBlocksRaycasts = group.blocksRaycasts,
                OriginalInteractable = group.interactable
            };
            state.Group.alpha = 0f;
            state.Group.blocksRaycasts = false;
            state.Group.interactable = false;
            replayCanvasStates.Add(state);
        }
    }

    private ReplayCanvasState FindReplayCanvasState(Canvas canvas)
    {
        for (int i = 0; i < replayCanvasStates.Count; i++)
        {
            ReplayCanvasState state = replayCanvasStates[i];
            if (state != null && state.Canvas == canvas) return state;
        }
        return null;
    }

    private void EnforceReplayCanvasHiding()
    {
        for (int i = replayCanvasStates.Count - 1; i >= 0; i--)
        {
            ReplayCanvasState state = replayCanvasStates[i];
            if (state == null || state.Canvas == null || state.Group == null)
            {
                replayCanvasStates.RemoveAt(i);
                continue;
            }
            if (state.Group.alpha != 0f) state.Group.alpha = 0f;
            if (state.Group.blocksRaycasts) state.Group.blocksRaycasts = false;
            if (state.Group.interactable) state.Group.interactable = false;
        }

        EnforceObjectOwners(photoOwner: false, replayOwner: true);
    }

    private void PruneReplayCanvasHiding()
    {
        for (int i = replayCanvasStates.Count - 1; i >= 0; i--)
        {
            ReplayCanvasState state = replayCanvasStates[i];
            if (state != null && state.Canvas != null && state.Group != null) continue;
            replayCanvasStates.RemoveAt(i);
        }
        PruneHiddenObjects();
    }

    private void RestoreReplayCanvasHiding()
    {
        for (int i = 0; i < replayCanvasStates.Count; i++)
        {
            ReplayCanvasState state = replayCanvasStates[i];
            if (state == null || state.Group == null) continue;
            if (state.AddedGroup)
            {
                state.Group.alpha = 1f;
                state.Group.blocksRaycasts = true;
                state.Group.interactable = true;
                Object.Destroy(state.Group);
            }
            else
            {
                state.Group.alpha = state.OriginalAlpha;
                state.Group.blocksRaycasts = state.OriginalBlocksRaycasts;
                state.Group.interactable = state.OriginalInteractable;
            }
        }
        replayCanvasStates.Clear();

        RestoreObjectOwners(photoOwner: false, replayOwner: true);
        nextReplayCanvasScan = 0f;
    }

    private void AddGroup(Transform root)
    {
        if (root == null) return;

        CanvasGroup group = root.GetComponent<CanvasGroup>();
        if (group == null) group = root.gameObject.AddComponent<CanvasGroup>();

        group.alpha = 0f;
        group.blocksRaycasts = false;
        group.interactable = false;
        groups.Add(group);
        groupRoots.Add(root);
        applyDirty = true;
    }

    private static Canvas FindMainCanvas()
    {
        // A player build can have the authored Canvas inactive while the first
        // scene's UI is being initialized. Walk the active scene's roots with
        // includeInactive so discovery does not depend on Editor-only behavior.
        // Do not select a canvas from an old loaded scene while Menu/AlphaIntro
        // is active: that would fade the previous level's HUD into the menu.
        Scene activeScene = SceneManager.GetActiveScene();
        string sceneName = activeScene.name;
        if (sceneName == "Menu" || sceneName == "AlphaIntro" || sceneName == "AlphaEnd")
            return null;
        Canvas canvas = FindMainCanvasInScene(activeScene);
        if (canvas != null) return canvas;

        // Runtime-created test canvases can be outside a normal scene root.
        // Accept the conventional authored Canvas name, or a non-bracketed
        // canvas with a direct HUD child, only from the active scene.
        Canvas[] canvases = Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include);
        Canvas hudFallback = null;
        for (int i = 0; i < canvases.Length; i++)
        {
            canvas = canvases[i];
            if (canvas == null || canvas.name.StartsWith("[", System.StringComparison.Ordinal)) continue;
            Scene owner = canvas.gameObject.scene;
            if (owner.IsValid() && !owner.Equals(activeScene)) continue;
            if (canvas.name == "Canvas") return canvas;
            if (canvas.transform.Find("HUD") == null) continue;
            if (hudFallback == null) hudFallback = canvas;
        }
        return hudFallback;
    }

    private static Canvas FindMainCanvasInScene(Scene scene)
    {
        if (!scene.IsValid() || !scene.isLoaded) return null;
        GameObject[] roots = scene.GetRootGameObjects();

        // The authored gameplay canvas is a root object. Check that fast path
        // first, before walking the much larger level hierarchy. Interface-only
        // scenes returned above never reach this authored-canvas lookup.
        for (int i = 0; i < roots.Length; i++)
        {
            if (roots[i] == null) continue;
            Canvas canvas = roots[i].GetComponent<Canvas>();
            if (canvas != null && canvas.name == "Canvas") return canvas;
        }

        Canvas fallback = null;
        for (int i = 0; i < roots.Length; i++)
        {
            if (roots[i] == null) continue;
            Canvas[] canvases = roots[i].GetComponentsInChildren<Canvas>(true);
            for (int c = 0; c < canvases.Length; c++)
            {
                Canvas canvas = canvases[c];
                if (canvas == null || canvas.name.StartsWith("[", System.StringComparison.Ordinal)) continue;
                if (canvas.name == "Canvas") return canvas;
                if (canvas.transform.Find("HUD") == null) continue;
                // Some test scenes use a different canvas name. A direct HUD
                // child is a safer fallback than picking an arbitrary overlay.
                if (fallback == null) fallback = canvas;
            }
        }
        return fallback;
    }

    private void Update()
    {
        RegisterLateGroups();
        PruneGroups();

        if (CanToggleGameplayHud() && PlayerInput.KeyPressedRaw(KeyCode.F1))
            ToggleGameplayHud();

        if (photoModeHidden)
        {
            alpha = 0f;
            revealPending = true;
            lastActivity = Time.unscaledTime;
            Apply();
            RefreshPhotoCanvasHiding(false);
            EnforcePhotoCanvasHiding();
            if (replayHidden)
            {
                RefreshReplayCanvasHiding(false);
                EnforceReplayCanvasHiding();
            }
            return;
        }

        float dt = Time.unscaledDeltaTime;
        bool stasis = PlayerInput.StasisLocked;

        if (replayHidden)
        {
            alpha = 0f;
            revealPending = true;
            lastActivity = Time.unscaledTime;
            Apply();
            RefreshReplayCanvasHiding(false);
            EnforceReplayCanvasHiding();
            return;
        }

        // Dialogue hides only the gameplay HUD. It must not reactivate that HUD
        // when the player had already pressed F1, nor change stasis/photo/replay
        // ownership. The persistent controller remains active while the authored
        // HUD object is inactive.
        if (dialogueHidden)
        {
            alpha = 0f;
            revealPending = true;
            lastActivity = Time.unscaledTime;
            Apply();
            return;
        }

        // Do not return early merely because a player build has not discovered
        // the authored HUD yet. These owners still need to advance their state;
        // RegisterLateGroups will apply it as soon as the roots become available.
        if (userHidden || stasis)
        {
            // F1 and the spawn stasis both own a hard HUD hide. Neither one
            // changes the visibility of dialogue, menus or system overlays.
            alpha = 0f;
            revealPending = true;
            lastActivity = Time.unscaledTime;
            Apply();
            return;
        }

        if (cutsceneHidden)
        {
            // Smooth forced fade, independent of menus/dialogue and AFK timers.
            alpha = Mathf.MoveTowards(alpha, 0f, CutsceneFadeSpeed * dt);
            revealPending = true;
            lastActivity = Time.unscaledTime;
            Apply();
            return;
        }

        if (groups.Count == 0) return;
        bool blocked = IsInterfaceBlocked();

        if (revealPending)
        {
            revealPending = false;
            alpha = 0f;
            lastActivity = Time.unscaledTime;
        }

        bool idle = !blocked && Time.unscaledTime - lastActivity >= AfkDelay;
        float target = idle ? AfkAlpha : 1f;
        float speed = target < alpha ? DimSpeed : ShowSpeed;
        alpha = Mathf.MoveTowards(alpha, target, speed * dt);

        if (!blocked && AnyInputActivity()) lastActivity = Time.unscaledTime;
        // While a menu/dialogue owns the frame the idle timer restarts, so
        // closing it never drops the HUD into an old AFK state.
        if (blocked) lastActivity = Time.unscaledTime;

        Apply();
    }

    private void Apply()
    {
        // Stasis, dialogue and F1 are hard hides even if another system calls
        // Apply between Update frames. Cutscene hiding remains a smooth fade.
        bool hidden = photoModeHidden || userHidden || replayHidden || dialogueHidden ||
            PlayerInput.StasisLocked;
        if (hidden) alpha = 0f;
        // Photo/replay/cutscene hiding uses canvas or alpha ownership. Only the
        // hard owners may deactivate the authored HUD object itself.
        EnforceHudRootActive(!userHidden && !dialogueHidden && !PlayerInput.StasisLocked);
        bool interactive = !hidden && alpha > 0.01f;
        if (!applyDirty && alpha == appliedAlpha && interactive == appliedInteractive) return;
        applyDirty = false;
        appliedAlpha = alpha;
        appliedInteractive = interactive;
        for (int i = 0; i < groups.Count; i++)
        {
            CanvasGroup group = groups[i];
            if (group == null) continue;
            group.alpha = hidden ? 0f : alpha;
            group.blocksRaycasts = interactive;
            group.interactable = interactive;
        }
    }

    private void PruneGroups()
    {
        for (int i = groups.Count - 1; i >= 0; i--)
        {
            if (groups[i] != null && groupRoots[i] != null) continue;
            groups.RemoveAt(i);
            groupRoots.RemoveAt(i);
        }

        EnsureMainCanvas();
    }

    private void RestoreHudRoot()
    {
        if (hudRoot == null || !hudRootHiddenByController) return;
        hudRoot.gameObject.SetActive(hudRootActiveBeforeControllerHide);
        hudRootHiddenByController = false;
    }

    private void CacheHudRoots()
    {
        hudRootHiddenByController = false;
        hudRootActiveBeforeControllerHide = true;
        if (mainCanvas == null)
        {
            hudRoot = null;
            loveShardRoot = null;
            textRoot = null;
            return;
        }

        hudRoot = mainCanvas.Find("HUD");
        loveShardRoot = mainCanvas.Find("LoveShardCounter");
        // Authored control hint placed directly on the canvas.
        textRoot = mainCanvas.Find("Text (TMP)");
    }

    /// <summary>
    /// Keeps the authored HUD object's active state under the same hard owners
    /// as its CanvasGroup. Only restore a root that this controller hid itself;
    /// an authored inactive root must remain under the other system's control.
    /// </summary>
    private void EnforceHudRootActive(bool shouldBeActive)
    {
        if (hudRoot == null) return;
        if (!shouldBeActive)
        {
            if (hudRoot.gameObject.activeSelf)
            {
                hudRootActiveBeforeControllerHide = true;
                hudRootHiddenByController = true;
                hudRoot.gameObject.SetActive(false);
            }
            return;
        }

        if (!hudRootHiddenByController) return;
        hudRoot.gameObject.SetActive(hudRootActiveBeforeControllerHide);
        hudRootHiddenByController = false;
    }

    private void EnsureMainCanvas()
    {
        if (mainCanvas != null) return;
        if (Time.unscaledTime < nextMainCanvasSearch) return;
        nextMainCanvasSearch = Time.unscaledTime + 0.25f;
        Canvas canvas = FindMainCanvas();
        if (canvas == null) return;
        mainCanvas = canvas.transform;
        CacheHudRoots();
        applyDirty = true;
    }

    /// <summary>
    /// Some HUD parts (the wallet counter is a runtime bootstrap) appear after
    /// the scene-loaded callback. Pick them up without rebuilding the list.
    /// </summary>
    private void RegisterLateGroups()
    {
        EnsureMainCanvas();
        if (mainCanvas == null) return;

        RegisterLateGroup(ref hudRoot, "HUD");
        RegisterLateGroup(ref loveShardRoot, "LoveShardCounter");
        RegisterLateGroup(ref textRoot, "Text (TMP)");
    }

    private void RegisterLateGroup(ref Transform cached, string childName)
    {
        if (cached == null)
        {
            cached = mainCanvas.Find(childName);
            if (cached == null) return;
        }
        AddGroupIfMissing(cached);
    }

    private void AddGroupIfMissing(Transform root)
    {
        if (root == null) return;
        for (int i = 0; i < groupRoots.Count; i++)
            if (groupRoots[i] == root) return;
        AddGroup(root);
    }

    private bool CanToggleGameplayHud()
    {
        if (GameFlow.Paused || GameFlow.PhotoMode || GameFlow.InputBlocked) return false;
        if (ReplayManager.IsPlaying || EntityAnimationGroup.IsReplayActive ||
            SceneFade.IsTransitioning) return false;
        if (PlayerInput.StasisLocked || PlayerInput.HealingLocked) return false;
        if (PauseMenu.Instance != null && PauseMenu.Instance.IsOpen) return false;
        string sceneName = SceneManager.GetActiveScene().name;
        return sceneName != "Menu" && sceneName != "AlphaIntro" && sceneName != "AlphaEnd";
    }

    private bool IsInterfaceBlocked()
    {
        if (GameFlow.Paused || GameFlow.PhotoMode || GameFlow.InputBlocked) return true;
        if (DialogueUI.IsDialogueBlockingInput) return true;
        if (inventory == null) inventory = Object.FindAnyObjectByType<PlayerInventory>();
        if (inventory != null && inventory.IsOpen) return true;
        if (PlayerHealth.Instance != null && PlayerHealth.Instance.BothDead) return true;
        return false;
    }

    private static bool AnyInputActivity()
    {
#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.anyKey.isPressed) return true;

        Mouse mouse = Mouse.current;
        if (mouse != null)
        {
            if (mouse.delta.ReadValue().sqrMagnitude > 0.25f) return true;
            if (mouse.scroll.ReadValue().sqrMagnitude > 0.01f) return true;
            if (mouse.leftButton.isPressed || mouse.rightButton.isPressed
                || mouse.middleButton.isPressed) return true;
        }
#endif

        // Legacy fallback for a scene where only the old input backend is active.
        try
        {
            if (Input.anyKey) return true;
            if (Mathf.Abs(Input.GetAxisRaw("Mouse X")) > 0.05f) return true;
            if (Mathf.Abs(Input.GetAxisRaw("Mouse Y")) > 0.05f) return true;
        }
        catch (System.InvalidOperationException)
        {
            // The legacy backend is disabled; the Input System branch above owns it.
        }
        return false;
    }

    private void OnDestroy()
    {
        // This host is persistent during normal play, but it can be destroyed
        // on play-mode teardown. Unsubscribe before clearing it so a sceneLoaded
        // callback cannot recreate the host while objects are being unloaded.
        SceneManager.sceneLoaded -= OnSceneLoaded;
        if (instance == this) instance = null;
        groups.Clear();
        groupRoots.Clear();
        replayCanvasStates.Clear();
        photoHiddenCanvases.Clear();
        hiddenObjects.Clear();
    }
}
