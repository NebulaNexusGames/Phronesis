using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Boots the vendored ACE Replay package in gameplay scenes, registers Phronesis
/// actors for visual capture, and exposes a single F5 toggle for its viewer.
/// ACE Replay replaces the former project-specific F5 save/browser system.
/// </summary>
[DefaultExecutionOrder(-10001)]
[DisallowMultipleComponent]
public sealed class ACEReplayIntegration : MonoBehaviour
{
    private const string ReplayPrefabResourcePath = "ACEReplay/ReplayManager";
    private const float ActorRescanInterval = 1f;

    private static readonly HashSet<string> ReplayActorComponentNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "CharacterBody",
        "PlayerAnimator",
        "PlayerCombat",
        "PlayerShield",
        "PlayerHealth",
        "MergeController",
        "CrystalFrog",
        "CrystalRoller",
        "MobHealth",
        "BossController",
        "BossHealth",
        "BossArena",
        "BridgeCutscene",
        "CrystalBridge",
        "MovingWaypointObject",
        "AcidCloud",
        "MobActivity",
        "WeaponPickup",
        "LoveShardPickup",
        "ParryableProjectile",
        "LeverController",
        "PressureButton",
        "BuildingDoorTrigger",
        "ShopEntranceController",
        "Corpse"
    };

    private static ACEReplayIntegration instance;

    private ACEReplay.ReplayManager replayManager;
    private GameObject replayManagerRoot;
    private ulong configuredSceneHandle = ulong.MaxValue;
    private float nextActorRescanAt;

    private bool hasSavedGameFlowState;
    private float savedTimeScale;
    private bool savedPaused;
    private bool savedInputBlocked;
    private bool savedPhotoMode;

    /// <summary>True while ACE's viewer is actively controlling the scene.</summary>
    public static bool IsPlaying => instance != null &&
        instance.replayManager != null && instance.replayManager.ReplayMode();

    /// <summary>True when the ACE manager has been created for the active game scene.</summary>
    public static bool IsAvailable => instance != null && instance.replayManager != null;

    /// <summary>True when there is enough buffered footage to open the viewer.</summary>
    public static bool CanStartReplay => instance != null && instance.CanStartReplayInternal;

    public static bool TryStartReplay()
    {
        return instance != null && instance.TryStartReplayInternal();
    }

    /// <summary>Registers a spawned actor or effect with the active ACE buffer.</summary>
    public static void RegisterActor(Transform actor)
    {
        if (actor == null || instance == null || instance.replayManager == null ||
            instance.replayManager.ReplayMode())
            return;

        Scene activeScene = SceneManager.GetActiveScene();
        if (!activeScene.IsValid() || actor.gameObject.scene.handle != activeScene.handle)
            return;

        instance.RegisterActorHierarchy(actor);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        instance = null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        if (instance != null) return;

        GameObject host = new GameObject("[ACE Replay Integration]");
        DontDestroyOnLoad(host);
        host.AddComponent<ACEReplayIntegration>();
    }

    private void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }

        instance = this;
        DontDestroyOnLoad(gameObject);
        SceneManager.sceneLoaded += OnSceneLoaded;
        ConfigureScene(SceneManager.GetActiveScene());
    }

    private void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        if (replayManager != null)
            replayManager.ReplayFinished -= RestoreGameFlowState;

        RestoreGameFlowState();
        if (replayManagerRoot != null)
            Destroy(replayManagerRoot);
        if (instance == this)
            instance = null;
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (mode == LoadSceneMode.Additive) return;

        RestoreGameFlowState();
        ReleaseSceneManager();
        configuredSceneHandle = ulong.MaxValue;
        ConfigureScene(scene);
    }

    private void ConfigureScene(Scene scene)
    {
        if (!scene.IsValid()) return;

        ulong sceneHandle = scene.handle.GetRawData();
        if (configuredSceneHandle == sceneHandle) return;
        configuredSceneHandle = sceneHandle;
        if (!IsGameplayScene(scene.name)) return;

        GameObject prefab = Resources.Load<GameObject>(ReplayPrefabResourcePath);
        if (prefab == null)
        {
            Debug.LogError("ACE Replay UI prefab is missing at Resources/" + ReplayPrefabResourcePath + ".prefab");
            configuredSceneHandle = ulong.MaxValue;
            return;
        }

        replayManagerRoot = Instantiate(prefab);
        replayManagerRoot.name = "ReplayManager";
        replayManager = replayManagerRoot.GetComponent<ACEReplay.ReplayManager>();
        if (replayManager == null)
        {
            Debug.LogError("The ACE Replay prefab does not contain ACEReplay.ReplayManager.", replayManagerRoot);
            Destroy(replayManagerRoot);
            replayManagerRoot = null;
            configuredSceneHandle = ulong.MaxValue;
            return;
        }

        replayManager.ReplayFinished += RestoreGameFlowState;
        ConfigureReplayCanvas();
        EnsureEventSystem();
        RegisterSceneActors(scene);
        nextActorRescanAt = Time.unscaledTime + ActorRescanInterval;
    }

    private void ReleaseSceneManager()
    {
        if (replayManager != null)
            replayManager.ReplayFinished -= RestoreGameFlowState;
        replayManager = null;

        if (replayManagerRoot != null)
            Destroy(replayManagerRoot);
        replayManagerRoot = null;
    }

    private void ConfigureReplayCanvas()
    {
        Canvas canvas = replayManagerRoot.GetComponentInChildren<Canvas>(true);
        if (canvas == null) return;

        // The original prefab serializes this RectTransform at zero scale.
        // Restore its intended screen-space UI size and place it above the HUD.
        RectTransform canvasRect = canvas.transform as RectTransform;
        if (canvasRect != null)
            canvasRect.localScale = Vector3.one;
        canvas.overrideSorting = true;
        canvas.sortingOrder = 1400;
    }

    private void EnsureEventSystem()
    {
        if (EventSystem.current != null) return;

        new GameObject("[ACE Replay EventSystem]",
            typeof(EventSystem), typeof(StandaloneInputModule));
    }

    private void Update()
    {
        if (replayManager == null)
        {
            if (hasSavedGameFlowState)
                RestoreGameFlowState();
            return;
        }

        if (replayManager.ReplayMode())
        {
            if (ReplayTogglePressed())
                replayManager.QuitReplayMode();
            return;
        }

        if (hasSavedGameFlowState)
            RestoreGameFlowState();

        if (ReplayTogglePressed())
            TryStartReplayInternal();

        if (Time.unscaledTime >= nextActorRescanAt)
        {
            RegisterSceneActors(SceneManager.GetActiveScene());
            nextActorRescanAt = Time.unscaledTime + ActorRescanInterval;
        }
    }

    private bool CanStartReplayInternal
    {
        get
        {
            return replayManager != null && !replayManager.ReplayMode() &&
                   replayManager.GetReplayLength() >= 2 &&
                   !PlayerShield.WorldFrozen;
        }
    }

    private bool TryStartReplayInternal()
    {
        if (replayManager == null || replayManager.ReplayMode()) return false;
        if (GameFlow.Paused || GameFlow.InputBlocked || GameFlow.PhotoMode || Time.timeScale <= 0.0001f)
            return false;
        if (CheatMenu.IsOpen || DialogueUI.IsDialogueBlockingInput)
            return false;
        if (PlayerShield.WorldFrozen)
            return false;

        RegisterSceneActors(SceneManager.GetActiveScene());
        if (replayManager.GetReplayLength() < 2)
        {
            Debug.Log("ACE Replay is still filling its buffer; play for a moment and press F5 again.");
            return false;
        }

        savedTimeScale = Time.timeScale;
        savedPaused = GameFlow.Paused;
        savedInputBlocked = GameFlow.InputBlocked;
        savedPhotoMode = GameFlow.PhotoMode;
        hasSavedGameFlowState = true;

        GameFlow.Paused = true;
        GameFlow.InputBlocked = true;
        GameFlow.PhotoMode = false;

        replayManager.EnterReplayMode();
        if (!replayManager.ReplayMode())
        {
            RestoreGameFlowState();
            return false;
        }
        return true;
    }

    private void RestoreGameFlowState()
    {
        if (!hasSavedGameFlowState) return;

        hasSavedGameFlowState = false;
        GameFlow.Paused = savedPaused;
        GameFlow.InputBlocked = savedInputBlocked;
        GameFlow.PhotoMode = savedPhotoMode;
        Time.timeScale = savedTimeScale;
    }

    private void RegisterSceneActors(Scene scene)
    {
        if (replayManager == null || !scene.IsValid()) return;

        MonoBehaviour[] components = FindObjectsByType<MonoBehaviour>(
            FindObjectsInactive.Include, FindObjectsSortMode.None);
        HashSet<Transform> actorRoots = new HashSet<Transform>();
        for (int i = 0; i < components.Length; i++)
        {
            MonoBehaviour component = components[i];
            if (component == null || component.gameObject.scene.handle != scene.handle ||
                !ReplayActorComponentNames.Contains(component.GetType().Name) ||
                IsUnderCanvas(component.transform))
                continue;

            actorRoots.Add(component.transform);
        }

        foreach (Transform actorRoot in actorRoots)
            RegisterActorHierarchy(actorRoot);
    }

    private void RegisterActorHierarchy(Transform actorRoot)
    {
        if (actorRoot == null) return;

        AddRecord(actorRoot.gameObject);

        Animator[] animators = actorRoot.GetComponentsInChildren<Animator>(true);
        for (int i = 0; i < animators.Length; i++)
            if (animators[i] != null) AddRecord(animators[i].gameObject);

        AudioSource[] audioSources = actorRoot.GetComponentsInChildren<AudioSource>(true);
        for (int i = 0; i < audioSources.Length; i++)
            if (audioSources[i] != null) AddRecord(audioSources[i].gameObject);

        ParticleSystem[] particles = actorRoot.GetComponentsInChildren<ParticleSystem>(true);
        for (int i = 0; i < particles.Length; i++)
            if (particles[i] != null) AddRecord(particles[i].gameObject);
    }

    private void AddRecord(GameObject actor)
    {
        if (actor == null || IsUnderCanvas(actor.transform)) return;
        if (actor.GetComponent<ACEReplay.Record>() == null)
            actor.AddComponent<ACEReplay.Record>();
    }

    private static bool IsUnderCanvas(Transform target)
    {
        return target != null && target.GetComponentInParent<Canvas>(true) != null;
    }

    private static bool IsGameplayScene(string sceneName)
    {
        return sceneName == "Prototype" ||
               sceneName == "PrototypeTestLvl" ||
               sceneName == "GameTestScene";
    }

    private static bool ReplayTogglePressed()
    {
#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null && Keyboard.current.f5Key.wasPressedThisFrame)
            return true;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        if (Input.GetKeyDown(KeyCode.F5))
            return true;
#endif
        return false;
    }
}
