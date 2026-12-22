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

    private readonly List<CanvasGroup> groups = new List<CanvasGroup>();
    private readonly List<Transform> groupRoots = new List<Transform>();

    private PlayerInventory inventory;
    private Transform mainCanvas;
    private float alpha;
    private float lastActivity;
    private bool revealPending = true;
    private bool cutsceneHidden;
    private bool replayHidden;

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

    /// <summary>Forces the gameplay HUD off while a replay is shown in photo mode.</summary>
    public static void SetReplayHidden(bool hidden)
    {
        EnsureInstance();
        if (instance == null || instance.replayHidden == hidden) return;

        instance.replayHidden = hidden;
        if (hidden)
        {
            instance.alpha = 0f;
            instance.lastActivity = Time.unscaledTime;
            instance.Apply();
        }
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

        Canvas canvas = FindMainCanvas();
        if (canvas != null)
        {
            mainCanvas = canvas.transform;
            AddGroup(mainCanvas.Find("HUD"));
            AddGroup(mainCanvas.Find("LoveShardCounter"));
            // Authored control hint placed directly on the canvas.
            AddGroup(mainCanvas.Find("Text (TMP)"));
        }

        // Start hidden and reveal over the first second; when the scene has the
        // stasis intro the reveal waits until PlayerInput.StasisLocked goes off.
        alpha = 0f;
        revealPending = true;
        cutsceneHidden = false;
        lastActivity = Time.unscaledTime;
        Apply();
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
    }

    private static Canvas FindMainCanvas()
    {
        Canvas[] canvases = Object.FindObjectsByType<Canvas>(
            FindObjectsInactive.Include, FindObjectsSortMode.None);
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
        if (groups.Count == 0) return;

        float dt = Time.unscaledDeltaTime;
        bool stasis = PlayerInput.StasisLocked;
        bool blocked = IsInterfaceBlocked();

        if (replayHidden)
        {
            alpha = 0f;
            revealPending = true;
            lastActivity = Time.unscaledTime;
            Apply();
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

        if (mainCanvas == null)
        {
            Canvas canvas = FindMainCanvas();
            if (canvas != null) mainCanvas = canvas.transform;
        }
    }

    /// <summary>
    /// Some HUD parts (the wallet counter is a runtime bootstrap) appear after
    /// the scene-loaded callback. Pick them up without rebuilding the list.
    /// </summary>
    private void RegisterLateGroups()
    {
        if (mainCanvas == null)
        {
            Canvas canvas = FindMainCanvas();
            if (canvas == null) return;
            mainCanvas = canvas.transform;
        }

        AddGroupIfMissing(mainCanvas.Find("HUD"));
        AddGroupIfMissing(mainCanvas.Find("LoveShardCounter"));
        AddGroupIfMissing(mainCanvas.Find("Text (TMP)"));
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
        if (instance == this) instance = null;
    }
}
