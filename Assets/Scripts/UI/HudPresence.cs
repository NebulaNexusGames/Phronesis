using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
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

    private sealed class ReplayCanvasState
    {
        public Canvas Canvas;
        public CanvasGroup Group;
        public bool AddedGroup;
        public float OriginalAlpha;
        public bool OriginalBlocksRaycasts;
        public bool OriginalInteractable;
    }

    private readonly List<CanvasGroup> groups = new List<CanvasGroup>();
    private readonly List<Transform> groupRoots = new List<Transform>();
    private readonly List<ReplayCanvasState> replayCanvasStates = new List<ReplayCanvasState>();
    private readonly List<GameObject> replayHiddenObjects = new List<GameObject>();

    private PlayerInventory inventory;
    private Transform mainCanvas;
    private Transform hudRoot;
    private Transform loveShardRoot;
    private Transform textRoot;
    private float nextMainCanvasSearch;
    private float alpha;
    private float lastActivity;
    private float nextReplayCanvasScan;
    private bool revealPending = true;
    private bool cutsceneHidden;
    private bool replayHidden;
    private float appliedAlpha = float.NaN;
    private bool appliedInteractive;
    private bool applyDirty = true;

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
        if (hidden) instance.lastActivity = Time.unscaledTime;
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
        SceneManager.sceneLoaded -= OnSceneLoaded;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        EnsureInstance();
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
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

    private static void EnsureInstance()
    {
        if (instance != null) return;

        GameObject host = new GameObject("[HudPresence]");
        Object.DontDestroyOnLoad(host);
        instance = host.AddComponent<HudPresence>();
    }

    private void CaptureScene()
    {
        groups.Clear();
        groupRoots.Clear();
        inventory = Object.FindAnyObjectByType<PlayerInventory>();
        mainCanvas = null;
        hudRoot = null;
        loveShardRoot = null;
        textRoot = null;
        nextMainCanvasSearch = 0f;
        applyDirty = true;

        Canvas canvas = FindMainCanvas();
        if (canvas != null)
        {
            mainCanvas = canvas.transform;
            hudRoot = mainCanvas.Find("HUD");
            loveShardRoot = mainCanvas.Find("LoveShardCounter");
            // Authored control hint placed directly on the canvas.
            textRoot = mainCanvas.Find("Text (TMP)");
            AddGroup(hudRoot);
            AddGroup(loveShardRoot);
            AddGroup(textRoot);
        }

        // Start hidden and reveal over the first second; when the scene has the
        // stasis intro the reveal waits until PlayerInput.StasisLocked goes off.
        alpha = 0f;
        revealPending = true;
        cutsceneHidden = false;
        lastActivity = Time.unscaledTime;
        nextReplayCanvasScan = 0f;
        PruneReplayCanvasHiding();
        if (replayHidden) RefreshReplayCanvasHiding(true);
        Apply();
    }

    // ---------------------------------------------------- replay HUD hiding

    private static bool IsReplayUiCanvas(Canvas canvas)
    {
        if (canvas == null) return true;
        string name = canvas.gameObject.name;
        // Keep the replay controls and the scene fade overlay visible.
        if (name == "[SceneFade]") return true;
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

        // Hide the authored world-space interaction prompts too.
        if (replayHiddenObjects.Count == 0 || force)
        {
            GameObject prompts = GameObject.Find("[InteractionPrompts]");
            if (prompts != null && prompts.activeSelf)
            {
                prompts.SetActive(false);
                replayHiddenObjects.Add(prompts);
            }
        }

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

        for (int i = replayHiddenObjects.Count - 1; i >= 0; i--)
        {
            GameObject hidden = replayHiddenObjects[i];
            if (hidden == null)
            {
                replayHiddenObjects.RemoveAt(i);
                continue;
            }
            if (hidden.activeSelf) hidden.SetActive(false);
        }
    }

    private void PruneReplayCanvasHiding()
    {
        for (int i = replayCanvasStates.Count - 1; i >= 0; i--)
        {
            ReplayCanvasState state = replayCanvasStates[i];
            if (state != null && state.Canvas != null && state.Group != null) continue;
            replayCanvasStates.RemoveAt(i);
        }
        for (int i = replayHiddenObjects.Count - 1; i >= 0; i--)
            if (replayHiddenObjects[i] == null) replayHiddenObjects.RemoveAt(i);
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

        for (int i = 0; i < replayHiddenObjects.Count; i++)
            if (replayHiddenObjects[i] != null) replayHiddenObjects[i].SetActive(true);
        replayHiddenObjects.Clear();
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
        Canvas[] canvases = Object.FindObjectsByType<Canvas>(
            FindObjectsInactive.Include);
        for (int i = 0; i < canvases.Length; i++)
        {
            Canvas canvas = canvases[i];
            if (canvas != null && canvas.name == "Canvas") return canvas;
        }
        return null;
    }

    private void Update()
    {
        RegisterLateGroups();
        PruneGroups();
        if (groups.Count == 0 && !replayHidden) return;

        float dt = Time.unscaledDeltaTime;
        bool stasis = PlayerInput.StasisLocked;
        bool blocked = IsInterfaceBlocked();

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

        if (stasis)
        {
            // Trapped in the crystal: no HUD at all, only the hint canvas.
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
        bool interactive = alpha > 0.01f;
        if (!applyDirty && alpha == appliedAlpha && interactive == appliedInteractive) return;
        applyDirty = false;
        appliedAlpha = alpha;
        appliedInteractive = interactive;
        for (int i = 0; i < groups.Count; i++)
        {
            CanvasGroup group = groups[i];
            if (group == null) continue;
            group.alpha = alpha;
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

    private void EnsureMainCanvas()
    {
        if (mainCanvas != null) return;
        if (Time.unscaledTime < nextMainCanvasSearch) return;
        nextMainCanvasSearch = Time.unscaledTime + 0.25f;
        Canvas canvas = FindMainCanvas();
        if (canvas != null) mainCanvas = canvas.transform;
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
        replayHiddenObjects.Clear();
    }
}
