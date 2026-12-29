using System.Collections;
using UnityEngine;

/// <summary>
/// The boss encounter volume. Walking into it:
///  - spawns MechaLove at the arena spawn point,
///  - locks the camera to the arena centre and zooms out until the whole arena
///    fits on screen,
///  - shows the two-half boss HUD,
///  - keeps both fighters inside the arena until the boss is defeated.
///
/// When Rose reaches her final HP after a successful player parry, the boss
/// flees; this component then releases its grip on him, follows him with the
/// camera and finally hands the camera/input back to the player.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(BoxCollider))]
public class BossArena : MonoBehaviour
{
    private enum State { Dormant, Intro, Fighting, Escape, Done }

    [Header("Encounter (auto-resolved)")]
    [SerializeField] private BossController boss;
    [SerializeField] private BossHealth bossHealth;

    [Header("Arena volume (local to this object)")]
    [SerializeField] private float arenaWidth = 50f;
    [SerializeField] private float arenaHeight = 22f;
    [SerializeField] private float arenaDepth = 12f;
    [SerializeField] private float cameraPadding = 1.08f;

    [Header("Spawn / escape route (offsets from this object)")]
    [SerializeField] private Vector3 bossSpawnOffset = new Vector3(-15f, -7.3f, 0f);
    [SerializeField] private Vector3[] escapeWaypointOffsets =
    {
        new Vector3(15f, -7.3f, 0f),
        new Vector3(26f, -7.3f, 0f)
    };
    [SerializeField] private Vector3 pitOffset = new Vector3(42f, -42f, 0f);
    [SerializeField] private float escapeSpeed = 11.5f;

    [Header("Camera feel")]
    [SerializeField] private float introDuration = 1.15f;
    [SerializeField] private float cutsceneFollowFov = 42f;
    [SerializeField] private float cutsceneFollowLerp = 4.5f;

    [Header("Intro dialogue")]
    [Tooltip("Rose/Blu exchange that plays while the boss stands at his spawn point.")]
    [SerializeField] private DialogueAsset introDialoguePartOne;
    [Tooltip("The final line after the boss has charged, been stopped and hidden.")]
    [SerializeField] private DialogueAsset introDialoguePartTwo;
    [Tooltip("Доля пути от спавна босса до игрока, после которой он останавливается (0.5 = половина).")]
    [SerializeField, Range(0.1f, 0.9f)] private float introStopFraction = 0.5f;
    [Tooltip("Минимальный зазор до игрока: босс не может остановиться прямо на нём.")]
    [SerializeField] private float introMinStopGap = 3f;
    [SerializeField] private float introRunSpeed = 14f;
    [Tooltip("Секунды перевода камеры с босса на игрока. Зум при этом не меняется.")]
    [SerializeField] private float introCameraTransfer = 0.85f;
    [Tooltip("Близкий FOV, пока камера летит рядом с бегущим боссом (меньше = ближе).")]
    [SerializeField] private float introBossFov = 33f;
    [Tooltip("Скорость, с которой интро-камера цепляется за босса.")]
    [SerializeField] private float introBossFollowLerp = 6f;
    [Tooltip("Секунды, за которые камера подлетает вплотную к боссу перед рывком.")]
    [SerializeField] private float introBossFocusTime = 0.55f;

    [Header("Battle music")]
    [Tooltip("Loops once the intro ends and the fight begins. Falls back to Resources/Music/BossBattle.")]
    [SerializeField] private AudioClip battleMusic;
    [SerializeField, Range(0f, 1f)] private float battleMusicVolume = 0.6f;

    [Header("Fight camera framing (tweak me)")]
    [Tooltip("Offset from the arena centre. X/Y move the framing; Z pulls the camera closer (+) or further (-).")]
    [SerializeField] private Vector3 cameraOffset = Vector3.zero;
    [Tooltip("0 = automatically fit the whole arena.")]
    [SerializeField] private float cameraFovOverride = 0f;

    private State state = State.Dormant;
    private Collider arenaCollider;
    private Camera cam;
    private Vector3 savedCameraPosition;
    private Quaternion savedCameraRotation;
    private float savedFov = 55f;
    private float fightFov;
    private bool fightFovCaptured;
    private FollowCamera[] followCameras;
    private bool[] followCameraStates;
    private bool weBlockedInput;
    private BossHealthUI healthUI;
    private Coroutine introRoutine;
    private bool replaySuspended;
    private bool fightStartPending;
    private AudioSource musicSource;

    private static bool GameplaySuspended =>
        ReplayManager.IsPlaying || EntityAnimationGroup.IsFrozen ||
        GameFlow.Paused || GameFlow.PhotoModePaused || PlayerShield.WorldFrozen ||
        Time.timeScale <= 0f;
    private static bool CutsceneSuspended => GameplaySuspended || PlayerShield.IsParrying;
    private Vector3 introStopPosition;

    public bool FightActive => state == State.Intro || state == State.Fighting;
    public bool IsEscaping => state == State.Escape;
    public Vector3 ArenaCenter => transform.position;
    public float ArenaHalfWidth => arenaWidth * 0.5f;
    public Vector3 BossSpawnPoint => transform.position + bossSpawnOffset;
    public Vector3 PitPoint => transform.position + pitOffset;

    /// <summary>The arena currently running an encounter, or null.</summary>
    public static BossArena ActiveFight { get; private set; }

    /// <summary>
    /// True while an arena encounter is running. Only manual merging/splitting is
    /// locked on it now: an involuntary split at 0 HP still happens, and the
    /// passive tactility bar lets the player revive, merge and heal mid-fight.
    /// </summary>
    public static bool BossFightActive => ActiveFight != null && ActiveFight.FightActive;

    private void Awake()
    {
        arenaCollider = GetComponent<Collider>();
        if (arenaCollider == null)
        {
            BoxCollider box = gameObject.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.size = new Vector3(arenaWidth, arenaHeight, arenaDepth);
            arenaCollider = box;
        }
        arenaCollider.isTrigger = true;

        if (boss == null)
            boss = FindAnyObjectByType<BossController>(FindObjectsInactive.Include);
        if (bossHealth == null)
            bossHealth = FindAnyObjectByType<BossHealth>(FindObjectsInactive.Include);
    }

    private void Start()
    {
        // The boss must not be visible before the player enters the volume.
        if (boss != null && state == State.Dormant)
            boss.gameObject.SetActive(false);
    }

    private void OnTriggerEnter(Collider other)
    {
        if (state != State.Dormant) return;
        if (other == null) return;

        // Only the player carries PlayerHealth. The boss also has a CharacterBody,
        // so it is explicitly rejected here.
        if (other.GetComponentInParent<PlayerHealth>() == null) return;
        if (other.GetComponentInParent<BossHealth>() != null) return;

        if (CutsceneSuspended)
        {
            // Do not consume a trigger while a menu/replay owns the world.
            // Update will start the encounter after that owner releases it.
            fightStartPending = true;
            return;
        }
        StartFight();
    }

    private void StartFight()
    {
        if (state != State.Dormant || CutsceneSuspended) return;

        fightStartPending = false;
        state = State.Intro;
        ActiveFight = this;

        if (boss == null)
            boss = FindAnyObjectByType<BossController>(FindObjectsInactive.Include);
        if (bossHealth == null)
            bossHealth = FindAnyObjectByType<BossHealth>(FindObjectsInactive.Include);

        if (boss == null)
        {
            Debug.LogWarning("[BossArena] No BossController found in the scene.", this);
            state = State.Done;
            if (ActiveFight == this) ActiveFight = null;
            return;
        }

        boss.gameObject.SetActive(true);
        boss.SpawnAt(BossSpawnPoint);

        CacheCameraAndFollow();
        weBlockedInput = !GameFlow.InputBlockedWithoutTransition;
        if (weBlockedInput) GameFlow.InputBlocked = true;

        HudPresence.SetCutsceneHidden(true);

        if (introRoutine != null) StopCoroutine(introRoutine);
        introRoutine = StartCoroutine(IntroRoutine());
    }

    private IEnumerator IntroRoutine()
    {
        // 1. Frame the whole arena while the opening exchange plays.
        yield return FrameArena();

        // 2. "Who is this? ... I don't know, but it seems to me..."
        yield return RunDialogue(introDialoguePartOne);

        // 3. The camera dives very close to the boss, then he charges. He stops
        //    halfway to the player, so the second half of the approach is covered
        //    by the camera transfer instead of showing him vanish or idle.
        CharacterBody player = ActivePlayerBody();
        Vector3 playerPosition = player != null ? player.Position : transform.position;
        float dx = playerPosition.x - boss.Position.x;
        float side = Mathf.Abs(dx) < 0.01f ? 1f : Mathf.Sign(dx);

        Bounds bounds = ArenaBounds();
        float travel = Mathf.Abs(dx);
        float fromSpawn = travel * Mathf.Clamp(introStopFraction, 0.1f, 0.9f);
        float keepGap = Mathf.Max(2f, introMinStopGap);
        fromSpawn = Mathf.Min(fromSpawn, Mathf.Max(0f, travel - keepGap));
        float stopX = boss.Position.x + side * Mathf.Max(0f, fromSpawn);
        stopX = Mathf.Clamp(stopX, bounds.min.x + 1.5f, bounds.max.x - 1.5f);
        introStopPosition = new Vector3(stopX, boss.Position.y, boss.Position.z);

        yield return FocusBossForIntro();

        while (CutsceneSuspended) yield return null;
        if (boss.gameObject.activeInHierarchy)
            boss.StartCoroutine(boss.IntroChargeTo(introStopPosition, introRunSpeed));

        while (boss.gameObject.activeInHierarchy &&
               (boss.Position - introStopPosition).sqrMagnitude > 0.06f)
        {
            if (CutsceneSuspended)
            {
                yield return GameplayFrame();
                continue;
            }
            FollowBossForIntro();
            yield return GameplayFrame();
        }
        FollowBossForIntro();
        yield return GameplayFrame();

        // 4. The camera transfers to the player. The boss is stopped and hidden
        //    the same moment: the player must not watch him run in place, and he
        //    must not be hit during the last line.
        yield return TransferCameraTo(player);
        if (boss != null) boss.gameObject.SetActive(false);

        // 5. "HE WANTS TO KILL US!"
        yield return RunDialogue(introDialoguePartTwo);

        // 6. Bring the boss back where he stopped and hand the fight over.
        yield return BeginFightSequence();

        introRoutine = null;
    }

    private IEnumerator FrameArena()
    {
        Vector3 target = CameraCenter();
        float targetFov = FitFieldOfView();

        float t = 0f;
        while (t < introDuration)
        {
            if (CutsceneSuspended)
            {
                yield return GameplayFrame();
                continue;
            }
            t += Time.deltaTime;
            float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / Mathf.Max(0.01f, introDuration)));
            if (cam != null)
            {
                cam.transform.position = Vector3.Lerp(savedCameraPosition, target, k);
                cam.fieldOfView = Mathf.Lerp(savedFov, targetFov, k);
            }
            yield return GameplayFrame();
        }

        if (cam != null)
        {
            cam.transform.position = target;
            cam.fieldOfView = targetFov;
        }
    }

    private IEnumerator GameplayFrame()
    {
        // A disabled MonoBehaviour keeps its coroutines alive. Wait on both
        // sides of the frame so ACE, pause, photo mode and a parry cannot be
        // overwritten by a cutscene step.
        while (CutsceneSuspended) yield return null;
        yield return null;
        while (CutsceneSuspended) yield return null;
    }

    private IEnumerator RunDialogue(DialogueAsset dialogue)
    {
        DialogueUI ui = DialogueUI.Instance;
        if (ui == null || dialogue == null) yield break;

        yield return GameplayFrame();
        if (ui == null || !ui.isActiveAndEnabled) yield break;
        ui.StartDialogue(dialogue, null, null, 0);

        // The window closes itself on the last authored line; wait for that.
        while (ui != null && ui.IsOpen)
            yield return GameplayFrame();

        // One extra frame so the click that closed the window does not also
        // skip the first beat of the cutscene.
        yield return GameplayFrame();
    }

    private IEnumerator TransferCameraTo(CharacterBody player)
    {
        if (cam == null) yield break;

        // The lens is captured once and never changed: the shot glides from the
        // boss to the player at exactly the same zoom.
        float fov = cam.fieldOfView;
        Vector3 start = cam.transform.position;

        float side = 1f;
        if (boss != null && player != null)
        {
            float delta = player.Position.x - boss.Position.x;
            if (Mathf.Abs(delta) > 0.01f) side = Mathf.Sign(delta);
        }

        Vector3 goal = player != null ? player.Position + new Vector3(0f, 1.5f, 0f) : CameraCenter();
        goal.z = cam.transform.position.z;

        float duration = Mathf.Max(0.01f, introCameraTransfer);
        float t = 0f;
        while (t < duration)
        {
            if (CutsceneSuspended)
            {
                yield return GameplayFrame();
                continue;
            }
            t += Time.deltaTime;
            float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / duration));
            cam.transform.position = Vector3.Lerp(start, goal, k);
            cam.fieldOfView = fov;
            yield return GameplayFrame();
        }

        cam.transform.position = goal;
        cam.fieldOfView = fov;

        // The boss stopped at the halfway point and must be hidden the moment
        // the next line starts. If the tight lens still contains him, slide the
        // camera further away from him (still at the same zoom) so vanishing is
        // never on screen.
        int guard = 0;
        while (BossInView(cam) && guard < 90)
        {
            if (CutsceneSuspended)
            {
                yield return GameplayFrame();
                continue;
            }
            guard++;
            cam.transform.position += new Vector3(side * 0.08f, 0f, 0f);
            cam.fieldOfView = fov;
            yield return GameplayFrame();
        }
    }

    private bool BossInView(Camera camera)
    {
        if (camera == null || boss == null) return false;
        Vector3 point = camera.WorldToViewportPoint(boss.Position + Vector3.up * 1.5f);
        return point.z > 0f && point.x > -0.02f && point.x < 1.02f &&
               point.y > -0.05f && point.y < 1.05f;
    }

    private IEnumerator BeginFightSequence()
    {
        // The boss was hidden for the last line. Put him back exactly where he
        // stopped instead of teleporting him away from the dramatic beat.
        if (boss != null)
        {
            Vector3 spawn = introStopPosition;
            spawn.z = boss.transform.position.z;
            boss.gameObject.SetActive(true);
            boss.SpawnAt(spawn);
        }

        if (bossHealth != null)
        {
            bossHealth.BeginFight();
            healthUI = BossHealthUI.Create(bossHealth);
            if (healthUI != null) healthUI.Show();
        }

        // Settle back onto the arena framing while the boss is already on screen.
        Vector3 target = CameraCenter();
        float targetFov = FitFieldOfView();
        fightFov = targetFov;
        fightFovCaptured = true;
        Vector3 start = cam != null ? cam.transform.position : target;
        float startFov = cam != null ? cam.fieldOfView : savedFov;

        float duration = Mathf.Max(0.01f, introDuration * 0.7f);
        float t = 0f;
        while (t < duration)
        {
            if (CutsceneSuspended)
            {
                yield return GameplayFrame();
                continue;
            }
            t += Time.deltaTime;
            float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / duration));
            if (cam != null)
            {
                cam.transform.position = Vector3.Lerp(start, target, k);
                cam.fieldOfView = Mathf.Lerp(startFov, targetFov, k);
            }
            yield return GameplayFrame();
        }

        if (cam != null)
        {
            cam.transform.position = target;
            cam.fieldOfView = targetFov;
        }

        while (CutsceneSuspended) yield return null;
        state = State.Fighting;
        if (boss != null) boss.BeginCombat();
        StartBattleMusic();

        // Hand movement back to the player once the fight has actually started.
        if (weBlockedInput)
        {
            weBlockedInput = false;
            GameFlow.InputBlocked = false;
        }

        // The intro is over: the gameplay HUD fades back in for the fight.
        HudPresence.SetCutsceneHidden(false);
    }

    /// <summary>
    /// Quick dive onto the boss before he starts running, so the first half of
    /// the charge is already filmed from a very close angle.
    /// </summary>
    private IEnumerator FocusBossForIntro()
    {
        if (cam == null || boss == null) yield break;

        Vector3 start = cam.transform.position;
        float startFov = cam.fieldOfView;
        Vector3 goal = boss.Position + new Vector3(0f, 1.6f, 0f);
        goal.z = cam.transform.position.z;

        float duration = Mathf.Max(0.01f, introBossFocusTime);
        float t = 0f;
        while (t < duration)
        {
            if (CutsceneSuspended)
            {
                yield return GameplayFrame();
                continue;
            }
            t += Time.deltaTime;
            float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / duration));
            cam.transform.position = Vector3.Lerp(start, goal, k);
            cam.fieldOfView = Mathf.Lerp(startFov, introBossFov, k);
            yield return GameplayFrame();
        }

        cam.transform.position = goal;
        cam.fieldOfView = introBossFov;
    }

    private void FollowBossForIntro()
    {
        if (CutsceneSuspended || cam == null || boss == null) return;

        Vector3 goal = boss.Position + new Vector3(0f, 1.6f, 0f);
        goal.z = cam.transform.position.z;
        float k = 1f - Mathf.Exp(-introBossFollowLerp * Time.deltaTime);
        cam.transform.position = Vector3.Lerp(cam.transform.position, goal, k);
        cam.fieldOfView = Mathf.Lerp(cam.fieldOfView, introBossFov, k);
    }

    private static CharacterBody ActivePlayerBody()
    {
        MergeController merge = MergeController.Instance;
        if (merge != null)
        {
            if (merge.IsMerged && merge.Love != null) return merge.Love;
            if (merge.Blu != null && merge.Blu.gameObject.activeInHierarchy) return merge.Blu;
            if (merge.Rose != null && merge.Rose.gameObject.activeInHierarchy) return merge.Rose;
        }

        PlayerHealth health = PlayerHealth.Instance;
        return health != null ? health.GetComponent<CharacterBody>() : null;
    }

    // --------------------------------------------------------------- music ---

    private AudioClip ResolveBattleMusic()
    {
        if (battleMusic != null) return battleMusic;
        return Resources.Load<AudioClip>("Music/BossBattle");
    }

    private void EnsureMusicSource()
    {
        if (musicSource != null) return;

        GameObject host = new GameObject("BossBattleMusic");
        host.transform.SetParent(transform, false);
        musicSource = host.AddComponent<AudioSource>();
        musicSource.playOnAwake = false;
        musicSource.loop = true;
        musicSource.spatialBlend = 0f;
        musicSource.volume = Mathf.Clamp01(battleMusicVolume);
        GameAudio.SetSourcePitch(musicSource, 1f);
    }

    private void StartBattleMusic()
    {
        AudioClip clip = ResolveBattleMusic();
        if (clip == null) return;

        EnsureMusicSource();
        musicSource.clip = clip;
        musicSource.loop = true;
        GameAudio.SetSourcePitch(musicSource, 1f);
        musicSource.Play();
    }

    private void StopBattleMusic()
    {
        if (musicSource == null) return;
        musicSource.Stop();
    }


    private void Update()
    {
        if (fightStartPending && !CutsceneSuspended)
        {
            fightStartPending = false;
            if (state == State.Dormant) StartFight();
        }
        if (replaySuspended && !CutsceneSuspended)
        {
            replaySuspended = false;
            if (state == State.Fighting)
            {
                ActiveFight = this;
                StartBattleMusic();
            }
        }
        if (CutsceneSuspended) return;
        if (state != State.Fighting) return;

        // A dead player should not leave the arena permanently input-locked.
        if (bossHealth != null && bossHealth.Defeated) return;
        if (PlayerHealth.Instance != null && PlayerHealth.Instance.BothDead)
        {
            // Let the death screen own the frame again.
            if (weBlockedInput)
            {
                weBlockedInput = false;
                GameFlow.InputBlocked = false;
            }
        }
    }

    private void LateUpdate()
    {
        if (CutsceneSuspended) return;
        if (state == State.Fighting)
        {
            // Photo mode owns the camera: the arena must not snap it back to
            // the fight frame while the player is panning. The world is frozen
            // anyway, so only skip the camera/clamp work.
            if (GameFlow.PhotoMode) return;

            if (cam != null)
            {
                cam.transform.position = CameraCenter();

                // Re-assert the battle lens. A parry writes its own FOV and then
                // asks the shared building zoom to reapply its value; that used
                // to restore the pre-fight FOV, so the camera stayed zoomed in
                // after the first parry. The arena owns the lens during the fight.
                if (fightFovCaptured && !PlayerShield.IsParrying && !GameFlow.Paused)
                {
                    cam.fieldOfView = fightFov;
                }
            }
            ClampFightersInsideArena();
        }
        else if (state == State.Escape && !GameFlow.PhotoMode)
        {
            FollowBossCutscene();
        }
    }

    // ------------------------------------------------------------- camera ---

    private Vector3 CameraCenter()
    {
        Vector3 c = transform.position + cameraOffset;
        return new Vector3(c.x, c.y, savedCameraPosition.z + cameraOffset.z);
    }

    private float FitFieldOfView()
    {
        if (cam == null) return savedFov;
        if (cameraFovOverride > 1f) return cameraFovOverride;

        Bounds bounds = ArenaBounds();
        float cameraZ = savedCameraPosition.z + cameraOffset.z;
        float distance = Mathf.Max(0.5f, Mathf.Abs(cameraZ - bounds.center.z));
        float halfHeight = bounds.extents.y * cameraPadding;
        float halfWidth = bounds.extents.x * cameraPadding;
        float tan = Mathf.Max(halfHeight / distance, halfWidth / (Mathf.Max(0.1f, cam.aspect) * distance));
        return Mathf.Clamp(2f * Mathf.Atan(tan) * Mathf.Rad2Deg, 25f, 110f);
    }

    private void CacheCameraAndFollow()
    {
        cam = Camera.main;
        if (cam == null) cam = FindAnyObjectByType<Camera>();
        if (cam != null)
        {
            savedCameraPosition = cam.transform.position;
            savedCameraRotation = cam.transform.rotation;
            savedFov = cam.fieldOfView;
        }

        followCameras = FindObjectsByType<FollowCamera>(FindObjectsInactive.Include);
        followCameraStates = new bool[followCameras.Length];
        for (int i = 0; i < followCameras.Length; i++)
        {
            if (followCameras[i] == null) continue;
            followCameraStates[i] = followCameras[i].enabled;
            followCameras[i].enabled = false;
        }
    }

    private void RestoreCameraAndFollow()
    {
        if (followCameras != null && followCameraStates != null)
        {
            for (int i = 0; i < followCameras.Length && i < followCameraStates.Length; i++)
            {
                if (followCameras[i] == null) continue;
                followCameras[i].enabled = followCameraStates[i];
            }
        }
        followCameras = null;
        followCameraStates = null;

        if (cam != null)
        {
            cam.transform.SetPositionAndRotation(savedCameraPosition, savedCameraRotation);
            cam.fieldOfView = savedFov;
        }
        fightFovCaptured = false;
        cam = null;
    }

    private void FollowBossCutscene()
    {
        if (CutsceneSuspended || cam == null || boss == null) return;

        Vector3 goal = boss.Position + new Vector3(0f, 1.6f, 0f);
        goal.z = cam.transform.position.z;
        float k = 1f - Mathf.Exp(-cutsceneFollowLerp * Time.deltaTime);
        cam.transform.position = Vector3.Lerp(cam.transform.position, goal, k);
        cam.fieldOfView = Mathf.Lerp(cam.fieldOfView, cutsceneFollowFov, k);
    }

    // -------------------------------------------------------------- arena ---

    private Bounds ArenaBounds()
    {
        if (arenaCollider != null && arenaCollider.enabled)
            return arenaCollider.bounds;

        return new Bounds(transform.position, new Vector3(arenaWidth, arenaHeight, arenaDepth));
    }

    private void ClampFightersInsideArena()
    {
        Bounds bounds = ArenaBounds();
        MergeController merge = MergeController.Instance;
        if (merge != null)
        {
            ClampBody(merge.Love, bounds);
            ClampBody(merge.Blu, bounds);
            ClampBody(merge.Rose, bounds);
        }
        if (boss != null) ClampBody(boss.Body, bounds);
    }

    private static void ClampBody(CharacterBody body, Bounds bounds)
    {
        if (body == null || !body.gameObject.activeInHierarchy) return;

        Collider col = body.ActiveCollider;
        Vector3 p = body.Body.position;

        // Use the collider's offset from the root instead of half extents: the
        // character root sits near the head of the tall model, so clamping by
        // half-height would lift the body a little every frame.
        float leftOffset = col != null ? p.x - col.bounds.min.x : 0.6f;
        float rightOffset = col != null ? col.bounds.max.x - p.x : 0.6f;
        float bottomOffset = col != null ? p.y - col.bounds.min.y : 2.4f;
        float topOffset = col != null ? col.bounds.max.y - p.y : 2.4f;

        float minX = bounds.min.x + leftOffset;
        float maxX = bounds.max.x - rightOffset;
        float minY = bounds.min.y + bottomOffset;
        float maxY = bounds.max.y - topOffset;
        if (minX > maxX) { float mid = (minX + maxX) * 0.5f; minX = maxX = mid; }
        if (minY > maxY) { float mid = (minY + maxY) * 0.5f; minY = maxY = mid; }

        float nx = Mathf.Clamp(p.x, minX, maxX);
        float ny = Mathf.Clamp(p.y, minY, maxY);
        if (Mathf.Approximately(nx, p.x) && Mathf.Approximately(ny, p.y)) return;

        Vector3 velocity = body.Body.linearVelocity;
        if (!Mathf.Approximately(nx, p.x)) velocity.x = 0f;
        if (!Mathf.Approximately(ny, p.y)) velocity.y = Mathf.Min(velocity.y, 0f);

        Vector3 clamped = new Vector3(nx, ny, p.z);
        body.Body.position = clamped;
        body.transform.position = clamped;
        // Escape/cutscene bodies can be kinematic; their transform is moved
        // above, so do not write a velocity Unity cannot apply.
        if (!body.Body.isKinematic) body.Body.linearVelocity = velocity;
    }

    // ------------------------------------------------------------- escape ---

    /// <summary>Called by BossHealth when Rose reaches her final HP.</summary>
    public void BeginBossEscape()
    {
        if (state == State.Escape || state == State.Done) return;
        if (boss == null) return;

        state = State.Escape;

        // The fight is over; fade the battle track with the boss bar.
        StopBattleMusic();

        if (!GameFlow.InputBlockedWithoutTransition)
        {
            GameFlow.InputBlocked = true;
            weBlockedInput = true;
        }

        HudPresence.SetCutsceneHidden(true);

        Vector3[] points = BuildEscapePoints();
        boss.BeginEscape(points, PitPoint, escapeSpeed);

        // The fight is over: hide the boss bar as soon as the cutscene starts.
        if (healthUI != null) healthUI.Hide();
    }

    public void OnBossEscaped()
    {
        if (state == State.Done) return;
        state = State.Done;
        if (ActiveFight == this) ActiveFight = null;

        if (bossHealth != null) bossHealth.EndFight();
        if (healthUI != null) healthUI.Hide();

        RestoreCameraAndFollow();

        if (weBlockedInput)
        {
            weBlockedInput = false;
            GameFlow.InputBlocked = false;
        }

        HudPresence.SetCutsceneHidden(false);
    }

    private Vector3[] BuildEscapePoints()
    {
        if (escapeWaypointOffsets == null || escapeWaypointOffsets.Length == 0)
            return new[] { transform.position + new Vector3(18f, bossSpawnOffset.y, 0f) };

        Vector3[] points = new Vector3[escapeWaypointOffsets.Length];
        for (int i = 0; i < points.Length; i++)
            points[i] = transform.position + escapeWaypointOffsets[i];
        return points;
    }

    private void OnDisable()
    {
        // ACE disables scripts without deactivating their GameObjects. Keep the
        // arena's fight/cutscene state and camera ownership intact; its coroutines
        // use GameplayFrame to wait until playback has ended.
        if (ReplayManager.IsPlaying)
        {
            replaySuspended = true;
            return;
        }

        if (introRoutine != null)
        {
            StopCoroutine(introRoutine);
            introRoutine = null;
        }
        if (ActiveFight == this) ActiveFight = null;
        StopBattleMusic();
        if (weBlockedInput)
        {
            weBlockedInput = false;
            GameFlow.InputBlocked = false;
        }
        HudPresence.SetCutsceneHidden(false);
        if (cam != null) cam.fieldOfView = savedFov;
        RestoreCameraAndFollow();
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(0.95f, 0.3f, 0.65f, 0.55f);
        Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
        Gizmos.DrawWireCube(Vector3.zero, new Vector3(arenaWidth, arenaHeight, arenaDepth));

        Gizmos.color = new Color(0.3f, 0.9f, 1f, 0.9f);
        Gizmos.DrawWireSphere(bossSpawnOffset, 0.5f);

        Gizmos.color = new Color(1f, 0.85f, 0.25f, 0.9f);
        if (escapeWaypointOffsets != null)
        {
            for (int i = 0; i < escapeWaypointOffsets.Length; i++)
                Gizmos.DrawWireSphere(escapeWaypointOffsets[i], 0.45f);
        }

        Gizmos.color = new Color(0.8f, 0.2f, 1f, 0.9f);
        Gizmos.DrawWireSphere(pitOffset, 0.7f);
    }
}
