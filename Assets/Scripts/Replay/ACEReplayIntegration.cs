using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Boots ACE Replay in gameplay scenes and registers visual actors. F5/Tab
/// controls the playback UI; the gameplay F5 recording toggle and pause-menu
/// recording button are disabled for this version. Public recording APIs and
/// the archive/browser/playback implementation remain Phronesis-owned; ACE
/// remains responsible for capturing and applying frames.
/// </summary>
[DefaultExecutionOrder(-10001)]
[DisallowMultipleComponent]
public sealed class ACEReplayIntegration : MonoBehaviour
{
    private const string ReplayPrefabResourcePath = "ACEReplay/ReplayManager";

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
    private static int shardSerial;

    private ACEReplay.ReplayManager replayManager;
    private GameObject replayManagerRoot;
    private ACEReplayPlaybackUI playbackUi;
    // Unity 6.3+ exposes Scene.handle as SceneHandle. Keep the typed handle
    // instead of assuming the older int API or converting through raw data.
    private SceneHandle configuredSceneHandle;
    private bool hasConfiguredSceneHandle;
    private string configuredSceneName = string.Empty;

    private bool hasSavedGameFlowState;
    private bool hasSavedSceneHandle;
    private SceneHandle savedSceneHandle;
    private float savedTimeScale;
    private bool savedPaused;
    private bool savedInputBlocked;
    private bool savedPhotoMode;
    private bool savedPhotoModePaused;
    private bool loadingPendingReplay;
    private bool replayRenderingMode;
    private bool recordingSessionActive;
    private bool replaySaving;
    private bool sceneTransitionPending;
    private bool advancingPlaybackSegment;
    private bool exitingReplayToMenu;
    private bool leavingReplayToMenu;
    private static int escapeConsumedFrame = -1;
    private ACEReplayClipData playbackClip;
    private int playbackSegmentIndex;
    private ACEReplayPlaybackState pendingPlaybackRestore;
    private readonly HashSet<Transform> actorRootsScratch = new HashSet<Transform>();
    // One hierarchy scan collects every component track instead of running four
    // separate GetComponentsInChildren traversals for each registered actor.
    private readonly List<Component> actorComponentBuffer = new List<Component>();
    private readonly List<GameObject> replayModelBuffer = new List<GameObject>();
    private readonly List<GameObject> animatorObjectBuffer = new List<GameObject>();
    private readonly List<GameObject> audioObjectBuffer = new List<GameObject>();
    private readonly List<GameObject> particleObjectBuffer = new List<GameObject>();
    private readonly Stack<Transform> proceduralPartStack = new Stack<Transform>();
    private readonly List<ACEReplaySceneSegmentData> recordedSegments =
        new List<ACEReplaySceneSegmentData>();
    private readonly List<ACEReplayAudioCapture> recordedAudioEvents =
        new List<ACEReplayAudioCapture>();
    private readonly List<ACEReplayFxCapture> recordedFxEvents =
        new List<ACEReplayFxCapture>();
    private List<ACEReplayFxEvent> playbackFxEvents;
    private int nextPlaybackFxIndex;
    private int lastPlaybackFrame = -1;
    private float recordingElapsedTime;
    private float recordingClockLastUpdatedAt;

    /// <summary>True while ACE's manager is applying replay frames.</summary>
    public static bool IsPlaying => instance != null &&
        instance.replayManager != null && instance.replayManager.ReplayMode();

    /// <summary>Replay clock rate for transient FX (0 while paused, else ACE speed).</summary>
    public static float PlaybackSpeed => instance != null && instance.replayManager != null &&
        instance.replayManager.ReplayMode()
        ? (instance.replayManager.IsPaused ? 0f : instance.replayManager.CurrentSpeed)
        : 1f;

    /// <summary>Current ACE frame while a replay is active, else -1.</summary>
    public static int CurrentPlaybackFrameIndex => instance != null && instance.replayManager != null &&
        instance.replayManager.ReplayMode() ? instance.replayManager.CurrentFrameIndex : -1;

    /// <summary>Sample duration of the active replay clip.</summary>
    public static float PlaybackSampleInterval => instance != null && instance.replayManager != null
        ? instance.replayManager.ReplaySampleInterval : 0.05f;

    /// <summary>True while the user-requested ACE capture is active.</summary>
    public static bool IsRecording => instance != null && instance.recordingSessionActive;

    /// <summary>
    /// Frame on which Escape closed replay playback. The pause menu ignores
    /// that press so leaving the replay viewer never also opens pause.
    /// </summary>
    public static int EscapeConsumedFrame => escapeConsumedFrame;

    /// <summary>
    /// True while replay saving/loading/transition should own the screen and
    /// the gameplay pause menu must stay closed.
    /// </summary>
    public static bool BlocksPauseMenu => instance != null &&
        (instance.leavingReplayToMenu || instance.exitingReplayToMenu ||
         instance.pendingPlaybackRestore != null || instance.loadingPendingReplay ||
         instance.replaySaving);

    public static bool IsAvailable => instance != null && instance.replayManager != null;

    public static bool CanStartRecording => instance != null && instance.CanStartRecordingInternal;

    /// <summary>Compatibility alias for legacy callers that used the replay viewer.</summary>
    public static bool CanStartReplay => CanStartRecording;

    public static bool TryStartReplay() { return TryStartRecording(); }

    public static bool TryStartRecording()
    {
        return instance != null && instance.StartRecordingInternal();
    }

    public static bool ToggleRecording()
    {
        if (instance == null || instance.replayManager == null) return false;
        return instance.recordingSessionActive
            ? instance.StopRecordingAndSave()
            : instance.StartRecordingInternal();
    }

    /// <summary>
    /// Closes the current replay scene before it is unloaded. Supported scene
    /// changes retain the recording session and start a new segment afterward.
    /// </summary>
    public static void BeforeSceneTransition()
    {
        BeforeSceneTransition(null);
    }

    public static void BeforeSceneTransition(string nextSceneName)
    {
        GameAudio.SetPitchMultiplier(1f);
        if (instance == null) return;

        if (instance.replayManager != null && instance.replayManager.IsCaptureEnabled)
        {
            instance.CaptureCurrentSegment();
            if (string.IsNullOrEmpty(nextSceneName) || IsGameplayScene(nextSceneName))
            {
                // The legacy overload does not identify its destination. Keep
                // the session pending and let sceneLoaded decide whether to
                // resume it or save it when the destination is known.
                instance.sceneTransitionPending = true;
            }
            else
            {
                instance.StopRecordingAndSave(false);
            }
        }

        if (instance.replayManager != null && instance.replayManager.ReplayMode())
        {
            instance.replayManager.QuitReplayMode();
            instance.playbackUi = null;
        }
    }

    /// <summary>Captures a transient visual FX spawn for the active ACE clip.</summary>
    public static void RecordFxEvent(string spriteName, Vector3 position, Color color,
        float startScale, float endScale, float duration, float spin, float angle,
        int sortingOrder)
    {
        if (instance == null || instance.replayManager == null ||
            !instance.replayManager.IsCaptureEnabled || string.IsNullOrEmpty(spriteName))
            return;

        instance.StoreFxEvent(spriteName, position, color, startScale, endScale,
            duration, spin, angle, sortingOrder);
    }

    /// <summary>Captures a one-shot sound event for the active ACE clip.</summary>
    public static void RecordAudioEvent(string clipName, Vector3 position, float volume,
        float pitch, float spatialBlend, float maxDistance)
    {
        if (instance == null || instance.replayManager == null ||
            !instance.replayManager.IsCaptureEnabled || string.IsNullOrEmpty(clipName))
            return;

        instance.StoreAudioEvent(clipName, position, volume, pitch,
            spatialBlend, maxDistance);
    }

    /// <summary>Registers a spawned actor or effect with the active ACE recorder.</summary>
    public static void RegisterActor(Transform actor)
    {
        if (actor == null || instance == null || instance.replayManager == null ||
            instance.loadingPendingReplay || instance.replayManager.ReplayMode())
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
        escapeConsumedFrame = -1;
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
        if (recordingSessionActive)
            StopRecordingAndSave(false);
        if (replayManager != null)
            replayManager.ReplayFinished -= OnReplayFinished;

        loadingPendingReplay = false;
        replaySaving = false;
        LoadingProgressUI.Hide();
        SetReplayRenderingMode(false);
        RestoreGameFlowState();
        if (replayManagerRoot != null)
            Destroy(replayManagerRoot);
        if (instance == this) instance = null;
    }

    private void OnApplicationQuit()
    {
        if (recordingSessionActive)
            StopRecordingAndSave(false);
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (mode == LoadSceneMode.Additive) return;

        bool wasReplayActive = replayManager != null && replayManager.ReplayMode();
        bool replayLoad = pendingPlaybackRestore != null ||
                          ACEReplayArchive.HasPendingReplayFor(scene.name);
        bool replayExit = leavingReplayToMenu || exitingReplayToMenu;
        bool replayTransition = wasReplayActive || replayLoad || replayExit;
        bool staleFlow = hasSavedGameFlowState && !SavedFlowBelongsToActiveScene();
        // A multi-scene replay intentionally carries its original saved flow
        // across scene handles. A new replay must not inherit stale state from
        // an unrelated earlier session.
        bool preserveSavedFlow = hasSavedGameFlowState &&
                                 (!staleFlow || pendingPlaybackRestore != null);

        // SceneFade finalizes the outgoing segment before activation. A direct
        // scene load is still closed safely here rather than leaving a stale
        // capture running against destroyed actors.
        if (replayManager != null && replayManager.IsCaptureEnabled)
        {
            CaptureCurrentSegment();
            StopRecordingAndSave(false);
        }
        if (wasReplayActive) replayManager.QuitReplayMode();

        loadingPendingReplay = false;
        leavingReplayToMenu = false;
        SetReplayRenderingMode(false);
        if (replayLoad && !replayExit)
        {
            // The new scene's Awake/Start runs before LoadPendingReplay. Keep
            // its HUD hidden during that import instead of flashing it for a
            // frame between the old and new replay segments.
            HudPresence.SetReplayHidden(true);
        }

        if (replayLoad && !replayExit && preserveSavedFlow)
        {
            // Keep the pre-replay state for OnReplayFinished, but do not let a
            // sceneLoaded handler or the outgoing scene's clock run the new
            // scene while playback is being prepared.
            SetReplayFlow();
        }
        else
        {
            // This includes replay exit, a direct load during replay, and any
            // ordinary scene change with stale saved flow. Reset in ACE as well
            // as PauseMenu so the result does not depend on subscriber order.
            if (replayTransition || staleFlow || hasSavedGameFlowState)
                DiscardGameFlowState();
            ResetFlowForScene(scene);
        }
        GameAudio.SetPitchMultiplier(1f);

        ReleaseSceneManager();
        configuredSceneHandle = default(SceneHandle);
        hasConfiguredSceneHandle = false;

        if (recordingSessionActive && !IsGameplayScene(scene.name))
            StopRecordingAndSave(false);
        ConfigureScene(scene);
        if (!loadingPendingReplay && !replaySaving && LoadingProgressUI.IsVisible)
            LoadingProgressUI.Hide();
    }

    private void ConfigureScene(Scene scene)
    {
        if (!scene.IsValid()) return;

        SceneHandle sceneHandle = scene.handle;
        if (hasConfiguredSceneHandle && configuredSceneHandle == sceneHandle) return;
        configuredSceneHandle = sceneHandle;
        hasConfiguredSceneHandle = true;
        configuredSceneName = scene.name;
        if (!IsGameplayScene(scene.name)) return;

        GameObject prefab = Resources.Load<GameObject>(ReplayPrefabResourcePath);
        if (prefab == null)
        {
            Debug.LogError("ACE Replay manager prefab is missing at Resources/" + ReplayPrefabResourcePath + ".prefab");
            configuredSceneHandle = default(SceneHandle);
            hasConfiguredSceneHandle = false;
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
            configuredSceneHandle = default(SceneHandle);
            hasConfiguredSceneHandle = false;
            return;
        }

        replayManager.SetCaptureEnabled(false);
        // 20 Hz samples (2400 = 120 s ring buffer): the prefab's 5 Hz rate
        // missed short mob one-shot states (frog mouth/land holds ~0.4 s).
        replayManager.SetRecordSettings(2400, 0.05f);
        replayManager.SetInterpolationEnabled(true);
        replayManager.ReplayFinished += OnReplayFinished;
        DisableDefaultReplayCanvas();
        EnsureEventSystem();
        RegisterSceneActors(scene);

        if (recordingSessionActive)
        {
            sceneTransitionPending = true;
            StartCoroutine(ResumeRecordingAfterSceneLoaded(scene));
        }

        if (ACEReplayArchive.HasPendingReplayFor(scene.name))
        {
            loadingPendingReplay = true;
            PauseGameplayForReplay();
            if (!LoadingProgressUI.IsVisible)
                LoadingProgressUI.Show(Localization.T("Загрузка реплея"), 0.62f);
            LoadingProgressUI.SetProgress(0.64f, Localization.T("Подготовка реплея"));
            StartCoroutine(LoadPendingReplay(scene));
        }
    }

    private void ReleaseSceneManager()
    {
        if (replayManager != null)
            replayManager.ReplayFinished -= OnReplayFinished;
        replayManager = null;
        playbackUi = null;

        if (replayManagerRoot != null)
            Destroy(replayManagerRoot);
        replayManagerRoot = null;
    }

    private IEnumerator ResumeRecordingAfterSceneLoaded(Scene scene)
    {
        // Wait until scene Start/OnEnable setup has settled before capturing
        // frame zero in the new scene (notably the Death scene's player setup).
        yield return null;
        yield return new WaitForEndOfFrame();

        if (!recordingSessionActive)
        {
            sceneTransitionPending = false;
            yield break;
        }

        if (replayManager == null || !scene.IsValid() ||
            SceneManager.GetActiveScene().handle != scene.handle ||
            !IsGameplayScene(scene.name))
        {
            StopRecordingAndSave(false);
            yield break;
        }

        RegisterSceneActors(scene);
        configuredSceneName = scene.name;
        if (!replayManager.BeginCapture())
        {
            StopRecordingAndSave(false);
            yield break;
        }

        recordedAudioEvents.Clear();
        recordedFxEvents.Clear();
        recordingElapsedTime = 0f;
        recordingClockLastUpdatedAt = Time.unscaledTime;
        sceneTransitionPending = false;
    }

    private void AdvancePlaybackSegment()
    {
        if (playbackClip == null || replayManager == null) return;
        int nextIndex = playbackSegmentIndex + 1;
        ACEReplaySceneSegmentData nextSegment = playbackClip.GetSegment(nextIndex);
        if (nextSegment == null) return;

        ACEReplayPlaybackState state = CapturePlaybackState();
        // Auto-advance continues seamlessly at the start of the next scene
        // segment while preserving playback speed, camera, UI and waypoints.
        state.localTime = 0f;
        state.playing = true;
        BeginPlaybackSegmentTransition(nextIndex, state);
    }

    private void SeekPlaybackSegment(int targetSegment, float localTime)
    {
        if (playbackClip == null || replayManager == null ||
            !replayManager.ReplayMode())
            return;
        if (targetSegment < 0 || targetSegment >= playbackClip.SegmentCount) return;

        ACEReplayPlaybackState state = CapturePlaybackState();
        state.localTime = Mathf.Max(0f, localTime);
        state.playing = false;
        BeginPlaybackSegmentTransition(targetSegment, state);
    }

    private ACEReplayPlaybackState CapturePlaybackState()
    {
        if (playbackUi != null)
        {
            ACEReplayPlaybackState captured = playbackUi.CaptureState();
            if (captured != null) return captured;
        }
        return new ACEReplayPlaybackState
        {
            segmentIndex = playbackSegmentIndex,
            speedIndex = replayManager != null ? replayManager.SpeedIndex : 2,
            playing = replayManager != null && replayManager.ReplayMode() &&
                     !replayManager.IsPaused,
            uiVisible = true,
            cameraMode = ACEReplayCameraMode.Player,
            selectedSceneCamera = -1,
            cinematicMode = false,
            localTime = replayManager != null
                ? Mathf.Max(0f, replayManager.CurrentReplayTime) : 0f,
            waypoints = Array.Empty<ACEReplayFreeCamera.CinematicWaypoint>()
        };
    }

    private void BeginPlaybackSegmentTransition(int targetSegment,
        ACEReplayPlaybackState restoreState)
    {
        if (playbackClip == null || replayManager == null) return;
        targetSegment = Mathf.Clamp(targetSegment, 0,
            Mathf.Max(0, playbackClip.SegmentCount - 1));
        ACEReplaySceneSegmentData target = playbackClip.GetSegment(targetSegment);
        if (target == null) return;

        pendingPlaybackRestore = restoreState;
        ACEReplayArchive.SetPendingReplay(playbackClip, targetSegment);
        advancingPlaybackSegment = true;
        replayManager.QuitReplayMode();
        advancingPlaybackSegment = false;
        playbackSegmentIndex = targetSegment;
        playbackUi = null;
        PauseGameplayForReplay();
        LoadingProgressUI.Show(Localization.T("Загрузка реплея"), 0.18f);
        LoadingProgressUI.SetTitle(Localization.T("Переход к следующему фрагменту"));
        SceneFade.LoadScene(target.sceneName);
    }

    private void DisableDefaultReplayCanvas()
    {
        Canvas canvas = replayManagerRoot != null
            ? replayManagerRoot.GetComponentInChildren<Canvas>(true) : null;
        if (canvas != null) canvas.gameObject.SetActive(false);
    }

    private void EnsureEventSystem()
    {
        if (EventSystem.current != null) return;
        new GameObject("[ACE Replay EventSystem]",
            typeof(EventSystem), typeof(StandaloneInputModule));
    }

    private void Update()
    {
        UpdateRecordingClock();
        GameSfx.TickReplayAudio();

        if (replayManager == null)
        {
            if (hasSavedGameFlowState && !loadingPendingReplay && !SceneFade.IsTransitioning)
                RestoreGameFlowState();
            return;
        }

        if (replayManager.ReplayMode())
        {
            // Auto-advance only when playback naturally reaches the last sample
            // while playing; pausing on the final frame stays in that segment.
            if (replayManager.ReachedReplayEnd && playbackClip != null &&
                playbackSegmentIndex + 1 < playbackClip.SegmentCount)
            {
                AdvancePlaybackSegment();
                return;
            }
            if (ReplayUiTogglePressed() && playbackUi != null)
                playbackUi.ToggleVisibility();
            if (EscapePressed())
            {
                escapeConsumedFrame = Time.frameCount;
                if (playbackUi != null)
                {
                    playbackUi.RequestExit();
                    return;
                }
            }
            DispatchPlaybackFx();
            return;
        }

        // A playback segment transition keeps the outgoing scene frozen until
        // the target segment's restored replay session takes over.
        if (pendingPlaybackRestore != null) return;
        if (replaySaving) return;
        if (sceneTransitionPending) return;
        if (hasSavedGameFlowState && !loadingPendingReplay && !SceneFade.IsTransitioning)
            RestoreGameFlowState();
    }

    private bool CanStartRecordingInternal
    {
        get
        {
            return replayManager != null && !replayManager.ReplayMode() &&
                   !recordingSessionActive && !replaySaving && !sceneTransitionPending &&
                   !PlayerShield.WorldFrozen && !PlayerInput.StasisLocked && !GameFlow.Paused &&
                   !GameFlow.InputBlocked && !GameFlow.PhotoMode &&
                   Time.timeScale > 0.0001f && !CheatMenu.IsOpen &&
                   !DialogueUI.IsDialogueBlockingInput && IsGameplayScene(configuredSceneName);
        }
    }

    private bool StartRecordingInternal()
    {
        if (!CanStartRecordingInternal)
        {
            if (replayManager != null && !recordingSessionActive)
                SaveToast.Show(Localization.T("Сейчас нельзя начать запись реплея"));
            return false;
        }

        Scene activeScene = SceneManager.GetActiveScene();
        // ConfigureScene has already registered the scene's actors, and runtime
        // actors register through ReplayManager.RegisterCommandReplayActor.
        // Repeating a full FindObjectsByType/hierarchy scan on every recording
        // start causes a large one-frame hitch. Keep the scan only as a fallback
        // for an unexpected active-scene change without ConfigureScene.
        if (!hasConfiguredSceneHandle || configuredSceneHandle != activeScene.handle ||
            replayManager.records.Count == 0)
            RegisterSceneActors(activeScene);
        if (!replayManager.BeginCapture()) return false;

        configuredSceneName = activeScene.name;
        recordedSegments.Clear();
        recordedAudioEvents.Clear();
        recordedFxEvents.Clear();
        recordingElapsedTime = 0f;
        recordingClockLastUpdatedAt = Time.unscaledTime;
        recordingSessionActive = true;
        sceneTransitionPending = false;
        // This toast is visible during the first recorded frames. Use the flat
        // style so its expensive lava shader cannot add GPU cost to that spike.
        SaveToast.Show(Localization.T("Запись реплея началась"), 3f, false);
        return true;
    }

    private void UpdateRecordingClock()
    {
        if (!recordingSessionActive || replayManager == null || !replayManager.IsCaptureEnabled)
            return;

        float now = Time.unscaledTime;
        if (Time.timeScale > 0.0001f)
            recordingElapsedTime += Mathf.Max(0f, now - recordingClockLastUpdatedAt);
        recordingClockLastUpdatedAt = now;
    }

    private float GetRecordingElapsedTime()
    {
        float elapsed = recordingElapsedTime;
        if (recordingSessionActive && replayManager != null &&
            replayManager.IsCaptureEnabled && Time.timeScale > 0.0001f)
            elapsed += Mathf.Max(0f, Time.unscaledTime - recordingClockLastUpdatedAt);
        return Mathf.Max(0f, elapsed);
    }

    private bool CaptureCurrentSegment(float elapsedOverride = -1f)
    {
        if (replayManager == null) return false;

        float elapsed;
        if (elapsedOverride >= 0f)
        {
            elapsed = elapsedOverride;
        }
        else
        {
            if (!replayManager.IsCaptureEnabled) return false;
            elapsed = GetRecordingElapsedTime();
            replayManager.EndCapture();
        }
        bool created = false;
        ACEReplaySceneSegmentData segment = null;
        string error = null;
        try
        {
            created = ACEReplayArchive.TryCreateSegment(replayManager, configuredSceneName,
                recordedAudioEvents, recordedFxEvents, elapsed, out segment, out error);
        }
        catch (Exception exception)
        {
            // Never wedge the recording session: report and let the caller
            // reset state and show the failure toast.
            error = exception.Message;
            Debug.LogError("[ACE Replay] Segment export failed: " + exception);
        }
        if (created)
        {
            // Cleanup only after the archive owns independent FrameData copies.
            // The failure path below deliberately leaves every source ring and
            // event intact for the caller to handle.
            for (int i = replayManager.records.Count - 1; i >= 0; i--)
            {
                ACEReplay.Record record = replayManager.records[i];
                if (ReferenceEquals(record, null) || record == null)
                {
                    // A destroyed wrapper cannot be cleared or replayed, so
                    // release it only after its immutable copy exists.
                    replayManager.RemoveRecordAt(i);
                    continue;
                }
                record.ClearFrameList();
            }
            recordedAudioEvents.Clear();
            recordedFxEvents.Clear();
            recordedSegments.Add(segment);
            return true;
        }

        if (!string.IsNullOrEmpty(error) && error != "Play for a moment before saving a replay.")
            Debug.LogWarning("[ACE Replay] Could not finalize scene segment: " + error);
        return false;
    }

    private bool StopRecordingAndSave(bool showToast = true)
    {
        if (!recordingSessionActive &&
            (replayManager == null || !replayManager.IsCaptureEnabled))
            return false;

        if (showToast && Application.isPlaying && isActiveAndEnabled && !replaySaving)
        {
            replaySaving = true;
            StartCoroutine(StopRecordingAndSaveRoutine());
            return true;
        }
        return StopRecordingAndSaveImmediate(showToast);
    }

    private bool StopRecordingAndSaveImmediate(bool showToast)
    {
        if (!recordingSessionActive &&
            (replayManager == null || !replayManager.IsCaptureEnabled))
            return false;

        CaptureCurrentSegment();
        recordingSessionActive = false;
        sceneTransitionPending = false;
        return FinishReplaySave(showToast, out _);
    }

    private bool FinishReplaySave(bool showToast, out string toast)
    {
        bool saved = ACEReplayArchive.SaveSegments(recordedSegments,
            out ACEReplayClipSummary summary, out string error);
        recordedSegments.Clear();
        recordedAudioEvents.Clear();
        recordedFxEvents.Clear();

        if (saved)
        {
            string message = "[ACE Replay] Saved " + summary.title;
            toast = Localization.T("Реплей ACE сохранён") + " · " + summary.title;
            if (showToast) SaveToast.Show(toast, 3.4f);
            else Debug.Log(message);
            return true;
        }

        string failure = "[ACE Replay] Could not save clip: " + error;
        toast = Localization.T("Не удалось сохранить реплей") +
                (string.IsNullOrEmpty(error) ? "." : ": " + error);
        if (showToast) SaveToast.Show(toast, 3.4f);
        else if (!string.IsNullOrEmpty(error)) Debug.LogWarning(failure);
        return false;
    }

    private IEnumerator StopRecordingAndSaveRoutine()
    {
        // Stop capture immediately so no frames are added while the progress
        // overlay is up, but keep the elapsed clock for audio/FX trimming.
        float elapsed = GetRecordingElapsedTime();
        if (replayManager != null) replayManager.EndCapture();
        recordingSessionActive = false;
        sceneTransitionPending = false;

        // Pause gameplay while the asynchronous-looking save UI animates.
        float savedTimeScale = Time.timeScale;
        bool savedPaused = GameFlow.Paused;
        bool savedInputBlocked = GameFlow.InputBlockedWithoutTransition;
        bool savedPhotoMode = GameFlow.PhotoMode;
        bool savedPhotoModePaused = GameFlow.PhotoModePaused;
        GameFlow.Paused = true;
        GameFlow.InputBlocked = true;
        GameFlow.PhotoMode = false;
        GameFlow.PhotoModePaused = false;
        Time.timeScale = 0f;
        EntityAnimationGroup.SyncFlowFrozen();

        LoadingProgressUI.Show(Localization.T("Сохранение реплея"), 0.03f);
        yield return null;

        // Short staged count-up: export, then write the archive.
        LoadingProgressUI.SetProgress(0.20f, Localization.T("Экспорт записи"));
        yield return AnimateReplayProgress(0.20f, 0.42f, 0.14f);

        CaptureCurrentSegment(elapsed);
        LoadingProgressUI.SetProgress(0.52f, Localization.T("Сохранение файла"));
        yield return null;
        yield return AnimateReplayProgress(0.52f, 0.78f, 0.12f);

        FinishReplaySave(false, out string toast);
        yield return AnimateReplayProgress(0.78f, 1f, 0.16f);
        LoadingProgressUI.SetProgress(1f, Localization.T("Готово"));
        yield return new WaitForSecondsRealtime(0.18f);

        LoadingProgressUI.Hide();
        GameFlow.Paused = savedPaused;
        GameFlow.InputBlocked = savedInputBlocked;
        GameFlow.PhotoMode = savedPhotoMode;
        GameFlow.PhotoModePaused = savedPhotoModePaused;
        Time.timeScale = savedTimeScale;
        EntityAnimationGroup.SyncFlowFrozen();
        replaySaving = false;
        SaveToast.Show(toast, 3.4f);
    }

    private static IEnumerator AnimateReplayProgress(float from, float to, float duration)
    {
        float time = 0f;
        while (time < duration)
        {
            time += Time.unscaledDeltaTime;
            LoadingProgressUI.SetProgress(Mathf.Lerp(from, to,
                Mathf.Clamp01(time / Mathf.Max(0.001f, duration))));
            yield return null;
        }
    }

    private void StoreAudioEvent(string clipName, Vector3 position, float volume,
        float pitch, float spatialBlend, float maxDistance)
    {
        float elapsed = GetRecordingElapsedTime();
        recordedAudioEvents.Add(new ACEReplayAudioCapture
        {
            elapsedTime = elapsed,
            clipName = clipName,
            position = position,
            volume = volume,
            pitch = pitch,
            spatialBlend = spatialBlend,
            maxDistance = maxDistance
        });

        float retainedDuration = replayManager != null
            ? replayManager.RecordCapacity * Mathf.Max(0.01f, replayManager.RecordInterval)
            : 0f;
        float oldestRetainedTime = elapsed - retainedDuration;
        for (int i = recordedAudioEvents.Count - 1; i >= 0; i--)
            if (recordedAudioEvents[i].elapsedTime < oldestRetainedTime)
                recordedAudioEvents.RemoveAt(i);
    }

    private void StoreFxEvent(string spriteName, Vector3 position, Color color,
        float startScale, float endScale, float duration, float spin, float angle,
        int sortingOrder)
    {
        float elapsed = GetRecordingElapsedTime();
        recordedFxEvents.Add(new ACEReplayFxCapture
        {
            elapsedTime = elapsed,
            spriteName = spriteName,
            position = position,
            color = color,
            startScale = startScale,
            endScale = endScale,
            duration = duration,
            spin = spin,
            angle = angle,
            sortingOrder = sortingOrder
        });

        float retainedDuration = replayManager != null
            ? replayManager.RecordCapacity * Mathf.Max(0.01f, replayManager.RecordInterval)
            : 0f;
        float oldestRetainedTime = elapsed - retainedDuration;
        for (int i = recordedFxEvents.Count - 1; i >= 0; i--)
            if (recordedFxEvents[i].elapsedTime < oldestRetainedTime)
                recordedFxEvents.RemoveAt(i);
    }

    private void DispatchPlaybackFx()
    {
        if (playbackFxEvents == null || playbackFxEvents.Count == 0 || replayManager == null)
            return;

        int currentFrame = replayManager.CurrentFrameIndex;
        if (currentFrame < lastPlaybackFrame)
        {
            // Seeked backwards: rewind the cursor to this frame.
            nextPlaybackFxIndex = 0;
            while (nextPlaybackFxIndex < playbackFxEvents.Count &&
                   playbackFxEvents[nextPlaybackFxIndex].frameIndex < currentFrame)
                nextPlaybackFxIndex++;
        }
        lastPlaybackFrame = currentFrame;

        while (nextPlaybackFxIndex < playbackFxEvents.Count)
        {
            ACEReplayFxEvent fx = playbackFxEvents[nextPlaybackFxIndex];
            if (fx == null)
            {
                nextPlaybackFxIndex++;
                continue;
            }
            if (fx.frameIndex > currentFrame) break;
            nextPlaybackFxIndex++;
            if (fx.frameIndex < currentFrame - 1) continue;
            GameplayFx.PlaybackSpawnFx(fx.spriteName, fx.position, fx.color,
                fx.startScale, fx.endScale, fx.duration, fx.spin, fx.angle, fx.sortingOrder);
        }
    }

    private void SetReplayRenderingMode(bool active)
    {
        if (replayRenderingMode != active)
        {
            replayRenderingMode = active;
            MobActivity.SetReplayMode(active);
            VisibilityCulling.SetReplayMode(active);
            if (active) PlayerInventory.CloseAnyOpen();
        }
        // No gameplay HUD, overlays, inventory, dialogue or menus may appear in
        // a watched replay. Always refresh/restore even when the mob rendering
        // flag did not change (pending replay load hides the HUD early).
        HudPresence.SetReplayHidden(active);
    }

    private void OnReplayFinished()
    {
        loadingPendingReplay = false;
        // Keep the HUD hidden across a multi-scene segment transition and
        // while exiting to the menu. A natural finish is the only path that
        // immediately restores the gameplay HUD.
        if (!advancingPlaybackSegment && !leavingReplayToMenu && !exitingReplayToMenu)
            SetReplayRenderingMode(false);
        else if (leavingReplayToMenu || exitingReplayToMenu)
            HudPresence.SetReplayHidden(true);
        GameSfx.StopTransientAudioForReplay();
        if (!exitingReplayToMenu && !leavingReplayToMenu && !advancingPlaybackSegment)
            RestoreGameFlowState();
        if (!advancingPlaybackSegment)
        {
            pendingPlaybackRestore = null;
            playbackUi = null;
            playbackFxEvents = null;
            nextPlaybackFxIndex = 0;
            lastPlaybackFrame = -1;
            playbackClip = null;
            playbackSegmentIndex = 0;
        }
    }

    private static void SetReplayFlow()
    {
        GameFlow.Paused = true;
        GameFlow.InputBlocked = true;
        GameFlow.PhotoMode = false;
        GameFlow.PhotoModePaused = false;
        Time.timeScale = 0f;
        EntityAnimationGroup.SyncFlowFrozen();
        PlayerShield.RestoreDeferredCameraAfterFlow();
        // EntityAnimationGroup.IsFrozen observes this flow state. Do not disable
        // live Animators here: ACE enables and writes them when it enters replay.
    }

    private static void ResetFlowForScene(Scene scene)
    {
        string sceneName = scene.IsValid() ? scene.name : string.Empty;
        bool preserveGameplayClock = DeathRunMode.Active || PlayerShield.IsParryInScene(scene);
        GameFlow.Paused = false;
        GameFlow.PhotoMode = false;
        GameFlow.PhotoModePaused = false;
        GameFlow.InputBlocked = sceneName == "Menu" || sceneName == "AlphaIntro" ||
                                sceneName == "AlphaEnd";
        HudPresence.SetPhotoModeHidden(false);
        if (!preserveGameplayClock) Time.timeScale = 1f;
        EntityAnimationGroup.SyncFlowFrozen();
        PlayerShield.RestoreDeferredCameraAfterFlow();
    }

    private static void ResetFlowForActiveScene()
    {
        ResetFlowForScene(SceneManager.GetActiveScene());
    }

    private void DiscardGameFlowState()
    {
        hasSavedGameFlowState = false;
        hasSavedSceneHandle = false;
        savedSceneHandle = default(SceneHandle);
    }

    private void PauseGameplayForReplay()
    {
        if (hasSavedGameFlowState) return;
        Scene activeScene = SceneManager.GetActiveScene();
        hasSavedSceneHandle = activeScene.IsValid();
        savedSceneHandle = hasSavedSceneHandle ? activeScene.handle : default(SceneHandle);
        savedTimeScale = Time.timeScale;
        savedPaused = GameFlow.Paused;
        savedInputBlocked = GameFlow.InputBlockedWithoutTransition;
        savedPhotoMode = GameFlow.PhotoMode;
        savedPhotoModePaused = GameFlow.PhotoModePaused;
        hasSavedGameFlowState = true;
        GameAudio.SetPitchMultiplier(1f);
        SetReplayFlow();
    }

    private IEnumerator LoadPendingReplay(Scene scene)
    {
        // Keep the freshly loaded gameplay HUD out of the initial replay frames
        // while the archive is being imported.
        HudPresence.SetReplayHidden(true);
        if (!LoadingProgressUI.IsVisible)
            LoadingProgressUI.Show(Localization.T("Загрузка реплея"), 0.62f);
        LoadingProgressUI.SetProgress(0.66f, Localization.T("Подготовка сцены"));
        // Let scene Awake/Start and the dynamically-added ACE Record components
        // resolve their manager and cache their visual components first.
        yield return null;
        yield return new WaitForEndOfFrame();
        if (replayManager == null || !scene.IsValid())
        {
            CancelPendingReplayLoad();
            yield break;
        }

        LoadingProgressUI.SetProgress(0.72f, Localization.T("Сборка актёров"));
        yield return null;

        ACEReplayClipData clip = ACEReplayArchive.ConsumePendingReplay(scene.name,
            out playbackSegmentIndex);
        if (clip == null)
        {
            CancelPendingReplayLoad();
            yield break;
        }
        playbackClip = clip;
        ACEReplaySceneSegmentData segment = clip.GetSegment(playbackSegmentIndex);
        if (segment == null)
        {
            CancelPendingReplayLoad();
            yield break;
        }

        PrepareStasisForReplay(scene);
        RegisterSceneActors(scene);
        LoadingProgressUI.SetProgress(0.80f, Localization.T("Импорт реплея"));
        yield return null;
        int importedTracks = ACEReplayArchive.ImportIntoScene(clip, replayManager, scene,
            playbackSegmentIndex);
        if (importedTracks == 0)
        {
            Debug.LogWarning("[ACE Replay] No saved ACE tracks matched actors in scene " + scene.name + ".");
            CancelPendingReplayLoad();
            SaveToast.Show(Localization.T("В этой сцене не удалось найти актёров реплея"), 3f);
            SceneFade.LoadScene("Menu");
            yield break;
        }

        LoadingProgressUI.SetProgress(0.90f, Localization.T("Настройка реплея"));
        yield return null;

        replayManager.SetReplaySampleInterval(segment.sampleInterval);
        replayManager.SetReplayAudioEvents(segment.audioEvents);
        playbackFxEvents = new List<ACEReplayFxEvent>();
        if (segment.fxEvents != null)
        {
            for (int i = 0; i < segment.fxEvents.Length; i++)
                if (segment.fxEvents[i] != null) playbackFxEvents.Add(segment.fxEvents[i]);
        }
        playbackFxEvents.Sort((a, b) => a.frameIndex.CompareTo(b.frameIndex));
        nextPlaybackFxIndex = 0;
        lastPlaybackFrame = -1;
        GameSfx.StopTransientAudioForReplay();
        LoadingProgressUI.SetProgress(0.96f, Localization.T("Запуск реплея"));
        yield return null;
        ACEReplayPlaybackState restoreState = pendingPlaybackRestore;
        playbackUi = ACEReplayPlaybackUI.Create(replayManager, clip, playbackSegmentIndex,
            ExitSavedReplay, SeekPlaybackSegment, restoreState);
        if (playbackUi == null || !replayManager.ReplayMode())
        {
            CancelPendingReplayLoad();
            SaveToast.Show(Localization.T("Не удалось запустить ACE реплей"), 3f);
            SceneFade.LoadScene("Menu");
            yield break;
        }

        pendingPlaybackRestore = null;
        loadingPendingReplay = false;
        SetReplayRenderingMode(true);
        LoadingProgressUI.SetProgress(1f, Localization.T("Реплей готов"));
        yield return new WaitForSecondsRealtime(0.22f);
        LoadingProgressUI.Hide();
    }

    private void PrepareStasisForReplay(Scene scene)
    {
        StasisSpawn[] spawns = FindObjectsByType<StasisSpawn>(
            FindObjectsInactive.Include);
        for (int i = 0; i < spawns.Length; i++)
        {
            StasisSpawn spawn = spawns[i];
            if (spawn != null && spawn.gameObject.scene.handle == scene.handle)
                spawn.PrepareForReplay(false);
        }

        if (scene.name == DeathFlow.DeathScene)
        {
            DeathSceneController[] controllers = FindObjectsByType<DeathSceneController>(
                FindObjectsInactive.Include);
            for (int i = 0; i < controllers.Length; i++)
                if (controllers[i] != null && controllers[i].gameObject.scene.handle == scene.handle)
                    controllers[i].PrepareForReplay();
        }
    }

    private void CancelPendingReplayLoad()
    {
        loadingPendingReplay = false;
        leavingReplayToMenu = false;
        pendingPlaybackRestore = null;
        playbackUi = null;
        playbackFxEvents = null;
        playbackClip = null;
        playbackSegmentIndex = 0;
        LoadingProgressUI.Hide();
        SetReplayRenderingMode(false);
        if (hasSavedGameFlowState)
        {
            RestoreGameFlowState();
        }
        else
        {
            ResetFlowForActiveScene();
            if (!GameFlow.Paused && !GameFlow.PhotoModePaused)
                PlayerShield.RestoreDeferredGameplayTimeAfterFlow();
        }
    }

    private void ExitSavedReplay()
    {
        LoadingProgressUI.Hide();
        leavingReplayToMenu = true;
        pendingPlaybackRestore = null;
        if (replayManager != null && replayManager.ReplayMode())
        {
            exitingReplayToMenu = true;
            replayManager.QuitReplayMode();
            exitingReplayToMenu = false;
        }
        playbackUi = null;
        playbackFxEvents = null;
        playbackClip = null;
        playbackSegmentIndex = 0;
        SceneFade.LoadScene("Menu");
    }

    private bool SavedFlowBelongsToActiveScene()
    {
        if (!hasSavedGameFlowState || !hasSavedSceneHandle) return false;
        Scene activeScene = SceneManager.GetActiveScene();
        return activeScene.IsValid() && savedSceneHandle == activeScene.handle;
    }

    private void RestoreGameFlowState()
    {
        if (!hasSavedGameFlowState)
        {
            // ACE restores its own previousTimeScale before raising
            // ReplayFinished. If no project flow snapshot exists, that value can
            // be the zero written by SetReplayFlow. Clear the replay-owned flow
            // only after loading/transition ownership has ended; otherwise a
            // normal scene reset would run underneath the incoming replay.
            bool replayStillOwnsFlow = ReplayManager.IsPlaying || BlocksPauseMenu ||
                loadingPendingReplay || pendingPlaybackRestore != null;
            if (!replayStillOwnsFlow)
            {
                ResetFlowForActiveScene();
                if (!GameFlow.Paused && !GameFlow.PhotoModePaused)
                    PlayerShield.RestoreDeferredGameplayTimeAfterFlow();
                return;
            }

            EntityAnimationGroup.SyncFlowFrozen();
            PlayerShield.RestoreDeferredCameraAfterFlow();
            if (!GameFlow.Paused && !GameFlow.PhotoModePaused)
                PlayerShield.RestoreDeferredGameplayTimeAfterFlow();
            return;
        }

        // A replay can span scenes. Its saved gameplay state is valid only in
        // the scene where it was captured; never apply that old clock or input
        // lock to a different scene when playback finishes or is cancelled.
        bool belongsToActiveScene = SavedFlowBelongsToActiveScene();
        DiscardGameFlowState();
        if (!belongsToActiveScene)
        {
            ResetFlowForActiveScene();
            if (!GameFlow.Paused && !GameFlow.PhotoModePaused)
                PlayerShield.RestoreDeferredGameplayTimeAfterFlow();
            return;
        }

        GameFlow.Paused = savedPaused;
        GameFlow.InputBlocked = savedInputBlocked;
        GameFlow.PhotoMode = savedPhotoMode;
        GameFlow.PhotoModePaused = savedPhotoModePaused;
        HudPresence.SetPhotoModeHidden(savedPhotoMode);
        Time.timeScale = savedTimeScale;
        EntityAnimationGroup.SyncFlowFrozen();
        PlayerShield.RestoreDeferredCameraAfterFlow();
        // ACE may have captured a parry's zero clock before the shield was
        // disabled. Once replay and any saved menu/photo state are released,
        // let the shield's deferred pre-parry value take precedence.
        if (!GameFlow.Paused && !GameFlow.PhotoModePaused)
            PlayerShield.RestoreDeferredGameplayTimeAfterFlow();
    }

    private void RegisterSceneActors(Scene scene)
    {
        if (replayManager == null || !scene.IsValid()) return;

        actorRootsScratch.Clear();
        MonoBehaviour[] components = FindObjectsByType<MonoBehaviour>(
            FindObjectsInactive.Include);
        for (int i = 0; i < components.Length; i++)
        {
            MonoBehaviour component = components[i];
            if (component == null || component.gameObject.scene.handle != scene.handle ||
                !ReplayActorComponentNames.Contains(component.GetType().Name) ||
                IsUnderCanvas(component.transform))
                continue;

            actorRootsScratch.Add(component.transform);
        }

        foreach (Transform actorRoot in actorRootsScratch)
            RegisterActorHierarchy(actorRoot);
        actorRootsScratch.Clear();
    }

    private void RegisterActorHierarchy(Transform actorRoot)
    {
        if (actorRoot == null) return;
        AddRecord(actorRoot.gameObject);

        replayModelBuffer.Clear();
        animatorObjectBuffer.Clear();
        audioObjectBuffer.Clear();
        particleObjectBuffer.Clear();
        actorComponentBuffer.Clear();
        actorRoot.GetComponentsInChildren(true, actorComponentBuffer);

        for (int i = 0; i < actorComponentBuffer.Count; i++)
        {
            Component component = actorComponentBuffer[i];
            if (component == null) continue;

            // CharacterBody mirrors its visual Model root in LateUpdate. That
            // script is paused by ACE during playback, so store the model pose
            // as its own transform track to preserve facing/root motion.
            CharacterBody body = component as CharacterBody;
            if (body != null)
            {
                Transform model = body.ReplayModel;
                if (model != null) replayModelBuffer.Add(model.gameObject);
            }

            Animator animator = component as Animator;
            if (animator != null) animatorObjectBuffer.Add(animator.gameObject);
            AudioSource audio = component as AudioSource;
            if (audio != null) audioObjectBuffer.Add(audio.gameObject);
            ParticleSystem particle = component as ParticleSystem;
            if (particle != null) particleObjectBuffer.Add(particle.gameObject);
        }

        // Keep the original track registration order: model mirrors first,
        // then Animator, audio and particle tracks. This also keeps archive
        // hierarchy grouping deterministic for existing clips.
        for (int i = 0; i < replayModelBuffer.Count; i++)
            AddRecord(replayModelBuffer[i]);
        for (int i = 0; i < animatorObjectBuffer.Count; i++)
            AddRecord(animatorObjectBuffer[i]);
        for (int i = 0; i < audioObjectBuffer.Count; i++)
            AddRecord(audioObjectBuffer[i]);
        for (int i = 0; i < particleObjectBuffer.Count; i++)
            AddRecord(particleObjectBuffer[i]);

        actorComponentBuffer.Clear();
        replayModelBuffer.Clear();
        animatorObjectBuffer.Clear();
        audioObjectBuffer.Clear();
        particleObjectBuffer.Clear();

        // Procedurally animated mob parts (frog tongue, roller pupils/eyelids)
        // are moved by code, and that code is frozen during playback. Record
        // their transforms directly, skipping Animator subtrees whose poses
        // already come from Animator snapshots.
        if (actorRoot.GetComponent<CrystalFrog>() != null ||
            actorRoot.GetComponent<CrystalRoller>() != null ||
            actorRoot.GetComponent<BossController>() != null)
            AddProceduralPartRecords(actorRoot);
    }

    private void AddProceduralPartRecords(Transform actorRoot)
    {
        proceduralPartStack.Clear();
        for (int i = 0; i < actorRoot.childCount; i++)
            proceduralPartStack.Push(actorRoot.GetChild(i));

        while (proceduralPartStack.Count > 0)
        {
            Transform part = proceduralPartStack.Pop();
            if (part == null) continue;
            if (part.GetComponent<Animator>() != null) continue;

            AddRecord(part.gameObject);
            for (int i = 0; i < part.childCount; i++)
                proceduralPartStack.Push(part.GetChild(i));
        }
    }

    private void AddRecord(GameObject actor)
    {
        if (actor == null || replayManager == null || IsUnderCanvas(actor.transform)) return;

        ACEReplay.Record record = actor.GetComponent<ACEReplay.Record>();
        if (record == null) record = actor.AddComponent<ACEReplay.Record>();

        // Assign explicitly instead of relying on GameObject.Find by name; a
        // scene transition can briefly leave the outgoing manager alive while
        // the new scene's records are initialized.
        record.replay = replayManager;
        // Cache the archive identity once, while the object is alive: short
        // lived actors (waves, dropped shards) are destroyed before export, and
        // runtime spawned roots can be shifted by earlier siblings dying. Only
        // an actual rename (the shard template clone becomes LoveShardDrop)
        // needs a fresh id; later rescans must keep the first one.
        string actorName = actor.name;
        if (string.IsNullOrEmpty(record.cachedActorId) || record.cachedActorName != actorName)
        {
            string actorId = ACEReplayArchive.StableActorId(actor.transform);
            if (actorName == "LoveShardDrop")
                actorId += "|drop" + (++shardSerial);
            record.cachedActorId = actorId;
            record.cachedActorName = actorName;
        }
        record.Initialize();
        replayManager.AddRecord(record);
    }

    private static bool IsUnderCanvas(Transform target)
    {
        return target != null && target.GetComponentInParent<Canvas>(true) != null;
    }

    private static bool IsGameplayScene(string sceneName)
    {
        return ACEReplayArchive.IsSupportedScene(sceneName);
    }

    private static bool ReplayUiTogglePressed()
    {
        if (PlaybackF5Pressed()) return true;
#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null && Keyboard.current.tabKey.wasPressedThisFrame)
            return true;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        try { return Input.GetKeyDown(KeyCode.Tab); }
        catch (InvalidOperationException) { return false; }
#endif
        return false;
    }

    private static bool PlaybackF5Pressed()
    {
#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null && Keyboard.current.f5Key.wasPressedThisFrame)
            return true;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        try { return Input.GetKeyDown(KeyCode.F5); }
        catch (InvalidOperationException) { return false; }
#endif
        return false;
    }

    private static bool EscapePressed()
    {
#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
            return true;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        try { return Input.GetKeyDown(KeyCode.Escape); }
        catch (InvalidOperationException) { return false; }
#endif
        return false;
    }
}
