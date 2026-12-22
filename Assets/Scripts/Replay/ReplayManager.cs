using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

[Serializable]
public sealed class ReplayData
{
    public int version = 1;
    public string title = "Replay";
    public string createdUtc = "";
    public string startScene = "";
    public float duration;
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
    public bool hasCharacterBody;
    public float facingDirection = 1f;
    public bool characterFrozen;
    public bool characterScriptedMove;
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
    public string name = "";
    public string detail = "";
}

/// <summary>
/// Records a compact timeline of gameplay transforms, physics velocities,
/// animator states/parameters, health, input presses and scene changes. F5
/// toggles recording in gameplay; F5 in the menu opens the replay browser.
/// Playback is a HUD-free photo mode with a free camera, pause, reverse scrub,
/// first-person view and scene fades.
/// </summary>
[DefaultExecutionOrder(10000)]
[DisallowMultipleComponent]
public sealed class ReplayManager : MonoBehaviour
{
    private const float SampleInterval = 0.1f;
    private const float MaxRecordingSeconds = 1800f;
    private const string ReplayFolderName = "Replays";
    private const int BrowserCanvasOrder = 1200;
    private const int PlaybackCanvasOrder = 1300;

    private static ReplayManager instance;
    public static bool IsPlaying => instance != null &&
        (instance.playback != null || instance.exitingPlayback);
    public static bool IsRecording => instance != null && instance.recording != null;

    private readonly List<ReplayFrame> recordingFrames = new List<ReplayFrame>();
    private readonly List<ReplayEvent> recordingEvents = new List<ReplayEvent>();
    private readonly Dictionary<string, Transform> playbackNodes = new Dictionary<string, Transform>();
    private readonly Dictionary<string, ReplayNodeState> nextFrameNodes = new Dictionary<string, ReplayNodeState>();

    private ReplayData recording;
    private ReplayData playback;
    private float recordingStartedAt;
    private float nextSampleAt;
    private bool exitingPlayback;
    private bool playbackPaused;
    private bool loadingScene;
    private bool firstPerson;
    private bool freeCameraOverride;
    private bool photoUiVisible = true;
    private float playbackTime;
    private float freeCameraYaw;
    private float freeCameraPitch;
    private float firstPersonYawOffset;
    private float firstPersonPitch;
    private Vector3 freeCameraPosition;
    private Quaternion freeCameraRotation;
    private Camera replayCamera;
    private Coroutine sceneLoadRoutine;
    private Coroutine sceneSetupRoutine;

    private GameObject browserCanvasRoot;
    private GameObject browserPanel;
    private RectTransform browserContent;
    private TMP_Text browserStatus;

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
            name = eventName,
            detail = detail ?? string.Empty
        });
    }

    private float RecordingElapsed => recording != null
        ? Mathf.Max(0f, Time.realtimeSinceStartup - recordingStartedAt)
        : 0f;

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
        SceneManager.sceneLoaded -= OnSceneLoaded;
        if (instance == this) instance = null;
    }

    private void Update()
    {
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
            RecordInputEvents();
            if (KeyPressed(KeyCode.F5))
            {
                StopRecording();
                return;
            }

            if (RecordingElapsed >= MaxRecordingSeconds)
            {
                StopRecording();
                return;
            }
            if (Time.realtimeSinceStartup >= nextSampleAt) CaptureFrame(false);
            return;
        }

        if (sceneName == "AlphaIntro") return;
        if (KeyPressed(KeyCode.F5)) StartRecording();
    }

    private void LateUpdate()
    {
        if (playback == null || loadingScene) return;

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
                CaptureFrame(true);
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
        }

        if (playback != null && scene.name != "Menu")
        {
            loadingScene = true;
            Time.timeScale = 0f;
            GameFlow.PhotoMode = true;
            GameFlow.Paused = false;
            GameFlow.InputBlocked = true;
            HudPresence.SetReplayHidden(true);
            if (sceneSetupRoutine != null) StopCoroutine(sceneSetupRoutine);
            sceneSetupRoutine = StartCoroutine(PreparePlaybackScene());
        }
    }

    private void StartRecording()
    {
        string sceneName = SceneManager.GetActiveScene().name;
        if (sceneName == "Menu" || sceneName == "AlphaIntro" || playback != null) return;

        recording = new ReplayData
        {
            title = "Replay " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            createdUtc = DateTime.UtcNow.ToString("o"),
            startScene = sceneName
        };
        recordingFrames.Clear();
        recordingEvents.Clear();
        recordingStartedAt = Time.realtimeSinceStartup;
        nextSampleAt = recordingStartedAt;
        RecordEvent("RecordingStarted", sceneName);
        CaptureFrame(true);
        Debug.Log("[Replay] Запись началась. Нажмите F5 ещё раз, чтобы сохранить реплей.");
    }

    private void StopRecording()
    {
        if (recording == null) return;
        if (SceneManager.GetActiveScene().name != "Menu") CaptureFrame(true);
        RecordEvent("RecordingStopped");

        recording.frames = recordingFrames.ToArray();
        recording.events = recordingEvents.ToArray();
        recording.duration = recording.frames.Length > 0
            ? recording.frames[recording.frames.Length - 1].time : 0f;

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
        recordingFrames.Clear();
        recordingEvents.Clear();
    }

    private void CaptureFrame(bool force)
    {
        if (recording == null) return;
        float elapsed = RecordingElapsed;
        if (!force && elapsed < nextSampleAt) return;
        nextSampleAt = elapsed + SampleInterval;

        ReplayFrame frame = new ReplayFrame
        {
            time = elapsed,
            scene = SceneManager.GetActiveScene().name,
            nodes = CaptureNodeStates()
        };

        Camera cam = FindGameplayCamera();
        if (cam != null)
        {
            frame.hasCamera = true;
            frame.cameraPosition = cam.transform.position;
            frame.cameraRotation = cam.transform.rotation;
            frame.cameraFieldOfView = cam.fieldOfView;
            frame.cameraOrthographic = cam.orthographic;
            frame.cameraOrthographicSize = cam.orthographicSize;
        }

        PlayerHealth health = PlayerHealth.Instance;
        if (health != null)
        {
            frame.bluHp = health.BluHp;
            frame.roseHp = health.RoseHp;
        }
        MergeController merge = MergeController.Instance;
        frame.merged = merge == null || merge.IsMerged;

        recordingFrames.Add(frame);
    }

    private void RecordInputEvents()
    {
        for (int layout = 0; layout < GameSettings.LayoutCount; layout++)
        {
            for (int action = 0; action < GameSettings.ActionCount; action++)
            {
                KeyCode key = GameSettings.GetKey((ControlLayout)layout, (PlayerAction)action);
                if (key == KeyCode.None || !KeyPressed(key)) continue;
                RecordEvent("Input", ((ControlLayout)layout) + ":" + (PlayerAction)action);
            }
        }
    }

    private static ReplayNodeState[] CaptureNodeStates()
    {
        List<Transform> nodes = CollectReplayNodes();
        ReplayNodeState[] result = new ReplayNodeState[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
        {
            Transform node = nodes[i];
            ReplayNodeState state = new ReplayNodeState
            {
                id = StableObjectId(node),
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
            }

            CharacterBody character = node.GetComponent<CharacterBody>();
            if (character != null)
            {
                state.hasCharacterBody = true;
                state.facingDirection = character.FacingDirection;
                state.characterFrozen = character.frozen;
                state.characterScriptedMove = character.scriptedMove;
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
                CaptureAnimator(animator, state);
            }
            result[i] = state;
        }
        return result;
    }

    private static void CaptureAnimator(Animator animator, ReplayNodeState state)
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
        // child transform at 10 Hz would bloat replay files without improving
        // visual fidelity.
        HashSet<Transform> nodeSet = new HashSet<Transform>(roots);
        foreach (Transform root in compositeRoots)
        {
            if (root == null || IsUiNode(root)) continue;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform child = root.GetChild(i);
                if (child != null && !IsUiNode(child)) nodeSet.Add(child);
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
        if (candidate != null && !IsUiNode(candidate)) roots.Add(candidate);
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
        ScrollRect scroll = scrollArea.gameObject.AddComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 60f;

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
        scroll.viewport = viewport;
        scroll.content = browserContent;

        RectTransform statusRect = RuntimeUI.Rect(panel, "Status");
        RuntimeUI.Place(statusRect, new Vector2(0f, 0f), new Vector2(1f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, 12f), new Vector2(-64f, 52f));
        browserStatus = RuntimeUI.AddText(statusRect, "F5 — открыть/закрыть список", 26f,
            TextAlignmentOptions.Center, new Color(0.82f, 0.86f, 0.96f, 1f));

        browserCanvasRoot.SetActive(false);
    }

    private void RefreshBrowser()
    {
        if (browserContent == null) return;
        for (int i = browserContent.childCount - 1; i >= 0; i--)
            Destroy(browserContent.GetChild(i).gameObject);

        string directory = ReplayDirectory;
        if (!Directory.Exists(directory))
        {
            if (browserStatus != null) browserStatus.text = "Записей пока нет. Нажмите F5 в игре, чтобы начать запись.";
            return;
        }

        string[] files = Directory.GetFiles(directory, "*.json");
        Array.Sort(files, (a, b) => File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)));
        int added = 0;
        for (int i = 0; i < files.Length; i++)
        {
            ReplayData data = ReadReplay(files[i]);
            if (!IsValidReplay(data)) continue;
            AddReplayButton(data);
            added++;
        }

        if (browserStatus != null)
            browserStatus.text = added == 0
                ? "Записей пока нет. Нажмите F5 в игре, чтобы начать запись."
                : "Выберите запись для просмотра  •  Esc — закрыть";

        Canvas.ForceUpdateCanvases();
        LayoutRebuilder.ForceRebuildLayoutImmediate(browserContent);
    }

    private void AddReplayButton(ReplayData data)
    {
        RectTransform row = RuntimeUI.Rect(browserContent, "ReplayRow");
        LayoutElement size = row.gameObject.AddComponent<LayoutElement>();
        size.preferredHeight = 90f;
        size.minHeight = 90f;
        TextMeshProUGUI label;
        string display = data.title + "  ·  " + data.startScene + "  ·  " + FormatTime(data.duration);
        Button button = RuntimeUI.AddButton(row, display, 26f,
            new Color(0.22f, 0.25f, 0.40f, 1f), out label);
        label.alignment = TextAlignmentOptions.MidlineLeft;
        label.margin = new Vector4(28f, 4f, 24f, 4f);
        button.onClick.AddListener(() => StartPlayback(data));
    }

    private void StartPlayback(ReplayData data)
    {
        if (!IsValidReplay(data)) return;
        CloseBrowser();

        recording = null;
        exitingPlayback = false;
        playback = data;
        playbackTime = 0f;
        playbackPaused = false;
        loadingScene = true;
        firstPerson = false;
        freeCameraOverride = false;
        playbackNodes.Clear();
        nextFrameNodes.Clear();
        photoUiVisible = true;

        EnsurePlaybackUi();
        if (playbackCanvasRoot != null) playbackCanvasRoot.SetActive(true);
        if (playbackOverlay != null) playbackOverlay.SetActive(true);
        GameFlow.PhotoMode = true;
        GameFlow.Paused = false;
        GameFlow.InputBlocked = true;
        Time.timeScale = 0f;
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
        playbackNodes.Clear();
        List<Transform> nodes = CollectReplayNodes();
        for (int i = 0; i < nodes.Count; i++)
            if (nodes[i] != null) playbackNodes[StableObjectId(nodes[i])] = nodes[i];

        ReplayFrame frame = FrameAt(playbackTime);
        if (frame != null && frame.hasCamera && replayCamera != null)
        {
            replayCamera.transform.SetPositionAndRotation(frame.cameraPosition, frame.cameraRotation);
            replayCamera.fieldOfView = frame.cameraFieldOfView;
            replayCamera.orthographic = frame.cameraOrthographic;
            replayCamera.orthographicSize = frame.cameraOrthographicSize;
            freeCameraPosition = frame.cameraPosition;
            freeCameraRotation = frame.cameraRotation;
            Vector3 euler = freeCameraRotation.eulerAngles;
            freeCameraPitch = NormalizeAngle(euler.x);
            freeCameraYaw = euler.y;
        }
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

    private void DisableFollowCameras()
    {
        FollowCamera[] cameras = FindObjectsByType<FollowCamera>(FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        for (int i = 0; i < cameras.Length; i++)
        {
            FollowCamera follow = cameras[i];
            if (follow != null) follow.enabled = false;
        }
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

        HandlePhotoCamera(Time.unscaledDeltaTime);
        SetPlaybackLock();
    }

    private void HandlePlaybackKeys()
    {
        if (KeyPressed(KeyCode.Escape))
        {
            ExitPlayback();
            return;
        }

        if (KeyPressed(KeyCode.P)) playbackPaused = !playbackPaused;
        if (KeyPressed(KeyCode.V)) ToggleFirstPerson();
        if (KeyPressed(KeyCode.T))
        {
            firstPerson = false;
            freeCameraOverride = false;
        }
        if (KeyPressed(KeyCode.C))
        {
            photoUiVisible = !photoUiVisible;
            if (playbackOverlay != null) playbackOverlay.SetActive(photoUiVisible);
        }
        if (KeyPressed(KeyCode.F12)) TakeScreenshot();
    }

    private void SetPlaybackLock()
    {
        GameFlow.PhotoMode = true;
        GameFlow.Paused = false;
        GameFlow.InputBlocked = true;
        if (!Mathf.Approximately(Time.timeScale, 0f)) Time.timeScale = 0f;
        HudPresence.SetReplayHidden(true);
    }

    private void BeginSceneTransition(string sceneName)
    {
        if (loadingScene || playback == null) return;
        loadingScene = true;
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
        if (playback == null || playback.frames == null || playback.frames.Length == 0) return;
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

        nextFrameNodes.Clear();
        if (b.nodes != null)
            for (int i = 0; i < b.nodes.Length; i++)
                if (b.nodes[i] != null && !string.IsNullOrEmpty(b.nodes[i].id))
                    nextFrameNodes[b.nodes[i].id] = b.nodes[i];

        ReplayNodeState[] currentNodes = a.nodes;
        if (currentNodes == null) return;
        for (int i = 0; i < currentNodes.Length; i++)
        {
            ReplayNodeState from = currentNodes[i];
            if (from == null || string.IsNullOrEmpty(from.id) ||
                !playbackNodes.TryGetValue(from.id, out Transform target) || target == null)
                continue;

            nextFrameNodes.TryGetValue(from.id, out ReplayNodeState to);
            if (to == null) to = from;
            target.position = Vector3.Lerp(from.position, to.position, blend);
            target.rotation = Quaternion.Slerp(from.rotation, to.rotation, blend);
            target.localScale = Vector3.Lerp(from.scale, to.scale, blend);
            if (target.gameObject.activeSelf != from.active && blend < 0.5f)
                target.gameObject.SetActive(from.active);
            else if (target.gameObject.activeSelf != to.active && blend >= 0.5f)
                target.gameObject.SetActive(to.active);

            ReplayNodeState physicsState = blend < 0.5f ? from : to;
            Rigidbody body = target.GetComponent<Rigidbody>();
            if (body != null && physicsState.hasRigidbody)
            {
                if (body.isKinematic != physicsState.rigidbodyKinematic)
                    body.isKinematic = physicsState.rigidbodyKinematic;
                if (!body.isKinematic) body.linearVelocity = Vector3.Lerp(from.velocity, to.velocity, blend);
            }

            CharacterBody character = target.GetComponent<CharacterBody>();
            if (character != null)
            {
                ReplayNodeState characterState = blend < 0.5f ? from : to;
                if (characterState.hasCharacterBody)
                {
                    character.FacingDirection = characterState.facingDirection;
                    character.ApplyFacing();
                    character.frozen = characterState.characterFrozen;
                    character.scriptedMove = characterState.characterScriptedMove;
                }
            }

            MobHealth mobHealth = target.GetComponent<MobHealth>();
            if (mobHealth != null)
            {
                ReplayNodeState healthState = blend < 0.5f ? from : to;
                if (healthState.hasMobHealth && mobHealth.Hp != healthState.mobHp)
                    mobHealth.RestoreHp(healthState.mobHp);
            }

            BossHealth bossHealth = target.GetComponent<BossHealth>();
            if (bossHealth != null)
            {
                ReplayNodeState healthState = blend < 0.5f ? from : to;
                if (healthState.hasBossHealth &&
                    (bossHealth.BluHp != healthState.bossBluHp ||
                     bossHealth.RoseHp != healthState.bossRoseHp ||
                     bossHealth.FightStarted != healthState.bossFightStarted ||
                     bossHealth.Defeated != healthState.bossDefeated))
                    bossHealth.ApplyReplaySnapshot(healthState.bossBluHp, healthState.bossRoseHp,
                        healthState.bossFightStarted, healthState.bossDefeated);
            }

            Animator animator = target.GetComponent<Animator>();
            if (animator != null)
            {
                ReplayNodeState animationState = blend < 0.5f ? from : to;
                ApplyAnimator(animator, animationState);
            }
        }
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
        replayCamera.orthographic = blend < 0.5f
            ? cameraFrom.cameraOrthographic : cameraTo.cameraOrthographic;
        replayCamera.fieldOfView = Mathf.Lerp(cameraFrom.cameraFieldOfView,
            cameraTo.cameraFieldOfView, blend);
        replayCamera.orthographicSize = Mathf.Lerp(cameraFrom.cameraOrthographicSize,
            cameraTo.cameraOrthographicSize, blend);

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

    private float ReplayDuration => playback != null && playback.frames != null && playback.frames.Length > 0
        ? Mathf.Max(playback.duration, playback.frames[playback.frames.Length - 1].time)
        : 0f;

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
            freeCameraOverride = true;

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
            freeCameraPosition = replayCamera.transform.position;
            freeCameraRotation = replayCamera.transform.rotation;
            firstPersonYawOffset = 0f;
            firstPersonPitch = 0f;
            firstPerson = true;
        }
        else
        {
            firstPerson = false;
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
            playbackHints.text = firstPerson
                ? "P — пауза   R — назад   V — свободная камера   T — сброс камеры   F12 — снимок   Esc — выход"
                : "P — пауза   R (удерживать) — назад   V — вид от первого лица   WASD + ПКМ — камера   T — сброс   Esc — выход";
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
        ReplayFrame frame = FrameAt(playbackTime);
        if (frame != null && frame.scene != SceneManager.GetActiveScene().name)
            BeginSceneTransition(frame.scene);
        else
            ApplyPlaybackAt(playbackTime);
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
        exitingPlayback = true;
        loadingScene = false;
        playbackPaused = true;
        firstPerson = false;
        playbackNodes.Clear();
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

    private static ReplayData ReadReplay(string path)
    {
        try
        {
            return JsonUtility.FromJson<ReplayData>(File.ReadAllText(path));
        }
        catch (Exception exception)
        {
            Debug.LogWarning("[Replay] Skipping unreadable file " + path + ": " + exception.Message);
            return null;
        }
    }

    private static bool IsValidReplay(ReplayData data)
    {
        if (data == null || data.version != 1 || data.frames == null || data.frames.Length == 0 ||
            string.IsNullOrEmpty(data.startScene) || data.duration < 0f ||
            float.IsNaN(data.duration) || float.IsInfinity(data.duration)) return false;

        float previousTime = -1f;
        for (int i = 0; i < data.frames.Length; i++)
        {
            ReplayFrame frame = data.frames[i];
            if (frame == null || string.IsNullOrEmpty(frame.scene) || frame.time < 0f ||
                float.IsNaN(frame.time) || float.IsInfinity(frame.time) || frame.time < previousTime)
                return false;
            if (i == 0 && frame.scene != data.startScene) return false;
            previousTime = frame.time;
        }
        return true;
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
