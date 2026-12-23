using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

public enum ReplayInputCommandType
{
    KeyDown,
    KeyUp,
    KeyState,
    MousePosition,
    AnyKeyDown
}

[Serializable]
public sealed class ReplayInputCommand
{
    public float time;
    public int type;
    public int keyCode;
    public bool held;
    public Vector2 mousePosition;
}

[Serializable]
public sealed class ReplayData
{
    // Version 1 is the legacy sampled-transform format. Version 2 combines an
    // initial actor checkpoint, sparse input/action commands and sampled actor
    // snapshots; version 3 adds compact high-frequency motion samples.
    public int version = 3;
    public string title = "Replay";
    public string createdUtc = "";
    public string startScene = "";
    public float duration;
    public ReplayInputCommand[] inputs = Array.Empty<ReplayInputCommand>();
    public int[] inputBindings = Array.Empty<int>();
    public ReplayNodeState[] initialActors = Array.Empty<ReplayNodeState>();
    // Version 3 adds compact high-frequency motion samples. Older version-2
    // replays remain valid and fall back to their full actor snapshots.
    public ReplayMotionFrame[] motionFrames = Array.Empty<ReplayMotionFrame>();
    public bool hasPlayerState;
    public bool initialInputBlocked;
    public int bluHp;
    public int roseHp;
    public bool merged;
    // Version 1 stores the legacy world samples here. Versions 2 and 3 store
    // periodic actor snapshots alongside the command stream.
    public ReplayFrame[] frames = Array.Empty<ReplayFrame>();
    public ReplayEvent[] events = Array.Empty<ReplayEvent>();
}

[Serializable]
public sealed class ReplayFrame
{
    public float time;
    public string scene = "";
    public ReplayNodeState[] nodes = Array.Empty<ReplayNodeState>();
    public bool hasCamera;
    public Vector3 cameraPosition;
    public Quaternion cameraRotation;
    public float cameraFieldOfView = 55f;
    public bool cameraOrthographic;
    public float cameraOrthographicSize = 5f;
    public int bluHp;
    public int roseHp;
    public bool merged;
}

[Serializable]
public sealed class ReplayMotionFrame
{
    public float time;
    public string scene = "";
    public ReplayMotionNode[] nodes = Array.Empty<ReplayMotionNode>();
    public bool hasCamera;
    public Vector3 cameraPosition;
    public Quaternion cameraRotation = Quaternion.identity;
}

/// <summary>Compact transform/physics sample used for smooth version-3 playback.</summary>
[Serializable]
public sealed class ReplayMotionNode
{
    public string id = "";
    public Vector3 position;
    public Quaternion rotation = Quaternion.identity;
    public Vector3 scale = Vector3.one;
    public bool active;
    public bool hasRigidbody;
    public bool rigidbodyKinematic;
    public Vector3 velocity;
    public Vector3 angularVelocity;
}

[Serializable]
public sealed class ReplayNodeState
{
    public string id = "";
    public Vector3 position;
    public Quaternion rotation = Quaternion.identity;
    public Vector3 scale = Vector3.one;
    public bool active;
    public bool hasRigidbody;
    public bool rigidbodyKinematic;
    public Vector3 velocity;
    public bool hasRigidbodyAngularVelocity;
    public Vector3 angularVelocity;
    public bool hasCharacterBody;
    public bool hasCharacterDetails;
    public float facingDirection = 1f;
    public bool characterFrozen;
    public bool characterScriptedMove;
    public bool characterCrouched;
    public float characterAxisInput;
    public bool characterJumpHeld;
    public bool characterCrouchHeld;
    public bool characterRunHeld;
    public bool characterJumpQueued;
    public bool characterDashQueued;
    public bool characterInteractHeld;
    public bool characterInteractPressed;
    public bool characterCrouchNeedsRelease;
    public bool characterTongueFrozen;
    public bool characterGrounded;
    public bool characterDialogueControl;
    public float characterDialogueAxis;
    public Vector3 characterScriptedMoveDirection;
    public float characterScriptedMoveSpeed;
    public float characterCoyoteCounter;
    public float characterJumpHoldTimer;
    public float characterJumpBufferTimer;
    public float characterDashTimer;
    public float characterDashCooldownTimer;
    public bool characterDashing;
    public float characterAttackMoveLock;
    public float characterAttackFacingLock;
    public bool hasMobHealth;
    public int mobHp;
    public bool hasBossHealth;
    public int bossBluHp;
    public int bossRoseHp;
    public bool bossFightStarted;
    public bool bossDefeated;
    public bool hasAnimator;
    public bool animatorEnabled;
    public int[] animatorStateHashes = Array.Empty<int>();
    public float[] animatorNormalizedTimes = Array.Empty<float>();
    public ReplayAnimatorParameter[] animatorParameters = Array.Empty<ReplayAnimatorParameter>();

    public ReplayNodeState Copy() => (ReplayNodeState)MemberwiseClone();
}

[Serializable]
public sealed class ReplayAnimatorParameter
{
    public int hash;
    public int type;
    public float floatValue;
    public int intValue;
    public bool boolValue;
}

[Serializable]
public sealed class ReplayEvent
{
    public float time;
    public string scene = "";
    public string name = "";
    public string detail = "";
    public string actorId = "";
    public string action = "";
    public Vector3 position;
    public Vector3 targetPosition;
    public bool hasTargetPosition;
    public float value;
}

/// <summary>
/// Records a command stream plus actor checkpoints and compact motion samples.
/// Key transitions and important actions preserve gameplay timing; snapshots
/// correct simulation drift and provide smooth, seekable playback. Version-1/2
/// replays remain readable. F5 toggles recording in gameplay; F5 in the menu
/// opens the replay browser.
/// </summary>
[DefaultExecutionOrder(-10000)]
[DisallowMultipleComponent]
public sealed class ReplayManager : MonoBehaviour
{
    private const float MaxRecordingSeconds = 1800f;
    // Full actor/Animator checkpoints stay relatively sparse. Version-3 motion
    // samples are compact and frequent enough to interpolate every rendered frame.
    private const float ActorSnapshotInterval = 0.5f;
    private const float MotionSnapshotInterval = 0.1f;
    private const float RecordingNodeRefreshInterval = 1f;
    private const string ReplayFolderName = "Replays";
    private const int BrowserCanvasOrder = 1200;
    private const int PlaybackCanvasOrder = 1300;
    private const int ReplayBrowserPageSize = 50;
    private const int ReplayBrowserRowsPerFrame = 8;
    private const int ReplayBrowserScanBatchSize = 128;

    private sealed class ReplayFileInfo
    {
        public readonly string Path;
        public readonly DateTime LastWriteTimeUtc;
        public readonly long Length;

        public ReplayFileInfo(string path, DateTime lastWriteTimeUtc, long length)
        {
            Path = path;
            LastWriteTimeUtc = lastWriteTimeUtc;
            Length = length;
        }
    }

    private sealed class ReplayFileIndexResult
    {
        public readonly List<ReplayFileInfo> Files;
        public readonly string Error;

        public ReplayFileIndexResult(List<ReplayFileInfo> files, string error = null)
        {
            Files = files;
            Error = error;
        }
    }

    private sealed class ReplayLoadResult
    {
        public readonly ReplayData Data;
        public readonly string Error;

        public ReplayLoadResult(ReplayData data, string error = null)
        {
            Data = data;
            Error = error;
        }
    }

    private static ReplayManager instance;
    public static bool IsPlaying => instance != null &&
        (instance.playback != null || instance.exitingPlayback);
    public static bool IsRecording => instance != null && instance.recording != null;
    public static bool IsCommandPlayback => instance != null && instance.playback != null &&
        instance.playback.version >= 2;

    private readonly List<ReplayInputCommand> recordingInputs = new List<ReplayInputCommand>();
    private readonly List<ReplayEvent> recordingEvents = new List<ReplayEvent>();
    private readonly List<ReplayFrame> recordingFrames = new List<ReplayFrame>();
    private readonly List<ReplayMotionFrame> recordingMotionFrames = new List<ReplayMotionFrame>();
    private readonly List<Transform> recordingNodes = new List<Transform>();
    private readonly List<Transform> recordingMotionNodes = new List<Transform>();
    private readonly Dictionary<Transform, string> recordingNodeIds =
        new Dictionary<Transform, string>();
    private readonly List<ReplayNodeState> recordingNodeStateScratch = new List<ReplayNodeState>();
    private readonly HashSet<string> currentRecordedActorIds = new HashSet<string>();
    private readonly Dictionary<string, ReplayNodeState> lastRecordedActorStates =
        new Dictionary<string, ReplayNodeState>();
    private readonly Dictionary<int, bool> recordedKeyStates = new Dictionary<int, bool>();
    private readonly Dictionary<int, int> lastRecordedKeyEdgeFrame = new Dictionary<int, int>();
    private readonly Dictionary<string, Transform> playbackNodes = new Dictionary<string, Transform>();
    private readonly Dictionary<string, ReplayNodeState> nextFrameNodes = new Dictionary<string, ReplayNodeState>();
    private readonly Dictionary<string, ReplayMotionNode> nextMotionNodes =
        new Dictionary<string, ReplayMotionNode>();
    private readonly HashSet<int> playbackHeldKeys = new HashSet<int>();
    private readonly HashSet<int> playbackPressedKeys = new HashSet<int>();
    private readonly HashSet<int> playbackReleasedKeys = new HashSet<int>();
    private readonly Dictionary<Animator, AnimatorCullingMode> playbackAnimatorCullingModes =
        new Dictionary<Animator, AnimatorCullingMode>();
    private readonly Dictionary<Rigidbody, RigidbodyInterpolation> playbackRigidbodyInterpolations =
        new Dictionary<Rigidbody, RigidbodyInterpolation>();

    private ReplayData recording;
    private ReplayData playback;
    private float recordingStartedAt;
    private int playbackInputIndex;
    private int playbackEventIndex;
    private bool playbackInitialStatePending;
    private bool exitingPlayback;
    private bool playbackPaused;
    private bool loadingScene;
    private bool firstPerson;
    private bool freeCameraOverride;
    private bool photoUiVisible = true;
    private bool hasPlaybackMousePosition;
    private bool playbackAnyKeyPressed;
    private int lastRecordedAnyKeyFrame = -1;
    private Vector2 playbackMousePosition;
    private bool hasRecordingMousePosition;
    private Vector2 recordingMousePosition;
    private float playbackTime;
    private string lastRecordingActorScene = "";
    private ulong recordingNodeSceneHandle = ulong.MaxValue;
    private float nextRecordingSnapshotAt;
    private float nextRecordingMotionSnapshotAt;
    private float nextRecordingNodeRefreshAt;
    private bool recordingNodesDirty = true;
    private bool recordingSceneStartPending;
    private ReplayFrame cachedPlaybackFrameA;
    private ReplayFrame cachedPlaybackFrameB;
    private ReplayMotionFrame cachedPlaybackMotionFrameA;
    private ReplayMotionFrame cachedPlaybackMotionFrameB;
    private ReplayFrame lastAppliedAnimationFrameA;
    private ReplayFrame lastAppliedAnimationFrameB;
    private bool suppressStasisForCurrentScene;

    private bool IsCommandPlaybackActive => playback != null && playback.version >= 2 && !loadingScene;
    private float RecordingElapsed => recording != null
        ? Mathf.Max(0f, Time.time - recordingStartedAt)
        : 0f;
    private float freeCameraYaw;
    private float freeCameraPitch;
    private float firstPersonYawOffset;
    private float firstPersonPitch;
    private Vector3 freeCameraPosition;
    private Quaternion freeCameraRotation;
    private Camera replayCamera;
    private bool playbackCameraLensCaptured;
    private bool playbackCameraOrthographic;
    private float playbackCameraFieldOfView;
    private float playbackCameraOrthographicSize;
    private FollowCamera[] playbackFollowCameras;
    private bool[] playbackFollowCameraStates;
    private Coroutine sceneLoadRoutine;
    private Coroutine sceneSetupRoutine;

    private GameObject browserCanvasRoot;
    private GameObject browserPanel;
    private RectTransform browserContent;
    private ScrollRect browserScrollRect;
    private TMP_Text browserStatus;
    private Button browserPreviousButton;
    private Button browserNextButton;
    private List<ReplayFileInfo> browserFiles = new List<ReplayFileInfo>();
    private Coroutine browserRefreshRoutine;
    private Coroutine browserPageRoutine;
    private Coroutine replayLoadRoutine;
    private CancellationTokenSource browserIndexCancellation;
    private CancellationTokenSource replayLoadCancellation;
    private Task<ReplayLoadResult> replayLoadTask;
    private int browserGeneration;
    private int browserPageGeneration;
    private int browserPageIndex;

    private GameObject playbackCanvasRoot;
    private GameObject playbackOverlay;
    private TMP_Text playbackTitle;
    private TMP_Text playbackHints;
    private TMP_Text playbackTimeLabel;
    private Slider seekSlider;
    private bool updatingSeekSlider;

    public static void RecordEvent(string eventName, string detail = "")
    {
        if (instance == null || instance.recording == null || string.IsNullOrEmpty(eventName)) return;
        instance.recordingEvents.Add(new ReplayEvent
        {
            time = instance.RecordingElapsed,
            scene = SceneManager.GetActiveScene().name,
            name = eventName,
            detail = detail ?? string.Empty
        });
    }

    /// <summary>Records a sparse, semantic action from a player or gameplay actor.</summary>
    public static void RecordActorAction(Component actor, string action, string detail = "",
        float value = 0f)
    {
        RecordActorAction(actor, action, detail, Vector3.zero, false, value);
    }

    /// <summary>Adds an actor created during playback to the cached replay-node map.</summary>
    public static void RegisterCommandReplayActor(Transform actor)
    {
        if (!IsCommandPlayback || instance.loadingScene || actor == null) return;
        instance.RegisterReplayActorHierarchy(actor);
    }

    public static void RecordActorActionAtTarget(Component actor, string action, string detail,
        Vector3 targetPosition, float value = 0f)
    {
        RecordActorAction(actor, action, detail, targetPosition, true, value);
    }

    private static void RecordActorAction(Component actor, string action, string detail,
        Vector3 targetPosition, bool hasTargetPosition, float value)
    {
        if (instance == null || instance.recording == null || actor == null ||
            string.IsNullOrEmpty(action)) return;
        instance.recordingEvents.Add(new ReplayEvent
        {
            time = instance.RecordingElapsed,
            scene = SceneManager.GetActiveScene().name,
            name = "ActorAction",
            actorId = StableObjectId(actor.transform),
            action = action,
            detail = detail ?? string.Empty,
            position = actor.transform.position,
            targetPosition = targetPosition,
            hasTargetPosition = hasTargetPosition,
            value = value
        });
    }

    /// <summary>Returns the replayed keyboard/mouse button state when simulating a v2 replay.</summary>
    public static bool TryGetReplayKeyHeld(KeyCode key, out bool held)
    {
        held = false;
        if (!IsCommandPlayback) return false;
        held = instance.playbackHeldKeys.Contains((int)key);
        return true;
    }

    public static bool TryGetReplayKeyPressed(KeyCode key, out bool pressed)
    {
        pressed = false;
        if (!IsCommandPlayback) return false;
        pressed = instance.playbackPressedKeys.Contains((int)key);
        return true;
    }

    public static bool TryGetReplayKeyReleased(KeyCode key, out bool released)
    {
        released = false;
        if (!IsCommandPlayback) return false;
        released = instance.playbackReleasedKeys.Contains((int)key);
        return true;
    }

    public static bool CommandAnyKeyPressed => IsCommandPlayback &&
        (instance.playbackAnyKeyPressed || instance.playbackPressedKeys.Count > 0);

    public static bool TryGetReplayMousePosition(out Vector2 position)
    {
        position = Vector2.zero;
        if (!IsCommandPlayback) return false;
        position = instance.hasPlaybackMousePosition
            ? instance.playbackMousePosition
            : new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
        return true;
    }

    /// <summary>Prevents off-screen actor animators from being culled during command playback.</summary>
    /// <summary>
    /// Keeps replay actors' Animator state machines available without forcing
    /// off-screen transform writes every frame.
    /// </summary>
    public static void EnsureReplayAnimatorPlaybackCulling(Animator animator)
    {
        if (IsCommandPlayback && animator != null)
            instance.SetReplayAnimatorPlaybackCulling(animator);
    }

    // Kept as a compatibility alias for gameplay scripts authored against the
    // previous replay API. Replay culling is intentionally no longer AlwaysAnimate.
    public static void EnsureReplayAnimatorAlwaysAnimate(Animator animator)
    {
        EnsureReplayAnimatorPlaybackCulling(animator);
    }

    public static bool TryGetReplayBinding(ControlLayout layout, PlayerAction action,
        out KeyCode key)
    {
        key = KeyCode.None;
        if (!IsCommandPlayback || instance.playback.inputBindings == null) return false;
        int layoutIndex = (int)layout;
        int actionIndex = (int)action;
        int index = layoutIndex * GameSettings.ActionCount + actionIndex;
        if (layoutIndex < 0 || layoutIndex >= GameSettings.LayoutCount ||
            actionIndex < 0 || actionIndex >= GameSettings.ActionCount ||
            index >= instance.playback.inputBindings.Length) return false;
        key = (KeyCode)instance.playback.inputBindings[index];
        return true;
    }

    private static int[] CaptureInputBindings()
    {
        int[] result = new int[GameSettings.LayoutCount * GameSettings.ActionCount];
        for (int layout = 0; layout < GameSettings.LayoutCount; layout++)
            for (int action = 0; action < GameSettings.ActionCount; action++)
                result[layout * GameSettings.ActionCount + action] =
                    (int)GameSettings.GetKey((ControlLayout)layout, (PlayerAction)action);
        return result;
    }

    public static void RecordKeyHeld(KeyCode key, bool held)
    {
        if (instance != null) instance.AddKeyState(key, held);
    }

    public static void RecordKeyPressed(KeyCode key)
    {
        if (instance != null) instance.AddKeyEdge(key, true);
    }

    public static void RecordKeyReleased(KeyCode key)
    {
        if (instance != null) instance.AddKeyEdge(key, false);
    }

    public static void RecordAnyKeyPressed()
    {
        if (instance != null) instance.AddAnyKeyEdge();
    }

    public static void RecordMousePosition(Vector2 position)
    {
        if (instance != null) instance.AddMousePosition(position);
    }

    private void AddKeyState(KeyCode key, bool held)
    {
        if (recording == null || key == KeyCode.None) return;
        int code = (int)key;
        if (recordedKeyStates.TryGetValue(code, out bool previous) && previous == held) return;
        recordedKeyStates[code] = held;
        if (!held && !previous) return;
        recordingInputs.Add(new ReplayInputCommand
        {
            time = RecordingElapsed,
            type = (int)ReplayInputCommandType.KeyState,
            keyCode = code,
            held = held
        });
    }

    private void AddKeyEdge(KeyCode key, bool down)
    {
        if (recording == null || key == KeyCode.None) return;
        int code = (int)key;
        if (lastRecordedKeyEdgeFrame.TryGetValue(code, out int frame) && frame == Time.frameCount) return;
        lastRecordedKeyEdgeFrame[code] = Time.frameCount;
        recordedKeyStates[code] = down;
        recordingInputs.Add(new ReplayInputCommand
        {
            time = RecordingElapsed,
            type = (int)(down ? ReplayInputCommandType.KeyDown : ReplayInputCommandType.KeyUp),
            keyCode = code,
            held = down
        });
    }

    private void AddAnyKeyEdge()
    {
        if (recording == null || lastRecordedAnyKeyFrame == Time.frameCount) return;
        lastRecordedAnyKeyFrame = Time.frameCount;
        recordingInputs.Add(new ReplayInputCommand
        {
            time = RecordingElapsed,
            type = (int)ReplayInputCommandType.AnyKeyDown
        });
    }

    private void AddMousePosition(Vector2 position)
    {
        if (recording == null || float.IsNaN(position.x) || float.IsNaN(position.y)) return;
        if (hasRecordingMousePosition && (position - recordingMousePosition).sqrMagnitude < 1f) return;
        hasRecordingMousePosition = true;
        recordingMousePosition = position;
        Vector2 normalized = new Vector2(
            position.x / Mathf.Max(1, Screen.width),
            position.y / Mathf.Max(1, Screen.height));
        recordingInputs.Add(new ReplayInputCommand
        {
            time = RecordingElapsed,
            type = (int)ReplayInputCommandType.MousePosition,
            mousePosition = normalized
        });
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
        ReplayManager existing = FindAnyObjectByType<ReplayManager>();
        if (existing != null)
        {
            instance = existing;
            return;
        }

        GameObject host = new GameObject("[ReplaySystem]");
        DontDestroyOnLoad(host);
        host.AddComponent<ReplayManager>();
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
    }

    private void OnDestroy()
    {
        CancelBrowserIndex();
        CancelBrowserPage();
        CancelReplayLoad();
        SceneManager.sceneLoaded -= OnSceneLoaded;
        RestoreFollowCameras();
        RestoreReplayAnimatorCulling();
        RestoreReplayRigidbodyInterpolations();
        SetReplayPresentationMode(false);
        if (instance == this) instance = null;
    }

    private void Update()
    {
        if (replayLoadRoutine == null && replayLoadTask != null && replayLoadTask.IsCompleted)
        {
            // Observe an abandoned worker if it faulted; normal parse errors are returned as data.
            if (replayLoadTask.IsFaulted) Debug.LogException(replayLoadTask.Exception);
            replayLoadTask = null;
        }

        if (playback != null)
        {
            UpdatePlayback();
            return;
        }
        if (exitingPlayback) return;

        string sceneName = SceneManager.GetActiveScene().name;
        bool inMenu = sceneName == "Menu";

        if (inMenu)
        {
            if (browserPanel != null && browserPanel.activeSelf && KeyPressed(KeyCode.Escape))
            {
                CloseBrowser();
                return;
            }
            if (KeyPressed(KeyCode.F5))
            {
                if (browserPanel != null && browserPanel.activeSelf) CloseBrowser();
                else OpenBrowser();
            }
            return;
        }

        if (recording != null)
        {
            if (KeyPressed(KeyCode.F5))
            {
                StopRecording();
                return;
            }

            PlayerInput.CaptureReplayInputState();
            if (RecordingElapsed >= MaxRecordingSeconds)
            {
                StopRecording();
                return;
            }
            return;
        }

        if (sceneName == "AlphaIntro") return;
        if (KeyPressed(KeyCode.F5)) StartRecording();
        if (recording != null) PlayerInput.CaptureReplayInputState();
    }

    private void LateUpdate()
    {
        if (recording != null)
        {
            if (recordingSceneStartPending) CaptureRecordingSceneStart();
            else
            {
                CaptureRecordingSnapshotIfDue();
                CaptureRecordingMotionSnapshotIfDue();
            }
        }
        if (playback == null || loadingScene) return;

        if ((playback.frames != null && playback.frames.Length > 0) ||
            (playback.version >= 3 && playback.motionFrames != null &&
             playback.motionFrames.Length > 0))
            ApplyPlaybackAt(playbackTime);
        if (firstPerson) UpdateFirstPersonCamera();
        UpdatePlaybackOverlay();
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (recording != null)
        {
            if (scene.name == "Menu")
            {
                RecordEvent("SceneLoaded", scene.name);
                StopRecording();
            }
            else
            {
                RecordEvent("SceneLoaded", scene.name);
                recordingNodesDirty = true;
                recordingSceneStartPending = true;
                lastRecordingActorScene = string.Empty;
            }
        }

        if (scene.name == "Menu" && exitingPlayback)
        {
            exitingPlayback = false;
            GameFlow.PhotoMode = false;
            GameFlow.Paused = false;
            GameFlow.InputBlocked = true;
            Time.timeScale = 1f;
            HudPresence.SetReplayHidden(false);
            SetReplayPresentationMode(false);
        }

        if (playback != null && scene.name != "Menu")
        {
            SetReplayPresentationMode(true);
            RestoreFollowCameras();
            RestoreReplayAnimatorCulling();
            RestoreReplayRigidbodyInterpolations();
            playbackCameraLensCaptured = false;
            firstPerson = false;
            freeCameraOverride = false;
            loadingScene = true;
            HudPresence.SetReplayHidden(true);
            if (playback.version >= 2)
            {
                Time.timeScale = 0f;
                GameFlow.PhotoMode = false;
                GameFlow.Paused = true;
            }
            else
            {
                Time.timeScale = 0f;
                GameFlow.InputBlocked = true;
                GameFlow.PhotoMode = true;
                GameFlow.Paused = false;
            }
            if (sceneSetupRoutine != null) StopCoroutine(sceneSetupRoutine);
            sceneSetupRoutine = StartCoroutine(PreparePlaybackScene());
        }
    }

    private void StartRecording()
    {
        string sceneName = SceneManager.GetActiveScene().name;
        if (sceneName == "Menu" || sceneName == "AlphaIntro" || playback != null) return;

        recordingInputs.Clear();
        recordingEvents.Clear();
        recordingFrames.Clear();
        recordingMotionFrames.Clear();
        lastRecordedActorStates.Clear();
        currentRecordedActorIds.Clear();
        recordingNodeStateScratch.Clear();
        recordedKeyStates.Clear();
        lastRecordedKeyEdgeFrame.Clear();
        lastRecordedAnyKeyFrame = -1;
        hasRecordingMousePosition = false;
        recordingSceneStartPending = false;
        recordingNodesDirty = true;
        RefreshRecordingNodeCache(true);

        ReplayNodeState[] initialActors = CaptureNodeStates(recordingNodes, recordingNodeIds, true);
        recordingStartedAt = Time.time;
        recording = new ReplayData
        {
            version = 3,
            title = "Replay " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            createdUtc = DateTime.UtcNow.ToString("o"),
            startScene = sceneName,
            initialInputBlocked = GameFlow.InputBlocked,
            inputBindings = CaptureInputBindings(),
            initialActors = initialActors
        };
        lastRecordingActorScene = sceneName;
        nextRecordingSnapshotAt = ActorSnapshotInterval;
        recordingMotionFrames.Add(CaptureRecordingMotionFrame(0f));
        nextRecordingMotionSnapshotAt = MotionSnapshotInterval;

        PlayerHealth health = PlayerHealth.Instance;
        if (health != null)
        {
            recording.hasPlayerState = true;
            recording.bluHp = health.BluHp;
            recording.roseHp = health.RoseHp;
        }
        MergeController merge = MergeController.Instance;
        recording.merged = merge == null || merge.IsMerged;

        // Reuse the initial checkpoint for frame zero instead of scanning and
        // allocating a duplicate snapshot at the same timestamp.
        recordingFrames.Add(CaptureRecordingFrame(0f, initialActors));
        RecordEvent("RecordingStarted", sceneName);
        RecordStasisSceneState(sceneName);
        RecordMousePosition(PlayerInput.MouseScreenPosition());
        Debug.Log("[Replay] Запись инструкций началась. Нажмите F5 ещё раз, чтобы сохранить реплей.");
    }

    private void StopRecording()
    {
        if (recording == null) return;
        if (recordingSceneStartPending) CaptureRecordingSceneStart();
        RecordEvent("RecordingStopped");

        if (SceneManager.GetActiveScene().name != "Menu")
        {
            float elapsed = RecordingElapsed;
            string sceneName = SceneManager.GetActiveScene().name;
            ReplayFrame lastFrame = recordingFrames.Count > 0
                ? recordingFrames[recordingFrames.Count - 1] : null;
            if (lastFrame == null || lastFrame.scene != sceneName ||
                elapsed - lastFrame.time > 0.001f)
                recordingFrames.Add(CaptureRecordingFrame(elapsed));

            ReplayMotionFrame lastMotionFrame = recordingMotionFrames.Count > 0
                ? recordingMotionFrames[recordingMotionFrames.Count - 1] : null;
            if (lastMotionFrame == null || lastMotionFrame.scene != sceneName ||
                elapsed - lastMotionFrame.time > 0.001f)
                recordingMotionFrames.Add(CaptureRecordingMotionFrame(elapsed));
        }

        recording.inputs = recordingInputs.ToArray();
        recording.frames = recordingFrames.ToArray();
        recording.motionFrames = recordingMotionFrames.ToArray();
        recording.events = recordingEvents.ToArray();
        recording.duration = RecordingElapsed;

        try
        {
            string directory = ReplayDirectory;
            Directory.CreateDirectory(directory);
            string fileName = "replay_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".json";
            string path = Path.Combine(directory, fileName);
            File.WriteAllText(path, JsonUtility.ToJson(recording, false));
            Debug.Log("[Replay] Реплей сохранён: " + path);
        }
        catch (Exception exception)
        {
            Debug.LogError("[Replay] Не удалось сохранить запись: " + exception.Message);
        }

        recording = null;
        recordingInputs.Clear();
        recordingEvents.Clear();
        recordingFrames.Clear();
        recordingMotionFrames.Clear();
        recordingNodes.Clear();
        recordingMotionNodes.Clear();
        recordingNodeIds.Clear();
        recordingNodeStateScratch.Clear();
        currentRecordedActorIds.Clear();
        lastRecordedActorStates.Clear();
        lastRecordingActorScene = string.Empty;
        recordingNodeSceneHandle = ulong.MaxValue;
        recordingNodesDirty = true;
        recordingSceneStartPending = false;
        recordedKeyStates.Clear();
        lastRecordedKeyEdgeFrame.Clear();
        lastRecordedAnyKeyFrame = -1;
        hasRecordingMousePosition = false;
        nextRecordingSnapshotAt = 0f;
        nextRecordingMotionSnapshotAt = 0f;
    }

    private void CaptureRecordingSnapshotIfDue()
    {
        float elapsed = RecordingElapsed;
        if (elapsed + 0.0001f < nextRecordingSnapshotAt) return;
        RefreshRecordingNodeCache(false);
        recordingFrames.Add(CaptureRecordingFrame(elapsed));
        nextRecordingSnapshotAt = elapsed + ActorSnapshotInterval;
    }

    private void CaptureRecordingMotionSnapshotIfDue()
    {
        float elapsed = RecordingElapsed;
        if (elapsed + 0.0001f < nextRecordingMotionSnapshotAt) return;
        RefreshRecordingNodeCache(false);
        recordingMotionFrames.Add(CaptureRecordingMotionFrame(elapsed));
        nextRecordingMotionSnapshotAt = elapsed + MotionSnapshotInterval;
    }

    private void CaptureRecordingSceneStart()
    {
        if (recording == null || !recordingSceneStartPending) return;
        recordingSceneStartPending = false;

        Scene scene = SceneManager.GetActiveScene();
        if (scene.name == "Menu") return;

        recordingNodesDirty = true;
        lastRecordingActorScene = string.Empty;
        RefreshRecordingNodeCache(true);
        lastRecordedActorStates.Clear();

        float elapsed = RecordingElapsed;
        RecordStasisSceneState(scene.name);
        recordingFrames.Add(CaptureRecordingFrame(elapsed,
            CaptureNodeStates(recordingNodes, recordingNodeIds, false)));
        recordingMotionFrames.Add(CaptureRecordingMotionFrame(elapsed));
        nextRecordingSnapshotAt = elapsed + ActorSnapshotInterval;
        nextRecordingMotionSnapshotAt = elapsed + MotionSnapshotInterval;
    }

    private void RefreshRecordingNodeCache(bool force)
    {
        Scene scene = SceneManager.GetActiveScene();
        ulong sceneHandle = scene.handle.GetRawData();
        if (recordingNodeSceneHandle != sceneHandle)
        {
            force = true;
            recordingNodesDirty = true;
            lastRecordingActorScene = string.Empty;
        }

        if (!force && !recordingNodesDirty && Time.unscaledTime < nextRecordingNodeRefreshAt)
            return;

        recordingNodes.Clear();
        recordingMotionNodes.Clear();
        recordingNodeIds.Clear();
        List<Transform> discovered = CollectReplayNodes();
        for (int i = 0; i < discovered.Count; i++)
        {
            Transform node = discovered[i];
            if (node == null) continue;
            recordingNodes.Add(node);
            recordingNodeIds[node] = StableObjectId(node);
            if (IsHighFrequencyMotionNode(node)) recordingMotionNodes.Add(node);
        }

        recordingNodeSceneHandle = sceneHandle;
        recordingNodesDirty = false;
        nextRecordingNodeRefreshAt = Time.unscaledTime + RecordingNodeRefreshInterval;
    }

    private ReplayFrame CaptureRecordingFrame(float time)
    {
        return CaptureRecordingFrame(time, null);
    }

    private ReplayFrame CaptureRecordingFrame(float time, ReplayNodeState[] captured)
    {
        string sceneName = SceneManager.GetActiveScene().name;
        if (sceneName != lastRecordingActorScene)
        {
            lastRecordedActorStates.Clear();
            lastRecordingActorScene = sceneName;
        }

        if (captured == null)
        {
            RefreshRecordingNodeCache(false);
            captured = CaptureNodeStates(recordingNodes, recordingNodeIds, false);
        }

        recordingNodeStateScratch.Clear();
        currentRecordedActorIds.Clear();
        for (int i = 0; i < captured.Length; i++)
        {
            ReplayNodeState state = captured[i];
            recordingNodeStateScratch.Add(state);
            if (state != null && !string.IsNullOrEmpty(state.id))
                currentRecordedActorIds.Add(state.id);
        }

        foreach (KeyValuePair<string, ReplayNodeState> previous in lastRecordedActorStates)
        {
            if (currentRecordedActorIds.Contains(previous.Key) || previous.Value == null) continue;
            ReplayNodeState inactive = previous.Value.Copy();
            inactive.active = false;
            recordingNodeStateScratch.Add(inactive);
        }

        lastRecordedActorStates.Clear();
        for (int i = 0; i < recordingNodeStateScratch.Count; i++)
        {
            ReplayNodeState state = recordingNodeStateScratch[i];
            if (state != null && !string.IsNullOrEmpty(state.id))
                lastRecordedActorStates[state.id] = state;
        }

        PlayerHealth health = PlayerHealth.Instance;
        MergeController merge = MergeController.Instance;
        return new ReplayFrame
        {
            time = time,
            scene = sceneName,
            nodes = recordingNodeStateScratch.ToArray(),
            bluHp = health != null ? health.BluHp : 0,
            roseHp = health != null ? health.RoseHp : 0,
            merged = merge == null || merge.IsMerged
        };
    }

    private ReplayMotionFrame CaptureRecordingMotionFrame(float time)
    {
        List<ReplayMotionNode> captured = new List<ReplayMotionNode>(recordingMotionNodes.Count);
        for (int i = 0; i < recordingMotionNodes.Count; i++)
        {
            Transform node = recordingMotionNodes[i];
            if (node == null) continue;
            string id = recordingNodeIds.TryGetValue(node, out string cachedId)
                ? cachedId : StableObjectId(node);
            Rigidbody body = node.GetComponent<Rigidbody>();
            captured.Add(new ReplayMotionNode
            {
                id = id,
                position = node.position,
                rotation = node.rotation,
                scale = node.localScale,
                active = node.gameObject.activeSelf,
                hasRigidbody = body != null,
                rigidbodyKinematic = body != null && body.isKinematic,
                velocity = body != null ? body.linearVelocity : Vector3.zero,
                angularVelocity = body != null ? body.angularVelocity : Vector3.zero
            });
        }

        Camera camera = FindGameplayCamera();
        return new ReplayMotionFrame
        {
            time = time,
            scene = SceneManager.GetActiveScene().name,
            nodes = captured.ToArray(),
            hasCamera = camera != null,
            cameraPosition = camera != null ? camera.transform.position : Vector3.zero,
            cameraRotation = camera != null ? camera.transform.rotation : Quaternion.identity
        };
    }

    private static bool IsHighFrequencyMotionNode(Transform node)
    {
        if (node == null) return false;
        if (node.GetComponent<CharacterBody>() != null || node.GetComponent<Rigidbody>() != null ||
            node.GetComponent<Animator>() != null)
            return true;

        MonoBehaviour[] components = node.GetComponents<MonoBehaviour>();
        for (int i = 0; i < components.Length; i++)
        {
            MonoBehaviour component = components[i];
            if (component != null && IsReplayActorType(component.GetType().Name)) return true;
        }
        return false;
    }

    private void RecordStasisSceneState(string sceneName)
    {
        if (recording == null || string.IsNullOrEmpty(sceneName)) return;

        Scene scene = SceneManager.GetActiveScene();
        StasisSpawn[] spawns = FindObjectsByType<StasisSpawn>(FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        bool foundSpawn = false;
        bool broken = false;
        for (int i = 0; i < spawns.Length; i++)
        {
            StasisSpawn spawn = spawns[i];
            if (spawn == null || spawn.gameObject.scene.handle != scene.handle) continue;
            foundSpawn = true;
            broken = spawn.IsCrystalBroken;
            break;
        }

        recordingEvents.Add(new ReplayEvent
        {
            time = RecordingElapsed,
            scene = sceneName,
            name = "StasisState",
            detail = foundSpawn ? (broken ? "broken" : "intact") : "none",
            value = broken ? 1f : 0f
        });
    }

    private static ReplayNodeState[] CaptureNodeStates(List<Transform> nodes,
        Dictionary<Transform, string> nodeIds, bool captureAnimatorParameters)
    {
        ReplayNodeState[] result = new ReplayNodeState[nodes != null ? nodes.Count : 0];
        if (nodes == null) return result;

        for (int i = 0; i < nodes.Count; i++)
        {
            Transform node = nodes[i];
            if (node == null) continue;
            string id = nodeIds != null && nodeIds.TryGetValue(node, out string cachedId)
                ? cachedId : StableObjectId(node);
            ReplayNodeState state = new ReplayNodeState
            {
                id = id,
                position = node.position,
                rotation = node.rotation,
                scale = node.localScale,
                active = node.gameObject.activeSelf
            };

            Rigidbody body = node.GetComponent<Rigidbody>();
            if (body != null)
            {
                state.hasRigidbody = true;
                state.rigidbodyKinematic = body.isKinematic;
                state.velocity = body.linearVelocity;
                state.hasRigidbodyAngularVelocity = true;
                state.angularVelocity = body.angularVelocity;
            }

            CharacterBody character = node.GetComponent<CharacterBody>();
            if (character != null)
            {
                state.hasCharacterBody = true;
                state.hasCharacterDetails = true;
                state.facingDirection = character.FacingDirection;
                state.characterFrozen = character.frozen;
                state.characterScriptedMove = character.scriptedMove;
                state.characterCrouched = character.IsCrouched;
                state.characterAxisInput = character.axisInput;
                state.characterJumpHeld = character.jumpHeld;
                state.characterCrouchHeld = character.crouchHeld;
                state.characterRunHeld = character.runHeld;
                state.characterJumpQueued = character.jumpQueued;
                state.characterDashQueued = character.dashQueued;
                state.characterInteractHeld = character.interactHeld;
                state.characterInteractPressed = character.interactPressed;
                state.characterCrouchNeedsRelease = character.crouchNeedsRelease;
                state.characterTongueFrozen = character.tongueFrozen;
                state.characterGrounded = character.groundedNow;
                state.characterDialogueControl = character.dialogueControl;
                state.characterDialogueAxis = character.dialogueAxis;
                state.characterScriptedMoveDirection = character.scriptedMoveDirection;
                state.characterScriptedMoveSpeed = character.scriptedMoveSpeed;
                state.characterCoyoteCounter = character.coyoteCounter;
                state.characterJumpHoldTimer = character.jumpHoldTimer;
                state.characterJumpBufferTimer = character.jumpBufferTimer;
                state.characterDashTimer = character.dashTimer;
                state.characterDashCooldownTimer = character.dashCooldownTimer;
                state.characterDashing = character.dashing;
                state.characterAttackMoveLock = character.attackMoveLock;
                state.characterAttackFacingLock = character.attackFacingLock;
            }

            MobHealth mobHealth = node.GetComponent<MobHealth>();
            if (mobHealth != null)
            {
                state.hasMobHealth = true;
                state.mobHp = mobHealth.Hp;
            }

            BossHealth bossHealth = node.GetComponent<BossHealth>();
            if (bossHealth != null)
            {
                state.hasBossHealth = true;
                state.bossBluHp = bossHealth.BluHp;
                state.bossRoseHp = bossHealth.RoseHp;
                state.bossFightStarted = bossHealth.FightStarted;
                state.bossDefeated = bossHealth.Defeated;
            }

            Animator animator = node.GetComponent<Animator>();
            if (animator != null)
            {
                state.hasAnimator = true;
                state.animatorEnabled = animator.enabled;
                CaptureAnimator(animator, state, captureAnimatorParameters);
            }
            result[i] = state;
        }
        return result;
    }

    private static void CaptureAnimator(Animator animator, ReplayNodeState state,
        bool captureParameters)
    {
        int layerCount = animator.layerCount;
        state.animatorStateHashes = new int[layerCount];
        state.animatorNormalizedTimes = new float[layerCount];
        for (int layer = 0; layer < layerCount; layer++)
        {
            AnimatorStateInfo info = animator.GetCurrentAnimatorStateInfo(layer);
            state.animatorStateHashes[layer] = info.fullPathHash;
            state.animatorNormalizedTimes[layer] = info.normalizedTime;
        }

        if (!captureParameters)
        {
            state.animatorParameters = Array.Empty<ReplayAnimatorParameter>();
            return;
        }

        AnimatorControllerParameter[] parameters = animator.parameters;
        state.animatorParameters = new ReplayAnimatorParameter[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            AnimatorControllerParameter parameter = parameters[i];
            ReplayAnimatorParameter value = new ReplayAnimatorParameter
            {
                hash = parameter.nameHash,
                type = (int)parameter.type
            };
            switch (parameter.type)
            {
                case AnimatorControllerParameterType.Float:
                    value.floatValue = animator.GetFloat(parameter.nameHash);
                    break;
                case AnimatorControllerParameterType.Int:
                    value.intValue = animator.GetInteger(parameter.nameHash);
                    break;
                case AnimatorControllerParameterType.Bool:
                    value.boolValue = animator.GetBool(parameter.nameHash);
                    break;
            }
            state.animatorParameters[i] = value;
        }
    }

    private static List<Transform> CollectReplayNodes()
    {
        HashSet<Transform> roots = new HashSet<Transform>();
        HashSet<Transform> compositeRoots = new HashSet<Transform>();
        CharacterBody[] bodies = FindObjectsByType<CharacterBody>(FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        for (int i = 0; i < bodies.Length; i++) AddCandidate(roots, bodies[i] != null ? bodies[i].transform : null);

        Animator[] animators = FindObjectsByType<Animator>(FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        for (int i = 0; i < animators.Length; i++) AddCandidate(roots, animators[i] != null ? animators[i].transform : null);

        Rigidbody[] rigidbodies = FindObjectsByType<Rigidbody>(FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        for (int i = 0; i < rigidbodies.Length; i++) AddCandidate(roots, rigidbodies[i] != null ? rigidbodies[i].transform : null);

        MonoBehaviour[] scripts = FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        for (int i = 0; i < scripts.Length; i++)
        {
            MonoBehaviour script = scripts[i];
            if (script == null || !IsReplayActorType(script.GetType().Name)) continue;
            AddCandidate(roots, script.transform);
            if (IsCompositeReplayActorType(script.GetType().Name))
                compositeRoots.Add(script.transform);
        }

        // Track actor/component transforms and only one level of authored
        // sub-objects for composite props (bridge models, levers, door pieces).
        // Animator states reproduce rig bones, so serializing every skeletal
        // child transform at the checkpoint rate would bloat replay files without
        // improving visual fidelity.
        HashSet<Transform> nodeSet = new HashSet<Transform>(roots);
        foreach (Transform root in compositeRoots)
        {
            if (root == null || IsUiNode(root)) continue;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform child = root.GetChild(i);
                if (child != null && !IsUiNode(child) && !IsStasisCrystalVisual(child))
                    nodeSet.Add(child);
            }
        }

        List<Transform> result = new List<Transform>(nodeSet);
        result.Sort((a, b) =>
        {
            int depth = TransformDepth(a).CompareTo(TransformDepth(b));
            return depth != 0 ? depth : string.CompareOrdinal(StableObjectId(a), StableObjectId(b));
        });
        return result;
    }

    private static void AddCandidate(HashSet<Transform> roots, Transform candidate)
    {
        if (candidate != null && !IsUiNode(candidate) && !IsStasisCrystalVisual(candidate))
            roots.Add(candidate);
    }

    private static bool IsStasisCrystalVisual(Transform node)
    {
        if (node == null) return false;
        Transform current = node;
        while (current != null)
        {
            if (current.name == "StasisCrystal" &&
                current.GetComponentInParent<StasisSpawn>(true) != null)
                return true;
            current = current.parent;
        }
        return false;
    }

    private static bool IsUiNode(Transform node)
    {
        return node.GetComponentInParent<Canvas>(true) != null ||
               node.GetComponentInParent<Graphic>(true) != null;
    }

    private static bool IsReplayActorType(string typeName)
    {
        switch (typeName)
        {
            case "MobHealth":
            case "CrystalFrog":
            case "CrystalRoller":
            case "PlayerAnimator":
            case "PlayerCombat":
            case "PlayerShield":
            case "PlayerHealth":
            case "MergeController":
            case "BossController":
            case "BossHealth":
            case "BossArena":
            case "BridgeCutscene":
            case "CrystalBridge":
            case "MovingWaypointObject":
            case "LeverController":
            case "PressureButton":
            case "BuildingDoorTrigger":
            case "ShopEntranceController":
            case "WeaponProjectile":
            case "BossMeleeStrike":
            case "Shockwave":
            case "DummyProjectile":
            case "AcidCloud":
            case "LoveShardPickup":
            case "WeaponPickup":
            case "Corpse":
            case "EndTrigger":
            case "KillTrigger":
            case "DeathSceneController":
                return true;
            default:
                return false;
        }
    }

    private static bool IsCompositeReplayActorType(string typeName)
    {
        switch (typeName)
        {
            case "BridgeCutscene":
            case "CrystalBridge":
            case "MovingWaypointObject":
            case "LeverController":
            case "PressureButton":
            case "BuildingDoorTrigger":
            case "ShopEntranceController":
                return true;
            default:
                return false;
        }
    }

    private static int TransformDepth(Transform node)
    {
        int depth = 0;
        while (node != null && node.parent != null)
        {
            depth++;
            node = node.parent;
        }
        return depth;
    }

    private static string StableObjectId(Transform node)
    {
        if (node == null) return string.Empty;
        List<Transform> path = new List<Transform>();
        Transform current = node;
        while (current != null)
        {
            path.Add(current);
            current = current.parent;
        }

        StringBuilder builder = new StringBuilder(64);
        builder.Append(node.gameObject.scene.name).Append('|');
        for (int i = path.Count - 1; i >= 0; i--)
        {
            Transform part = path[i];
            builder.Append(part.GetSiblingIndex()).Append(':')
                .Append(part.name.Replace("|", "_").Replace("/", "_"));
            if (i > 0) builder.Append('/');
        }
        return builder.ToString();
    }

    private void OpenBrowser()
    {
        EnsureBrowserUi();
        RefreshBrowser();
        if (browserCanvasRoot != null) browserCanvasRoot.SetActive(true);
        if (browserPanel != null) browserPanel.SetActive(true);
    }

    private void CloseBrowser()
    {
        browserGeneration++;
        browserPageGeneration++;
        CancelBrowserIndex();
        CancelBrowserPage();
        CancelReplayLoad();
        browserFiles = new List<ReplayFileInfo>();
        browserPageIndex = 0;
        ClearBrowserRows();
        SetBrowserPagerButtons(false);
        if (browserPanel != null) browserPanel.SetActive(false);
        if (browserCanvasRoot != null) browserCanvasRoot.SetActive(false);
    }

    private void EnsureBrowserUi()
    {
        if (browserCanvasRoot != null) return;

        browserCanvasRoot = RuntimeUI.CreateCanvas("[ReplayBrowser]", BrowserCanvasOrder);
        DontDestroyOnLoad(browserCanvasRoot);
        RectTransform root = RuntimeUI.Rect(browserCanvasRoot.transform, "Backdrop");
        RuntimeUI.Stretch(root);
        RuntimeUI.AddImage(root, new Color(0f, 0f, 0f, 0.76f), true);
        browserPanel = root.gameObject;

        RectTransform panel = RuntimeUI.Rect(root, "Panel");
        RuntimeUI.Place(panel, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1320f, 900f));
        RuntimeUI.AddImage(panel, new Color(0.12f, 0.14f, 0.22f, 0.98f), true);

        RectTransform titleRect = RuntimeUI.Rect(panel, "Title");
        RuntimeUI.Place(titleRect, new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 1f), new Vector2(34f, -24f), new Vector2(900f, 82f));
        RuntimeUI.AddText(titleRect, "Реплеи", 60f, TextAlignmentOptions.Left, Color.white);

        RectTransform closeRect = RuntimeUI.Rect(panel, "Back");
        RuntimeUI.Place(closeRect, new Vector2(1f, 1f), new Vector2(1f, 1f),
            new Vector2(1f, 1f), new Vector2(-28f, -24f), new Vector2(230f, 66f));
        TextMeshProUGUI closeLabel;
        Button close = RuntimeUI.AddButton(closeRect, "Назад", 30f,
            new Color(0.32f, 0.30f, 0.49f, 1f), out closeLabel);
        close.onClick.AddListener(CloseBrowser);

        RectTransform scrollArea = RuntimeUI.Rect(panel, "ScrollArea");
        RuntimeUI.Place(scrollArea, new Vector2(0f, 0f), new Vector2(1f, 1f),
            new Vector2(0.5f, 0.5f), new Vector2(0f, 16f), new Vector2(-64f, -150f));
        browserScrollRect = scrollArea.gameObject.AddComponent<ScrollRect>();
        browserScrollRect.horizontal = false;
        browserScrollRect.vertical = true;
        browserScrollRect.movementType = ScrollRect.MovementType.Clamped;
        browserScrollRect.scrollSensitivity = 60f;

        RectTransform viewport = RuntimeUI.Rect(scrollArea, "Viewport");
        RuntimeUI.Stretch(viewport);
        RuntimeUI.AddImage(viewport, new Color(0f, 0f, 0f, 0.12f), true);
        viewport.gameObject.AddComponent<RectMask2D>();

        browserContent = RuntimeUI.Rect(viewport, "Content");
        browserContent.anchorMin = new Vector2(0f, 1f);
        browserContent.anchorMax = new Vector2(1f, 1f);
        browserContent.pivot = new Vector2(0.5f, 1f);
        browserContent.anchoredPosition = Vector2.zero;
        browserContent.sizeDelta = Vector2.zero;
        VerticalLayoutGroup layout = browserContent.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(12, 12, 12, 12);
        layout.spacing = 12f;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        ContentSizeFitter fitter = browserContent.gameObject.AddComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        browserScrollRect.viewport = viewport;
        browserScrollRect.content = browserContent;

        RectTransform statusRect = RuntimeUI.Rect(panel, "Status");
        RuntimeUI.Place(statusRect, new Vector2(0f, 0f), new Vector2(1f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, 12f), new Vector2(-64f, 52f));
        browserStatus = RuntimeUI.AddText(statusRect, "F5 — открыть/закрыть список", 20f,
            TextAlignmentOptions.MidlineLeft, new Color(0.82f, 0.86f, 0.96f, 1f));
        browserStatus.margin = new Vector4(18f, 0f, 310f, 0f);

        RectTransform previousRect = RuntimeUI.Rect(statusRect, "PreviousPage");
        RuntimeUI.Place(previousRect, new Vector2(1f, 0f), new Vector2(1f, 0f),
            new Vector2(1f, 0f), new Vector2(-154f, 4f), new Vector2(140f, 44f));
        browserPreviousButton = RuntimeUI.AddButton(previousRect, "‹ Назад", 20f,
            new Color(0.32f, 0.30f, 0.49f, 1f), out closeLabel);
        browserPreviousButton.onClick.AddListener(() => ShowBrowserPage(browserPageIndex - 1));

        RectTransform nextRect = RuntimeUI.Rect(statusRect, "NextPage");
        RuntimeUI.Place(nextRect, new Vector2(1f, 0f), new Vector2(1f, 0f),
            new Vector2(1f, 0f), new Vector2(-8f, 4f), new Vector2(140f, 44f));
        browserNextButton = RuntimeUI.AddButton(nextRect, "Далее ›", 20f,
            new Color(0.32f, 0.30f, 0.49f, 1f), out closeLabel);
        browserNextButton.onClick.AddListener(() => ShowBrowserPage(browserPageIndex + 1));
        SetBrowserPagerButtons(false);

        browserCanvasRoot.SetActive(false);
    }

    private void RefreshBrowser()
    {
        if (browserContent == null) return;

        browserGeneration++;
        browserPageGeneration++;
        CancelBrowserIndex();
        CancelBrowserPage();
        CancelReplayLoad();
        browserFiles = new List<ReplayFileInfo>();
        browserPageIndex = 0;
        ClearBrowserRows();
        SetBrowserPagerButtons(false);
        browserStatus.text = "Сканирование списка реплеев...";

        string directory = ReplayDirectory;
        CancellationTokenSource cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        Task<ReplayFileIndexResult> task = Task.Run(
            () => BuildReplayFileIndex(directory, token), token);
        browserIndexCancellation = cancellation;
        browserRefreshRoutine = StartCoroutine(
            WaitForBrowserIndex(browserGeneration, task, cancellation));
    }

    private IEnumerator WaitForBrowserIndex(int generation,
        Task<ReplayFileIndexResult> task, CancellationTokenSource cancellation)
    {
        // Yield once so StartCoroutine's handle is stored before this can finish.
        yield return null;
        while (generation == browserGeneration && !task.IsCompleted) yield return null;
        if (generation != browserGeneration) yield break;

        browserRefreshRoutine = null;
        if (browserIndexCancellation == cancellation) browserIndexCancellation = null;
        cancellation.Dispose();

        if (task.IsCanceled)
        {
            browserStatus.text = "Сканирование списка отменено.";
            SetBrowserPagerButtons(false);
            yield break;
        }
        if (task.IsFaulted)
        {
            Exception exception = task.Exception != null
                ? task.Exception.GetBaseException() : null;
            browserStatus.text = "Не удалось прочитать список реплеев.";
            Debug.LogWarning("[Replay] Не удалось просканировать каталог реплеев: " +
                (exception != null ? exception.Message : "неизвестная ошибка"));
            SetBrowserPagerButtons(false);
            yield break;
        }

        ReplayFileIndexResult result = task.Result;
        if (result == null || result.Error != null)
        {
            browserStatus.text = "Не удалось прочитать список реплеев.";
            if (result != null)
                Debug.LogWarning("[Replay] Не удалось просканировать каталог реплеев: " + result.Error);
            SetBrowserPagerButtons(false);
            yield break;
        }

        browserFiles = result.Files;
        if (browserFiles.Count == 0)
        {
            browserStatus.text = "Записей пока нет. Нажмите F5 в игре, чтобы начать запись.";
            SetBrowserPagerButtons(false);
            yield break;
        }

        ShowBrowserPage(0);
    }

    private void ShowBrowserPage(int requestedPage)
    {
        if (browserFiles.Count == 0) return;

        int pageCount = (browserFiles.Count + ReplayBrowserPageSize - 1) /
            ReplayBrowserPageSize;
        browserPageIndex = Mathf.Clamp(requestedPage, 0, pageCount - 1);
        CancelBrowserPage();
        int generation = ++browserPageGeneration;
        SetBrowserPagerButtons(false);
        browserStatus.text = "Загрузка страницы списка...";
        browserPageRoutine = StartCoroutine(BuildBrowserPage(generation, browserPageIndex));
    }

    private IEnumerator BuildBrowserPage(int generation, int pageIndex)
    {
        yield return null;
        if (generation != browserPageGeneration) yield break;

        ClearBrowserRows();
        if (browserScrollRect != null)
        {
            browserScrollRect.StopMovement();
            browserScrollRect.verticalNormalizedPosition = 1f;
        }

        int start = pageIndex * ReplayBrowserPageSize;
        int end = Mathf.Min(start + ReplayBrowserPageSize, browserFiles.Count);
        int added = 0;
        for (int i = start; i < end; i++)
        {
            if (generation != browserPageGeneration) yield break;
            AddReplayButton(browserFiles[i]);
            added++;
            if (added % ReplayBrowserRowsPerFrame == 0 && i + 1 < end)
                yield return null;
        }

        if (generation != browserPageGeneration) yield break;
        browserPageRoutine = null;
        SetBrowserPagerButtons(true);
        int pageCount = (browserFiles.Count + ReplayBrowserPageSize - 1) /
            ReplayBrowserPageSize;
        browserStatus.text = "Стр. " + (pageIndex + 1) + "/" + pageCount +
            " • " + browserFiles.Count + " файлов • ЛКМ — играть • удерж. ПКМ 1,2 с — удалить";
    }

    private void ClearBrowserRows()
    {
        if (browserContent == null) return;
        for (int i = browserContent.childCount - 1; i >= 0; i--)
            Destroy(browserContent.GetChild(i).gameObject);
    }

    private void CancelBrowserIndex()
    {
        if (browserRefreshRoutine != null)
        {
            StopCoroutine(browserRefreshRoutine);
            browserRefreshRoutine = null;
        }
        if (browserIndexCancellation != null)
        {
            browserIndexCancellation.Cancel();
            browserIndexCancellation.Dispose();
            browserIndexCancellation = null;
        }
    }

    private void CancelBrowserPage()
    {
        if (browserPageRoutine != null)
        {
            StopCoroutine(browserPageRoutine);
            browserPageRoutine = null;
        }
    }

    private void CancelReplayLoad()
    {
        if (replayLoadRoutine != null)
        {
            StopCoroutine(replayLoadRoutine);
            replayLoadRoutine = null;
        }
        if (replayLoadCancellation != null)
        {
            replayLoadCancellation.Cancel();
            replayLoadCancellation.Dispose();
            replayLoadCancellation = null;
        }
    }

    private void SetBrowserPagerButtons(bool enabled)
    {
        int pageCount = browserFiles.Count == 0 ? 0 :
            (browserFiles.Count + ReplayBrowserPageSize - 1) / ReplayBrowserPageSize;
        bool canNavigate = enabled && browserRefreshRoutine == null &&
            browserPageRoutine == null && replayLoadRoutine == null;
        if (browserPreviousButton != null)
            browserPreviousButton.interactable = canNavigate && browserPageIndex > 0;
        if (browserNextButton != null)
            browserNextButton.interactable = canNavigate && browserPageIndex + 1 < pageCount;
    }

    private void AddReplayButton(ReplayFileInfo file)
    {
        RectTransform row = RuntimeUI.Rect(browserContent, "ReplayRow");
        LayoutElement size = row.gameObject.AddComponent<LayoutElement>();
        size.preferredHeight = 90f;
        size.minHeight = 90f;
        TextMeshProUGUI label;
        string title = Path.GetFileNameWithoutExtension(file.Path);
        if (title.StartsWith("replay_", StringComparison.OrdinalIgnoreCase))
            title = "Replay " + file.LastWriteTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        string display = title + "  ·  " + FormatReplayFileSize(file.Length);
        Button button = RuntimeUI.AddButton(row, display, 26f,
            new Color(0.22f, 0.25f, 0.40f, 1f), out label);
        label.alignment = TextAlignmentOptions.MidlineLeft;
        label.margin = new Vector4(28f, 4f, 24f, 4f);
        button.onClick.AddListener(() => LoadReplayForPlayback(file.Path));

        ReplaySlotView slot = row.gameObject.AddComponent<ReplaySlotView>();
        slot.Configure(file.Path, RefreshBrowser);
    }

    private void LoadReplayForPlayback(string filePath)
    {
        if (replayLoadRoutine != null || string.IsNullOrEmpty(filePath)) return;
        if (replayLoadTask != null && !replayLoadTask.IsCompleted)
        {
            browserStatus.text = "Завершается отменённая загрузка; повторите выбор после её окончания.";
            return;
        }
        replayLoadTask = null;

        browserStatus.text = "Загрузка и проверка реплея в фоне...";
        SetBrowserPagerButtons(false);
        CancellationTokenSource cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        Task<ReplayLoadResult> task = Task.Run(
            () => ReadReplayForPlayback(filePath, token), token);
        replayLoadCancellation = cancellation;
        replayLoadTask = task;
        replayLoadRoutine = StartCoroutine(WaitForReplayLoad(filePath, task, cancellation));
    }

    private IEnumerator WaitForReplayLoad(string filePath,
        Task<ReplayLoadResult> task, CancellationTokenSource cancellation)
    {
        yield return null;
        while (replayLoadCancellation == cancellation && !task.IsCompleted)
            yield return null;
        if (replayLoadCancellation != cancellation) yield break;

        replayLoadRoutine = null;
        replayLoadCancellation = null;
        if (replayLoadTask == task) replayLoadTask = null;
        cancellation.Dispose();

        if (task.IsCanceled)
        {
            browserStatus.text = "Загрузка реплея отменена.";
            SetBrowserPagerButtons(true);
            yield break;
        }
        if (task.IsFaulted)
        {
            Exception exception = task.Exception != null
                ? task.Exception.GetBaseException() : null;
            browserStatus.text = "Не удалось открыть реплей.";
            Debug.LogWarning("[Replay] Не удалось загрузить " + filePath + ": " +
                (exception != null ? exception.Message : "неизвестная ошибка"));
            SetBrowserPagerButtons(true);
            yield break;
        }

        ReplayLoadResult result = task.Result;
        if (result == null || result.Data == null)
        {
            browserStatus.text = "Файл не является корректным реплеем или не читается.";
            if (result != null && !string.IsNullOrEmpty(result.Error))
                Debug.LogWarning("[Replay] Не удалось загрузить " + filePath + ": " + result.Error);
            SetBrowserPagerButtons(true);
            yield break;
        }

        StartPlayback(result.Data);
    }

    private static string FormatReplayFileSize(long bytes)
    {
        if (bytes < 1024L * 1024L)
            return Math.Max(1L, (bytes + 512L) / 1024L).ToString() + " KB";
        double megabytes = bytes / (1024d * 1024d);
        return megabytes < 1024d
            ? megabytes.ToString("0.#") + " MB"
            : (megabytes / 1024d).ToString("0.##") + " GB";
    }

    private void StartPlayback(ReplayData data)
    {
        // The browser reads and validates this data on a worker before playback starts.
        CloseBrowser();

        recording = null;
        exitingPlayback = false;
        playback = data;
        playbackTime = 0f;
        playbackPaused = false;
        loadingScene = true;
        firstPerson = false;
        freeCameraOverride = false;
        suppressStasisForCurrentScene = false;
        playbackInitialStatePending = data.version >= 2;
        playbackInputIndex = 0;
        playbackEventIndex = 0;
        playbackNodes.Clear();
        nextFrameNodes.Clear();
        nextMotionNodes.Clear();
        cachedPlaybackFrameA = null;
        cachedPlaybackFrameB = null;
        cachedPlaybackMotionFrameA = null;
        cachedPlaybackMotionFrameB = null;
        playbackCameraLensCaptured = false;
        lastAppliedAnimationFrameA = null;
        lastAppliedAnimationFrameB = null;
        playbackHeldKeys.Clear();
        playbackPressedKeys.Clear();
        playbackReleasedKeys.Clear();
        playbackAnyKeyPressed = false;
        playbackMousePosition = Vector2.zero;
        hasPlaybackMousePosition = false;
        photoUiVisible = true;
        RestoreFollowCameras();
        RestoreReplayAnimatorCulling();
        RestoreReplayRigidbodyInterpolations();
        SetReplayPresentationMode(true);

        EnsurePlaybackUi();
        if (playbackCanvasRoot != null) playbackCanvasRoot.SetActive(true);
        if (playbackOverlay != null) playbackOverlay.SetActive(true);
        bool commandPlayback = data.version >= 2;
        GameFlow.PhotoMode = !commandPlayback;
        GameFlow.Paused = commandPlayback;
        GameFlow.InputBlocked = true;
        Time.timeScale = 0f;
        // Command replays can now scrub their recorded snapshots, including
        // after reaching the end of the command stream.
        if (seekSlider != null) seekSlider.interactable = true;
        HudPresence.SetReplayHidden(true);

        if (sceneLoadRoutine != null) StopCoroutine(sceneLoadRoutine);
        sceneLoadRoutine = StartCoroutine(LoadReplayScene(data.startScene));
    }

    private IEnumerator LoadReplayScene(string sceneName)
    {
        SceneFade.FadeToBlack(0.28f);
        yield return new WaitForSecondsRealtime(0.30f);
        if (playback == null) yield break;
        SceneManager.LoadScene(sceneName);
        sceneLoadRoutine = null;
    }

    private IEnumerator PreparePlaybackScene()
    {
        if (playback != null && playback.version >= 2)
        {
            loadingScene = true;
            Time.timeScale = 0f;
            GameFlow.PhotoMode = false;
            GameFlow.Paused = true;
            HudPresence.SetReplayHidden(true);

            // Allow Awake/Start and one render boundary to complete before the
            // actor checkpoint and initial stasis policy are applied. Gameplay
            // simulation still consumes the recorded command stream, while
            // high-frequency transform samples take ownership of rendered poses.
            yield return null;
            yield return new WaitForEndOfFrame();
            if (playback == null) yield break;

            DisableFollowCameras();
            BuildingDarkness.ForceRestore();
            ParryWorldDimmer.Restore();
            replayCamera = FindGameplayCamera();
            CapturePlaybackCameraLens();
            RebuildPlaybackNodeMap();
            PrepareStasisForPlayback();
            if (playbackInitialStatePending)
            {
                ApplyInitialActorState();
                GameFlow.InputBlocked = playback.initialInputBlocked;
                playbackInitialStatePending = false;
            }

            loadingScene = false;
            sceneSetupRoutine = null;
            if (playback.frames != null && playback.frames.Length > 0)
                ApplyPlaybackAt(playbackTime);
            PrepareStasisForPlayback();
            CaptureFreeCameraPose();
            Time.timeScale = playbackPaused ? 0f : 1f;
            SetPlaybackLock();
            yield break;
        }

        loadingScene = true;
        Time.timeScale = 0f;
        GameFlow.PhotoMode = true;
        GameFlow.Paused = false;
        GameFlow.InputBlocked = true;
        HudPresence.SetReplayHidden(true);

        // Let scene Start methods finish before taking over their transforms,
        // animator state, camera and HUD visibility.
        yield return null;
        yield return new WaitForEndOfFrame();
        DisableFollowCameras();
        freeCameraOverride = false;
        replayCamera = FindGameplayCamera();
        CapturePlaybackCameraLens();
        RebuildPlaybackNodeMap();
        PrepareStasisForPlayback();

        ReplayFrame frame = FrameAt(playbackTime);
        if (frame != null && frame.hasCamera && replayCamera != null)
            ApplyRecordedCamera(frame, frame, 0f);
        else if (replayCamera != null)
        {
            freeCameraPosition = replayCamera.transform.position;
            freeCameraRotation = replayCamera.transform.rotation;
            Vector3 euler = freeCameraRotation.eulerAngles;
            freeCameraPitch = NormalizeAngle(euler.x);
            freeCameraYaw = euler.y;
        }

        loadingScene = false;
        sceneSetupRoutine = null;
    }

    private void CapturePlaybackCameraLens()
    {
        playbackCameraLensCaptured = replayCamera != null;
        if (!playbackCameraLensCaptured) return;

        // Camera motion is replayed, but lens effects recorded by buildings,
        // parries or other gameplay systems are intentionally not reproduced.
        playbackCameraOrthographic = replayCamera.orthographic;
        playbackCameraFieldOfView = replayCamera.fieldOfView;
        playbackCameraOrthographicSize = replayCamera.orthographicSize;
    }

    private void ApplyPlaybackCameraLens()
    {
        if (replayCamera == null || !playbackCameraLensCaptured) return;
        replayCamera.orthographic = playbackCameraOrthographic;
        replayCamera.fieldOfView = playbackCameraFieldOfView;
        replayCamera.orthographicSize = playbackCameraOrthographicSize;
    }

    private void CaptureFreeCameraPose()
    {
        if (replayCamera == null) replayCamera = FindGameplayCamera();
        if (replayCamera == null) return;

        freeCameraPosition = replayCamera.transform.position;
        freeCameraRotation = replayCamera.transform.rotation;
        Vector3 euler = freeCameraRotation.eulerAngles;
        freeCameraPitch = NormalizeAngle(euler.x);
        freeCameraYaw = euler.y;
    }

    private void RebuildPlaybackNodeMap()
    {
        playbackNodes.Clear();
        List<Transform> actors = CollectReplayNodes();
        for (int i = 0; i < actors.Count; i++)
            RegisterPlaybackNode(actors[i]);

        nextFrameNodes.Clear();
        nextMotionNodes.Clear();
        cachedPlaybackFrameA = null;
        cachedPlaybackFrameB = null;
        cachedPlaybackMotionFrameA = null;
        cachedPlaybackMotionFrameB = null;
        lastAppliedAnimationFrameA = null;
        lastAppliedAnimationFrameB = null;
    }

    private void RegisterReplayActorHierarchy(Transform root)
    {
        RegisterPlaybackNode(root);

        CharacterBody[] bodies = root.GetComponentsInChildren<CharacterBody>(true);
        for (int i = 0; i < bodies.Length; i++)
            if (bodies[i] != null) RegisterPlaybackNode(bodies[i].transform);

        Animator[] animators = root.GetComponentsInChildren<Animator>(true);
        for (int i = 0; i < animators.Length; i++)
            if (animators[i] != null) RegisterPlaybackNode(animators[i].transform);

        Rigidbody[] bodies3D = root.GetComponentsInChildren<Rigidbody>(true);
        for (int i = 0; i < bodies3D.Length; i++)
            if (bodies3D[i] != null) RegisterPlaybackNode(bodies3D[i].transform);

        MonoBehaviour[] behaviours = root.GetComponentsInChildren<MonoBehaviour>(true);
        for (int i = 0; i < behaviours.Length; i++)
        {
            MonoBehaviour behaviour = behaviours[i];
            if (behaviour == null || !IsReplayActorType(behaviour.GetType().Name)) continue;
            RegisterPlaybackNode(behaviour.transform);

            if (!IsCompositeReplayActorType(behaviour.GetType().Name)) continue;
            Transform composite = behaviour.transform;
            for (int childIndex = 0; childIndex < composite.childCount; childIndex++)
                RegisterPlaybackNode(composite.GetChild(childIndex));
        }
    }

    private void RegisterPlaybackNode(Transform actor)
    {
        if (actor == null || IsUiNode(actor) || IsStasisCrystalVisual(actor)) return;

        string id = StableObjectId(actor);
        if (playbackNodes.TryGetValue(id, out Transform registered) && registered == actor)
        {
            if (playback != null && playback.version >= 2)
                SetReplayAnimatorPlaybackCulling(actor.GetComponent<Animator>());
            if (playback != null) SetReplayRigidbodyInterpolation(actor);
            return;
        }

        playbackNodes[id] = actor;
        if (playback != null && playback.version >= 2)
            SetReplayAnimatorPlaybackCulling(actor.GetComponent<Animator>());
        if (playback != null) SetReplayRigidbodyInterpolation(actor);
    }

    private void PrepareStasisForPlayback()
    {
        if (playback == null)
        {
            suppressStasisForCurrentScene = false;
            return;
        }

        Scene activeScene = SceneManager.GetActiveScene();
        StasisSpawn[] spawns = FindObjectsByType<StasisSpawn>(FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        bool hasStasisSpawn = false;
        for (int i = 0; i < spawns.Length; i++)
        {
            if (spawns[i] == null || spawns[i].gameObject.scene.handle != activeScene.handle) continue;
            hasStasisSpawn = true;
            break;
        }

        bool crystalBroken = IsStasisBrokenAtPlaybackTime(activeScene.name);
        suppressStasisForCurrentScene = hasStasisSpawn && crystalBroken;
        for (int i = 0; i < spawns.Length; i++)
        {
            StasisSpawn spawn = spawns[i];
            if (spawn == null || spawn.gameObject.scene.handle != activeScene.handle) continue;
            spawn.PrepareForReplay(!crystalBroken);
        }
    }

    /// <summary>
    /// Resolves stasis for this scene visit, while keeping a completed crystal
    /// broken across later scene transitions. The explicit StasisState event is
    /// written at recording start and each scene entry; older replays fall back
    /// to their break events.
    /// </summary>
    private bool IsStasisBrokenAtPlaybackTime(string sceneName)
    {
        ReplayEvent[] events = playback != null ? playback.events : null;
        if (events == null || string.IsNullOrEmpty(sceneName)) return true;

        // A shattered crystal is a one-way state for the replay session. Do not
        // let a newly loaded scene's fresh StasisSpawn make it visible again.
        for (int i = 0; i < events.Length; i++)
        {
            ReplayEvent replayEvent = events[i];
            if (replayEvent == null) continue;
            if (replayEvent.time > playbackTime + 0.0001f) break;
            if (replayEvent.name == "StasisCrystalBroken" ||
                (replayEvent.name == "StasisState" && replayEvent.detail == "broken"))
                return true;
        }

        string sceneAtTime = playback.startScene;
        float visitStart = 0f;
        int visitStartIndex = -1;
        for (int i = 0; i < events.Length; i++)
        {
            ReplayEvent replayEvent = events[i];
            if (replayEvent == null || replayEvent.time > playbackTime + 0.0001f) break;
            if (replayEvent.name != "SceneLoaded") continue;

            sceneAtTime = !string.IsNullOrEmpty(replayEvent.detail)
                ? replayEvent.detail : replayEvent.scene;
            visitStart = replayEvent.time;
            visitStartIndex = i;
        }

        // During scene preparation the playback clock is held at the SceneLoaded
        // timestamp, which is exactly when this scene becomes the active one.
        if (sceneAtTime != sceneName) return true;

        float visitEnd = float.PositiveInfinity;
        for (int i = visitStartIndex + 1; i < events.Length; i++)
        {
            ReplayEvent replayEvent = events[i];
            if (replayEvent != null && replayEvent.name == "SceneLoaded")
            {
                visitEnd = replayEvent.time;
                break;
            }
        }

        ReplayEvent stateAtSceneStart = null;
        for (int i = visitStartIndex + 1; i < events.Length; i++)
        {
            ReplayEvent replayEvent = events[i];
            if (replayEvent == null) continue;
            if (replayEvent.time >= visitEnd) break;
            if (replayEvent.name == "StasisState" &&
                (string.IsNullOrEmpty(replayEvent.scene) || replayEvent.scene == sceneName))
            {
                stateAtSceneStart = replayEvent;
                break;
            }
        }

        bool broken = false;
        float stateTime = visitStart;
        if (stateAtSceneStart != null)
        {
            stateTime = stateAtSceneStart.time;
            broken = stateAtSceneStart.detail == "broken" || stateAtSceneStart.detail == "none" ||
                     stateAtSceneStart.value > 0.5f;
        }

        bool sawPastBreak = false;
        bool sawFutureBreak = false;
        for (int i = visitStartIndex + 1; i < events.Length; i++)
        {
            ReplayEvent replayEvent = events[i];
            if (replayEvent == null) continue;
            if (replayEvent.time >= visitEnd) break;
            if (replayEvent.name != "StasisCrystalBroken" ||
                (!string.IsNullOrEmpty(replayEvent.scene) && replayEvent.scene != sceneName) ||
                replayEvent.time < stateTime)
                continue;

            if (replayEvent.time <= playbackTime + 0.0001f) sawPastBreak = true;
            else sawFutureBreak = true;
        }

        if (sawPastBreak) return true;
        if (stateAtSceneStart != null) return broken;
        if (sawFutureBreak) return false;

        // Before the explicit state marker existed, a replay with no break event
        // represented a scene where stasis had already been completed.
        return true;
    }

    private void SetReplayAnimatorPlaybackCulling(Animator animator)
    {
        if (animator == null) return;
        if (!playbackAnimatorCullingModes.ContainsKey(animator))
            playbackAnimatorCullingModes.Add(animator, animator.cullingMode);
        animator.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
    }

    private void RestoreReplayAnimatorCulling()
    {
        foreach (KeyValuePair<Animator, AnimatorCullingMode> pair in playbackAnimatorCullingModes)
            if (pair.Key != null) pair.Key.cullingMode = pair.Value;
        playbackAnimatorCullingModes.Clear();
    }

    private void SetReplayRigidbodyInterpolation(Transform actor)
    {
        Rigidbody body = actor != null ? actor.GetComponent<Rigidbody>() : null;
        if (body == null) return;
        if (!playbackRigidbodyInterpolations.ContainsKey(body))
            playbackRigidbodyInterpolations.Add(body, body.interpolation);
        body.interpolation = RigidbodyInterpolation.None;
    }

    private void RestoreReplayRigidbodyInterpolations()
    {
        foreach (KeyValuePair<Rigidbody, RigidbodyInterpolation> pair in
                 playbackRigidbodyInterpolations)
            if (pair.Key != null) pair.Key.interpolation = pair.Value;
        playbackRigidbodyInterpolations.Clear();
    }

    private static Vector3 InterpolateReplayPosition(Vector3 from, Vector3 to,
        Vector3 fromVelocity, Vector3 toVelocity, float blend, float duration,
        bool hasRigidbodyVelocity)
    {
        blend = Mathf.Clamp01(blend);
        Vector3 chord = to - from;
        if (!hasRigidbodyVelocity || duration <= 0.0001f || chord.sqrMagnitude < 0.000001f)
            return Vector3.Lerp(from, to, blend);

        // Hermite interpolation follows the recorded endpoint velocities. This
        // retains jump/fall curvature and constant-speed platform travel without
        // the visible corners created by a coarse linear chord.
        float t2 = blend * blend;
        float t3 = t2 * blend;
        Vector3 tangentFrom = Vector3.ClampMagnitude(fromVelocity * duration,
            Mathf.Max(0.5f, chord.magnitude * 3f));
        Vector3 tangentTo = Vector3.ClampMagnitude(toVelocity * duration,
            Mathf.Max(0.5f, chord.magnitude * 3f));
        float h00 = 2f * t3 - 3f * t2 + 1f;
        float h10 = t3 - 2f * t2 + blend;
        float h01 = -2f * t3 + 3f * t2;
        float h11 = t3 - t2;
        return h00 * from + h10 * tangentFrom + h01 * to + h11 * tangentTo;
    }

    private void ApplyReplayNodeState(Transform target, ReplayNodeState from,
        ReplayNodeState to, float blend, float sampleDuration, bool applyAnimatorSnapshot)
    {
        if (target == null || from == null) return;
        if (to == null) to = from;

        blend = Mathf.Clamp01(blend);
        ReplayNodeState discrete = blend < 0.5f ? from : to;
        if (target.gameObject.activeSelf != discrete.active)
            target.gameObject.SetActive(discrete.active);

        CharacterBody character = target.GetComponent<CharacterBody>();
        Rigidbody body = target.GetComponent<Rigidbody>();
        if (character != null && body != null && discrete.hasCharacterBody &&
            discrete.hasCharacterDetails && character.IsCrouched != discrete.characterCrouched)
            character.SetCrouched(discrete.characterCrouched, true);

        Vector3 position = InterpolateReplayPosition(from.position, to.position,
            from.velocity, to.velocity, blend, sampleDuration,
            from.hasRigidbody && to.hasRigidbody && !from.rigidbodyKinematic &&
            !to.rigidbodyKinematic);
        Quaternion rotation = Quaternion.Slerp(from.rotation, to.rotation, blend);
        target.SetPositionAndRotation(position, rotation);
        target.localScale = Vector3.Lerp(from.scale, to.scale, blend);

        if (body != null && discrete.hasRigidbody)
        {
            if (body.isKinematic != discrete.rigidbodyKinematic)
                body.isKinematic = discrete.rigidbodyKinematic;
            body.position = position;
            body.rotation = rotation;
            if (!body.isKinematic)
            {
                body.linearVelocity = Vector3.Lerp(from.velocity, to.velocity, blend);
                if (discrete.hasRigidbodyAngularVelocity)
                    body.angularVelocity = Vector3.Lerp(from.angularVelocity, to.angularVelocity, blend);
            }
        }

        if (character != null && discrete.hasCharacterBody)
        {
            character.FacingDirection = discrete.facingDirection;
            character.ApplyFacing();
            character.frozen = suppressStasisForCurrentScene ? false : discrete.characterFrozen;
            character.scriptedMove = discrete.characterScriptedMove;
            if (discrete.hasCharacterDetails)
            {
                character.axisInput = Mathf.Lerp(from.characterAxisInput, to.characterAxisInput, blend);
                character.jumpHeld = discrete.characterJumpHeld;
                character.crouchHeld = discrete.characterCrouchHeld;
                character.runHeld = discrete.characterRunHeld;
                character.jumpQueued = discrete.characterJumpQueued;
                character.dashQueued = discrete.characterDashQueued;
                character.interactHeld = discrete.characterInteractHeld;
                character.interactPressed = discrete.characterInteractPressed;
                character.crouchNeedsRelease = discrete.characterCrouchNeedsRelease;
                character.tongueFrozen = discrete.characterTongueFrozen;
                character.groundedNow = discrete.characterGrounded;
                character.dialogueControl = discrete.characterDialogueControl;
                character.dialogueAxis = Mathf.Lerp(from.characterDialogueAxis,
                    to.characterDialogueAxis, blend);
                character.scriptedMoveDirection = Vector3.Lerp(
                    from.characterScriptedMoveDirection, to.characterScriptedMoveDirection, blend);
                character.scriptedMoveSpeed = Mathf.Lerp(from.characterScriptedMoveSpeed,
                    to.characterScriptedMoveSpeed, blend);
                character.coyoteCounter = Mathf.Lerp(from.characterCoyoteCounter,
                    to.characterCoyoteCounter, blend);
                character.jumpHoldTimer = Mathf.Lerp(from.characterJumpHoldTimer,
                    to.characterJumpHoldTimer, blend);
                character.jumpBufferTimer = Mathf.Lerp(from.characterJumpBufferTimer,
                    to.characterJumpBufferTimer, blend);
                character.dashTimer = Mathf.Lerp(from.characterDashTimer,
                    to.characterDashTimer, blend);
                character.dashCooldownTimer = Mathf.Lerp(from.characterDashCooldownTimer,
                    to.characterDashCooldownTimer, blend);
                character.dashing = discrete.characterDashing;
                character.attackMoveLock = Mathf.Lerp(from.characterAttackMoveLock,
                    to.characterAttackMoveLock, blend);
                character.attackFacingLock = Mathf.Lerp(from.characterAttackFacingLock,
                    to.characterAttackFacingLock, blend);
            }
        }

        MobHealth mobHealth = target.GetComponent<MobHealth>();
        if (mobHealth != null && discrete.hasMobHealth && mobHealth.Hp != discrete.mobHp)
            mobHealth.RestoreHp(discrete.mobHp);

        BossHealth bossHealth = target.GetComponent<BossHealth>();
        if (bossHealth != null && discrete.hasBossHealth &&
            (bossHealth.BluHp != discrete.bossBluHp ||
             bossHealth.RoseHp != discrete.bossRoseHp ||
             bossHealth.FightStarted != discrete.bossFightStarted ||
             bossHealth.Defeated != discrete.bossDefeated))
            bossHealth.ApplyReplaySnapshot(discrete.bossBluHp, discrete.bossRoseHp,
                discrete.bossFightStarted, discrete.bossDefeated);

        if (applyAnimatorSnapshot)
        {
            Animator animator = target.GetComponent<Animator>();
            if (animator != null)
                ApplyAnimator(animator, discrete);
        }
    }

    private void ApplyInitialActorState()
    {
        if (playback == null) return;

        MergeController merge = MergeController.Instance;
        if (merge != null && merge.IsMerged != playback.merged)
            merge.RestoreMergedState(playback.merged);

        PlayerHealth playerHealth = PlayerHealth.Instance;
        if (playerHealth != null && playback.hasPlayerState)
            playerHealth.RestoreState(playback.bluHp, playback.roseHp);

        ReplayNodeState[] actors = playback.initialActors;
        if (actors == null) return;
        for (int i = 0; i < actors.Length; i++)
        {
            ReplayNodeState state = actors[i];
            if (state == null || string.IsNullOrEmpty(state.id) ||
                !playbackNodes.TryGetValue(state.id, out Transform target) || target == null)
                continue;

            ApplyReplayNodeState(target, state, state, 0f, 0f, true);
        }
    }

    private void DisableFollowCameras()
    {
        if (playbackFollowCameras != null) return;
        playbackFollowCameras = FindObjectsByType<FollowCamera>(FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        playbackFollowCameraStates = new bool[playbackFollowCameras.Length];
        for (int i = 0; i < playbackFollowCameras.Length; i++)
        {
            FollowCamera follow = playbackFollowCameras[i];
            if (follow == null) continue;
            playbackFollowCameraStates[i] = follow.enabled;
            follow.enabled = false;
        }
    }

    private void RestoreFollowCameras()
    {
        if (playbackFollowCameras == null || playbackFollowCameraStates == null) return;
        for (int i = 0; i < playbackFollowCameras.Length &&
             i < playbackFollowCameraStates.Length; i++)
        {
            if (playbackFollowCameras[i] != null)
                playbackFollowCameras[i].enabled = playbackFollowCameraStates[i];
        }
        playbackFollowCameras = null;
        playbackFollowCameraStates = null;
    }

    private void UpdatePlayback()
    {
        HandlePlaybackKeys();
        if (playback == null) return;

        if (loadingScene)
        {
            SetPlaybackLock();
            return;
        }

        ReplayFrame frameAtTime = FrameAt(playbackTime);
        if (frameAtTime != null && frameAtTime.scene != SceneManager.GetActiveScene().name)
        {
            BeginSceneTransition(frameAtTime.scene);
            return;
        }

        if (IsCommandPlaybackActive)
        {
            UpdateCommandPlayback();
            return;
        }

        bool rewinding = KeyHeld(KeyCode.R);
        if (rewinding)
            playbackTime -= Time.unscaledDeltaTime * 3f;
        else if (!playbackPaused)
            playbackTime += Time.unscaledDeltaTime;

        playbackTime = Mathf.Clamp(playbackTime, 0f, ReplayDuration);
        if (!rewinding && playbackTime >= ReplayDuration) playbackPaused = true;

        ReplayFrame frame = FrameAt(playbackTime);
        if (frame != null && frame.scene != SceneManager.GetActiveScene().name)
        {
            BeginSceneTransition(frame.scene);
            return;
        }

        ProcessRecordedStasisBreaks();
        HandlePhotoCamera(Time.unscaledDeltaTime);
        SetPlaybackLock();
    }

    private void UpdateCommandPlayback()
    {
        playbackPressedKeys.Clear();
        playbackReleasedKeys.Clear();
        playbackAnyKeyPressed = false;

        if (!playbackPaused)
            playbackTime = Mathf.Min(ReplayDuration, playbackTime + Time.deltaTime);

        ProcessCommandInputs();
        if (ProcessRecordedEvents())
        {
            SetPlaybackLock();
            return;
        }

        HandlePhotoCamera(Time.unscaledDeltaTime);

        if (!playbackPaused && playbackTime >= ReplayDuration)
        {
            playbackPaused = true;
            Time.timeScale = 0f;
        }

        SetPlaybackLock();
    }

    private void ProcessCommandInputs()
    {
        ReplayInputCommand[] commands = playback != null ? playback.inputs : null;
        if (commands == null) return;

        while (playbackInputIndex < commands.Length &&
               commands[playbackInputIndex] != null &&
               commands[playbackInputIndex].time <= playbackTime + 0.0001f)
        {
            ReplayInputCommand command = commands[playbackInputIndex++];
            int key = command.keyCode;
            switch ((ReplayInputCommandType)command.type)
            {
                case ReplayInputCommandType.KeyDown:
                    playbackHeldKeys.Add(key);
                    playbackPressedKeys.Add(key);
                    break;
                case ReplayInputCommandType.KeyUp:
                    playbackHeldKeys.Remove(key);
                    playbackReleasedKeys.Add(key);
                    break;
                case ReplayInputCommandType.KeyState:
                    if (command.held) playbackHeldKeys.Add(key);
                    else playbackHeldKeys.Remove(key);
                    break;
                case ReplayInputCommandType.MousePosition:
                    playbackMousePosition = new Vector2(
                        command.mousePosition.x * Screen.width,
                        command.mousePosition.y * Screen.height);
                    hasPlaybackMousePosition = true;
                    break;
                case ReplayInputCommandType.AnyKeyDown:
                    playbackAnyKeyPressed = true;
                    break;
            }
        }
    }

    private bool ProcessRecordedEvents()
    {
        ReplayEvent[] events = playback != null ? playback.events : null;
        if (events == null) return false;

        while (playbackEventIndex < events.Length)
        {
            ReplayEvent replayEvent = events[playbackEventIndex];
            if (replayEvent == null)
            {
                playbackEventIndex++;
                continue;
            }
            if (replayEvent.time > playbackTime + 0.0001f) break;
            playbackEventIndex++;

            if (replayEvent.name == "StasisCrystalBroken")
            {
                ApplyRecordedStasisBreak(replayEvent);
                continue;
            }

            if (replayEvent.name == "ActorAction")
            {
                ApplyRecordedActorAction(replayEvent);
                continue;
            }

            if (replayEvent.name != "SceneLoaded" || string.IsNullOrEmpty(replayEvent.detail) ||
                replayEvent.detail == SceneManager.GetActiveScene().name || replayEvent.detail == "Menu")
                continue;

            BeginSceneTransition(replayEvent.detail);
            return true;
        }
        return false;
    }

    private void ProcessRecordedStasisBreaks()
    {
        ReplayEvent[] events = playback != null ? playback.events : null;
        if (events == null) return;

        while (playbackEventIndex < events.Length)
        {
            ReplayEvent replayEvent = events[playbackEventIndex];
            if (replayEvent == null)
            {
                playbackEventIndex++;
                continue;
            }
            if (replayEvent.time > playbackTime + 0.0001f) break;
            playbackEventIndex++;
            if (replayEvent.name == "StasisCrystalBroken")
                ApplyRecordedStasisBreak(replayEvent);
        }
    }

    private void ApplyRecordedStasisBreak(ReplayEvent replayEvent)
    {
        if (replayEvent == null || (!string.IsNullOrEmpty(replayEvent.scene) &&
            replayEvent.scene != SceneManager.GetActiveScene().name)) return;

        StasisSpawn[] spawns = FindObjectsByType<StasisSpawn>(FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        Scene activeScene = SceneManager.GetActiveScene();
        for (int i = 0; i < spawns.Length; i++)
        {
            StasisSpawn spawn = spawns[i];
            if (spawn == null || spawn.gameObject.scene.handle != activeScene.handle) continue;
            spawn.BreakForReplay();
        }
    }

    private void ApplyRecordedActorAction(ReplayEvent replayEvent)
    {
        if (replayEvent == null || string.IsNullOrEmpty(replayEvent.actorId) ||
            !playbackNodes.TryGetValue(replayEvent.actorId, out Transform actor) || actor == null)
            return;

        CrystalFrog frog = actor.GetComponent<CrystalFrog>();
        if (frog != null && frog.ApplyReplayAction(replayEvent)) return;
        CrystalRoller roller = actor.GetComponent<CrystalRoller>();
        if (roller != null && roller.ApplyReplayAction(replayEvent)) return;
        BossController boss = actor.GetComponent<BossController>();
        if (boss != null && boss.ApplyReplayAction(replayEvent)) return;

        Animator[] animators = actor.GetComponentsInChildren<Animator>(true);
        if (animators == null || animators.Length == 0) return;

        if (replayEvent.action == "AnimationState" && !string.IsNullOrEmpty(replayEvent.detail))
        {
            int stateHash = Animator.StringToHash(replayEvent.detail);
            for (int i = 0; i < animators.Length; i++)
            {
                Animator animator = animators[i];
                if (animator == null || !animator.enabled || animator.layerCount == 0 ||
                    !animator.HasState(0, stateHash)) continue;
                animator.Play(replayEvent.detail, 0, 0f);
            }
        }
        else if (replayEvent.action == "AnimationTrigger" && !string.IsNullOrEmpty(replayEvent.detail))
        {
            for (int i = 0; i < animators.Length; i++)
            {
                Animator animator = animators[i];
                if (animator == null || !animator.enabled) continue;
                AnimatorControllerParameter[] parameters = animator.parameters;
                for (int p = 0; p < parameters.Length; p++)
                {
                    AnimatorControllerParameter parameter = parameters[p];
                    if (parameter.type == AnimatorControllerParameterType.Trigger &&
                        parameter.name == replayEvent.detail)
                    {
                        animator.SetTrigger(parameter.nameHash);
                        break;
                    }
                }
            }
        }
        else if (replayEvent.action == "AnimationBool" && !string.IsNullOrEmpty(replayEvent.detail))
        {
            for (int i = 0; i < animators.Length; i++)
            {
                Animator animator = animators[i];
                if (animator == null || !animator.enabled) continue;
                AnimatorControllerParameter[] parameters = animator.parameters;
                for (int p = 0; p < parameters.Length; p++)
                {
                    AnimatorControllerParameter parameter = parameters[p];
                    if (parameter.type == AnimatorControllerParameterType.Bool &&
                        parameter.name == replayEvent.detail)
                    {
                        animator.SetBool(parameter.nameHash, replayEvent.value > 0.5f);
                        break;
                    }
                }
            }
        }
    }

    private void HandlePlaybackKeys()
    {
        if (KeyPressed(KeyCode.Escape))
        {
            ExitPlayback();
            return;
        }

        if (KeyPressed(KeyCode.P))
        {
            playbackPaused = !playbackPaused;
            if (playback != null && playback.version >= 2)
                Time.timeScale = playbackPaused ? 0f : 1f;
        }
        if (KeyPressed(KeyCode.V)) ToggleFirstPerson();
        if (KeyPressed(KeyCode.T))
        {
            firstPerson = false;
            freeCameraOverride = false;
            if (playback != null && playback.version >= 2) DisableFollowCameras();
        }
        if (KeyPressed(KeyCode.C))
        {
            photoUiVisible = !photoUiVisible;
            if (playbackOverlay != null) playbackOverlay.SetActive(photoUiVisible);
        }
        if (KeyPressed(KeyCode.F12)) TakeScreenshot();
    }

    private void SetReplayPresentationMode(bool active)
    {
        ScreenEffects.SetReplaySuppressed(active);
        DamageFlash.SetReplaySuppressed(active);
        if (active)
        {
            ParryWorldDimmer.Restore();
            BuildingArea.PrepareReplayScene();
            MobActivity.SetReplayMode(true);
            VisibilityCulling.SetReplayMode(true);
        }
        else
        {
            BuildingDarkness.ForceRestore();
            MobActivity.SetReplayMode(false);
            VisibilityCulling.SetReplayMode(false);
        }
    }

    private void SetPlaybackLock()
    {
        HudPresence.SetReplayHidden(true);

        if (playback != null && playback.version >= 2)
        {
            GameFlow.PhotoMode = false;
            GameFlow.Paused = playbackPaused || loadingScene;
            if ((playbackPaused || loadingScene) && !Mathf.Approximately(Time.timeScale, 0f))
                Time.timeScale = 0f;
            return;
        }

        GameFlow.InputBlocked = true;
        GameFlow.PhotoMode = true;
        GameFlow.Paused = false;
        if (!Mathf.Approximately(Time.timeScale, 0f)) Time.timeScale = 0f;
    }

    private void BeginSceneTransition(string sceneName)
    {
        if (loadingScene || playback == null) return;
        loadingScene = true;
        RestoreFollowCameras();
        RestoreReplayAnimatorCulling();
        RestoreReplayRigidbodyInterpolations();
        playbackCameraLensCaptured = false;
        firstPerson = false;
        freeCameraOverride = false;
        if (playback.version >= 2)
        {
            Time.timeScale = 0f;
            GameFlow.PhotoMode = false;
            GameFlow.Paused = true;
        }
        if (sceneLoadRoutine != null) StopCoroutine(sceneLoadRoutine);
        sceneLoadRoutine = StartCoroutine(LoadPlaybackTransition(sceneName));
    }

    private IEnumerator LoadPlaybackTransition(string sceneName)
    {
        SceneFade.FadeToBlack(0.28f);
        yield return new WaitForSecondsRealtime(0.30f);
        if (playback == null) yield break;
        SceneManager.LoadScene(sceneName);
        sceneLoadRoutine = null;
    }

    private void ApplyPlaybackAt(float time)
    {
        if (playback == null) return;
        if (playback.frames == null || playback.frames.Length == 0)
        {
            ApplyPlaybackMotionAt(time);
            return;
        }
        FindFrameBracket(time, out ReplayFrame a, out ReplayFrame b, out float blend);
        if (a == null) return;
        if (a.scene != SceneManager.GetActiveScene().name) return;
        if (b == null || b.scene != a.scene) { b = a; blend = 0f; }
        ReplayFrame globalState = blend < 0.5f ? a : b;
        MergeController merge = MergeController.Instance;
        if (merge != null && merge.IsMerged != globalState.merged)
            merge.RestoreMergedState(globalState.merged);

        PlayerHealth playerHealth = PlayerHealth.Instance;
        if (playerHealth != null &&
            (playerHealth.BluHp != globalState.bluHp || playerHealth.RoseHp != globalState.roseHp))
            playerHealth.RestoreState(globalState.bluHp, globalState.roseHp);

        ApplyRecordedCamera(a, b, blend);

        bool framePairChanged = a != cachedPlaybackFrameA || b != cachedPlaybackFrameB;
        if (framePairChanged)
        {
            nextFrameNodes.Clear();
            if (b.nodes != null)
                for (int i = 0; i < b.nodes.Length; i++)
                    if (b.nodes[i] != null && !string.IsNullOrEmpty(b.nodes[i].id))
                        nextFrameNodes[b.nodes[i].id] = b.nodes[i];
            cachedPlaybackFrameA = a;
            cachedPlaybackFrameB = b;
        }

        bool applyAnimatorSnapshot = a != lastAppliedAnimationFrameA ||
                                     b != lastAppliedAnimationFrameB;
        if (applyAnimatorSnapshot)
        {
            lastAppliedAnimationFrameA = a;
            lastAppliedAnimationFrameB = b;
        }

        ReplayNodeState[] currentNodes = a.nodes;
        if (currentNodes != null)
        {
            float sampleDuration = b != null ? Mathf.Max(0f, b.time - a.time) : 0f;
            for (int i = 0; i < currentNodes.Length; i++)
            {
                ReplayNodeState from = currentNodes[i];
                if (from == null || string.IsNullOrEmpty(from.id) ||
                    !playbackNodes.TryGetValue(from.id, out Transform target) || target == null)
                    continue;

                nextFrameNodes.TryGetValue(from.id, out ReplayNodeState to);
                ApplyReplayNodeState(target, from, to, blend, sampleDuration,
                    applyAnimatorSnapshot);
            }
        }

        ApplyPlaybackMotionAt(time);
    }

    private void ApplyPlaybackMotionAt(float time)
    {
        if (playback == null || playback.version < 3) return;
        ReplayMotionFrame[] frames = playback.motionFrames;
        if (frames == null || frames.Length == 0) return;

        FindMotionFrameBracket(time, out ReplayMotionFrame a, out ReplayMotionFrame b,
            out float blend);
        if (a == null || a.scene != SceneManager.GetActiveScene().name) return;
        if (b == null || b.scene != a.scene) { b = a; blend = 0f; }

        bool framePairChanged = a != cachedPlaybackMotionFrameA ||
                                b != cachedPlaybackMotionFrameB;
        if (framePairChanged)
        {
            nextMotionNodes.Clear();
            if (b.nodes != null)
            {
                for (int i = 0; i < b.nodes.Length; i++)
                {
                    ReplayMotionNode state = b.nodes[i];
                    if (state != null && !string.IsNullOrEmpty(state.id))
                        nextMotionNodes[state.id] = state;
                }
            }
            cachedPlaybackMotionFrameA = a;
            cachedPlaybackMotionFrameB = b;
        }

        float sampleDuration = Mathf.Max(0f, b.time - a.time);
        ReplayMotionNode[] currentNodes = a.nodes;
        if (currentNodes != null)
        {
            for (int i = 0; i < currentNodes.Length; i++)
            {
                ReplayMotionNode from = currentNodes[i];
                if (from == null || string.IsNullOrEmpty(from.id) ||
                    !playbackNodes.TryGetValue(from.id, out Transform target) || target == null)
                    continue;

                nextMotionNodes.TryGetValue(from.id, out ReplayMotionNode to);
                if (to == null) to = from;
                ReplayMotionNode discrete = blend < 0.5f ? from : to;
                if (target.gameObject.activeSelf != discrete.active)
                    target.gameObject.SetActive(discrete.active);

                Vector3 position = InterpolateReplayPosition(from.position, to.position,
                    from.velocity, to.velocity, blend, sampleDuration,
                    from.hasRigidbody && to.hasRigidbody && !from.rigidbodyKinematic &&
                    !to.rigidbodyKinematic);
                Quaternion rotation = Quaternion.Slerp(from.rotation, to.rotation, blend);
                target.SetPositionAndRotation(position, rotation);
                target.localScale = Vector3.Lerp(from.scale, to.scale, blend);

                Rigidbody body = target.GetComponent<Rigidbody>();
                if (body != null && discrete.hasRigidbody)
                {
                    if (body.isKinematic != discrete.rigidbodyKinematic)
                        body.isKinematic = discrete.rigidbodyKinematic;
                    body.position = position;
                    body.rotation = rotation;
                    if (!body.isKinematic)
                    {
                        body.linearVelocity = Vector3.Lerp(from.velocity, to.velocity, blend);
                        body.angularVelocity = Vector3.Lerp(from.angularVelocity,
                            to.angularVelocity, blend);
                    }
                }
            }
        }

        if (!firstPerson && !freeCameraOverride && a.hasCamera)
        {
            if (replayCamera == null) replayCamera = FindGameplayCamera();
            if (replayCamera != null)
            {
                ReplayMotionFrame cameraTo = b.hasCamera ? b : a;
                Vector3 position = Vector3.Lerp(a.cameraPosition, cameraTo.cameraPosition, blend);
                Quaternion rotation = Quaternion.Slerp(a.cameraRotation,
                    cameraTo.cameraRotation, blend);
                replayCamera.transform.SetPositionAndRotation(position, rotation);
                ApplyPlaybackCameraLens();
                freeCameraPosition = position;
                freeCameraRotation = rotation;
                freeCameraYaw = rotation.eulerAngles.y;
                freeCameraPitch = NormalizeAngle(rotation.eulerAngles.x);
            }
        }
    }

    private void FindMotionFrameBracket(float time, out ReplayMotionFrame before,
        out ReplayMotionFrame after, out float blend)
    {
        before = null;
        after = null;
        blend = 0f;
        ReplayMotionFrame[] frames = playback != null ? playback.motionFrames : null;
        if (frames == null || frames.Length == 0) return;

        int low = 0;
        int high = frames.Length - 1;
        while (low <= high)
        {
            int mid = low + (high - low) / 2;
            if (frames[mid].time <= time) low = mid + 1;
            else high = mid - 1;
        }

        int beforeIndex = Mathf.Clamp(high, 0, frames.Length - 1);
        int afterIndex = Mathf.Clamp(beforeIndex + 1, 0, frames.Length - 1);
        before = frames[beforeIndex];
        after = frames[afterIndex];
        if (afterIndex == beforeIndex || after.time <= before.time || after.scene != before.scene)
            return;
        blend = Mathf.Clamp01((time - before.time) / (after.time - before.time));
    }

    private void ApplyRecordedCamera(ReplayFrame from, ReplayFrame to, float blend)
    {
        if (firstPerson || freeCameraOverride) return;
        if (replayCamera == null) replayCamera = FindGameplayCamera();
        if (replayCamera == null) return;

        ReplayFrame cameraFrom = from != null && from.hasCamera ? from
            : to != null && to.hasCamera ? to : null;
        if (cameraFrom == null) return;
        ReplayFrame cameraTo = to != null && to.hasCamera ? to : cameraFrom;

        Vector3 position = Vector3.Lerp(cameraFrom.cameraPosition, cameraTo.cameraPosition, blend);
        Quaternion rotation = Quaternion.Slerp(cameraFrom.cameraRotation, cameraTo.cameraRotation, blend);
        replayCamera.transform.SetPositionAndRotation(position, rotation);
        if (playback != null && playback.version < 2)
        {
            replayCamera.orthographic = blend < 0.5f
                ? cameraFrom.cameraOrthographic : cameraTo.cameraOrthographic;
            replayCamera.fieldOfView = Mathf.Lerp(cameraFrom.cameraFieldOfView,
                cameraTo.cameraFieldOfView, blend);
            replayCamera.orthographicSize = Mathf.Lerp(cameraFrom.cameraOrthographicSize,
                cameraTo.cameraOrthographicSize, blend);
        }
        else
        {
            ApplyPlaybackCameraLens();
        }

        freeCameraPosition = position;
        freeCameraRotation = rotation;
        freeCameraYaw = rotation.eulerAngles.y;
        freeCameraPitch = NormalizeAngle(rotation.eulerAngles.x);
    }

    private static void ApplyAnimator(Animator animator, ReplayNodeState state)
    {
        if (animator == null || !state.hasAnimator) return;
        animator.enabled = state.animatorEnabled;
        if (!animator.enabled) return;

        ReplayAnimatorParameter[] parameters = state.animatorParameters;
        if (parameters != null)
        {
            for (int i = 0; i < parameters.Length; i++)
            {
                ReplayAnimatorParameter parameter = parameters[i];
                if (parameter == null) continue;
                switch ((AnimatorControllerParameterType)parameter.type)
                {
                    case AnimatorControllerParameterType.Float:
                        animator.SetFloat(parameter.hash, parameter.floatValue);
                        break;
                    case AnimatorControllerParameterType.Int:
                        animator.SetInteger(parameter.hash, parameter.intValue);
                        break;
                    case AnimatorControllerParameterType.Bool:
                        animator.SetBool(parameter.hash, parameter.boolValue);
                        break;
                }
            }
        }

        if (state.animatorStateHashes != null)
        {
            int layers = Mathf.Min(animator.layerCount, state.animatorStateHashes.Length);
            for (int layer = 0; layer < layers; layer++)
            {
                int hash = state.animatorStateHashes[layer];
                if (hash == 0) continue;
                float normalized = state.animatorNormalizedTimes != null &&
                                   layer < state.animatorNormalizedTimes.Length
                    ? state.animatorNormalizedTimes[layer] : 0f;
                animator.Play(hash, layer, normalized);
            }
            animator.Update(0f);
        }
    }

    private void FindFrameBracket(float time, out ReplayFrame before, out ReplayFrame after,
        out float blend)
    {
        before = null;
        after = null;
        blend = 0f;
        ReplayFrame[] frames = playback != null ? playback.frames : null;
        if (frames == null || frames.Length == 0) return;

        int low = 0;
        int high = frames.Length - 1;
        while (low <= high)
        {
            int mid = low + (high - low) / 2;
            if (frames[mid].time <= time) low = mid + 1;
            else high = mid - 1;
        }

        int beforeIndex = Mathf.Clamp(high, 0, frames.Length - 1);
        int afterIndex = Mathf.Clamp(beforeIndex + 1, 0, frames.Length - 1);
        before = frames[beforeIndex];
        after = frames[afterIndex];
        if (afterIndex == beforeIndex || after.time <= before.time || after.scene != before.scene) return;
        blend = Mathf.Clamp01((time - before.time) / (after.time - before.time));
    }

    private ReplayFrame FrameAt(float time)
    {
        FindFrameBracket(time, out ReplayFrame before, out _, out _);
        return before;
    }

    private float ReplayDuration
    {
        get
        {
            if (playback == null) return 0f;
            if (playback.version < 2)
                return playback.frames != null && playback.frames.Length > 0
                    ? Mathf.Max(playback.duration, playback.frames[playback.frames.Length - 1].time)
                    : 0f;

            float duration = Mathf.Max(0f, playback.duration);
            if (playback.inputs != null && playback.inputs.Length > 0)
            {
                ReplayInputCommand last = playback.inputs[playback.inputs.Length - 1];
                if (last != null) duration = Mathf.Max(duration, last.time);
            }
            if (playback.events != null && playback.events.Length > 0)
            {
                ReplayEvent last = playback.events[playback.events.Length - 1];
                if (last != null) duration = Mathf.Max(duration, last.time);
            }
            if (playback.frames != null && playback.frames.Length > 0)
            {
                ReplayFrame last = playback.frames[playback.frames.Length - 1];
                if (last != null) duration = Mathf.Max(duration, last.time);
            }
            if (playback.version >= 3 && playback.motionFrames != null &&
                playback.motionFrames.Length > 0)
            {
                ReplayMotionFrame last = playback.motionFrames[playback.motionFrames.Length - 1];
                if (last != null) duration = Mathf.Max(duration, last.time);
            }
            return duration;
        }
    }

    private void HandlePhotoCamera(float dt)
    {
        if (replayCamera == null) replayCamera = FindGameplayCamera();
        if (replayCamera == null || firstPerson) return;

        Transform cameraTransform = replayCamera.transform;
        bool rotating = MouseHeld(1);
        Vector3 move = Vector3.zero;
        if (KeyHeld(KeyCode.W) || KeyHeld(KeyCode.UpArrow)) move += cameraTransform.forward;
        if (KeyHeld(KeyCode.S) || KeyHeld(KeyCode.DownArrow)) move -= cameraTransform.forward;
        if (KeyHeld(KeyCode.D) || KeyHeld(KeyCode.RightArrow)) move += cameraTransform.right;
        if (KeyHeld(KeyCode.A) || KeyHeld(KeyCode.LeftArrow)) move -= cameraTransform.right;
        if (KeyHeld(KeyCode.E)) move += Vector3.up;
        if (KeyHeld(KeyCode.Q)) move -= Vector3.up;
        float scroll = ReadScroll();

        if (rotating || move.sqrMagnitude > 0.0001f || Mathf.Abs(scroll) > 0.01f)
        {
            if (!freeCameraOverride && IsCommandPlaybackActive)
                DisableFollowCameras();
            freeCameraOverride = true;
        }

        if (rotating)
        {
            Vector2 mouseDelta = ReadMouseDelta();
            freeCameraYaw += mouseDelta.x * 0.12f;
            freeCameraPitch = Mathf.Clamp(freeCameraPitch - mouseDelta.y * 0.12f, -89f, 89f);
            cameraTransform.rotation = Quaternion.Euler(freeCameraPitch, freeCameraYaw, 0f);
            freeCameraRotation = cameraTransform.rotation;
        }

        if (move.sqrMagnitude > 0.0001f)
        {
            float speed = KeyHeld(KeyCode.LeftShift) || KeyHeld(KeyCode.RightShift) ? 30f : 11f;
            cameraTransform.position += move.normalized * speed * Mathf.Min(dt, 0.1f);
            freeCameraPosition = cameraTransform.position;
        }

        if (Mathf.Abs(scroll) > 0.01f)
        {
            if (replayCamera.orthographic)
                replayCamera.orthographicSize = Mathf.Clamp(replayCamera.orthographicSize - scroll * 0.6f, 0.5f, 60f);
            else
                replayCamera.fieldOfView = Mathf.Clamp(replayCamera.fieldOfView - scroll * 2.5f, 10f, 100f);
        }
    }

    private void ToggleFirstPerson()
    {
        if (replayCamera == null) replayCamera = FindGameplayCamera();
        if (replayCamera == null) return;

        if (!firstPerson)
        {
            if (IsCommandPlaybackActive) DisableFollowCameras();
            freeCameraPosition = replayCamera.transform.position;
            freeCameraRotation = replayCamera.transform.rotation;
            firstPersonYawOffset = 0f;
            firstPersonPitch = 0f;
            firstPerson = true;
        }
        else
        {
            firstPerson = false;
            if (IsCommandPlaybackActive) DisableFollowCameras();
            replayCamera.transform.SetPositionAndRotation(freeCameraPosition, freeCameraRotation);
            freeCameraYaw = freeCameraRotation.eulerAngles.y;
            freeCameraPitch = NormalizeAngle(freeCameraRotation.eulerAngles.x);
        }
    }

    private void UpdateFirstPersonCamera()
    {
        if (replayCamera == null) return;
        CharacterBody player = FindVisiblePlayerBody();
        if (player == null) return;

        if (MouseHeld(1))
        {
            Vector2 delta = ReadMouseDelta();
            firstPersonYawOffset += delta.x * 0.12f;
            firstPersonPitch = Mathf.Clamp(firstPersonPitch - delta.y * 0.12f, -65f, 65f);
        }

        float facing = Mathf.Abs(player.FacingDirection) > 0.01f ? player.FacingDirection : 1f;
        float baseYaw = facing >= 0f ? 90f : -90f;
        Vector3 eye = player.Position + Vector3.up * 0.9f;
        if (player.ActiveCollider != null)
            eye.y = player.ActiveCollider.bounds.center.y + 0.2f;

        replayCamera.transform.SetPositionAndRotation(eye,
            Quaternion.Euler(firstPersonPitch, baseYaw + firstPersonYawOffset, 0f));
    }

    private static CharacterBody FindVisiblePlayerBody()
    {
        MergeController merge = MergeController.Instance;
        if (merge != null)
        {
            if (merge.Love != null && merge.Love.gameObject.activeInHierarchy) return merge.Love;
            if (merge.Blu != null && merge.Blu.gameObject.activeInHierarchy) return merge.Blu;
            if (merge.Rose != null && merge.Rose.gameObject.activeInHierarchy) return merge.Rose;
        }

        CharacterBody[] bodies = FindObjectsByType<CharacterBody>(FindObjectsInactive.Exclude,
            FindObjectsSortMode.None);
        for (int i = 0; i < bodies.Length; i++)
        {
            if (bodies[i] == null || !bodies[i].gameObject.activeInHierarchy) continue;
            if (bodies[i].GetComponentInParent<PlayerHealth>() != null) return bodies[i];
        }
        return null;
    }

    private void UpdatePlaybackOverlay()
    {
        if (playbackOverlay == null || !playbackOverlay.activeInHierarchy) return;
        if (playbackTitle != null)
            playbackTitle.text = (playback != null ? playback.title : "Replay") +
                (playbackPaused ? "  [Пауза]" : "") + (KeyHeld(KeyCode.R) ? "  [Назад]" : "");
        if (playbackHints != null)
        {
            if (IsCommandPlaybackActive)
                playbackHints.text = firstPerson
                    ? "P — пауза   C — скрыть интерфейс   V — свободная камера   T — сброс   F12 — снимок   Esc — выход"
                    : "P — пауза   C — скрыть интерфейс   V — вид от первого лица   WASD/стрелки — движение   Q/E — высота   Shift — быстрее   ПКМ — поворот   колесо — зум   T — сброс   F12 — снимок   Esc — выход";
            else
                playbackHints.text = firstPerson
                    ? "P — пауза   R — назад   C — скрыть интерфейс   V — свободная камера   T — сброс камеры   F12 — снимок   Esc — выход"
                    : "P — пауза   R (удерживать) — назад   C — скрыть интерфейс   V — вид от первого лица   WASD/стрелки — движение   Q/E — высота   Shift — быстрее   ПКМ — поворот   колесо — зум   T — сброс   Esc — выход";
        }
        if (playbackTimeLabel != null)
            playbackTimeLabel.text = FormatTime(playbackTime) + " / " + FormatTime(ReplayDuration);
        if (seekSlider != null && !updatingSeekSlider)
        {
            updatingSeekSlider = true;
            float normalized = ReplayDuration > 0f ? playbackTime / ReplayDuration : 0f;
            seekSlider.SetValueWithoutNotify(Mathf.Clamp01(normalized));
            updatingSeekSlider = false;
        }
    }

    private void EnsurePlaybackUi()
    {
        if (playbackCanvasRoot != null) return;

        playbackCanvasRoot = RuntimeUI.CreateCanvas("[ReplayPhotoMode]", PlaybackCanvasOrder);
        DontDestroyOnLoad(playbackCanvasRoot);
        RectTransform root = RuntimeUI.Rect(playbackCanvasRoot.transform, "Overlay");
        RuntimeUI.Stretch(root);
        playbackOverlay = root.gameObject;

        RectTransform caption = RuntimeUI.Rect(root, "Caption");
        RuntimeUI.Place(caption, new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 1f), new Vector2(26f, -24f), new Vector2(1130f, 174f));
        RuntimeUI.AddImage(caption, new Color(0.08f, 0.10f, 0.17f, 0.78f), true);

        RectTransform titleRect = RuntimeUI.Rect(caption, "Title");
        RuntimeUI.Place(titleRect, new Vector2(0f, 1f), new Vector2(1f, 1f),
            new Vector2(0f, 1f), new Vector2(22f, -14f), new Vector2(-44f, 54f));
        playbackTitle = RuntimeUI.AddText(titleRect, "Replay", 34f,
            TextAlignmentOptions.Left, Color.white);

        RectTransform hintsRect = RuntimeUI.Rect(caption, "Hints");
        RuntimeUI.Place(hintsRect, new Vector2(0f, 0f), new Vector2(1f, 0f),
            new Vector2(0f, 0f), new Vector2(22f, 14f), new Vector2(-44f, 74f));
        playbackHints = RuntimeUI.AddText(hintsRect, string.Empty, 23f,
            TextAlignmentOptions.Left, new Color(0.85f, 0.88f, 0.98f, 1f));

        RectTransform timeline = RuntimeUI.Rect(root, "Timeline");
        RuntimeUI.Place(timeline, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, 28f), new Vector2(1000f, 82f));
        RuntimeUI.AddImage(timeline, new Color(0.08f, 0.10f, 0.17f, 0.82f), true);
        RectTransform timeRect = RuntimeUI.Rect(timeline, "Time");
        RuntimeUI.Place(timeRect, new Vector2(0f, 1f), new Vector2(1f, 1f),
            new Vector2(0.5f, 1f), new Vector2(0f, -4f), new Vector2(-28f, 28f));
        playbackTimeLabel = RuntimeUI.AddText(timeRect, "00:00 / 00:00", 22f,
            TextAlignmentOptions.Center, Color.white);

        RectTransform sliderRect = RuntimeUI.Rect(timeline, "Seek");
        RuntimeUI.Place(sliderRect, new Vector2(0f, 0f), new Vector2(1f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, 6f), new Vector2(-46f, 42f));
        TextMeshProUGUI unusedLabel;
        seekSlider = RuntimeUI.AddSlider(sliderRect, 0f, out unusedLabel, 1f, 1f);
        seekSlider.minValue = 0f;
        seekSlider.maxValue = 1f;
        seekSlider.onValueChanged.AddListener(OnSeekChanged);

        playbackCanvasRoot.SetActive(false);
    }

    private void OnSeekChanged(float normalized)
    {
        if (updatingSeekSlider || playback == null) return;
        playbackTime = Mathf.Clamp01(normalized) * ReplayDuration;
        playbackPaused = true;
        if (playback.version >= 2)
        {
            Time.timeScale = 0f;
            RebuildCommandPlaybackCursor(playbackTime);
        }

        ReplayFrame frame = FrameAt(playbackTime);
        if (!loadingScene && frame != null &&
            frame.scene != SceneManager.GetActiveScene().name)
        {
            BeginSceneTransition(frame.scene);
            return;
        }

        if (!loadingScene)
        {
            if (playback.version >= 2) PrepareStasisForPlayback();
            ApplyPlaybackAt(playbackTime);
            SetPlaybackLock();
        }
    }

    private void RebuildCommandPlaybackCursor(float time)
    {
        playbackHeldKeys.Clear();
        playbackPressedKeys.Clear();
        playbackReleasedKeys.Clear();
        playbackAnyKeyPressed = false;
        playbackMousePosition = Vector2.zero;
        hasPlaybackMousePosition = false;

        ReplayInputCommand[] commands = playback != null ? playback.inputs : null;
        playbackInputIndex = 0;
        while (commands != null && playbackInputIndex < commands.Length &&
               commands[playbackInputIndex] != null &&
               commands[playbackInputIndex].time <= time + 0.0001f)
        {
            ReplayInputCommand command = commands[playbackInputIndex++];
            int key = command.keyCode;
            switch ((ReplayInputCommandType)command.type)
            {
                case ReplayInputCommandType.KeyDown:
                    playbackHeldKeys.Add(key);
                    break;
                case ReplayInputCommandType.KeyUp:
                    playbackHeldKeys.Remove(key);
                    break;
                case ReplayInputCommandType.KeyState:
                    if (command.held) playbackHeldKeys.Add(key);
                    else playbackHeldKeys.Remove(key);
                    break;
                case ReplayInputCommandType.MousePosition:
                    playbackMousePosition = new Vector2(
                        command.mousePosition.x * Screen.width,
                        command.mousePosition.y * Screen.height);
                    hasPlaybackMousePosition = true;
                    break;
            }
        }

        ReplayEvent[] events = playback != null ? playback.events : null;
        playbackEventIndex = 0;
        while (events != null && playbackEventIndex < events.Length &&
               events[playbackEventIndex] != null &&
               events[playbackEventIndex].time <= time + 0.0001f)
            playbackEventIndex++;
    }

    private void TakeScreenshot()
    {
        try
        {
            string directory = Path.Combine(Application.persistentDataPath, "Photos");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "Replay_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png");
            ScreenCapture.CaptureScreenshot(path);
            Debug.Log("[Replay] Снимок сохранён: " + path);
        }
        catch (Exception exception)
        {
            Debug.LogWarning("[Replay] Не удалось сохранить снимок: " + exception.Message);
        }
    }

    private void ExitPlayback()
    {
        if (playback == null) return;
        playback = null;
        RestoreFollowCameras();
        RestoreReplayAnimatorCulling();
        RestoreReplayRigidbodyInterpolations();
        playbackHeldKeys.Clear();
        playbackPressedKeys.Clear();
        playbackReleasedKeys.Clear();
        playbackAnyKeyPressed = false;
        exitingPlayback = true;
        loadingScene = false;
        playbackPaused = true;
        firstPerson = false;
        suppressStasisForCurrentScene = false;
        playbackNodes.Clear();
        nextFrameNodes.Clear();
        nextMotionNodes.Clear();
        cachedPlaybackFrameA = null;
        cachedPlaybackFrameB = null;
        cachedPlaybackMotionFrameA = null;
        cachedPlaybackMotionFrameB = null;
        playbackCameraLensCaptured = false;
        lastAppliedAnimationFrameA = null;
        lastAppliedAnimationFrameB = null;
        if (sceneLoadRoutine != null) StopCoroutine(sceneLoadRoutine);
        if (sceneSetupRoutine != null) StopCoroutine(sceneSetupRoutine);
        sceneLoadRoutine = null;
        sceneSetupRoutine = null;

        if (playbackCanvasRoot != null) playbackCanvasRoot.SetActive(false);
        if (browserCanvasRoot != null) browserCanvasRoot.SetActive(false);
        // Keep gameplay frozen while the unscaled scene fade is in progress;
        // otherwise a replay ending at zero HP can launch a real Death flow.
        GameFlow.PhotoMode = true;
        GameFlow.Paused = false;
        GameFlow.InputBlocked = true;
        Time.timeScale = 0f;

        SceneFade.LoadScene("Menu", 0.35f);
    }

    private void OnApplicationQuit()
    {
        if (recording != null) StopRecording();
    }

    // The index only gathers file metadata; JSON is read and validated only when
    // a replay is selected, so opening the browser never loads every large replay.
    private static ReplayFileIndexResult BuildReplayFileIndex(string directory,
        CancellationToken cancellationToken)
    {
        List<ReplayFileInfo> files = new List<ReplayFileInfo>();
        try
        {
            if (!Directory.Exists(directory)) return new ReplayFileIndexResult(files);

            int scanned = 0;
            foreach (string path in Directory.EnumerateFiles(directory, "*.json",
                SearchOption.TopDirectoryOnly))
            {
                if (scanned++ % ReplayBrowserScanBatchSize == 0)
                    cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    FileInfo file = new FileInfo(path);
                    if (file.Exists)
                        files.Add(new ReplayFileInfo(path, file.LastWriteTimeUtc, file.Length));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            cancellationToken.ThrowIfCancellationRequested();
            int comparisons = 0;
            files.Sort((left, right) =>
            {
                if (comparisons++ % ReplayBrowserScanBatchSize == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                int byDate = right.LastWriteTimeUtc.CompareTo(left.LastWriteTimeUtc);
                return byDate != 0 ? byDate :
                    string.Compare(left.Path, right.Path, StringComparison.OrdinalIgnoreCase);
            });
            cancellationToken.ThrowIfCancellationRequested();
            return new ReplayFileIndexResult(files);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(cancellationToken);
            return new ReplayFileIndexResult(null, exception.Message);
        }
    }

    private static ReplayLoadResult ReadReplayForPlayback(string path,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            string json = File.ReadAllText(path);
            cancellationToken.ThrowIfCancellationRequested();
            ReplayData data = JsonUtility.FromJson<ReplayData>(json);
            if (!IsValidReplay(data, cancellationToken))
                return new ReplayLoadResult(null, "Replay data failed validation.");
            return new ReplayLoadResult(data);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new ReplayLoadResult(null, exception.Message);
        }
    }

    private static bool IsValidReplay(ReplayData data, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (data == null || data.version < 1 || data.version > 3 ||
            string.IsNullOrEmpty(data.startScene) || data.duration < 0f ||
            float.IsNaN(data.duration) || float.IsInfinity(data.duration)) return false;

        if (data.version == 1)
        {
            if (data.frames == null || data.frames.Length == 0) return false;
            float previousFrameTime = -1f;
            for (int i = 0; i < data.frames.Length; i++)
            {
                if (i % ReplayBrowserScanBatchSize == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                ReplayFrame frame = data.frames[i];
                if (frame == null || string.IsNullOrEmpty(frame.scene) || frame.time < 0f ||
                    float.IsNaN(frame.time) || float.IsInfinity(frame.time) ||
                    frame.time < previousFrameTime) return false;
                if (i == 0 && frame.scene != data.startScene) return false;
                previousFrameTime = frame.time;
            }
            return true;
        }

        float previousCommandTime = -1f;
        if (data.inputs != null)
        {
            for (int i = 0; i < data.inputs.Length; i++)
            {
                if (i % ReplayBrowserScanBatchSize == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                ReplayInputCommand command = data.inputs[i];
                if (command == null || command.time < 0f || float.IsNaN(command.time) ||
                    float.IsInfinity(command.time) || command.time < previousCommandTime ||
                    command.type < 0 || command.type > (int)ReplayInputCommandType.AnyKeyDown)
                    return false;
                previousCommandTime = command.time;
            }
        }

        float previousEventTime = -1f;
        if (data.events != null)
        {
            for (int i = 0; i < data.events.Length; i++)
            {
                if (i % ReplayBrowserScanBatchSize == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                ReplayEvent replayEvent = data.events[i];
                if (replayEvent == null || replayEvent.time < 0f ||
                    float.IsNaN(replayEvent.time) || float.IsInfinity(replayEvent.time) ||
                    replayEvent.time < previousEventTime) return false;
                previousEventTime = replayEvent.time;
            }
        }

        float previousActorFrameTime = -1f;
        if (data.frames != null)
        {
            for (int i = 0; i < data.frames.Length; i++)
            {
                if (i % ReplayBrowserScanBatchSize == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                ReplayFrame frame = data.frames[i];
                if (frame == null || string.IsNullOrEmpty(frame.scene) || frame.time < 0f ||
                    float.IsNaN(frame.time) || float.IsInfinity(frame.time) ||
                    frame.time < previousActorFrameTime) return false;
                if (i == 0 && frame.scene != data.startScene) return false;
                previousActorFrameTime = frame.time;
            }
        }

        if (data.version >= 3)
        {
            if (data.motionFrames == null || data.motionFrames.Length == 0) return false;
            float previousMotionTime = -1f;
            HashSet<string> motionNodeIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < data.motionFrames.Length; i++)
            {
                if (i % ReplayBrowserScanBatchSize == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                ReplayMotionFrame frame = data.motionFrames[i];
                if (frame == null || string.IsNullOrEmpty(frame.scene) || frame.time < 0f ||
                    float.IsNaN(frame.time) || float.IsInfinity(frame.time) ||
                    frame.time < previousMotionTime ||
                    (frame.hasCamera && (!IsFinite(frame.cameraPosition) ||
                        !IsFinite(frame.cameraRotation)))) return false;
                if (i == 0 && frame.scene != data.startScene) return false;
                motionNodeIds.Clear();
                if (frame.nodes != null)
                {
                    for (int nodeIndex = 0; nodeIndex < frame.nodes.Length; nodeIndex++)
                    {
                        ReplayMotionNode node = frame.nodes[nodeIndex];
                        if (node == null || string.IsNullOrEmpty(node.id) ||
                            !motionNodeIds.Add(node.id) ||
                            !IsFinite(node.position) || !IsFinite(node.rotation) ||
                            !IsFinite(node.scale) || !IsFinite(node.velocity) ||
                            !IsFinite(node.angularVelocity)) return false;
                    }
                }
                previousMotionTime = frame.time;
            }
        }

        return true;
    }

    private static bool IsFinite(Vector3 value)
    {
        return IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);
    }

    private static bool IsFinite(Quaternion value)
    {
        return IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z) &&
               IsFinite(value.w) && value.x * value.x + value.y * value.y +
               value.z * value.z + value.w * value.w > 0.000001f;
    }

    private static bool IsFinite(float value)
    {
        return !float.IsNaN(value) && !float.IsInfinity(value);
    }

    private static string ReplayDirectory => Path.Combine(Application.persistentDataPath, ReplayFolderName);

    private static string FormatTime(float seconds)
    {
        int total = Mathf.Max(0, Mathf.FloorToInt(seconds));
        return (total / 60).ToString("00") + ":" + (total % 60).ToString("00");
    }

    private static float NormalizeAngle(float angle)
    {
        angle %= 360f;
        if (angle > 180f) angle -= 360f;
        return angle;
    }

    private static Camera FindGameplayCamera()
    {
        Camera main = Camera.main;
        if (main != null && main.enabled && !main.name.StartsWith("PreviewCamera")) return main;

        Camera[] cameras = FindObjectsByType<Camera>(FindObjectsInactive.Exclude,
            FindObjectsSortMode.None);
        for (int i = 0; i < cameras.Length; i++)
        {
            Camera camera = cameras[i];
            if (camera == null || !camera.enabled || camera.name.StartsWith("PreviewCamera")) continue;
            return camera;
        }
        return null;
    }

    private static bool KeyPressed(KeyCode key)
    {
        if (key == KeyCode.None) return false;
        try { if (Input.GetKeyDown(key)) return true; }
        catch (InvalidOperationException) { }
#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
        {
            string name = key.ToString();
            if (Enum.TryParse(name, out Key systemKey) && keyboard[systemKey] != null &&
                keyboard[systemKey].wasPressedThisFrame) return true;
        }
        Mouse mouse = Mouse.current;
        if (mouse != null)
        {
            if (key == KeyCode.Mouse0) return mouse.leftButton.wasPressedThisFrame;
            if (key == KeyCode.Mouse1) return mouse.rightButton.wasPressedThisFrame;
        }
#endif
        return false;
    }

    private static bool KeyHeld(KeyCode key)
    {
        if (key == KeyCode.None) return false;
        try { if (Input.GetKey(key)) return true; }
        catch (InvalidOperationException) { }
#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
        {
            string name = key.ToString();
            if (Enum.TryParse(name, out Key systemKey) && keyboard[systemKey] != null &&
                keyboard[systemKey].isPressed) return true;
        }
        Mouse mouse = Mouse.current;
        if (mouse != null)
        {
            if (key == KeyCode.Mouse0) return mouse.leftButton.isPressed;
            if (key == KeyCode.Mouse1) return mouse.rightButton.isPressed;
        }
#endif
        return false;
    }

    private static bool MouseHeld(int button)
    {
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse != null)
        {
            if (button == 0) return mouse.leftButton.isPressed;
            if (button == 1) return mouse.rightButton.isPressed;
            if (button == 2) return mouse.middleButton.isPressed;
        }
#endif
        try { return Input.GetMouseButton(button); }
        catch (InvalidOperationException) { return false; }
    }

    private static Vector2 ReadMouseDelta()
    {
#if ENABLE_INPUT_SYSTEM
        if (Mouse.current != null) return Mouse.current.delta.ReadValue();
#endif
        try { return new Vector2(Input.GetAxisRaw("Mouse X"), Input.GetAxisRaw("Mouse Y")) * 12f; }
        catch (InvalidOperationException) { return Vector2.zero; }
    }

    private static float ReadScroll()
    {
#if ENABLE_INPUT_SYSTEM
        if (Mouse.current != null) return Mouse.current.scroll.ReadValue().y / 120f;
#endif
        try { return Input.mouseScrollDelta.y; }
        catch (InvalidOperationException) { return 0f; }
    }
}
