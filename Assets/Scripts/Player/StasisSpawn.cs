using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

/// <summary>
/// Spawn intro: the player wakes up trapped inside the stasis crystal.
///
/// While trapped every gameplay action is locked and the body is frozen. A single
/// on-screen hint asks the player to mash the movement keys. Each press cracks the
/// crystal, pulls the camera closer and darkens the world around it; releasing the
/// keys pulls the camera back. When enough presses land the crystal shatters:
/// the camera and lighting snap back instantly, the Crash animation plays, the
/// crystal disappears and twenty shards fly out. Only then does control return.
///
/// The darkening reuses the shared <see cref="BuildingDarkness"/> world dimmer
/// (characters and the marked crystal stay lit), and the camera "approach"
/// is a dolly on the main camera's Z, which <see cref="FollowCamera"/> preserves.
/// </summary>
[DefaultExecutionOrder(-150)]
public class StasisSpawn : MonoBehaviour
{
    [Header("Ссылки")]
    [SerializeField] private MergeController merge;
    [SerializeField] private Transform crystal;

    [Header("Разбитие")]
    [Tooltip("Сколько нажатий движения нужно, чтобы разбить кристалл.")]
    [SerializeField] private int pressesToBreak = 12;
    [Tooltip("Сколько нажатий «сгорает» за секунду без ввода.")]
    [SerializeField] private float chargeDecayPerSecond = 2.5f;
    [Tooltip("Как быстро камера догоняет текущее нажатие.")]
    [SerializeField] private float visualApproachSpeed = 3.5f;

    [Header("Камера и тьма")]
    [Tooltip("Доля глубины камеры в самом близком состоянии (0.5 = вдвое ближе).")]
    [SerializeField, Range(0.2f, 0.95f)] private float closeCameraFraction = 0.5f;
    [Tooltip("Яркость мира в самом тёмном состоянии.")]
    [SerializeField, Range(0.01f, 1f)] private float minBrightness = 0.05f;

    [Header("Шарды")]
    [SerializeField] private int shardCount = 20;
    [SerializeField] private float shardLifetime = 3f;
    [SerializeField] private float shardForce = 6f;

    [Header("Свет кристалла")]
    [SerializeField] private Color crystalLightColor = new Color(0.62f, 0.88f, 1f, 1f);
    [SerializeField] private float crystalLightIntensity = 7f;
    [SerializeField] private float crystalLightRange = 9f;

    private Camera mainCamera;
    private float baselineZ;
    private float charge;
    private float visual;
    private bool active;
    private bool breaking;
    private bool crystalBroken;
    private bool replayManaged;
    private bool replaySuppressed;
    private Light crystalLight;
    private AudioSource audioSource;
    private AudioClip crackClip;
    private GameObject hintRoot;
    private TextMeshProUGUI hintText;
    private Vector3 crystalOffset;
    private bool crystalOffsetCaptured;

    /// <summary>True once the authored stasis crystal has shattered.</summary>
    public bool IsCrystalBroken => crystalBroken;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
    }

    /// <summary>
    /// The stasis runs every time a scene with the authored crystal loads, so a
    /// death reload (or any other scene load) starts the intro again. The
    /// component is only added when the scene does not already have one.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
        HandleMergeScene(Object.FindAnyObjectByType<MergeController>());
    }

    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        MergeController found = Object.FindAnyObjectByType<MergeController>();
        if (found == null || found.gameObject.scene != scene) return;
        HandleMergeScene(found);
    }

    private static void HandleMergeScene(MergeController found)
    {
        if (found == null) return;
        if (SceneManager.GetActiveScene().name == DeathFlow.DeathScene) return;
        if (found.transform.Find("StasisCrystal") == null) return;
        if (found.GetComponent<StasisSpawn>() != null) return;

        found.gameObject.AddComponent<StasisSpawn>();
    }

    private void Awake()
    {
        if (merge == null) merge = GetComponent<MergeController>();
        if (crystal == null) crystal = transform.Find("StasisCrystal");
        EnsureAudio();
        // Replay playback owns stasis timing. Mark the component before Start
        // so physical key presses during scene setup cannot break the crystal.
        replayManaged = ReplayManager.IsPlaying ||
                       ACEReplayArchive.HasPendingReplayFor(SceneManager.GetActiveScene().name);
        if (replayManaged && crystal != null) crystal.gameObject.SetActive(false);
        // Awake runs at sceneLoaded, before the save loader teleports Love to
        // the respawn point, so this is the authored crystal-to-character gap.
        CaptureCrystalOffset();
    }

    private void CaptureCrystalOffset()
    {
        if (crystalOffsetCaptured || crystal == null || merge == null || merge.Love == null) return;
        crystalOffset = crystal.position - merge.Love.transform.position;
        crystalOffsetCaptured = true;
    }

    private void Start()
    {
        if (!replayManaged) BeginStasis();
    }

    private void BeginStasis()
    {
        if (SceneManager.GetActiveScene().name == DeathFlow.DeathScene)
        {
            Destroy(this);
            return;
        }

        if (merge == null || merge.Love == null || crystal == null)
        {
            Destroy(this);
            return;
        }

        crystal.gameObject.SetActive(true);
        // Remember the authored crystal-to-character offset. The save loader
        // teleports Love to the respawn point after this runs, so the crystal
        // follows the body instead of staying at the old spawn.
        CaptureCrystalOffset();

        foreach (Collider collider in crystal.GetComponentsInChildren<Collider>(true))
            if (collider != null) collider.enabled = false;

        if (crystal.GetComponent<BuildingDarknessIgnore>() == null)
            crystal.gameObject.AddComponent<BuildingDarknessIgnore>();

        active = true;
        breaking = false;
        crystalBroken = false;
        charge = 0f;
        visual = 0f;

        PlayerInput.StasisLocked = true;
        SetBodiesFrozen(true);

        CaptureCamera();
        CreateCrystalLight();
        BuildHint();
    }

    /// <summary>
    /// Leaves the spawn intro under replay-timeline control. If no break event
    /// was recorded, remove the authored crystal and unlock the party entirely.
    /// </summary>
    internal void PrepareForReplay(bool keepStasisUntilRecordedBreak)
    {
        replayManaged = true;
        replaySuppressed = !keepStasisUntilRecordedBreak;
        enabled = true;

        if (!keepStasisUntilRecordedBreak)
        {
            crystalBroken = true;
            SuppressStasisForReplay();
            enabled = false;
            return;
        }

        if (!active && !breaking)
            BeginStasis();
        else
        {
            if (crystal != null) crystal.gameObject.SetActive(true);
            PlayerInput.StasisLocked = true;
            SetBodiesFrozen(true);
        }
    }

    /// <summary>Called by ReplayManager at the recorded break timestamp.</summary>
    internal void BreakForReplay()
    {
        if (!replayManaged || replaySuppressed || breaking) return;
        if (!active) BeginStasis();
        if (active) BreakCrystal();
    }

    private void SuppressStasisForReplay()
    {
        bool ownedStasisEffects = active || breaking;
        StopAllCoroutines();
        active = false;
        breaking = false;
        PlayerInput.StasisLocked = false;
        SetBodiesFrozen(false);
        BuildingDarkness.Remove(this);
        if (ownedStasisEffects) BuildingDarkness.ForceRestore();
        RestoreCamera();
        if (crystalLight != null)
        {
            Destroy(crystalLight.gameObject);
            crystalLight = null;
        }
        HideHint();
        if (crystal != null) crystal.gameObject.SetActive(false);
    }

    private void CaptureCamera()
    {
        mainCamera = Camera.main;
        if (mainCamera == null) return;

        baselineZ = mainCamera.transform.position.z;

        // Snap to the character so the intro never starts with the editor camera
        // flying across the world. FollowCamera keeps this position afterwards.
        Transform point = merge.Love.transform.Find("CameraPoint");
        Vector3 anchor = point != null ? point.position : merge.Love.transform.position;
        mainCamera.transform.position = new Vector3(anchor.x, anchor.y, baselineZ);
    }

    private void Update()
    {
        if (!active || breaking || replayManaged || ReplayManager.IsPlaying ||
            EntityAnimationGroup.IsFrozen || GameFlow.Paused || GameFlow.PhotoModePaused) return;

        float dt = Time.deltaTime;

        // Photo mode uses the same movement keys to fly its free camera. P may
        // resume simulation behind that camera, but those keys are camera input,
        // never a request to crack the spawn crystal.
        if (!GameFlow.PhotoMode && PlayerInput.MovementPressedRaw(out _))
        {
            charge += 1f;
            if (charge < pressesToBreak) PlayCrack();
        }
        else
        {
            charge = Mathf.Max(0f, charge - chargeDecayPerSecond * dt);
        }

        charge = Mathf.Clamp(charge, 0f, pressesToBreak);

        float target = pressesToBreak > 0 ? charge / pressesToBreak : 0f;
        visual = Mathf.MoveTowards(visual, target, visualApproachSpeed * dt);

        ApplyDarkness(visual);

        if (charge >= pressesToBreak) BreakCrystal();
    }

    private void LateUpdate()
    {
        // Pause/photo/common freeze own the intro camera. During ACE playback
        // the crystal may still follow the archived body, but the dolly must not.
        if (GameFlow.Paused || GameFlow.PhotoMode ||
            (EntityAnimationGroup.IsFrozen && !EntityAnimationGroup.IsReplayActive)) return;
        FollowCrystal();

        // ReplayManager owns camera input and camera pose. Keep the crystal
        // attached to the player, but never let the intro dolly fight free cam.
        if (replayManaged || ReplayManager.IsPlaying || EntityAnimationGroup.IsReplayActive ||
            !active || breaking || mainCamera == null) return;

        Vector3 position = mainCamera.transform.position;
        position.z = Mathf.Lerp(baselineZ, baselineZ * closeCameraFraction, visual);
        mainCamera.transform.position = position;
    }

    /// <summary>Keeps the stasis crystal wrapped around the live character.</summary>
    private void FollowCrystal()
    {
        if (!active || crystal == null || merge == null || merge.Love == null) return;
        crystal.position = merge.Love.transform.position + crystalOffset;
    }

    private void ApplyDarkness(float amount)
    {
        float brightness = Mathf.Lerp(1f, minBrightness, amount);
        // A very high speed makes the shared dimmer follow our already-smoothed
        // amount exactly; the pull-back on key release stays smooth because it
        // comes from the smoothed value, not from this dimmer.
        BuildingDarkness.Add(this, brightness, 1000f, true, null);
        BuildingDarkness.Step(Time.deltaTime);
    }

    private void BreakCrystal()
    {
        if (breaking || !active) return;
        breaking = true;
        crystalBroken = true;
        // The run clock starts at the authored crystal break, not at scene load.
        // Replay playback must not change the player's real session timer.
        if (!replayManaged && !ReplayManager.IsPlaying) GameRunTimer.Start();
        ReplayManager.RecordEvent("StasisCrystalBroken");

        // The break is instant: no fade, exactly as requested.
        charge = 0f;
        visual = 0f;
        RestoreCamera();
        BuildingDarkness.Remove(this);
        BuildingDarkness.ForceRestore();
        if (crystalLight != null) crystalLight.enabled = false;
        HideHint();

        // Capture the shard look from the still-active crystal, then hide it.
        SpawnShards();
        if (crystal != null) crystal.gameObject.SetActive(false);
        GameSfx.Play("AcidGlass", 0.85f);

        PlayerAnimator animator = merge.Love != null ? merge.Love.GetComponent<PlayerAnimator>() : null;
        float crashLength = animator != null ? animator.PlayCrash() : 0f;
        StartCoroutine(WakeAfter(crashLength));
    }

    private IEnumerator WakeAfter(float crashLength)
    {
        if (crashLength > 0f) yield return new WaitForSeconds(crashLength);

        PlayerAnimator animator = merge.Love != null ? merge.Love.GetComponent<PlayerAnimator>() : null;
        if (animator != null) animator.EndCrash();

        SetBodiesFrozen(false);
        PlayerInput.StasisLocked = false;

        // The crystal is mashed with the movement keys, and crouch is one of
        // them. If it is still held when the crystal shatters the party wakes up
        // short and slow and cannot jump out of the spawn pool, which reads as
        // being stuck. Stand them up as soon as there is room; holding crouch
        // again afterwards still works normally.
        if (merge != null && merge.Love != null)
        {
            merge.Love.crouchHeld = false;
            merge.Love.crouchNeedsRelease = true;
            // CanStandUp probes the whole standing footprint (not a box that a
            // nearby wall could fill), so it is safe to trust here. If a real
            // ceiling is low the party stays crouched, but jumping no longer
            // requires standing, so it can still leave the pool.
            if (merge.Love.IsCrouched && merge.Love.CanStandUp(~0))
            {
                merge.Love.SetCrouched(false);
            }
        }

        RestoreCamera();
        active = false;
        breaking = false;
    }

    private void RestoreCamera()
    {
        if (mainCamera == null) return;
        Vector3 position = mainCamera.transform.position;
        position.z = baselineZ;
        mainCamera.transform.position = position;
    }

    private void SetBodiesFrozen(bool frozen)
    {
        if (merge == null) return;
        if (merge.Love != null) merge.Love.frozen = frozen;
        if (merge.Blu != null) merge.Blu.frozen = frozen;
        if (merge.Rose != null) merge.Rose.frozen = frozen;
    }

    private void CreateCrystalLight()
    {
        Bounds bounds = CrystalBounds();

        GameObject host = new GameObject("StasisCrystalLight");
        host.transform.SetParent(crystal, false);
        host.transform.position = bounds.center;

        Light light = host.AddComponent<Light>();
        light.type = LightType.Point;
        light.color = crystalLightColor;
        light.intensity = crystalLightIntensity;
        light.range = crystalLightRange;
        light.shadows = LightShadows.None;
        light.renderMode = LightRenderMode.Auto;

        // Light both the world layer and the player-model layer, so the crystal
        // and the character stay visible while everything else is darkened.
        UniversalAdditionalLightData data = host.GetComponent<UniversalAdditionalLightData>();
        if (data == null) data = host.AddComponent<UniversalAdditionalLightData>();
        data.renderingLayers = 3u;

        crystalLight = light;
    }

    private Bounds CrystalBounds()
    {
        Bounds bounds = new Bounds(crystal.position, Vector3.zero);
        bool has = false;
        Renderer[] renderers = crystal.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null) continue;
            if (!has)
            {
                bounds = renderer.bounds;
                has = true;
            }
            else
            {
                bounds.Encapsulate(renderer.bounds);
            }
        }
        return bounds;
    }

    private void SpawnShards()
    {
        Bounds bounds = CrystalBounds();
        Material material = null;
        Renderer[] crystalRenderers = crystal.GetComponentsInChildren<Renderer>(true);
        if (crystalRenderers.Length > 0 && crystalRenderers[0] != null)
            material = crystalRenderers[0].sharedMaterial;

        List<Collider> playerColliders = new List<Collider>();
        AddPlayerColliders(merge.Love, playerColliders);
        AddPlayerColliders(merge.Blu, playerColliders);
        AddPlayerColliders(merge.Rose, playerColliders);

        for (int i = 0; i < shardCount; i++)
        {
            GameObject shard = GameObject.CreatePrimitive(PrimitiveType.Cube);
            shard.name = "StasisShard";
            shard.transform.position = bounds.center + Random.insideUnitSphere * 0.6f;
            shard.transform.rotation = Random.rotation;
            shard.transform.localScale = Vector3.one * Random.Range(0.14f, 0.38f);

            Renderer renderer = shard.GetComponent<Renderer>();
            if (renderer != null && material != null) renderer.sharedMaterial = material;

            Collider shardCollider = shard.GetComponent<Collider>();
            // Stasis fragments are visual only and cannot disturb player or camera.
            if (shardCollider != null) shardCollider.enabled = false;
            for (int c = 0; c < playerColliders.Count; c++)
            {
                if (shardCollider != null && playerColliders[c] != null)
                    Physics.IgnoreCollision(shardCollider, playerColliders[c]);
            }

            Rigidbody body = shard.AddComponent<Rigidbody>();
            body.detectCollisions = false;
            Vector3 outward = (shard.transform.position - bounds.center);
            if (outward.sqrMagnitude < 0.0001f) outward = Random.onUnitSphere;
            outward.Normalize();
            body.linearVelocity = outward * Random.Range(shardForce * 0.5f, shardForce)
                                  + Vector3.up * Random.Range(1f, 4f);
            body.angularVelocity = Random.insideUnitSphere * 8f;

            Object.Destroy(shard, shardLifetime + Random.Range(0f, 0.6f));
        }
    }

    private static void AddPlayerColliders(CharacterBody body, List<Collider> target)
    {
        if (body == null) return;
        Collider[] colliders = body.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
            if (colliders[i] != null && colliders[i].enabled) target.Add(colliders[i]);
    }

    private void EnsureAudio()
    {
        audioSource = GetComponent<AudioSource>();
        if (audioSource == null) audioSource = gameObject.AddComponent<AudioSource>();
        audioSource.playOnAwake = false;
        audioSource.loop = false;
        audioSource.spatialBlend = 0f;
        audioSource.dopplerLevel = 0f;
        audioSource.volume = 1f;

        AudioClip source = GameSfx.Clip("PickupShard");
        crackClip = Truncate(source, 0.22f, 0.06f);
    }

    private void PlayCrack()
    {
        if (crackClip == null || audioSource == null) return;
        GameSettings.EnsureLoaded();
        audioSource.PlayOneShot(crackClip, Mathf.Clamp01(0.55f * GameSettings.SfxVolume));
    }

    private static AudioClip Truncate(AudioClip source, float keepSeconds, float releaseSeconds)
    {
        if (source == null) return null;

        int channels = Mathf.Max(1, source.channels);
        int keep = Mathf.Clamp(Mathf.RoundToInt(source.frequency * keepSeconds), 1, source.samples);
        float[] samples = new float[keep * channels];
        source.GetData(samples, 0);

        int release = Mathf.Clamp(Mathf.RoundToInt(source.frequency * releaseSeconds), 1, keep);
        for (int i = 0; i < keep; i++)
        {
            int fromEnd = keep - i;
            if (fromEnd >= release) continue;
            float gain = fromEnd / (float)release;
            for (int c = 0; c < channels; c++) samples[i * channels + c] *= gain;
        }

        AudioClip clip = AudioClip.Create("StasisCrack", keep, channels, source.frequency, false);
        clip.SetData(samples, 0);
        return clip;
    }

    private void BuildHint()
    {
        if (hintRoot != null) return;

        hintRoot = RuntimeUI.CreateCanvas("StasisHintCanvas", 850);
        RectTransform rect = RuntimeUI.Rect(hintRoot.transform, "Hint");
        RuntimeUI.Place(rect,
            new Vector2(0.5f, 0.17f), new Vector2(0.5f, 0.17f),
            new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1500f, 170f));

        hintText = RuntimeUI.AddText(rect, BuildHintString(), 40f,
            TextAlignmentOptions.Center, new Color(0.86f, 0.95f, 1f, 1f));
        hintText.textWrappingMode = TextWrappingModes.Normal;

        Localization.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged()
    {
        if (hintText != null) hintText.text = BuildHintString();
    }

    private string BuildHintString()
    {
        GameSettings.EnsureLoaded();

        PlayerAction[] order =
        {
            PlayerAction.Jump, PlayerAction.Left, PlayerAction.Crouch, PlayerAction.Right
        };

        System.Text.StringBuilder keys = new System.Text.StringBuilder();
        for (int i = 0; i < order.Length; i++)
        {
            KeyCode key = GameSettings.GetKey(ControlLayout.Player1Standard, order[i]);
            if (key == KeyCode.None) continue;
            if (keys.Length > 0) keys.Append(' ');
            keys.Append(Localization.KeyLabel(key));
        }

        string prefix = Localization.T("Разбей стазис-кристалл: жми");
        return keys.Length == 0 ? prefix : prefix + "\n<size=70%>" + keys + "</size>";
    }

    private void HideHint()
    {
        Localization.LanguageChanged -= OnLanguageChanged;
        if (hintRoot != null) Destroy(hintRoot);
        hintRoot = null;
        hintText = null;
    }

    private void OnDisable()
    {
        // Replay owns teardown while it is active; otherwise a component
        // disabled mid-break must not leave the party frozen and input locked.
        if (replayManaged || (!active && !breaking)) return;
        StopAllCoroutines();
        active = false;
        breaking = false;
        PlayerInput.StasisLocked = false;
        SetBodiesFrozen(false);
        BuildingDarkness.Remove(this);
        BuildingDarkness.ForceRestore();
        RestoreCamera();
        HideHint();
    }

    private void OnDestroy()
    {
        Localization.LanguageChanged -= OnLanguageChanged;

        // Never leave the game locked if the scene unloads mid-intro.
        if (active || breaking)
        {
            PlayerInput.StasisLocked = false;
            SetBodiesFrozen(false);
            BuildingDarkness.Remove(this);
            BuildingDarkness.ForceRestore();
            RestoreCamera();
        }
    }
}
