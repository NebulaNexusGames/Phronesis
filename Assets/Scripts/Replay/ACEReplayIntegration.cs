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
/// Boots ACE Replay in gameplay scenes, registers visual actors and exposes the
/// F5 start/stop recording toggle. The archive/browser and replay controls are
/// Phronesis-owned; ACE remains responsible for capturing and applying frames.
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
    private ACEReplayPlaybackUI playbackUi;
    private ulong configuredSceneHandle = ulong.MaxValue;
    private float nextActorRescanAt;
    private string configuredSceneName = string.Empty;

    private bool hasSavedGameFlowState;
    private float savedTimeScale;
    private bool savedPaused;
    private bool savedInputBlocked;
    private bool savedPhotoMode;
    private bool loadingPendingReplay;
    private bool replayRenderingMode;
    private bool recordingSessionActive;
    private bool sceneTransitionPending;
    private bool advancingPlaybackSegment;
    private ACEReplayClipData playbackClip;
    private int playbackSegmentIndex;
    private readonly List<ACEReplaySceneSegmentData> recordedSegments =
        new List<ACEReplaySceneSegmentData>();
    private readonly List<ACEReplayAudioCapture> recordedAudioEvents =
        new List<ACEReplayAudioCapture>();
    private float recordingElapsedTime;
    private float recordingClockLastUpdatedAt;

    /// <summary>True while ACE's manager is applying replay frames.</summary>
    public static bool IsPlaying => instance != null &&
        instance.replayManager != null && instance.replayManager.ReplayMode();

    /// <summary>True while the user-requested ACE capture is active.</summary>
    public static bool IsRecording => instance != null && instance.recordingSessionActive;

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
        if (recordingSessionActive)
            StopRecordingAndSave(false);
        if (replayManager != null)
            replayManager.ReplayFinished -= OnReplayFinished;

        loadingPendingReplay = false;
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

        // SceneFade finalizes the outgoing segment before activation. A direct
        // scene load is still closed safely here rather than leaving a stale
        // capture running against destroyed actors.
        if (replayManager != null && replayManager.IsCaptureEnabled)
        {
            CaptureCurrentSegment();
            StopRecordingAndSave(false);
        }
        if (replayManager != null && replayManager.ReplayMode())
            replayManager.QuitReplayMode();

        loadingPendingReplay = false;
        SetReplayRenderingMode(false);
        RestoreGameFlowState();
        ReleaseSceneManager();
        configuredSceneHandle = ulong.MaxValue;

        if (recordingSessionActive && !IsGameplayScene(scene.name))
            StopRecordingAndSave(false);
        ConfigureScene(scene);
    }

    private void ConfigureScene(Scene scene)
    {
        if (!scene.IsValid()) return;

        ulong sceneHandle = scene.handle.GetRawData();
        if (configuredSceneHandle == sceneHandle) return;
        configuredSceneHandle = sceneHandle;
        configuredSceneName = scene.name;
        if (!IsGameplayScene(scene.name)) return;

        GameObject prefab = Resources.Load<GameObject>(ReplayPrefabResourcePath);
        if (prefab == null)
        {
            Debug.LogError("ACE Replay manager prefab is missing at Resources/" + ReplayPrefabResourcePath + ".prefab");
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

        replayManager.SetCaptureEnabled(false);
        replayManager.ReplayFinished += OnReplayFinished;
        DisableDefaultReplayCanvas();
        EnsureEventSystem();
        RegisterSceneActors(scene);
        nextActorRescanAt = Time.unscaledTime + ActorRescanInterval;

        if (recordingSessionActive)
        {
            sceneTransitionPending = true;
            StartCoroutine(ResumeRecordingAfterSceneLoaded(scene));
        }

        if (ACEReplayArchive.HasPendingReplayFor(scene.name))
        {
            loadingPendingReplay = true;
            PauseGameplayForReplay();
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
        recordingElapsedTime = 0f;
        recordingClockLastUpdatedAt = Time.unscaledTime;
        nextActorRescanAt = Time.unscaledTime + ActorRescanInterval;
        sceneTransitionPending = false;
    }

    private void AdvancePlaybackSegment()
    {
        if (playbackClip == null || replayManager == null) return;
        int nextIndex = playbackSegmentIndex + 1;
        ACEReplaySceneSegmentData nextSegment = playbackClip.GetSegment(nextIndex);
        if (nextSegment == null) return;

        ACEReplayArchive.SetPendingReplay(playbackClip, nextIndex);
        advancingPlaybackSegment = true;
        replayManager.QuitReplayMode();
        advancingPlaybackSegment = false;
        playbackSegmentIndex = nextIndex;
        playbackUi = null;
        PauseGameplayForReplay();
        SceneFade.LoadScene(nextSegment.sceneName);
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
            if (hasSavedGameFlowState && !loadingPendingReplay) RestoreGameFlowState();
            return;
        }

        if (replayManager.ReplayMode())
        {
            if (replayManager.IsAtEnd && playbackClip != null &&
                playbackSegmentIndex + 1 < playbackClip.SegmentCount)
            {
                AdvancePlaybackSegment();
                return;
            }
            if (ReplayUiTogglePressed() && playbackUi != null)
                playbackUi.ToggleVisibility();
            if (EscapePressed() && playbackUi != null)
                playbackUi.RequestExit();
            return;
        }

        if (sceneTransitionPending) return;
        if (hasSavedGameFlowState && !loadingPendingReplay) RestoreGameFlowState();

        if (ReplayTogglePressed())
        {
            if (recordingSessionActive) StopRecordingAndSave();
            else StartRecordingInternal();
        }

        if (recordingSessionActive && replayManager.IsCaptureEnabled &&
            Time.unscaledTime >= nextActorRescanAt)
        {
            RegisterSceneActors(SceneManager.GetActiveScene());
            nextActorRescanAt = Time.unscaledTime + ActorRescanInterval;
        }
    }

    private bool CanStartRecordingInternal
    {
        get
        {
            return replayManager != null && !replayManager.ReplayMode() &&
                   !recordingSessionActive && !sceneTransitionPending &&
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
        RegisterSceneActors(activeScene);
        if (!replayManager.BeginCapture()) return false;

        configuredSceneName = activeScene.name;
        recordedSegments.Clear();
        recordedAudioEvents.Clear();
        recordingElapsedTime = 0f;
        recordingClockLastUpdatedAt = Time.unscaledTime;
        recordingSessionActive = true;
        sceneTransitionPending = false;
        nextActorRescanAt = Time.unscaledTime + ActorRescanInterval;
        SaveToast.Show(Localization.T("Запись реплея началась — F5 для сохранения"), 3f);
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

    private bool CaptureCurrentSegment()
    {
        if (replayManager == null || !replayManager.IsCaptureEnabled) return false;

        float elapsed = GetRecordingElapsedTime();
        replayManager.EndCapture();
        bool created = ACEReplayArchive.TryCreateSegment(replayManager, configuredSceneName,
            recordedAudioEvents, elapsed, out ACEReplaySceneSegmentData segment, out string error);
        for (int i = 0; i < replayManager.records.Count; i++)
        {
            ACEReplay.Record record = replayManager.records[i];
            if (record != null) record.ClearFrameList();
        }
        recordedAudioEvents.Clear();
        if (created)
        {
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

        CaptureCurrentSegment();
        recordingSessionActive = false;
        sceneTransitionPending = false;
        bool saved = ACEReplayArchive.SaveSegments(recordedSegments,
            out ACEReplayClipSummary summary, out string error);
        recordedSegments.Clear();
        recordedAudioEvents.Clear();

        if (saved)
        {
            string message = "[ACE Replay] Saved " + summary.title;
            if (showToast)
                SaveToast.Show(Localization.T("Реплей ACE сохранён") + " · " + summary.title, 3.4f);
            else
                Debug.Log(message);
            return true;
        }

        string failure = "[ACE Replay] Could not save clip: " + error;
        if (showToast)
            SaveToast.Show(Localization.T("Не удалось сохранить реплей") +
                           (string.IsNullOrEmpty(error) ? "." : ": " + error), 3.4f);
        else if (!string.IsNullOrEmpty(error))
            Debug.LogWarning(failure);
        return false;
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

    private void SetReplayRenderingMode(bool active)
    {
        if (replayRenderingMode == active) return;
        replayRenderingMode = active;
        MobActivity.SetReplayMode(active);
        VisibilityCulling.SetReplayMode(active);
    }

    private void OnReplayFinished()
    {
        loadingPendingReplay = false;
        SetReplayRenderingMode(false);
        GameSfx.StopTransientAudioForReplay();
        RestoreGameFlowState();
        if (!advancingPlaybackSegment)
        {
            playbackClip = null;
            playbackSegmentIndex = 0;
        }
    }

    private void PauseGameplayForReplay()
    {
        if (hasSavedGameFlowState) return;
        savedTimeScale = Time.timeScale;
        savedPaused = GameFlow.Paused;
        savedInputBlocked = GameFlow.InputBlocked;
        savedPhotoMode = GameFlow.PhotoMode;
        hasSavedGameFlowState = true;
        GameFlow.Paused = true;
        GameFlow.InputBlocked = true;
        GameFlow.PhotoMode = false;
        Time.timeScale = 0f;
    }

    private IEnumerator LoadPendingReplay(Scene scene)
    {
        // Let scene Awake/Start and the dynamically-added ACE Record components
        // resolve their manager and cache their visual components first.
        yield return null;
        yield return new WaitForEndOfFrame();
        if (replayManager == null || !scene.IsValid())
        {
            CancelPendingReplayLoad();
            yield break;
        }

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

        replayManager.SetReplaySampleInterval(segment.sampleInterval);
        replayManager.SetReplayAudioEvents(segment.audioEvents);
        GameSfx.StopTransientAudioForReplay();
        playbackUi = ACEReplayPlaybackUI.Create(replayManager, clip, playbackSegmentIndex,
            ExitSavedReplay);
        if (playbackUi == null || !replayManager.ReplayMode())
        {
            CancelPendingReplayLoad();
            SaveToast.Show(Localization.T("Не удалось запустить ACE реплей"), 3f);
            SceneFade.LoadScene("Menu");
            yield break;
        }

        loadingPendingReplay = false;
        SetReplayRenderingMode(true);
    }

    private void PrepareStasisForReplay(Scene scene)
    {
        StasisSpawn[] spawns = FindObjectsByType<StasisSpawn>(
            FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < spawns.Length; i++)
        {
            StasisSpawn spawn = spawns[i];
            if (spawn != null && spawn.gameObject.scene.handle == scene.handle)
                spawn.PrepareForReplay(false);
        }

        if (scene.name == DeathFlow.DeathScene)
        {
            DeathSceneController[] controllers = FindObjectsByType<DeathSceneController>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < controllers.Length; i++)
                if (controllers[i] != null && controllers[i].gameObject.scene.handle == scene.handle)
                    controllers[i].PrepareForReplay();
        }
    }

    private void CancelPendingReplayLoad()
    {
        loadingPendingReplay = false;
        SetReplayRenderingMode(false);
        RestoreGameFlowState();
    }

    private void ExitSavedReplay()
    {
        if (replayManager != null && replayManager.ReplayMode())
            replayManager.QuitReplayMode();
        playbackUi = null;
        SceneFade.LoadScene("Menu");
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

        // CharacterBody mirrors its visual Model root in LateUpdate. That script
        // is paused by ACE during playback, so store the model pose as its own
        // transform track to preserve facing and authored root-motion poses.
        CharacterBody[] characterBodies = actorRoot.GetComponentsInChildren<CharacterBody>(true);
        for (int i = 0; i < characterBodies.Length; i++)
        {
            Transform model = characterBodies[i] != null ? characterBodies[i].ReplayModel : null;
            if (model != null) AddRecord(model.gameObject);
        }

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
        if (actor == null || replayManager == null || IsUnderCanvas(actor.transform)) return;

        ACEReplay.Record record = actor.GetComponent<ACEReplay.Record>();
        if (record == null) record = actor.AddComponent<ACEReplay.Record>();

        // Assign explicitly instead of relying on GameObject.Find by name; a
        // scene transition can briefly leave the outgoing manager alive while
        // the new scene's records are initialized.
        record.replay = replayManager;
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
        if (ReplayTogglePressed()) return true;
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

    private static bool ReplayTogglePressed()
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
