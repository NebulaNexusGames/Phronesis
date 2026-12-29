using System.Collections.Generic;
using UnityEngine;

[DefaultExecutionOrder(500)]
[RequireComponent(typeof(Rigidbody))]
public class CrystalFrog : MonoBehaviour, IParryableProjectile
{
    private static PhysicsMaterial noStickMaterial;
    public bool IsMother => isMother;
    // Tongue parry mode from prefab: ordinary frog uses Parry (blue star, normal
    // parry, no perfect window — also enforced by EffectiveTongueParryType), and
    // Mother uses PerfectParry (green window + perfect parry). Dash has its own
    // DashParryType: ordinary dash = Parry (parryable), Mother dash = NoParry.
    public ParryType tongueParryType = ParryType.Parry;

    [Header("Режим (true = Матерь кристаляшек)")]
    [SerializeField] private bool isMother;

    [Header("Модель (для разворота)")]
    [SerializeField] private Transform model;

    [Header("Прыжок")]
    [SerializeField] private float jumpInterval = 3f;
    [SerializeField] private float motherJumpInterval = 2f;
    [SerializeField] private float jumpHeight = 2f;
    [SerializeField] private float jumpDistance = 3.2f;
    [SerializeField] private float maxHopSpeed = 8f;
    [SerializeField] private float retreatHopDist = 1.4f;
    [SerializeField] private float backOffTime = 0.9f;
    [SerializeField] private float motherHeightMult = 3f;
    [SerializeField] private float motherDistanceMult = 1.5f;
    [SerializeField] private float motherAttackJumpSpeedMult = 1.8f;
    [SerializeField] private float motherAttackJumpRiseSpeedMult = 1.35f;
    [SerializeField] private float motherAttackJumpGravityMult = 2.5f;
    [SerializeField] private float motherAttackJumpHoverTime = 0.75f;
    [SerializeField] private float motherAttackJumpDropSpeed = 20f;
    [SerializeField] private float dashSpeed = 18f;
    [SerializeField] private float dashDuration = 0.16f;
    [SerializeField] private float motherDashSpeed = 22f;
    [SerializeField] private float motherDashDuration = 0.55f;
    [SerializeField] private float dashCooldown = 4f;
    [SerializeField] private float dashTrailInterval = 0.03f;
    [SerializeField] private float dashTrailLifetime = 0.4f;
    [SerializeField] private float dashTrailSize = 0.65f;

    [Header("Трейл прыжка атаки (только у матери)")]
    [SerializeField] private float motherJumpTrailInterval = 0.04f;
    [SerializeField] private float motherJumpTrailLifetime = 0.5f;
    [SerializeField] private float motherJumpTrailSize = 1f;

    [Header("Зрение и дальность")]
    [SerializeField] private float senseRange = 14f;
    [SerializeField] private float tongueRange = 7f;

    [Header("Язык (LineRenderer)")]
    [SerializeField] private LineRenderer tongueLine;
    [Tooltip("Точка на модели, откуда начинается язык. Если пусто — используется рот по умолчанию.")]
    [SerializeField] private Transform tonguePoint;
    private Vector3 mouthLocal;
    private Vector3 groundLocal;
    private Collider mouthTrigger;
    private bool setup3D;
    private bool tongueParried;
    private bool perfectParryPending;
    private float perfectStarTimer;
    private GameObject blueStarFx;
    private GameObject greenStarFx;
    [SerializeField] private float tongueSpeed = 13f;
    [SerializeField] private float tongueWidth = 0.65f;
    [SerializeField] private float tongueAccelTime = 0.12f;
    [SerializeField] private float tongueRetractSlowdown = 0.4f;
    [SerializeField] private float tongueRadius = 0.15f;
    [SerializeField] private float tongueMaxLength = 12f;
    [SerializeField] private float tongueLifetime = 2f;
    [SerializeField] private float channelTime = 1f;
    [SerializeField] private float tongueCooldownTime = 3f;
    [SerializeField] private float pullSpeed = 2.2f;
    [SerializeField] private float pullRate = 5f;
    [SerializeField] private int playerBiteDamage = 1;

    [Header("Хват рта (урон наносит MouthDamageTrigger)")]
    [Tooltip("Дочерний объект DamageTrigger. Если пусто — ищется по имени.")]
    [SerializeField] private Collider damageTriggerCollider;
    [SerializeField] private Collider grabGhostCollider;
    [SerializeField] private bool requireMouthAnimation = true;
    [SerializeField] private float releaseDuration = 1.5f;
    [SerializeField] private float openMouthDur = 0.4f;
    [SerializeField] private bool debugLog = false;

    [Header("Притягивание жертвы")]
    [SerializeField] private float pullReachRange = 0.5f;
    [SerializeField] private float pullTimeout = 1.5f;
    [Tooltip("Окно одновременного захвата (с): если несколько лягушек схватили одну жертву за это время, одна случайная тянет её к себе, а остальные отпускают и забывают её.")]
    [SerializeField] private float grabContestWindow = 0.35f;
    [Tooltip("На сколько секунд лягушка, отпустившая жертву в пользу другой, забывает про неё и не выбирает её целью.")]
    [SerializeField] private float forgetVictimDuration = 6f;

    [Header("Освобождение спамом WASD")]
    [SerializeField] private int escapePressesRequired = 12;
    [SerializeField] private float escapeWindow = 1.5f;
    [Tooltip("Насколько сильно камера приближается при полном прогрессе освобождения. 1 = без приближения.")]
    [SerializeField, Range(0.3f, 1f)] private float escapeCameraMinZoom = 0.6f;
    private readonly List<KeyCode> escapeKeys = new List<KeyCode>();
    private readonly List<float> escapeTimes = new List<float>();
    private bool victimInsideMouth;
    private float escapeCameraProgress;
    private float escapeLastMashTime;
    private bool escapeCameraReturning;
    private bool escapeZoomActive;

    [Header("Урон при приземлении (Матерь)")]
    [SerializeField] private int motherLandingDamage = 1;
    [SerializeField] private float motherLandingRadius = 1.2f;

    [Header("Спавн кристаляшек (Матерь)")]
    [Tooltip("Префаб ОБЫЧНОЙ кристалягушки (не Матери), которого рожает Матерь. Ссылка работает и вне Resources и имеет приоритет над путём ниже.")]
    [SerializeField] private GameObject normalFrogPrefab;
    [Tooltip("Путь к префабу внутри Resources без .prefab. Используется только если ссылка выше пуста.")]
    [SerializeField] private string childPrefabPath = "";
    [SerializeField] private float spawnInterval = 30f;
    [SerializeField] private float spawnAttackInterval = 30f;
    [SerializeField] private int spawnCount = 1;
    [SerializeField] private float spawnRadius = 1.5f;
    [SerializeField] private float spawnRetryDelay = 0.5f;
    [SerializeField] private float childScale = 0.8f;

    [Header("Проверки")]
    [SerializeField] private float groundCheckDistance = 0.2f;
    [SerializeField] private LayerMask groundMask;
    [SerializeField] private LayerMask wallMask;
    [SerializeField] private LayerMask obstacleMask;
    [SerializeField] private float maxFallDepth = 0.9f;
    [Tooltip("Самый широкий разрыв, через который жаба ещё может перепрыгнуть. Всё шире — разворот.")]
    [SerializeField] private float maxCrossableGap = 0.45f;
    [SerializeField] private float blockedEscapeTime = 1.5f;

    [Header("Остановка после прыжка")]
    [SerializeField] private float minPostJumpPause = 5f;
    [SerializeField] private float maxPostJumpPause = 10f;
    private float nextPostJumpPause;

    [Header("Звуки")]
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip tongueSound;

    [Header("Анимации (имена параметров аниматора)")]
    [SerializeField] private Animator animator;
    [SerializeField] private string jumpAnimParam = "Jump";
    [SerializeField] private string fallAnimParam = "Fall";
    [SerializeField] private string landAnimParam = "Land";
    [SerializeField] private string openMouthAnimParam = "OpenMouth";
    [SerializeField] private string closeMouthAnimParam = "CloseMouth";
    [SerializeField] private string idleAnimParam = "Idle";
    [SerializeField] private string idleOpenMouthAnimParam = "IdleOpenMouth";
    [SerializeField] private string birthAnimParam = "Birth";

    [Header("3D-состояния (в контроллере Anims нет параметров)")]
    [SerializeField] private string jumpState = "Jump";
    [SerializeField] private string fallState = "Fly";
    [SerializeField] private string landState = "Land";
    [SerializeField] private string openMouthState = "MouthOpen";
    [SerializeField] private string openMouthHoldState = "MouthOpenHold";
    [SerializeField] private string closeMouthState = "MouthClose";
    [SerializeField] private string idleState = "Idle";
    [SerializeField] private string dashState = "Dash";
    [SerializeField] private string motherDamageLandState = "DamageLand";

    private enum TongueState
    {
        Ready,
        Extending,
        Pulling,
        Retracting
    }

    private static readonly List<CrystalFrog> FrogRegistry = new List<CrystalFrog>();
    private static readonly RaycastHit[] hopProbeHits = new RaycastHit[12];
    private readonly RaycastHit[] wallProbeHits = new RaycastHit[32];
    private readonly RaycastHit[] groundProbeHits = new RaycastHit[32];

    // Reusable overlap buffers. They grow through DamageQueryFilter when a
    // query returns more hits than the current capacity.
    private Collider[] dashOverlapBuffer;
    private Collider[] tongueOverlapBuffer;
    private Collider[] landingOverlapBuffer;
    private Collider[] senseOverlapBuffer;
    private List<CharacterBody> senseBodies;
    private HashSet<PlayerHealth> landingPlayers;
    private HashSet<MobHealth> landingMobs;

    private Rigidbody body;
    private Collider selfCollider;
    private MobHealth myHealth;
    private GameObject childPrefab;
    private bool childPrefabResolved;
    [SerializeField, HideInInspector] private bool spawnedChild;
    [SerializeField, HideInInspector] private string spawnedSaveId = string.Empty;
    [SerializeField] private float gravityScale = 1f;

    /// <summary>True when this ordinary frog was born from a Mother at runtime.</summary>
    public bool IsSpawnedChild => spawnedChild;

    /// <summary>Stable save identity assigned to a spawned child.</summary>
    public string SpawnedSaveId => spawnedSaveId;

    /// <summary>Returns the child's persistent save identity, assigning one if needed.</summary>
    public string EnsureSpawnedSaveId()
    {
        if (!spawnedChild) return string.Empty;
        if (string.IsNullOrEmpty(spawnedSaveId))
            spawnedSaveId = System.Guid.NewGuid().ToString("N");
        return spawnedSaveId;
    }

    private float jumpTimer;
    private bool isJumping;
    private bool wasAirborne;
    private bool landingDamageDone;
    private float croakTimer;
    private bool damageSubscribed;
    private bool facingRight = true;
    [SerializeField] private float baseYaw = 90f;
    private bool initialized;
    private string current3DState = "";
    private float stateHoldUntil;

    private Transform target;

    private bool channeling;
    private float channelTimer;
    private Vector3 channelAim;
    private float tongueCooldown;
    private float senseTimer;
    private float blockedEscapeTimer;
    private float dashTimer;
    private float dashCooldownTimer;
    private float dashTrailTimer;
    private float motherJumpTrailTimer;
    private bool dashing;
    private bool attackJump;
    private float attackJumpApex;
    private float attackJumpLandX;
    private Transform attackJumpTarget;
    private bool attackJumpApexLocked;
    private bool attackJumpHovering;
    private float attackJumpHoverTimer;
    private Vector3 attackJumpHoverPosition;
    private bool attackJumpRestoreGravity;
    private bool dashHitTarget;
    private float attackRollTimer;
    private enum MotherAttack { Tongue, Dash, Jump }
    private readonly MotherAttack[] motherAttackOrder = new MotherAttack[3];
    private int motherAttackOrderIndex = 3;
    private MotherAttack[] previousMotherAttackOrder;
    private float spawnTimer;
    private int moveDirection = 1;

    private bool trjActive;
    private Vector3 trjStart;
    private float trjVx;
    private float trjVy;
    private float trjG;
    private float trjDuration;
    private bool trjLandFound;
    private float trjLandTime;
    private Vector3 trjLandPoint;
    private float plannedHopDist;

    private TongueState tongueState = TongueState.Ready;
    private bool homingTongue;
    private Transform homingTarget;
    private Vector3 tongueAim;
    private Vector3 tongueRoot;
    private Vector3 tongueTip;
    private Vector3 tongueDir;
    private float tongueTimer;

    private bool grabbedIsPlayer;
    private PlayerHealth grabbedHp;
    private CharacterBody grabbedBody;
    private CharacterBody grabbedDeadCharacter;
    private GameObject grabbedModelObject;
    private bool grabbedModelWasActive;
    private bool grabbedVictimDead;
    private ControlLayout grabbedLayout;
    private int escapeKeyMask;
    private CrystalRoller grabbedRoller;
    private Rigidbody grabbedRb;
    private Collider grabbedCollider;
    private bool grabbedRbUseGravity;
    private bool grabbedRbGravityCached;

    private struct CollisionIgnorePair
    {
        public Collider Frog;
        public Collider Victim;
    }

    private readonly List<CollisionIgnorePair> grabbedIgnorePairs = new List<CollisionIgnorePair>();
    private readonly List<CollisionIgnorePair> pendingRestorePairs = new List<CollisionIgnorePair>();
    private readonly List<Collider> frogColliderBuffer = new List<Collider>();
    private readonly List<Collider> victimColliderBuffer = new List<Collider>();

    private bool mouthOpen;
    private float releaseCooldown;
    private float pullStuckTimer;
    private float grabStartTime = -100f;
    private CharacterBody forgottenBody;
    private CrystalRoller forgottenRoller;
    private Transform forgottenTarget;
    private float forgottenTimer;
    private bool releasedThisGrab;
    private float openMouthTimer;

    private PlayerHealth pendingHp;
    private CrystalRoller pendingRoller;
    private Collider pendingCollider;

    private void Awake()
    {
        ApplyNoStickMaterial();
        Setup3D();
        InitRuntime(false);
        // Lets MobActivity hide this frog's model while it is off-screen. Its
        // AI keeps running, so it is never asleep when the player comes back.
        MobActivity.Register(this);
    }

    private void ApplyNoStickMaterial()
    {
        if (noStickMaterial == null)
            noStickMaterial = new PhysicsMaterial("MobNoStick")
            {
                dynamicFriction = 0f,
                staticFriction = 0f,
                bounciness = 0f,
                frictionCombine = PhysicsMaterialCombine.Minimum,
                bounceCombine = PhysicsMaterialCombine.Minimum
            };
        Collider[] colliders = GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
            if (colliders[i] != null && !colliders[i].isTrigger)
                colliders[i].material = noStickMaterial;
    }

    private void Update()
    {
        if (EntityAnimationGroup.IsFrozen || PlayerShield.IsParrying) return;
        CheckEscapeMash();
        UpdateEscapeCamera();
    }

    /// <summary>
    /// While the victim is inside the mouth, the camera zooms in as the escape
    /// mash progresses. Releasing the keys (or escaping) lets it return to the
    /// authored view; after a release the return is deliberately faster.
    /// The zoom goes through BuildingCameraZoom so it composes with the normal
    /// building/dialogue FOV instead of fighting it.
    /// </summary>
    private void UpdateEscapeCamera()
    {
        if (!escapeZoomActive)
        {
            if (!victimInsideMouth) return;
            escapeZoomActive = true;
            escapeCameraReturning = false;
        }

        if (victimInsideMouth && escapeKeys.Count > 0 &&
            Time.unscaledTime - escapeLastMashTime > escapeWindow)
            ClearEscapeMash();

        // Keep this frog's zoom owner in sync even when the catch ends while
        // another camera effect (dialogue/building) is active.

        float returnSpeed;
        if (victimInsideMouth)
        {
            // Only a recent mash keeps the zoom in. Idle hands let the camera
            // drift back even before the victim is free.
            bool mashing = Time.unscaledTime - escapeLastMashTime <= 0.25f;
            returnSpeed = mashing ? 0f : 0.8f;
        }
        else
        {
            escapeCameraReturning = true;
            returnSpeed = 3f;
        }

        if (returnSpeed > 0f)
            escapeCameraProgress = Mathf.MoveTowards(escapeCameraProgress, 0f, Time.deltaTime * returnSpeed);

        if (!victimInsideMouth && escapeCameraProgress <= 0.001f)
        {
            BuildingCameraZoom.Remove(this);
            escapeZoomActive = false;
            escapeCameraReturning = false;
            return;
        }

        float zoom = Mathf.Lerp(1f, escapeCameraMinZoom, escapeCameraProgress);
        BuildingCameraZoom.Add(this, zoom, escapeCameraReturning ? 0.08f : 0.12f);
    }

    private void ClearEscapeCamera()
    {
        if (!escapeZoomActive) return;
        BuildingCameraZoom.Remove(this);
        escapeZoomActive = false;
        escapeCameraProgress = 0f;
        escapeCameraReturning = false;
    }

    /// <summary>
    /// All frog logic lives on this object. The authored Model child keeps its
    /// FBX, materials and Animator clips; everything else is added to this
    /// GameObject at Play time. No external bootstrap, helper objects or
    /// components on other scene objects are used.
    /// </summary>
    private void Setup3D()
    {
        if (setup3D) return;
        setup3D = true;

        if (model == null)
            model = FindChild(transform, "Model");
        if (model == null) return;

        // The Animator animates the Model transform itself. Keep Model at its
        // authored local zero transform and move the gameplay root to the
        // authored model transform, exactly like CrystalRoller3DBootstrap.
        // The collider is then offset by the renderer bounds, so the visual
        // frog and the physics frog stay in the same place at every frame.
        Bounds worldBounds = AccumulateBounds(model);
        transform.SetPositionAndRotation(model.position, model.rotation);
        transform.localScale = model.lossyScale;
        // Remember the authored forward yaw so SetFacing can turn the whole
        // root between +X and -X instead of mirroring the depth axis.
        baseYaw = transform.eulerAngles.y;
        model.localPosition = Vector3.zero;
        model.localRotation = Quaternion.identity;
        model.localScale = Vector3.one;

        Bounds local = ToLocalBounds(transform, worldBounds);

        Rigidbody body = GetComponent<Rigidbody>();
        if (body == null) body = gameObject.AddComponent<Rigidbody>();
        body.mass = 1f;
        body.useGravity = true;
        body.linearDamping = 0f;
        body.angularDamping = 0f;
        body.constraints = RigidbodyConstraints.FreezeRotation | RigidbodyConstraints.FreezePositionZ;
        body.collisionDetectionMode = CollisionDetectionMode.Continuous;

        // The frog script must not create, resize or delete body colliders.
        // An authored/user collider is used as-is; if there is none, the frog
        // simply stays without a solid body collider.
        Collider solidCollider = grabGhostCollider != null
            ? grabGhostCollider
            : FindCollider<Collider>(false);
        grabGhostCollider = solidCollider;

        // Weapons and tongue grabs look for MobHealth on the hit collider's
        // parent. The authored frog scene objects only had a Transform, so the
        // health component must be added here, on the frog itself.
        MobHealth health = GetComponent<MobHealth>();
        if (health == null) health = gameObject.AddComponent<MobHealth>();
        myHealth = health;
        ConfigureHealth();

        float scaleY = Mathf.Abs(transform.lossyScale.y);
        if (scaleY < 0.001f) scaleY = 1f;
        float bottom;
        if (solidCollider != null)
            bottom = ToLocalBounds(transform, solidCollider.bounds).min.y;
        else
            bottom = local.center.y - local.size.y * 0.45f;
        groundLocal = new Vector3(local.center.x, bottom + 0.12f / scaleY, local.center.z);
        // The authored FBX looks along local +Z; the root rotation turns that
        // into the gameplay +X direction.
        mouthLocal = new Vector3(local.center.x,
            local.center.y + local.size.y * 0.18f,
            local.center.z + local.size.z * 0.35f);

        if (tonguePoint == null)
            tonguePoint = FindChild(transform, "TonguePoint");

        // Use the authored DamageTrigger instead of creating a mouth collider.
        if (damageTriggerCollider == null)
        {
            Transform triggerObject = FindChild(transform, "DamageTrigger");
            if (triggerObject != null) damageTriggerCollider = triggerObject.GetComponent<Collider>();
        }
        mouthTrigger = damageTriggerCollider;
        if (mouthTrigger != null) mouthTrigger.isTrigger = true;

        MouthDamageTrigger damage = GetComponent<MouthDamageTrigger>();
        if (damage == null) damage = gameObject.AddComponent<MouthDamageTrigger>();
        damage.Configure(this, mouthTrigger);

        if (tongueLine == null) tongueLine = GetComponent<LineRenderer>();
        if (tongueLine == null) tongueLine = gameObject.AddComponent<LineRenderer>();
        tongueLine.useWorldSpace = true;
        tongueLine.positionCount = 2;
        tongueLine.startWidth = tongueWidth;
        tongueLine.endWidth = tongueWidth * 0.7f;
        tongueLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        tongueLine.receiveShadows = false;
        tongueLine.enabled = false;
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null) shader = Shader.Find("Unlit/Color");
        if (shader != null)
        {
            Material mat = new Material(shader);
            mat.color = new Color(1f, 0.28f, 0.72f, 1f);
            tongueLine.material = mat;
        }

        if (audioSource == null) audioSource = GetComponent<AudioSource>();
        if (audioSource == null) audioSource = gameObject.AddComponent<AudioSource>();
        audioSource.playOnAwake = false;
        audioSource.spatialBlend = 0f;

        if (animator == null) animator = GetComponentInChildren<Animator>();
        openMouthState = isMother ? "OpenMouth" : "MouthOpen";
    }

    private void ConfigureHealth()
    {
        MobHealth health = GetComponent<MobHealth>();
        if (health != null) health.ConfigureMaxHp(isMother ? 30 : 15);
    }

    private T FindCollider<T>(bool trigger) where T : Collider
    {
        T[] all = GetComponents<T>();
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i].isTrigger == trigger) return all[i];
        }
        return null;
    }

    private static Transform FindChild(Transform root, string name)
    {
        if (root == null) return null;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform child = root.GetChild(i);
            if (child.name == name) return child;
            Transform nested = FindChild(child, name);
            if (nested != null) return nested;
        }
        return null;
    }

    private static Bounds AccumulateBounds(Transform model)
    {
        Bounds bounds = new Bounds(model.position, Vector3.zero);
        Renderer[] renderers = model.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
            bounds.Encapsulate(renderers[i].bounds);
        if (bounds.size == Vector3.zero || renderers.Length == 0)
            bounds = new Bounds(model.position, Vector3.one);
        return bounds;
    }

    private static Bounds ToLocalBounds(Transform root, Bounds world)
    {
        Vector3 min = root.InverseTransformPoint(world.center);
        Vector3 max = min;
        for (int i = 0; i < 8; i++)
        {
            Vector3 corner = new Vector3(
                (i & 1) == 0 ? world.min.x : world.max.x,
                (i & 2) == 0 ? world.min.y : world.max.y,
                (i & 4) == 0 ? world.min.z : world.max.z);
            corner = root.InverseTransformPoint(corner);
            min = Vector3.Min(min, corner);
            max = Vector3.Max(max, corner);
        }
        return new Bounds((min + max) * 0.5f, max - min);
    }

    private void InitRuntime(bool force)
    {
        if (initialized && !force) return;
        initialized = true;

        body = GetComponent<Rigidbody>();
        if (body != null)
            body.constraints = RigidbodyConstraints.FreezeRotation | RigidbodyConstraints.FreezePositionZ;
        selfCollider = grabGhostCollider != null ? grabGhostCollider : GetComponent<Collider>();
        jumpTimer = JumpInterval() * Random.Range(0.3f, 0.7f);
        spawnTimer = isMother ? 30f : spawnInterval;
        nextPostJumpPause = minPostJumpPause;
        croakTimer = Random.Range(4f, 10f);

        if (tongueLine == null)
            tongueLine = GetComponentInChildren<LineRenderer>();
        InitTongueLine();

        if (animator == null)
            animator = GetComponentInChildren<Animator>();
    }

    private void Start()
    {
        // The trigger belongs to this frog's root. Never rebind another nested
        // frog's trigger while a hierarchy is being cloned or rearranged.
        MouthDamageTrigger trigger = GetComponent<MouthDamageTrigger>();
        if (trigger != null) trigger.SetFrog(this);
    }

    private void OnEnable()
    {
        FrogRegistry.Add(this);
        if (audioSource == null) audioSource = GetComponent<AudioSource>();
        IgnoreAllFrogCollisions();
        MobHealth.Died += OnMobDied;
        // A disabled/re-enabled frog must pick its pose again instead of
        // assuming the cached state is still on screen, and stale triggers
        // from before the disable must not cut into the first Update.
        current3DState = string.Empty;
        stateHoldUntil = 0f;
        if (animator == null) animator = GetComponentInChildren<Animator>(true);
        if (animator != null && AnimatorSafety.EnsureReady(animator))
            AnimatorSafety.ResetTriggers(animator);
    }

    private void OnDisable()
    {
        FrogRegistry.Remove(this);
        MobHealth.Died -= OnMobDied;
        if (damageSubscribed && myHealth != null) myHealth.Damaged -= OnDamaged;
        damageSubscribed = false;
        UnregisterParry();
        EndMotherAttackJump();
        dashing = false;
        stateHoldUntil = 0f;
        current3DState = string.Empty;
        // Dying (MobHealth deactivates this object) must not leave the player
        // frozen in CharacterBody.tongueFrozen with no frog left to release it.
        ReleaseGrabOnDisable();
    }

    private void OnMobDied(MobHealth died)
    {
        // The event fires before MobHealth deactivates this frog, so the drop
        // still uses its authored position: 2x a roller's pile, mother 4x.
        if (died == null || died != myHealth) return;
        // The mother is the same species but bigger; only her croak is lower.
        // All other frog sounds stay identical between the small frogs and her.
        GameSfx.PlayAt(transform.position, "FrogDeathCroak", 0.9f, 1f, 32f, 0.04f);
        LoveShardDropper.Drop(transform.position, isMother ? 4 : 2);
    }

    private void OnDamaged(MobHealth health)
    {
        if (health == null || health != myHealth || health.IsDead) return;
        GameSfx.PlayAt(transform.position + Vector3.up * 0.4f, "FrogHurtCroak", 0.7f);
    }

    private void OnDestroy()
    {
        MobActivity.Unregister(this);
        UnregisterParry();
        ReleaseGrabOnDisable();
    }

    /// <summary>Cheat "AI off": hold position, drop any grabbed target and stop attacking.</summary>
    private void SuspendForCheat()
    {
        EndMotherAttackJump();
        if (tongueState != TongueState.Ready || grabbedBody != null || grabbedRoller != null || grabbedHp != null)
            ReleaseGrabOnDisable();

        channeling = false;
        isJumping = false;
        wasAirborne = false;
        target = null;
        if (body != null && !body.isKinematic)
            body.linearVelocity = new Vector3(0f, body.linearVelocity.y, 0f);
    }

    private void ReleaseGrabOnDisable()
    {
        ClearPending();
        channeling = false;
        tongueState = TongueState.Ready;
        ReleaseGrab(GrabbedVictimHasDied());
        // No FixedUpdate will run after deactivation, so restore every ignored
        // collision pair here instead of deferring it to the pending-restore check.
        RestoreAllCollisionIgnoresImmediate();
        if (tongueLine != null) tongueLine.enabled = false;
    }

    private bool GrabbedVictimHasDied()
    {
        if (grabbedVictimDead) return true;
        if (grabbedIsPlayer)
            return CapturedPlayerHasDied();
        MobHealth rollerHealth = grabbedRoller != null ? grabbedRoller.GetComponent<MobHealth>() : null;
        return rollerHealth != null && rollerHealth.IsDead;
    }

    private bool CapturedPlayerHasDied()
    {
        if (grabbedHp == null || grabbedBody == null) return true;
        MergeController merge = MergeController.Instance;
        if (merge != null && grabbedBody == merge.Love)
            return grabbedHp.BothDead || grabbedHp.DeadCharacter != null;
        return grabbedHp.IsCharacterDead(grabbedBody);
    }

    public static bool TryFrogThreat(Vector3 from, float maxDist, out Vector3 threatPos)
    {
        threatPos = Vector3.zero;
        CrystalFrog best = null;
        float bestSqr = maxDist * maxDist;
        for (int i = 0; i < FrogRegistry.Count; i++)
        {
            CrystalFrog f = FrogRegistry[i];
            if (f == null || !f.gameObject.activeInHierarchy) continue;

            float dSqr = ((Vector3)f.transform.position - from).sqrMagnitude;
            if (dSqr < bestSqr)
            {
                bestSqr = dSqr;
                best = f;
            }
        }
        if (best == null) return false;
        threatPos = best.transform.position;
        return true;
    }

    private void FixedUpdate()
    {
        // ACE, the common entity freeze and scripted cutscenes own kinematic
        // bodies. Do not let normal AI write velocity underneath them.
        if (EntityAnimationGroup.IsFrozen || PlayerShield.IsParrying ||
            body == null || body.isKinematic || ReplayManager.IsPlaying) return;

        float dt = Time.fixedDeltaTime;
        bool grounded = IsGrounded();

        if (dashCooldownTimer > 0f) dashCooldownTimer -= dt;
        if (dashing)
        {
            if (isMother && (target == null || !TargetAlive() || !IsVisibleThreat(target)))
            {
                dashing = false;
                UnregisterParry();
            }
            else
            {
                TickDash(dt);
            }
            if (dashing)
            {
                // The dash state owns the model until the lunge finishes; running
                // the locomotion UpdateAnimations here used to replace it with Idle.
                PlayDashAnimation(false);
                return;
            }
            ReleaseDashHold();
            UpdateAnimations(grounded, false, false);
        }

        if (CheatState.MobsAiDisabled)
        {
            SuspendForCheat();
            return;
        }

        if (!damageSubscribed && myHealth != null)
        {
            myHealth.Damaged += OnDamaged;
            damageSubscribed = true;
        }

        croakTimer -= dt;
        if (croakTimer <= 0f)
        {
            croakTimer = Random.Range(6f, 13f);
            if (!isJumping && tongueState == TongueState.Ready)
                GameSfx.PlayAt(MouthWorld(), "FrogCroak", 0.5f, 1f, 28f, 0.04f,
                    isMother ? 0.70f : 1f);
        }

        if (isJumping)
        {
            if (!grounded) wasAirborne = true;
            if (wasAirborne && grounded)
            {
                bool landedFromAttackJump = attackJump;
                isJumping = false;
                wasAirborne = false;
                trjActive = false;
                EndMotherAttackJump();
                jumpTimer = nextPostJumpPause;
                nextPostJumpPause = nextPostJumpPause >= maxPostJumpPause ? minPostJumpPause : nextPostJumpPause + 1f;
                if (!landingDamageDone)
                {
                    landingDamageDone = true;
                    // The aimed attack jump of the Mother lands with DamageLand;
                    // ordinary hops keep using the regular Land state.
                    if (landedFromAttackJump && isMother) PlayMotherDamageLand();
                    else AnimTrigger(landAnimParam);
                    GameSfx.PlayAt(transform.position, "FrogLandCroak", 0.6f);
                    if (landedFromAttackJump) ApplyMotherLandingDamage();
                }
            }
        }
        else
        {
            wasAirborne = !grounded;
            landingDamageDone = false;
        }

        bool tongueBusy = tongueState != TongueState.Ready;
        if (tongueBusy)
            UpdateTongue(dt);

        if (tongueCooldown > 0f) tongueCooldown -= dt;
        if (jumpTimer > 0f) jumpTimer -= dt;

        if (releaseCooldown > 0f)
        {
            releaseCooldown -= dt;
            if (releaseCooldown <= 0f)
                releasedThisGrab = false;
        }

        // A frog that had to let this victim go to another frog keeps forgetting
        // about her for forgetVictimDuration: no target lock and no channeling.
        if (forgottenTimer > 0f)
        {
            forgottenTimer -= dt;
            if (forgottenTimer <= 0f)
                ClearForgottenVictim();
            else if (target != null && TargetMatchesForgotten(target))
            {
                target = null;
                channeling = false;
            }
        }

        senseTimer -= dt;
        if (blockedEscapeTimer > 0f)
            blockedEscapeTimer -= dt;
        if (senseTimer <= 0f)
        {
            senseTimer = 0.25f;
            SenseTarget();
        }

        if (isMother && target != null && !IsVisibleThreat(target))
        {
            target = null;
            channeling = false;
        }

        float vx = 0f;

        if (target != null && TargetAlive())
        {
            float dist = Vector3.Distance((Vector3)transform.position, (Vector3)target.position);
            float reach = TongueReach();

            if (dist <= reach || !isMother)
            {
                if (!tongueBusy && !channeling && tongueCooldown <= 0f && releaseCooldown <= 0f
                    && grounded && !isJumping)
                {
                    if (!isMother && dashCooldownTimer <= 0f && Random.value < 0.18f)
                    {
                        StartDash(target.position.x >= transform.position.x ? 1f : -1f);
                        return;
                    }
                    if (isMother && dashCooldownTimer <= 0f)
                    {
                        MotherAttack attack = NextMotherAttack();
                        if (attack == MotherAttack.Dash)
                        {
                            StartDash(target.position.x >= transform.position.x ? 1f : -1f);
                            return;
                        }
                        if (attack == MotherAttack.Jump)
                        {
                            StartMotherAttackJump(target);
                            return;
                        }
                    }
                    if (!isMother || dashCooldownTimer <= 0f)
                    {
                        channeling = true;
                        channelTimer = channelTime;
                        channelAim = (Vector3)target.position;
                    }
                }

                if (channeling)
                {
                    channelTimer -= dt;
                    if (channelTimer <= 0f)
                    {
                        StartTongue();
                        channeling = false;
                    }
                }
                else if (tongueBusy)
                {
                    vx = 0f;
                }
                else if (isMother && grounded && !isJumping && jumpTimer <= 0f)
                {
                    float hopDir = target.position.x >= transform.position.x ? 1f : -1f;
                    HandleWallAndHop(hopDir, JumpDistance());
                    jumpTimer = JumpInterval();
                }
            }
            else
            {
                channeling = false;
                // Mothers remain reactive and do not close distance to distant
                // threats. Ordinary frogs fire from their current position.
                vx = 0f;
            }
        }
        else
        {
            channeling = false;
            target = null;

            if (!tongueBusy && grounded && !isJumping)
            {
                WallAction act = CheckJumpAhead(moveDirection);
                if (act == WallAction.Turn)
                {
                    EscapeFromWall(moveDirection);
                    jumpTimer = JumpInterval();
                }
                else if (act == WallAction.Jump)
                {
                    Hop(moveDirection, plannedHopDist);
                    jumpTimer = JumpInterval();
                }
                else if (act == WallAction.Back)
                {
                    RetreatFromWall(moveDirection);
                    jumpTimer = JumpInterval();
                }
                else if (ObstacleAhead(moveDirection))
                {
                    HandleWallAndHop(moveDirection, JumpDistance());
                    jumpTimer = JumpInterval();
                }
                else if (jumpTimer <= 0f)
                {
                    Hop(moveDirection, plannedHopDist);
                    jumpTimer = JumpInterval();
                }
                else
                {
                    vx = moveDirection * 0.5f;
                }
            }
        }

        if (jumpTimer > 0f)
            vx = 0f;

        if (!isJumping)
            body.linearVelocity = new Vector3(tongueBusy ? 0f : vx, body.linearVelocity.y, 0f);

        if (attackJump && isJumping)
        {
            TickMotherJumpTrail(dt);
            TickMotherAttackJump(dt);
        }

        float faceX = vx;
        if (!IsPulling())
        {
            if (target != null && TargetAlive())
                faceX = target.position.x >= transform.position.x ? 1f : -1f;
            else if (grabbedBody != null)
                faceX = grabbedBody.transform.position.x >= transform.position.x ? 1f : -1f;
            else if (grabbedRoller != null)
                faceX = grabbedRoller.transform.position.x >= transform.position.x ? 1f : -1f;
        }

        EnsureFacing(faceX);

        bool airborne = !grounded;
        bool falling = airborne && body.linearVelocity.y < -0.01f;
        bool jumping = airborne && body.linearVelocity.y > 0.01f;
        UpdateAnimations(grounded, jumping, falling);

        if (!tongueBusy && tongueLine != null && tongueLine.enabled)
        {
            tongueLine.enabled = false;
        }

        if (tongueState == TongueState.Pulling)
            RefreshGrabbedCollisionIgnores();
        RestorePendingCollisionIgnores();

        if (isMother)
        {
            bool inAttack = channeling || tongueBusy || IsAttackingTarget();
            spawnTimer -= dt;
            if (spawnTimer <= 0f)
            {
                if (CanGiveBirth())
                {
                    spawnTimer = 30f;
                    SpawnChildren();
                }
                else
                {
                    spawnTimer = spawnRetryDelay;
                }
            }
        }
    }

    private float JumpInterval() { return isMother ? motherJumpInterval : jumpInterval; }
    private float JumpHeight() { return jumpHeight * (isMother ? motherHeightMult : 1f); }
    private float JumpDistance() { return jumpDistance * (isMother ? motherDistanceMult : 1f); }
    private float TongueReach() { return Mathf.Max(tongueRange, tongueMaxLength); }

    private bool IsPulling()
    {
        return tongueState == TongueState.Pulling;
    }

    private float TargetDirX()
    {
        if (target == null) return moveDirection;
        return target.position.x >= transform.position.x ? 1f : -1f;
    }

    private void EnsureFacing(float vx)
    {
        if (vx > 0.01f && !facingRight) SetFacing(true);
        else if (vx < -0.01f && facingRight) SetFacing(false);
    }

    // The authored FBX faces along local +Z. With the authored root yaw of 90
    // that is world +X. Mirroring Model.localScale.x only changed depth, so the
    // frog could attack backwards. Turn the whole frog root instead; the
    // Animator only drives the Model child, so this rotation survives.
    private void SetFacing(bool right)
    {
        facingRight = right;
        Quaternion rot = Quaternion.Euler(0f, baseYaw + (right ? 0f : 180f), 0f);
        // Apply to the Transform as well so the visual and the mouth/mouth
        // trigger point at the target in the same frame, not a physics step later.
        transform.rotation = rot;
        if (body != null) body.rotation = rot;
    }

    private bool HasParam(string name)
    {
        return AnimatorSafety.HasParameter(animator, name);
    }

    // The controllers in Assets/Anims use named states with no parameters, so
    // the legacy bool/trigger calls are translated to Animator.Play(state).
    private string StateForParam(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (name == jumpAnimParam) return jumpState;
        if (name == fallAnimParam) return fallState;
        if (name == landAnimParam) return landState;
        if (name == openMouthAnimParam) return openMouthState;
        if (name == closeMouthAnimParam) return closeMouthState;
        if (name == idleOpenMouthAnimParam) return openMouthHoldState;
        if (name == idleAnimParam) return idleState;
        return null;
    }

    private void PlayState(string state, float hold, bool force = false)
    {
        if (EntityAnimationGroup.IsFrozen) return;
        if (animator == null || string.IsNullOrEmpty(state)) return;
        // FixedUpdate can run several times before the Animator evaluates a
        // Play() call. Asking GetCurrentAnimatorStateInfo here reported the old
        // state and restarted Fly at time 0 every step, so the clip looked like
        // a stuttering first frame. Track the requested state ourselves.
        if (!force && state == current3DState) return;
        if (!AnimatorSafety.Play(animator, state)) return;
        current3DState = state;
        stateHoldUntil = Time.time + hold;
        ReplayManager.RecordActorAction(this, "AnimationState", state, hold);
    }

    private bool StateLocked(string name)
    {
        return Time.time < stateHoldUntil &&
               (name == idleAnimParam || name == idleOpenMouthAnimParam ||
                name == fallAnimParam || name == landAnimParam);
    }

    private void AnimBool(string name, bool value)
    {
        if (HasParam(name))
        {
            AnimatorSafety.SetBool(animator, name, value);
            return;
        }
        if (!value || StateLocked(name)) return;
        string state = StateForParam(name);
        if (string.IsNullOrEmpty(state)) return;
        // Keep Idle from cutting into the fall clip. The authored Fly clip loops;
        // holding this state for one full clip length lets it play through and
        // repeat before any grounded pose can take over.
        float hold = name == fallAnimParam ? ClipLength(state) : 0f;
        PlayState(state, hold);
    }

    private float ClipLength(string state)
    {
        if (animator == null || animator.runtimeAnimatorController == null) return 0f;
        AnimationClip[] clips = animator.runtimeAnimatorController.animationClips;
        if (clips == null) return 0f;
        for (int i = 0; i < clips.Length; i++)
        {
            if (clips[i] != null && clips[i].name == state)
                return Mathf.Max(0.1f, clips[i].length);
        }
        return 0f;
    }

    private void AnimTrigger(string name)
    {
        if (EntityAnimationGroup.IsFrozen) return;
        ReplayManager.RecordActorAction(this, "AnimationTrigger", name);
        // Every mouth action has its own croak-derived sound. The clip plays
        // before the animator early-outs, so it works with authored triggers,
        // named states and missing parameters alike.
        if (name == openMouthAnimParam)
            GameSfx.PlayAt(MouthWorld(), "FrogMouthOpen", 0.5f, 1f, 24f);
        else if (name == closeMouthAnimParam)
            GameSfx.PlayAt(MouthWorld(), "FrogMouthClose", 0.3f, 1f, 24f);

        if (HasParam(name))
        {
            AnimatorSafety.SetTrigger(animator, name, true);
            return;
        }
        string state = StateForParam(name);
        if (string.IsNullOrEmpty(state)) return;

        float hold = 0f;
        if (name == landAnimParam) hold = 0.35f;
        else if (name == openMouthAnimParam || name == closeMouthAnimParam) hold = 0.42f;
        // One-shot actions must replay even when the Animator still reports the
        // same state from a previous trigger.
        PlayState(state, hold, true);
    }

    /// <summary>Applies authoritative mob actions recorded in a v2 command replay.</summary>
    public bool ApplyReplayAction(ReplayEvent replayEvent)
    {
        if (replayEvent == null) return false;
        string action = replayEvent.action;
        switch (action)
        {
            case "FrogJump":
                if (!attackJump)
                    Hop(replayEvent.detail == "Right" ? 1f : -1f,
                        Mathf.Max(0f, replayEvent.value), true);
                return true;
            case "FrogDash":
                StartDash(replayEvent.detail == "Right" ? 1f : -1f, true);
                return true;
            case "MotherAttackJump":
                if (isMother && replayEvent.hasTargetPosition)
                {
                    Transform visibleTarget = target != null && IsVisibleThreat(target) ? target : null;
                    StartMotherAttackJumpAt(replayEvent.targetPosition, visibleTarget,
                        Mathf.Max(0.1f, replayEvent.value), true);
                }
                return true;
            case "MotherAttackDrop":
                StartMotherAttackDrop(true);
                return true;
            case "TongueStarted":
                if (replayEvent.hasTargetPosition && tongueState == TongueState.Ready)
                {
                    channelAim = replayEvent.targetPosition;
                    StartTongue();
                }
                return true;
            case "SpawnChild":
                if (isMother && replayEvent.hasTargetPosition)
                {
                    GameObject prefab = ResolveChildPrefab();
                    Quaternion rotation = prefab != null ? prefab.transform.rotation : Quaternion.identity;
                    CrystalFrog child = CreateRestoredChild(replayEvent.targetPosition, rotation,
                        Mathf.Max(0.01f, replayEvent.value), System.Guid.NewGuid().ToString("N"));
                    if (child != null)
                        ReplayManager.RegisterCommandReplayActor(child.transform);
                }
                return true;
            case "AnimationState":
                ApplyReplayAnimationState(replayEvent.detail, replayEvent.value);
                return true;
            case "AnimationTrigger":
                if (animator == null || string.IsNullOrEmpty(replayEvent.detail)) return true;
                if (HasParam(replayEvent.detail))
                {
                    AnimatorSafety.SetTrigger(animator, replayEvent.detail, true);
                }
                else
                {
                    string state = StateForParam(replayEvent.detail);
                    if (!string.IsNullOrEmpty(state))
                    {
                        float hold = replayEvent.detail == landAnimParam ? 0.35f
                            : replayEvent.detail == openMouthAnimParam ||
                              replayEvent.detail == closeMouthAnimParam ? 0.42f : 0f;
                        PlayState(state, hold, true);
                    }
                }
                return true;
            default:
                return false;
        }
    }

    private void ApplyReplayAnimationState(string state, float hold)
    {
        if (animator == null || string.IsNullOrEmpty(state)) return;
        if (!AnimatorSafety.Play(animator, state)) return;
        current3DState = state;
        stateHoldUntil = Time.time + Mathf.Max(0f, hold);
    }

    private void AnimFloat(string name, float value)
    {
        if (HasParam(name))
            AnimatorSafety.SetFloat(animator, name, value);
    }

    private void UpdateAnimations(bool grounded, bool jumping, bool falling)
    {
        if (EntityAnimationGroup.IsFrozen || animator == null) return;
        AnimBool(jumpAnimParam, jumping);
        AnimBool(fallAnimParam, falling);

        bool idleOpen = (tongueState == TongueState.Pulling && !victimInsideMouth) ||
                        tongueState == TongueState.Extending ||
                        tongueState == TongueState.Retracting;
        // Keep the locomotion idle parameter from immediately replacing the
        // close-mouth one-shot after the tongue has pulled a victim in.
        bool holdingVictim = tongueState == TongueState.Pulling && grabbedIsPlayer && victimInsideMouth;
        bool idle = !idleOpen && !holdingVictim && grounded && !jumping && !falling;
        AnimBool(idleOpenMouthAnimParam, idleOpen);
        AnimBool(idleAnimParam, idle);
    }

public void OnMouthOpened()
    {
        mouthOpen = true;
    }

    public void OnMouthClosed()
    {
        mouthOpen = false;
    }

    public CharacterBody GrabbedCharacter => grabbedBody;
    public CrystalRoller GrabbedRoller => grabbedRoller;
    public bool VictimInsideMouth => victimInsideMouth;
    public bool GrabbedVictimDead => grabbedVictimDead;
    public bool IsGrabbedTargetAlive() => grabbedIsPlayer ? GrabbedAlive() : grabbedRoller != null && grabbedRoller.gameObject.activeInHierarchy;

    public bool TryGetGrabbedModelInitialState(GameObject model, out bool wasActive)
    {
        wasActive = false;
        if (model == null || model != grabbedModelObject) return false;
        wasActive = grabbedModelWasActive;
        return true;
    }

    public void SetMouthVictimInside(bool inside)
    {
        inside = inside && tongueState == TongueState.Pulling &&
                 (grabbedIsPlayer ? grabbedBody != null : grabbedRoller != null);
        if (victimInsideMouth == inside) return;
        victimInsideMouth = inside;
        if (inside)
        {
            if (grabbedModelObject != null) grabbedModelObject.SetActive(false);
            if (grabbedIsPlayer)
            {
                mouthOpen = false;
                AnimTrigger(closeMouthAnimParam);
            }
        }
        else if (grabbedModelObject != null)
        {
            grabbedModelObject.SetActive(grabbedModelWasActive);
        }
        if (!inside)
        {
            ClearEscapeMash();
            escapeCameraProgress = 0f;
        }
    }

    public bool IsReleasing()
    {
        return releaseCooldown > 0f;
    }

    public bool IsPlayerVictim(PlayerHealth hp)
    {
        return grabbedIsPlayer && grabbedHp == hp;
    }

    public static void NotifyCapturedPlayerCharacterDied(PlayerHealth hp, CharacterBody fallenBody)
    {
        if (hp == null || fallenBody == null) return;
        for (int i = FrogRegistry.Count - 1; i >= 0; i--)
        {
            CrystalFrog frog = FrogRegistry[i];
            if (frog == null || !frog.IsPlayerVictim(hp)) continue;
            frog.OnCapturedCharacterDied(fallenBody);
        }
    }

    public bool IsRollerVictim(MobHealth mh)
    {
        if (grabbedIsPlayer || grabbedRoller == null || mh == null) return false;
        MobHealth grabbedMobHp = grabbedRoller.GetComponent<MobHealth>();
        return grabbedMobHp != null && grabbedMobHp == mh;
    }

    public void ReleaseFromMouth()
    {
        if (tongueState != TongueState.Pulling) return;
        CompleteGrabRelease(GrabbedVictimHasDied());
    }

    public void OnCapturedCharacterDied(CharacterBody fallenBody)
    {
        if (tongueState != TongueState.Pulling || !grabbedIsPlayer ||
            grabbedHp == null || fallenBody == null) return;

        MergeController merge = MergeController.Instance;
        bool capturedLove = merge != null && grabbedBody == merge.Love;
        bool belongsToCapture = fallenBody == grabbedBody ||
                                (capturedLove && grabbedHp.DeadCharacter == fallenBody);
        if (!belongsToCapture) return;

        grabbedDeadCharacter = fallenBody;
        grabbedVictimDead = true;
        if (capturedLove && !merge.IsMerged)
        {
            CharacterBody survivor = grabbedHp.BluHp > 0 ? merge.Blu
                : grabbedHp.RoseHp > 0 ? merge.Rose : null;
            if (survivor != null && survivor.gameObject.activeInHierarchy)
            {
                // ForceSplit hands the halves over at Love's tongue position,
                // but the freshly activated survivor can still sit on a stale
                // prefab spot there. Put it exactly where the split belongs so
                // the mouth trigger keeps seeing it, then spit only the corpse.
                Vector3 capturedAt = grabbedRb != null ? grabbedRb.position
                                     : grabbedBody != null ? grabbedBody.Position
                                        : tongueTip;
                merge.PlaceHalvesAt(capturedAt);
                EjectPlayerCorpse(merge.Love, fallenBody);
                RebindCaptureToSurvivor(survivor);
                return;
            }
        }

        CompleteGrabRelease(true);
    }

    private void CompleteGrabRelease(bool victimDied)
    {
        if (victimDied && grabbedDeadCharacter == null && grabbedHp != null)
            grabbedDeadCharacter = grabbedHp.DeadCharacter;
        ReleaseGrab(victimDied);
        tongueState = TongueState.Ready;
        tongueCooldown = tongueCooldownTime;
        mouthOpen = false;
        AnimTrigger(closeMouthAnimParam);
        StartReleaseCooldown();
        ClearEscapeMash();
        UnregisterParry();
        UpdateTongueLine(false);
    }

    private void EjectPlayerCorpse(CharacterBody caughtBody, CharacterBody fallenBody)
    {
        if (grabbedHp == null || caughtBody == null || fallenBody == null) return;
        float direction = facingRight ? 1f : -1f;

        if (!isMother)
        {
            // Ordinary frog only (isMother == false): corpse bursts out of her open
            // mouth along her facing direction, flies in one clear arc on the
            // camera side of her silhouette and lands lying on the real floor on
            // her gameplay Z lane, where the survivor can revive it.
            Vector3 frogRoot = transform.position;
            Vector3 mouth = MouthWorld();
            // spitStart = initial body-center world position: at mouth height,
            // 1.3m forward along her facing direction (at her mouth opening) and
            // 3m toward Main Camera on Z (in front of her front body plane) so
            // frog meshes never hide the body on frame 0. EjectSimple sets the
            // soles onto startFloorY (>= real floor on frog's lane) and flies to
            // spitLanding.x on frog's lane Z (landingReference.z).
            Vector3 spitStart = new Vector3(
                frogRoot.x + direction * 1.3f,
                mouth.y,
                mouth.z - 3.0f);
            Vector3 spitLanding = new Vector3(frogRoot.x + direction * 6.4f, frogRoot.y, frogRoot.z);
            // simpleArc uses position targets (velocity is unused on this path).
            grabbedHp.EjectCorpse(caughtBody, fallenBody, Vector3.zero, spitStart, true, spitLanding);
            return;
        }

        // Mother keeps her existing corpse spit.
        Vector3 motherLaunchPosition = fallenBody.Position + Vector3.right * direction * 1.15f + Vector3.up * 0.2f;
        Vector3 motherLaunchVelocity = new Vector3(direction * 4.5f, 3.5f, 0f);
        grabbedHp.EjectCorpse(caughtBody, fallenBody, motherLaunchVelocity, motherLaunchPosition);
    }

    private void RebindCaptureToSurvivor(CharacterBody survivor)
    {
        if (survivor == null) return;
        bool wasInsideMouth = victimInsideMouth;
        CharacterBody oldBody = grabbedBody;
        Rigidbody oldRb = grabbedRb;

        RestoreGrabBody();
        if (oldBody != null) oldBody.tongueFrozen = false;
        if (grabbedModelObject != null)
            grabbedModelObject.SetActive(grabbedModelWasActive);
        RestoreGrabbedCollisionIgnores(true);

        // ForceSplit already placed the living half beside the old Love body.
        // Keep that split spot, but make sure it is the tongue's current grab
        // position: teleporting the survivor to the stale rigidbody root of the
        // Love prefab could send it across the level and kill it instantly.
        // When the capture cleanup runs after the split (the tongue victim was
        // Love), grabbedRb still points at the hidden Love prefab whose root
        // sits at a stale authored spot - possibly below the map. Prefer the
        // survivor's real split position, then the cached Love anchor, so the
        // rebind can never teleport the living half under the world.
        Vector3 heldPosition = survivor.Position;
        MergeController merge = MergeController.Instance;
        Rigidbody loveRb = merge != null && merge.Love != null ? merge.Love.Body : null;
        if (grabbedRb != null && loveRb != null && grabbedRb == loveRb &&
            !merge.Love.gameObject.activeInHierarchy)
            heldPosition = merge.LastLovePosition;
        else if (grabbedRb != null)
            heldPosition = grabbedRb.position;
        survivor.Teleport(heldPosition);
        if (grabbedRb != null && !grabbedRb.isKinematic) grabbedRb.linearVelocity = Vector3.zero;
        grabbedBody = survivor;
        grabbedRb = survivor.GetComponent<Rigidbody>();
        grabbedCollider = survivor.ActiveCollider;
        if (grabbedCollider == null)
        {
            Collider[] colliders = survivor.GetComponentsInChildren<Collider>();
            for (int i = 0; i < colliders.Length; i++)
            {
                if (colliders[i] != null && colliders[i].enabled && !colliders[i].isTrigger)
                {
                    grabbedCollider = colliders[i];
                    break;
                }
            }
        }
        if (grabbedRb == null && grabbedCollider != null)
            grabbedRb = grabbedCollider.attachedRigidbody;
        grabbedRbGravityCached = false;
        FreezeGrabBody();
        survivor.tongueFrozen = true;

        PlayerController controller = survivor.GetComponentInParent<PlayerController>();
        if (controller == null) controller = FindAnyObjectByType<PlayerController>();
        grabbedLayout = controller != null ? controller.GetLayoutFor(survivor) : ControlLayout.Player1Standard;
        Transform model = FindVictimModel(survivor.transform);
        grabbedModelObject = model != null ? model.gameObject : null;
        grabbedModelWasActive = grabbedModelObject != null && grabbedModelObject.activeSelf;
        if (wasInsideMouth && grabbedModelObject != null) grabbedModelObject.SetActive(false);
        victimInsideMouth = wasInsideMouth;
        grabbedDeadCharacter = null;
        grabbedVictimDead = false;
        RefreshGrabbedCollisionIgnores();

        PlayerAnimator animator = survivor.GetComponent<PlayerAnimator>();
        if (animator == null) animator = survivor.GetComponentInChildren<PlayerAnimator>(true);
        if (animator != null) animator.PlayStateNow("Catch");
        tongueTip = grabbedRb != null ? grabbedRb.position : heldPosition;
        UpdateTongueLine(true);
    }

    // --- IParryableProjectile -------------------------------------------------
    // Ordinary frog (!isMother):
    //   dash   -> Parry (blue star, parryable on fresh press, no perfect frames)
    //   tongue -> Parry (normal parry allowed, NO perfect parry frames / green star)
    // Mother (isMother):
    //   dash   -> NoParry (never parryable, no parry star, not in ParryRegistry)
    //   tongue -> tongueParryType (PerfectParry on prefab: blue star + green window)
    private global::ParryType DashParryType =>
        isMother ? global::ParryType.NoParry : global::ParryType.Parry;

    private global::ParryType EffectiveTongueParryType =>
        !isMother && tongueParryType == global::ParryType.PerfectParry
            ? global::ParryType.Parry
            : tongueParryType;

    public ParryType ParryType => dashing ? DashParryType : EffectiveTongueParryType;
    public bool PerfectStarLit => ParryType == global::ParryType.PerfectParry && perfectStarTimer > 0f;
    public bool PerfectArmed { get; private set; }
    public Transform Source => transform;

    public bool IsWithinReach(Vector3 playerPosition, float reach)
    {
        if (ParryType == global::ParryType.NoParry || tongueParried || reach <= 0f)
            return false;
        if (tongueState == TongueState.Ready && !dashing) return false;

        // The authored scene and the gameplay plane differ in Z, so compare in
        // the side-view XY plane just like the weapon projectiles do.
        Vector2 p = new Vector2(playerPosition.x, playerPosition.y);
        Vector2 a = new Vector2(tongueRoot.x, tongueRoot.y);
        Vector2 b = new Vector2(tongueTip.x, tongueTip.y);
        Vector2 ab = b - a;
        float t = ab.sqrMagnitude > 0.0001f
            ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude)
            : 0f;
        Vector2 delta = a + ab * t - p;
        return delta.sqrMagnitude <= reach * reach;
    }

    public bool TryArmPerfect()
    {
        if (!PerfectStarLit) return false;
        PerfectArmed = true;
        return true;
    }

    public void ApplyParry(bool perfect)
    {
        // Only invoked by PlayerShield after TryParry accepted this hit (already
        // filtered for NoParry and parry window). Handles both dash and tongue.
        tongueParried = true;
        PerfectArmed = false;
        UnregisterParry();
        ReleaseParryFx();

        if (tongueState == TongueState.Pulling) ReleaseGrab(true);
        dashing = false;
        tongueState = TongueState.Ready;
        tongueCooldown = tongueCooldownTime;
        mouthOpen = false;
        AnimTrigger(closeMouthAnimParam);
        StartReleaseCooldown();
        ClearEscapeMash();
        UpdateTongueLine(false);

        // The interrupted tongue bite is reflected back into the frog: 2x its
        // bite damage, or 3x for a perfect parry.
        int parryDamage = playerBiteDamage * (perfect ? 3 : 2);
        if (myHealth != null && !myHealth.IsDead)
            myHealth.TakeDamage(parryDamage);

        GameplayFx.PlayAt(transform.position, "ThrowHit", 1f);
    }

    /// <summary>
    /// Interrupts an accepted dash/tongue parry without applying reflected damage.
    /// PlayerShield can cancel the freeze during replay or disable; the frog must
    /// not remain stuck in its parried tongue state afterwards.
    /// </summary>
    public void CancelPendingParry()
    {
        tongueParried = false;
        PerfectArmed = false;
        UnregisterParry();
        ClearPending();

        if (tongueState == TongueState.Pulling) ReleaseGrab(false, true);
        dashing = false;
        tongueState = TongueState.Ready;
        tongueCooldown = tongueCooldownTime;
        mouthOpen = false;
        // Cancellation can happen from OnDisable or while ACE owns the Animator.
        // Release the gameplay contact without authoring a new animation pose.
        if (isActiveAndEnabled && !ReplayManager.IsPlaying)
            AnimTrigger(closeMouthAnimParam);
        StartReleaseCooldown();
        ClearEscapeMash();
        UpdateTongueLine(false);

        if (body != null && !body.isKinematic)
            body.linearVelocity = new Vector3(0f, body.linearVelocity.y, 0f);
    }

    private void RegisterParry()
    {
        global::ParryType mode = ParryType;
        if (mode == global::ParryType.NoParry)
        {
            // Mother dash (and any NoParry attack) is never registered for parry
            // and never shows a parry star.
            UnregisterParry();
            return;
        }

        UnregisterParry();
        ParryRegistry.Register(this);
        float starLife = dashing ? Mathf.Max(0.5f, dashDuration + 0.2f) : tongueLifetime + 0.5f;
        blueStarFx = GameplayFx.SpawnStar(tongueRoot, ParryableProjectile.BlueStarColor, starLife);
        perfectParryPending = mode == global::ParryType.PerfectParry;
    }

    private void UnregisterParry()
    {
        ParryRegistry.Unregister(this);
        PerfectArmed = false;
        perfectParryPending = false;
        perfectStarTimer = 0f;
        ReleaseParryFx();
    }

    private void ReleaseParryFx()
    {
        if (blueStarFx != null) Destroy(blueStarFx);
        if (greenStarFx != null) Destroy(greenStarFx);
        blueStarFx = null;
        greenStarFx = null;
    }

    private void TickParryFx(float dt)
    {
        Vector3 mid = Vector3.Lerp(tongueRoot, tongueTip, 0.5f);
        if (blueStarFx != null)
            blueStarFx.transform.position = new Vector3(mid.x, mid.y, mid.z - 0.35f);

        if (ParryType == global::ParryType.PerfectParry && perfectParryPending)
        {
            // Light the green marker shortly before impact, not after a fixed
            // share of the tongue's lifetime: a close target is reached long
            // before that and the perfect window would already be gone.
            Vector3 aim = homingTarget != null && homingTarget.gameObject.activeInHierarchy
                ? homingTarget.position
                : tongueAim;
            float remaining = Vector2.Distance(
                new Vector2(tongueTip.x, tongueTip.y),
                new Vector2(aim.x, aim.y));
            float lead = Mathf.Max(1.5f, tongueSpeed * 0.25f);
            if (remaining <= lead)
            {
                perfectParryPending = false;
                perfectStarTimer = ParryableProjectile.PerfectParryWindow;
                greenStarFx = GameplayFx.SpawnStar(mid, ParryableProjectile.PerfectStarColor,
                    ParryableProjectile.PerfectParryWindow);
                GameplayFx.Play("ShieldStarIgnitePerfectGreen", 0.55f);
            }
        }

        if (perfectStarTimer <= 0f) return;
        perfectStarTimer -= dt;
        if (perfectStarTimer > 0f) return;
        perfectStarTimer = 0f;
        if (greenStarFx != null) Destroy(greenStarFx);
        greenStarFx = null;
    }

    private void CheckEscapeMash()
    {
        // Escape input only counts after the victim is fully inside the mouth
        // and its Model object has been disabled.
        if (tongueState != TongueState.Pulling || !grabbedIsPlayer || !victimInsideMouth) return;

        KeyCode key;
        // Accept either keyboard cluster regardless of which player was caught;
        // the accumulated direction mask still requires all four directions.
        if (!PlayerInput.EscapeMovementPressed(grabbedLayout, out key)) return;

        float now = Time.unscaledTime;
        if (escapeTimes.Count > 0 && now - escapeTimes[0] > escapeWindow)
            ClearEscapeMash();

        escapeKeys.Add(key);
        escapeTimes.Add(now);
        escapeKeyMask |= EscapeKeyBit(key);
        escapeLastMashTime = now;
        escapeCameraReturning = false;
        escapeZoomActive = true;

        // The camera only reaches its tightest framing when both conditions are
        // true: enough total presses and every one of the four directions has
        // been used at least once. This is what makes the zoom read as "closer
        // to breaking free", not just "pressed a lot".
        int distinct = EscapeDistinctCount(escapeKeyMask);
        float pressProgress = escapeKeys.Count / (float)Mathf.Max(1, escapePressesRequired);
        float keyProgress = distinct / 4f;
        escapeCameraProgress = Mathf.Clamp01(Mathf.Min(pressProgress, keyProgress));

        if (escapeKeys.Count >= escapePressesRequired)
            EscapeByMash();
    }

    private static int EscapeDistinctCount(int mask)
    {
        int count = 0;
        while (mask != 0)
        {
            count += mask & 1;
            mask >>= 1;
        }
        return count;
    }

    private static int EscapeKeyBit(KeyCode key)
    {
        if (key == KeyCode.UpArrow || key == KeyCode.W)
            return 1;
        if (key == KeyCode.LeftArrow || key == KeyCode.A)
            return 2;
        if (key == KeyCode.DownArrow || key == KeyCode.S)
            return 4;
        if (key == KeyCode.RightArrow || key == KeyCode.D)
            return 8;
        return 0;
    }

    private void EscapeByMash()
    {
        if (!grabbedIsPlayer || !victimInsideMouth) return;
        PlayerAnimator animator = grabbedBody != null ? grabbedBody.GetComponent<PlayerAnimator>() : null;
        if (animator != null) animator.PlayCrash();
        ReleaseFromMouth();
    }

    private void ClearEscapeMash()
    {
        escapeKeys.Clear();
        escapeTimes.Clear();
        escapeKeyMask = 0;
    }

    private void StartReleaseCooldown()
    {
        releasedThisGrab = true;
        releaseCooldown = releaseDuration;
    }

    private void HandleWallAndHop(float dirX, float dist)
    {
        if (IsPitAhead(dirX))
        {
            target = null;
            EscapeFromWall(dirX);
            return;
        }

        WallAction act = CheckJumpAhead(dirX);
        if (act == WallAction.Turn)
        {
            target = null;
            EscapeFromWall(dirX);
        }
        else if (act == WallAction.Jump)
        {
            Hop(dirX, plannedHopDist);
        }
        else if (act == WallAction.Back)
        {
            target = null;
            RetreatFromWall(dirX);
        }
        else
        {
            Hop(dirX, plannedHopDist);
        }
    }

    private void EscapeFromWall(float blockedDirX)
    {
        int cand = -Mathf.RoundToInt(blockedDirX);
        if (IsPitAhead(cand))
            cand = -cand;

        if (CheckJumpAhead(cand) == WallAction.Turn)
        {
            blockedEscapeTimer = blockedEscapeTime;
            return;
        }

        moveDirection = cand;
        EnsureFacing(moveDirection);
        blockedEscapeTimer = blockedEscapeTime;
        Hop(moveDirection, plannedHopDist);
    }

    private void RetreatFromWall(float blockedDirX)
    {
        int dir = -Mathf.RoundToInt(blockedDirX);

        // Backing away from a wall can be a hop straight into a pit.
        if (IsPitAhead(dir))
        {
            blockedEscapeTimer = blockedEscapeTime;
            target = null;
            return;
        }

        moveDirection = dir;
        EnsureFacing(moveDirection);
        blockedEscapeTimer = backOffTime;
        Hop(moveDirection, retreatHopDist);
    }

    private void Hop(float dirX, float dist, bool replayForce = false)
    {
        if (!replayForce && (isJumping || !IsGrounded() || body.linearVelocity.y > 0.01f)) return;

        float g = Mathf.Abs(Physics.gravity.y * gravityScale);
        if (g <= 0.001f) g = 9.81f;

        float riseTime = Mathf.Sqrt(2f * JumpHeight() / g);
        bool motherAttackHop = isMother && target != null && TargetAlive();
        float flight = Mathf.Max(2f * riseTime / (motherAttackHop ? Mathf.Max(1f, motherAttackJumpSpeedMult) : 1f), 0.1f);

        float reachable = Mathf.Clamp(dist, 0f, maxHopSpeed * flight);

        // A hop is a jump: never arc over a chasm wider than a crossable crack,
        // even when the far side has something to land on.
        if (!replayForce && HopCrossesPit(dirX, reachable))
        {
            moveDirection = dirX >= 0f ? -1 : 1;
            EnsureFacing(moveDirection);
            return;
        }

        float vx = (reachable / flight) * Mathf.Sign(dirX);
        float vy = riseTime * g;

        body.linearVelocity = new Vector3(vx, vy, 0f);
        isJumping = true;
        ReplayManager.RecordActorAction(this, "FrogJump",
            dirX >= 0f ? "Right" : "Left", reachable);
        landingDamageDone = false;
        EnsureFacing(vx);
        GameSfx.PlayAt(transform.position, "FrogJumpCroak", 0.55f);

        RecordJumpTrajectory(vx, vy, g, flight);
    }

    private void StartDash(float dir, bool replayForce = false)
    {
        if (!replayForce && (dashing || dashCooldownTimer > 0f)) return;
        moveDirection = dir >= 0f ? 1 : -1;
        EnsureFacing(moveDirection);
        dashing = true;
        ReplayManager.RecordActorAction(this, "FrogDash",
            moveDirection > 0 ? "Right" : "Left", isMother ? motherDashDuration : dashDuration);
        dashHitTarget = false;
        dashTimer = isMother ? motherDashDuration : dashDuration;
        dashTrailTimer = 0f;
        dashCooldownTimer = dashCooldown;
        channeling = false;
        tongueParried = false;
        tongueRoot = BodyCenter();
        tongueTip = tongueRoot;
        tongueAim = target != null ? target.position : tongueRoot + Vector3.right * moveDirection;
        RegisterParry();
        PlayDashAnimation(true);
    }

    private string DashStateName => string.IsNullOrEmpty(dashState) ? "Dash" : dashState;

    private void PlayDashAnimation(bool force)
    {
        string state = DashStateName;
        float dashSeconds = Mathf.Max(0.1f, isMother ? motherDashDuration : dashDuration);
        float activeTime = Mathf.Max(dashSeconds, dashTimer);
        // Dash.anim is 0.5s long while the small frog's lunge is 0.16s: let a
        // short follow-through tail play instead of snapping back to Idle on
        // frame three of the clip. FixedUpdate skips locomotion while dashing,
        // and ReleaseDashHold clears the hold the moment the lunge ends early.
        float tail = Mathf.Min(ClipLength(state), 0.45f);
        float hold = Mathf.Max(activeTime + 0.08f, tail);
        PlayState(state, hold, force);
    }

    private void ReleaseDashHold()
    {
        if (current3DState == DashStateName && Time.time < stateHoldUntil)
        {
            stateHoldUntil = 0f;
            // Force a locomotion refresh on the next UpdateAnimations pass.
            current3DState = string.Empty;
        }
    }

    private void PlayMotherDamageLand()
    {
        string state = string.IsNullOrEmpty(motherDamageLandState)
            ? "DamageLand" : motherDamageLandState;
        float length = ClipLength(state);
        float hold = length > 0.05f ? length : 0.42f;
        PlayState(state, hold, true);
    }

    private void StartMotherAttackJump(Transform visibleTarget)
    {
        if (visibleTarget == null || !IsVisibleThreat(visibleTarget)) return;
        float targetDistance = Mathf.Abs(visibleTarget.position.x - transform.position.x);
        float plannedDistance = Mathf.Clamp(targetDistance + 0.4f, 0.8f, JumpDistance());
        ReplayManager.RecordActorActionAtTarget(this, "MotherAttackJump",
            visibleTarget.name, visibleTarget.position, plannedDistance);
        StartMotherAttackJumpAt(visibleTarget.position, visibleTarget, plannedDistance, false);
    }

    private void StartMotherAttackJumpAt(Vector3 targetPosition, Transform visibleTarget,
        float plannedDistance, bool replayForce)
    {
        float dir = targetPosition.x >= transform.position.x ? 1f : -1f;
        EnsureFacing(dir);
        float startY = transform.position.y;
        Hop(dir, plannedDistance, replayForce);
        attackJump = isJumping;
        motherJumpTrailTimer = 0f;
        if (attackJump)
        {
            Vector3 velocity = body.linearVelocity;
            float baseGravity = Mathf.Abs(Physics.gravity.y * gravityScale);
            if (baseGravity < 0.001f) baseGravity = 9.81f;
            float gravity = baseGravity * Mathf.Max(1f, motherAttackJumpGravityMult);
            float riseHeight = JumpHeight() * Mathf.Max(1f, motherAttackJumpRiseSpeedMult);
            velocity.y = Mathf.Sqrt(2f * gravity * riseHeight);
            body.linearVelocity = velocity;
            float riseTime = velocity.y / gravity;
            attackJumpApex = startY + riseHeight;
            attackJumpTarget = visibleTarget;
            attackJumpLandX = targetPosition.x;
            attackJumpApexLocked = false;
            attackJumpHovering = false;
            attackJumpHoverTimer = 0f;
            RecordJumpTrajectory(velocity.x, velocity.y, gravity, riseTime * 2f);
        }
        dashCooldownTimer = dashCooldown;
        jumpTimer = JumpInterval();
    }

    private void TickMotherAttackJump(float dt)
    {
        if (!attackJumpHovering)
        {
            float baseGravity = Mathf.Abs(Physics.gravity.y * gravityScale);
            if (baseGravity < 0.001f) baseGravity = 9.81f;
            float gravityMultiplier = Mathf.Max(1f, motherAttackJumpGravityMult);
            body.AddForce(Vector3.down * (baseGravity * (gravityMultiplier - 1f)), ForceMode.Acceleration);
        }

        if (!attackJumpApexLocked)
        {
            Transform visibleTarget = attackJumpTarget;
            if (visibleTarget != null && IsVisibleThreat(visibleTarget))
                attackJumpLandX = visibleTarget.position.x;
            else
                attackJumpTarget = null;

            float baseGravity = Mathf.Abs(Physics.gravity.y * gravityScale);
            if (baseGravity < 0.001f) baseGravity = 9.81f;
            float gravity = baseGravity * Mathf.Max(1f, motherAttackJumpGravityMult);
            Vector3 velocity = body.linearVelocity;
            if (velocity.y > 0.05f && body.position.y < attackJumpApex - 0.08f)
            {
                float timeToApex = Mathf.Max(dt, velocity.y / gravity);
                float desiredVx = Mathf.Clamp((attackJumpLandX - body.position.x) / timeToApex,
                    -maxHopSpeed * 1.5f, maxHopSpeed * 1.5f);
                velocity.x = Mathf.MoveTowards(velocity.x, desiredVx, maxHopSpeed * 6f * dt);
                body.linearVelocity = velocity;
                return;
            }

            // Commit the last visible aim at the apex. A small horizontal snap
            // places the mother above that point before she hangs in the air.
            if (attackJumpTarget != null && IsVisibleThreat(attackJumpTarget))
                attackJumpLandX = attackJumpTarget.position.x;
            attackJumpApexLocked = true;
            attackJumpHoverPosition = new Vector3(attackJumpLandX, body.position.y, body.position.z);
            body.position = attackJumpHoverPosition;
            attackJumpRestoreGravity = body.useGravity;
            body.useGravity = false;
            body.linearVelocity = Vector3.zero;
            attackJumpHovering = true;
            attackJumpHoverTimer = Mathf.Max(0f, motherAttackJumpHoverTime);
        }

        if (attackJumpHovering)
        {
            attackJumpHoverTimer -= dt;
            body.position = attackJumpHoverPosition;
            body.linearVelocity = Vector3.zero;
            if (attackJumpHoverTimer <= 0f)
                StartMotherAttackDrop();
        }
        else
        {
            Vector3 velocity = body.linearVelocity;
            velocity.x = 0f;
            if (velocity.y > -motherAttackJumpDropSpeed)
                velocity.y = -motherAttackJumpDropSpeed;
            body.linearVelocity = velocity;
        }
    }

    private void StartMotherAttackDrop(bool replayForce = false)
    {
        if (!attackJumpHovering && !replayForce) return;
        if (body == null) return;
        body.useGravity = attackJumpHovering ? attackJumpRestoreGravity : true;
        attackJumpHovering = false;
        ReplayManager.RecordActorAction(this, "MotherAttackDrop", "", motherAttackJumpDropSpeed);
        body.linearVelocity = new Vector3(0f, -Mathf.Max(1f, motherAttackJumpDropSpeed), 0f);
    }

    private void EndMotherAttackJump()
    {
        if (attackJumpHovering && body != null)
            body.useGravity = attackJumpRestoreGravity;
        attackJump = false;
        attackJumpTarget = null;
        attackJumpApexLocked = false;
        attackJumpHovering = false;
        attackJumpHoverTimer = 0f;
        motherJumpTrailTimer = 0f;
    }

    private void TickMotherJumpTrail(float dt)
    {
        if (!isMother) return;
        motherJumpTrailTimer -= dt;
        if (motherJumpTrailTimer > 0f) return;

        Vector3 position = TrailSpawnPosition(BodyCenter());
        // While hovering Mother is pinned to one point; scatter squares slightly
        // so they do not stack into a single square at her center.
        Vector2 jitter = Random.insideUnitCircle * 0.55f;
        position.x += jitter.x;
        position.y += jitter.y;

        GameplayFx.SpawnTrail(position, new Color(1f, 0.06f, 0.06f, 0.95f),
            motherJumpTrailSize, motherJumpTrailLifetime, "Debris");
        motherJumpTrailTimer = Mathf.Max(0.02f, motherJumpTrailInterval) *
                               Mathf.Max(1f, GamePerformanceBudget.TrailIntervalScale);
    }

    // Places squares toward the camera from the frog's front surface so its own
    // 3D mesh (several meters deep) does not hide them behind opaque depth.
    private Vector3 TrailSpawnPosition(Vector3 center)
    {
        float z = selfCollider != null ? selfCollider.bounds.min.z - 0.5f : center.z - 2f;
        return new Vector3(center.x, center.y, z);
    }

    private MotherAttack NextMotherAttack()
    {
        if (motherAttackOrderIndex >= motherAttackOrder.Length)
        {
            // Shuffle the existing array instead of allocating a new array and
            // cloning it for the previous-order check on every attack cycle.
            motherAttackOrder[0] = MotherAttack.Tongue;
            motherAttackOrder[1] = MotherAttack.Dash;
            motherAttackOrder[2] = MotherAttack.Jump;
            for (int i = motherAttackOrder.Length - 1; i > 0; i--)
            {
                int j = Random.Range(0, i + 1);
                MotherAttack temp = motherAttackOrder[i];
                motherAttackOrder[i] = motherAttackOrder[j];
                motherAttackOrder[j] = temp;
            }
            if (previousMotherAttackOrder != null &&
                motherAttackOrder[0] == previousMotherAttackOrder[0] &&
                motherAttackOrder[1] == previousMotherAttackOrder[1] &&
                motherAttackOrder[2] == previousMotherAttackOrder[2])
            {
                MotherAttack temp = motherAttackOrder[0];
                motherAttackOrder[0] = motherAttackOrder[1];
                motherAttackOrder[1] = temp;
            }
            if (previousMotherAttackOrder == null)
                previousMotherAttackOrder = new MotherAttack[3];
            for (int i = 0; i < motherAttackOrder.Length; i++)
                previousMotherAttackOrder[i] = motherAttackOrder[i];
            motherAttackOrderIndex = 0;
        }
        return motherAttackOrder[motherAttackOrderIndex++];
    }

    private void TickDash(float dt)
    {
        float dir = moveDirection;
        float speed = isMother ? motherDashSpeed : dashSpeed;
        float distance = speed * dt;
        float radius = selfCollider != null ? Mathf.Max(0.15f, selfCollider.bounds.extents.x * 0.6f) : 0.25f;
        Vector3 origin = BodyCenter();
        RaycastHit wall;
        bool blocked = Physics.SphereCast(origin, radius, Vector3.right * dir, out wall, distance, ScanMask(), QueryTriggerInteraction.Ignore)
            && wall.collider != null && wall.collider.GetComponentInParent<CrystalFrog>() == null;
        if (blocked) distance = Mathf.Max(0f, wall.distance - radius * 0.25f);
        body.MovePosition(body.position + new Vector3(dir * distance, 0f, 0f));
        tongueRoot = BodyCenter();
        tongueTip = tongueRoot;
        dashTrailTimer -= dt;
        if (dashTrailTimer <= 0f)
        {
            GameplayFx.SpawnTrail(TrailSpawnPosition(BodyCenter()),
                new Color(1f, 0.06f, 0.06f, 0.95f), dashTrailSize, dashTrailLifetime, "Debris");
            dashTrailTimer = Mathf.Max(0.02f, dashTrailInterval) *
                             Mathf.Max(1f, GamePerformanceBudget.TrailIntervalScale);
        }
        TickParryFx(dt);

        if (!dashHitTarget)
        {
            int hitCount = DamageQueryFilter.OverlapSphereNonAlloc(
                origin + Vector3.right * dir * (radius + 0.45f), radius + 0.55f,
                ref dashOverlapBuffer);
            for (int i = 0; i < hitCount; i++)
            {
                Collider hit = dashOverlapBuffer[i];
                if (hit == null || hit.isTrigger || hit.GetComponentInParent<CrystalFrog>() != null) continue;
                PlayerHealth hp = hit.GetComponentInParent<PlayerHealth>();
                if (hp != null)
                {
                    Vector3 contact = hit.ClosestPoint(origin + Vector3.right * dir * radius);
                    // Only the ordinary frog's dash is parryable; Mother's dash
                    // is never parried (DashParryType is NoParry for Mother).
                    if (DashParryType != global::ParryType.NoParry && PlayerShield.Instance != null &&
                        PlayerShield.Instance.TryParry(this, contact, transform.position))
                    {
                        dashing = false;
                        UnregisterParry();
                        body.linearVelocity = new Vector3(0f, body.linearVelocity.y, 0f);
                        return;
                    }
                    CharacterBody victim = hit.GetComponentInParent<CharacterBody>();
                    // Mother's dash itself is still not parryable (no TryParry on
                    // it), but a raised, held shield absorbs its damage in PlayerHealth.
                    if (victim != null) hp.TakeDamageCharacter(victim, playerBiteDamage, transform.position);
                    else hp.TakeDamage(playerBiteDamage, transform.position);
                    dashHitTarget = true;
                    break;
                }
                MobHealth mob = hit.GetComponentInParent<MobHealth>();
                if (mob != null && !mob.IsDead && MobScreenVisibility.CanDamageMob(this, mob))
                {
                    mob.TakeDamage(playerBiteDamage);
                    dashHitTarget = true;
                    break;
                }
            }
        }

        dashTimer -= dt;
        if (blocked || dashHitTarget || dashTimer <= 0f)
        {
            dashing = false;
            UnregisterParry();
            body.linearVelocity = new Vector3(0f, body.linearVelocity.y, 0f);
        }
    }

    /// <summary>
    /// True when a hop of <paramref name="dist"/> would pass over a hole wider
    /// than <see cref="maxCrossableGap"/>. Wall tops and raised platforms count
    /// as solid because only a real drop is dangerous.
    /// </summary>
    private bool HopCrossesPit(float dirX, float dist)
    {
        float halfW = selfCollider != null ? selfCollider.bounds.extents.x : 0.4f;
        float halfH = selfCollider != null ? selfCollider.bounds.extents.y : 0.5f;
        Vector3 center = BodyCenter();
        float feetY = center.y - halfH;
        LayerMask mask = ScanMask();
        if (mask == 0) mask = -1;

        float from = halfW + 0.05f;
        float to = Mathf.Min(dist, JumpDistance()) + halfW + 0.2f;
        if (to <= from) return false;

        const float step = 0.15f;
        float originOffsetY = 1.5f - halfH;
        float length = 1.5f + maxFallDepth + 0.6f;
        float gap = 0f;

        for (float d = from; d <= to; d += step)
        {
            Vector3 origin = center + new Vector3(Mathf.Sign(dirX) * d, originOffsetY, 0f);
            bool solid = false;
            int count = Physics.RaycastNonAlloc(origin, Vector3.down, hopProbeHits, length, mask,
                QueryTriggerInteraction.Ignore);

            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = hopProbeHits[i];
                if (hit.collider == null || hit.collider.isTrigger) continue;
                if (hit.collider.transform == transform || hit.collider.transform.IsChildOf(transform)) continue;
                if (hit.collider.GetComponentInParent<CrystalFrog>() != null) continue;
                if (hit.normal.y < 0.5f) continue;
                if (hit.point.y < feetY - maxFallDepth) continue;
                solid = true;
                break;
            }

            if (solid)
            {
                gap = 0f;
                continue;
            }

            gap += step;
            if (gap > maxCrossableGap) return true;
        }

        return false;
    }

    private void RecordJumpTrajectory(float vx, float vy, float g, float duration)
    {
        trjStart = (Vector3)transform.position;
        trjVx = vx;
        trjVy = vy;
        trjG = g;
        trjDuration = duration;
        trjActive = true;
        trjLandFound = SimulateLanding(trjStart, vx, vy, g, out trjLandPoint, out trjLandTime);
    }

    private bool SimulateLanding(Vector3 start, float vx, float vy, float g, out Vector3 landPoint, out float landTime)
    {
        landPoint = start;
        landTime = 0f;

        LayerMask mask = ScanMask();
        if (mask == 0) mask = -1;
        float halfHeight = selfCollider != null ? selfCollider.bounds.extents.y : 0.4f;

        const float simDt = 0.05f;
        const float maxT = 4f;
        int steps = Mathf.CeilToInt(maxT / simDt);

        for (int s = 1; s <= steps; s++)
        {
            float t = s * simDt;
            float x = start.x + vx * t;
            float y = start.y + vy * t - 0.5f * g * t * t;

            if (vy - g * t >= 0f) continue;

            RaycastHit hit;
            if (TryCastWall(new Vector3(x, y, 0f), Vector3.down, halfHeight + 0.2f, mask, out hit))
            {
                landPoint = new Vector3(x, hit.point.y, 0f);
                landTime = t;
                return true;
            }

            if (y < start.y - 3f) break;
        }

        landTime = steps * simDt;
        landPoint = new Vector3(start.x + vx * landTime, start.y - 2f, 0f);
        return false;
    }

    private bool ArcClearsObstacle(Vector3 start, float halfH, Collider obstacle, float nearD, float farD, float targetDist)
    {
        if (obstacle == null || farD <= nearD) return true;

        float g = Mathf.Abs(Physics.gravity.y * gravityScale);
        if (g <= 0.001f) g = 9.81f;
        float riseTime = Mathf.Sqrt(2f * JumpHeight() / g);
        float flight = Mathf.Max(2f * riseTime, 0.1f);

        float reachable = Mathf.Clamp(targetDist, 0f, maxHopSpeed * flight);
        float vx = reachable / flight;
        if (vx <= 0.001f) return false;
        float vy = riseTime * g;
        float top = obstacle.bounds.max.y;

        for (float d = nearD; d <= farD + 0.05f; d += 0.1f)
        {
            float t = d / vx;
            float height = vy * t - 0.5f * g * t * t;
            float feet = start.y + height - halfH;
            if (feet < top + 0.08f) return false;
        }
        return true;
    }

    private Vector3 MouthWorld()
    {
        if (tonguePoint != null)
            return tonguePoint.position;
        if (setup3D)
            return transform.TransformPoint(mouthLocal);

        Vector3 pos = (Vector3)transform.position;
        float upOff = 0.25f;
        if (model != null)
            upOff = Mathf.Max(model.localScale.y * 0.5f, 0.25f);
        else if (selfCollider != null)
            upOff = selfCollider.bounds.extents.y * 1.4f;
        return pos + Vector3.up * Mathf.Max(upOff, 0.25f);
    }

    private void InitTongueLine()
    {
        if (tongueLine == null) return;
        tongueLine.useWorldSpace = true;
        tongueLine.positionCount = 2;
        tongueLine.startWidth = tongueWidth;
        tongueLine.endWidth = tongueWidth * 0.7f;
        tongueLine.enabled = false;
    }

    private void UpdateTongueLine(bool active)
    {
        if (tongueLine == null) return;
        tongueLine.enabled = active;
        if (active)
        {
            tongueLine.SetPosition(0, tongueRoot);
            tongueLine.SetPosition(1, tongueTip);
        }
    }

    private void StartTongue()
    {
        // The shot is committed to the last observed position. Tracking a live
        // Transform here made the tongue bend after launch and removed counterplay.
        homingTongue = false;
        homingTarget = null;
        tongueAim = channelAim;

        tongueRoot = MouthWorld();
        tongueTip = tongueRoot + Vector3.up * 0.1f;

        Vector3 d = tongueAim - tongueTip;
        tongueDir = d.sqrMagnitude > 0.0001f ? d.normalized : Vector3.right;

        tongueTimer = 0f;
        tongueParried = false;
        tongueState = TongueState.Extending;
        ReplayManager.RecordActorActionAtTarget(this, "TongueStarted",
            target != null ? target.name : "Aim", tongueAim, tongueMaxLength);
        mouthOpen = false;
        openMouthTimer = openMouthDur;
        ClearEscapeMash();
        RegisterParry();
        AnimTrigger(openMouthAnimParam);

        // Only the croak-derived tongue sound plays; the old flick clip was not
        // frog-like and would double up on every attack.
        GameSfx.PlayAt(MouthWorld(), "FrogTongueCroak", 0.75f, 1f, 30f);

        UpdateTongueLine(true);
    }

    private void UpdateTongue(float dt)
    {
        if (tongueParried) return;
        if (isMother && tongueState == TongueState.Extending &&
            (target == null || !TargetAlive() || !IsVisibleThreat(target)))
        {
            StartRetract();
            UpdateTongueLine(true);
            return;
        }
        tongueTimer += dt;
        TickParryFx(dt);

            if (tongueState == TongueState.Extending)
            {
                if (!mouthOpen && !requireMouthAnimation)
                    mouthOpen = true;
                if (!mouthOpen && openMouthTimer > 0f)
                {
                    openMouthTimer -= dt;
                    if (openMouthTimer <= 0f)
                        mouthOpen = true;
                }

                if (homingTongue && homingTarget != null && homingTarget.gameObject.activeInHierarchy)
                {
                    Vector3 dir = (Vector3)homingTarget.position - tongueTip;
                    tongueDir = dir.sqrMagnitude > 0.0001f ? dir.normalized : tongueDir;
                }

                float accelFactor = tongueAccelTime > 0.01f
                    ? Mathf.Clamp01(tongueTimer / tongueAccelTime)
                    : 1f;

                tongueTip += tongueDir * tongueSpeed * accelFactor * dt;

                bool maxReach = Vector3.Distance(tongueRoot, tongueTip) >= tongueMaxLength;
                bool timedOut = tongueTimer >= tongueLifetime;
                bool lostTarget = homingTongue && (homingTarget == null || !homingTarget.gameObject.activeInHierarchy);

                CheckTongueHit();

                ProcessPendingGrab();

                if (tongueState != TongueState.Extending)
                    return;

                if (maxReach || timedOut || lostTarget)
                {
                    StartRetract();
                    UpdateTongueLine(true);
                    return;
                }

                UpdateTongueLine(true);
            }
        else if (tongueState == TongueState.Retracting)
        {
            tongueRoot = MouthWorld();
            float dist = Vector3.Distance(tongueTip, tongueRoot);
            float slowFactor = Mathf.Lerp(tongueRetractSlowdown, 1f, Mathf.Clamp01(dist / 0.5f));
            tongueTip = Vector3.MoveTowards(tongueTip, tongueRoot, pullSpeed * 3f * slowFactor * dt);
            UpdateTongueLine(true);

            if (dist < 0.05f)
            {
                tongueState = TongueState.Ready;
                tongueCooldown = tongueCooldownTime;
                AnimTrigger(closeMouthAnimParam);
                UpdateTongueLine(false);
            }
        }
        else if (tongueState == TongueState.Pulling)
        {
            UpdatePull(dt);
        }
    }

    private void CheckTongueHit()
    {
        Vector3 seg = tongueTip - tongueRoot;
        float segLen = seg.magnitude;
        if (segLen < 0.01f)
            return;

        Vector3 dir = seg / segLen;
        int samples = Mathf.Max(2, Mathf.CeilToInt(segLen / (tongueRadius * 2f)) + 1);
        float startT = 0.6f;

        for (int s = 0; s < samples; s++)
        {
            float t = startT + (1f - startT) * ((float)s / Mathf.Max(samples - 1, 1));
            Vector3 p = tongueRoot + dir * (segLen * t);
            Collider hit = FilterVictim(p);
            if (hit == null) continue;

            PlayerHealth hp = hit.GetComponentInParent<PlayerHealth>();
            CrystalRoller cr = hit.GetComponentInParent<CrystalRoller>();
            MobHealth mob = isMother ? hit.GetComponentInParent<MobHealth>() : null;

            if (hp != null && hp.gameObject.activeInHierarchy && EffectiveTongueParryType != global::ParryType.NoParry &&
                PlayerShield.Instance != null &&
                PlayerShield.Instance.TryParry(this, hit.transform.position, transform.position))
            {
                tongueParried = true;
                ClearPending();
                return;
            }

            if (releaseCooldown > 0f)
            {
                ClearPending();
                StartRetract();
                return;
            }

            if (hp != null && hp.gameObject.activeInHierarchy)
            {
                // A raised, held shield blocks the tongue itself: the tongue
                // stops on the shield and retracts without grabbing Love into
                // the mouth (where her held shield is dropped and damage ticks).
                // A fresh press inside the parry window was already handled above.
                if (PlayerShield.Instance != null && PlayerShield.Instance.BlocksFrontal(transform.position))
                {
                    ClearPending();
                    StartRetract();
                    return;
                }
                HandlePendingGrab(hp, hit);
                return;
            }
            if (cr != null && cr.gameObject.activeInHierarchy)
            {
                HandlePendingGrab(cr, hit);
                return;
            }
            if (mob != null && !mob.IsDead && hit.GetComponentInParent<CrystalFrog>() == null)
            {
                OnTongueHitMob(mob);
                return;
            }
        }
    }

    private void HandlePendingGrab(PlayerHealth hp, Collider hit)
    {
        if (requireMouthAnimation && !mouthOpen)
        {
            pendingHp = hp;
            pendingRoller = null;
            pendingCollider = hit;
            return;
        }
        OnTongueHitPlayer(hp, hit);
    }

    private void HandlePendingGrab(CrystalRoller roller, Collider hit)
    {
        if (requireMouthAnimation && !mouthOpen)
        {
            pendingHp = null;
            pendingRoller = roller;
            pendingCollider = hit;
            return;
        }
        OnTongueHitRoller(roller, hit);
    }

    private void ProcessPendingGrab()
    {
        if (pendingRoller != null)
        {
            if (releaseCooldown > 0f)
            {
                ClearPending();
                StartRetract();
                return;
            }
            if (requireMouthAnimation && !mouthOpen) return;
            CrystalRoller r = pendingRoller;
            Collider c = pendingCollider;
            ClearPending();
            OnTongueHitRoller(r, c);
            return;
        }
        if (pendingHp != null)
        {
            if (releaseCooldown > 0f)
            {
                ClearPending();
                StartRetract();
                return;
            }
            if (requireMouthAnimation && !mouthOpen) return;
            PlayerHealth h = pendingHp;
            Collider c = pendingCollider;
            ClearPending();
            OnTongueHitPlayer(h, c);
            return;
        }
    }

    private void ClearPending()
    {
        pendingHp = null;
        pendingRoller = null;
        pendingCollider = null;
    }

    private Collider FilterVictim(Vector3 point)
    {
        int hitCount = DamageQueryFilter.OverlapSphereNonAlloc(point, tongueRadius,
            ref tongueOverlapBuffer);
        Collider best = null;
        float bestSqr = float.MaxValue;

        for (int i = 0; i < hitCount; i++)
        {
            Collider h = tongueOverlapBuffer[i];
            if (h == null || h.isTrigger) continue;
            if (h.transform == transform || h.transform.IsChildOf(transform)) continue;
            if (selfCollider != null && h == selfCollider) continue;

            if (h.GetComponentInParent<PlayerHealth>() == null &&
                h.GetComponentInParent<CrystalRoller>() == null &&
                (!isMother || h.GetComponentInParent<MobHealth>() == null || h.GetComponentInParent<CrystalFrog>() != null))
                continue;

            float dSqr = ((Vector3)h.transform.position - point).sqrMagnitude;
            if (dSqr < bestSqr)
            {
                bestSqr = dSqr;
                best = h;
            }
        }
        return best;
    }

    private void OnTongueHitPlayer(PlayerHealth hp, Collider hitCollider)
    {
        if (tongueParried) return;
        if (isMother)
        {
            DeathLog.SetPendingCause(DeathLog.CrystalFrogMother);
            CharacterBody victim = hitCollider != null ? hitCollider.GetComponentInParent<CharacterBody>() : null;
            if (victim != null) hp.TakeDamageCharacter(victim, 1, transform.position);
            else hp.TakeDamage(1, transform.position);
            StartRetract();
            return;
        }

        CharacterBody cb = hitCollider != null ? hitCollider.GetComponentInParent<CharacterBody>() : null;
        if (cb == null || (hp != null && cb.GetComponentInParent<PlayerHealth>() != hp))
            cb = FindCharacterBody(hp, hitCollider);

        // Only one frog may hold/pull a victim. Simultaneous grabs go to one
        // random winner; losers retract their own tongue and forget her.
        if (!TryClaimVictim(cb, hp, null))
        {
            StartRetract();
            return;
        }

        if (cb != null)
            cb.tongueFrozen = true;

        grabbedIsPlayer = true;
        grabbedHp = hp;
        grabbedBody = cb;
        grabbedDeadCharacter = hp != null ? hp.DeadCharacter : null;
        grabbedVictimDead = cb != null && hp != null && hp.IsCharacterDead(cb);
        PlayerController playerController = cb != null ? cb.GetComponentInParent<PlayerController>() : null;
        if (playerController == null) playerController = FindAnyObjectByType<PlayerController>();
        grabbedLayout = playerController != null ? playerController.GetLayoutFor(cb) : ControlLayout.Player1Standard;
        PlayerAnimator caughtAnimator = cb != null ? cb.GetComponentInParent<PlayerAnimator>() : null;
        if (caughtAnimator == null && cb != null) caughtAnimator = cb.GetComponentInChildren<PlayerAnimator>(true);
        if (caughtAnimator != null) caughtAnimator.PlayStateNow("Catch");
        if (cb != null) cb.tongueFrozen = true;
        Transform caughtModel = FindVictimModel(cb != null ? cb.transform : (hp != null ? hp.transform : hitCollider.transform));
        grabbedModelObject = caughtModel != null ? caughtModel.gameObject : null;
        grabbedModelWasActive = grabbedModelObject != null && grabbedModelObject.activeSelf;
        grabbedCollider = hitCollider;
        grabbedRb = hitCollider.GetComponentInParent<Rigidbody>();
        if (grabbedRb == null && cb != null) grabbedRb = cb.GetComponent<Rigidbody>();
        pullStuckTimer = 0f;
        FreezeGrabBody();

        tongueState = TongueState.Pulling;
        RefreshGrabbedCollisionIgnores();
        grabStartTime = Time.time;
        UnregisterParry();

        // A new grab starts with a clean escape record and the camera parked at
        // its authored depth, so progress from the previous victim never leaks in.
        ClearEscapeMash();
        escapeCameraProgress = 0f;
        escapeCameraReturning = false;
        escapeLastMashTime = Time.unscaledTime;

        if (debugLog)
            Debug.Log("[Frog] GRAB player, hp=" + (grabbedHp != null)
                + " rb=" + (grabbedRb != null) + " mouthOpen=" + mouthOpen);
    }

    private static Transform FindVictimModel(Transform victimRoot)
    {
        if (victimRoot == null) return null;
        if (victimRoot.name == "Model") return victimRoot;
        return FindChild(victimRoot, "Model");
    }

    private static CharacterBody FindCharacterBody(PlayerHealth hp, Collider hitCollider)
    {
        if (hp == null) return null;
        CharacterBody[] bodies = hp.GetComponentsInChildren<CharacterBody>(true);
        CharacterBody best = null;
        float bestDistance = float.MaxValue;
        Vector3 point = hitCollider != null ? hitCollider.bounds.center : hp.transform.position;
        for (int i = 0; i < bodies.Length; i++)
        {
            CharacterBody candidate = bodies[i];
            if (candidate == null || !candidate.gameObject.activeInHierarchy) continue;
            float distance = (candidate.transform.position - point).sqrMagnitude;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = candidate;
            }
        }
        return best;
    }

    private void OnTongueHitMob(MobHealth mob)
    {
        if (isMother && mob != null && !mob.IsDead && MobScreenVisibility.CanDamageMob(this, mob))
        {
            DeathLog.SetPendingCause(DeathLog.CrystalFrogMother);
            mob.TakeDamage(1);
        }
        StartRetract();
    }

    private void OnTongueHitRoller(CrystalRoller roller, Collider hitCollider)
    {
        if (isMother)
        {
            MobHealth mh = roller.GetComponent<MobHealth>();
            // The mother's tongue is a single strike, not a swallow. Damage
            // is intentionally the same one point used against characters.
            if (mh != null && !mh.IsDead && MobScreenVisibility.CanDamageMob(this, mh))
                mh.TakeDamage(1);
            StartRetract();
            return;
        }

        // One frog per victim: simultaneous grabs go to one random frog only.
        if (!TryClaimVictim(null, null, roller))
        {
            StartRetract();
            return;
        }

        roller.tongueGrabbed = true;
        grabbedIsPlayer = false;
        grabbedRoller = roller;
        Transform rollerModel = FindVictimModel(roller.transform);
        grabbedModelObject = rollerModel != null ? rollerModel.gameObject : null;
        grabbedModelWasActive = grabbedModelObject != null && grabbedModelObject.activeSelf;
        grabbedCollider = hitCollider;
        grabbedRb = hitCollider.GetComponentInParent<Rigidbody>();
        pullStuckTimer = 0f;
        FreezeGrabBody();

        tongueState = TongueState.Pulling;
        RefreshGrabbedCollisionIgnores();
        grabStartTime = Time.time;
        UnregisterParry();
    }

    private void UpdatePull(float dt)
    {
        // Character colliders can be swapped during damage/animation. Rebind the
        // body rigidbody instead of treating a transient missing reference as a
        // reason to spit out a living victim.
        if (grabbedIsPlayer && grabbedRb == null && grabbedBody != null)
            grabbedRb = grabbedBody.GetComponent<Rigidbody>();

        if (grabbedIsPlayer && grabbedBody != null && !grabbedBody.gameObject.activeInHierarchy)
        {
            MergeController merge = MergeController.Instance;
            CharacterBody fallenBody = grabbedHp != null ? grabbedHp.DeadCharacter : null;
            bool capturedBodyDied = fallenBody != null &&
                (fallenBody == grabbedBody || (merge != null && grabbedBody == merge.Love));
            if (capturedBodyDied)
            {
                OnCapturedCharacterDied(fallenBody);
                return;
            }

            // A manual split or merge replaces the captured body without a
            // death. Release that old body cleanly; death is handled above by
            // the exact half which PlayerHealth recorded.
            ReleaseGrab(false);
            tongueState = TongueState.Ready;
            tongueCooldown = tongueCooldownTime;
            UpdateTongueLine(false);
            return;
        }

        if (grabbedRoller != null && !grabbedRoller.gameObject.activeInHierarchy)
        {
            MobHealth mobHealth = grabbedRoller.GetComponent<MobHealth>();
            bool died = mobHealth != null && mobHealth.IsDead;
            ReleaseGrab(died);
            tongueState = TongueState.Ready;
            tongueCooldown = tongueCooldownTime;
            UpdateTongueLine(false);
            return;
        }

        if (!GrabbedAlive())
        {
            CharacterBody fallenBody = grabbedHp != null ? grabbedHp.DeadCharacter : null;
            if (fallenBody != null)
                OnCapturedCharacterDied(fallenBody);
            else
                CompleteGrabRelease(true);
            return;
        }

        if (grabbedRb == null)
        {
            if (grabbedIsPlayer && victimInsideMouth) return;
            StartRetract();
            return;
        }

        RefreshGrabbedCollisionIgnores();

        Vector3 mouthPos = MouthWorld();
        tongueRoot = mouthPos;

        GameObject victimGo = grabbedIsPlayer && grabbedBody != null ? grabbedBody.gameObject
                            : grabbedRoller != null ? grabbedRoller.gameObject : null;

        Vector3 pullTarget = mouthPos;
        if (victimGo != null)
        {
            Collider vc = grabbedCollider != null ? grabbedCollider
                          : victimGo.GetComponentInChildren<Collider>();
            if (vc != null)
                pullTarget = mouthPos - Vector3.up * vc.bounds.extents.y;
        }

        Vector3 from = grabbedRb.position;
        Vector3 toTarget = pullTarget - from;
        float dist = toTarget.magnitude;

        float t = 1f - Mathf.Exp(-pullRate * dt);
        grabbedRb.MovePosition(Vector3.Lerp(from, pullTarget, t));
        if (!grabbedRb.isKinematic) grabbedRb.linearVelocity = Vector3.zero;

        tongueTip = grabbedRb.position;
        if (dist > 0.05f)
            tongueTip += toTarget.normalized * 0.25f;
        UpdateTongueLine(true);

        if (dist <= pullReachRange)
        {
            pullStuckTimer = 0f;
            if (grabbedIsPlayer && !victimInsideMouth)
            {
                escapeCameraReturning = false;
                escapeCameraProgress = 0f;
                escapeLastMashTime = Time.unscaledTime;
            }
        }
        else if (!victimInsideMouth && !grabbedIsPlayer)
        {
            pullStuckTimer += dt;
            if (pullStuckTimer >= pullTimeout)
            {
                StartRetract();
                if (debugLog)
                    Debug.Log("[Frog] pull stuck -> retract");
            }
        }
    }

    private void FreezeGrabBody()
    {
        if (grabbedRb != null)
        {
            grabbedRbUseGravity = grabbedRb.useGravity;
            grabbedRbGravityCached = true;
            grabbedRb.useGravity = false;
            if (!grabbedRb.isKinematic) grabbedRb.linearVelocity = Vector3.zero;
        }
    }

    private void RestoreGrabBody()
    {
        if (grabbedRb != null)
        {
            if (grabbedRbGravityCached) grabbedRb.useGravity = grabbedRbUseGravity;
            if (!grabbedRb.isKinematic) grabbedRb.linearVelocity = Vector3.zero;
        }
        grabbedRbGravityCached = false;
    }

    private Transform GetGrabbedVictimRoot()
    {
        if (grabbedIsPlayer)
        {
            if (grabbedBody != null) return grabbedBody.transform;
            if (grabbedCollider != null)
            {
                CharacterBody body = grabbedCollider.GetComponentInParent<CharacterBody>();
                if (body != null) return body.transform;
            }
            if (grabbedHp != null) return grabbedHp.transform;
        }
        else
        {
            if (grabbedRoller != null) return grabbedRoller.transform;
        }
        return grabbedCollider != null ? grabbedCollider.transform : null;
    }

    private void CollectFrogSolidColliders(List<Collider> results)
    {
        results.Clear();
        transform.GetComponentsInChildren(true, results);
        if (selfCollider != null && selfCollider.enabled && !selfCollider.isTrigger &&
            !results.Contains(selfCollider))
            results.Add(selfCollider);
        if (grabGhostCollider != null && grabGhostCollider.enabled && !grabGhostCollider.isTrigger &&
            !results.Contains(grabGhostCollider))
            results.Add(grabGhostCollider);
        for (int i = results.Count - 1; i >= 0; i--)
        {
            Collider c = results[i];
            if (c == null || !c.enabled || c.isTrigger)
                results.RemoveAt(i);
        }
    }

    private void CollectGrabbedVictimColliders(List<Collider> results)
    {
        results.Clear();
        Transform root = GetGrabbedVictimRoot();
        if (root != null)
            root.GetComponentsInChildren(true, results);
        for (int i = results.Count - 1; i >= 0; i--)
        {
            Collider c = results[i];
            if (c == null || !c.enabled || c.isTrigger ||
                c.transform == transform || c.transform.IsChildOf(transform))
                results.RemoveAt(i);
        }
        if (grabbedCollider != null && grabbedCollider.enabled && !grabbedCollider.isTrigger &&
            grabbedCollider.transform != transform && !grabbedCollider.transform.IsChildOf(transform) &&
            !results.Contains(grabbedCollider))
            results.Add(grabbedCollider);
    }

    /// <summary>
    /// Keeps every solid collider of the grabbed victim intangible to this
    /// frog's solid colliders for the whole grab, including collider swaps
    /// (crouch/stand) and rebinding to a split survivor.
    /// </summary>
    private void RefreshGrabbedCollisionIgnores()
    {
        CollectFrogSolidColliders(frogColliderBuffer);
        CollectGrabbedVictimColliders(victimColliderBuffer);

        if (victimColliderBuffer.Count > 0 &&
            (grabbedCollider == null || !grabbedCollider.enabled || grabbedCollider.isTrigger ||
             !victimColliderBuffer.Contains(grabbedCollider)))
            grabbedCollider = victimColliderBuffer[0];

        for (int i = grabbedIgnorePairs.Count - 1; i >= 0; i--)
        {
            CollisionIgnorePair pair = grabbedIgnorePairs[i];
            bool stillWanted = pair.Frog != null && pair.Victim != null &&
                pair.Frog.enabled && !pair.Frog.isTrigger &&
                pair.Victim.enabled && !pair.Victim.isTrigger &&
                frogColliderBuffer.Contains(pair.Frog) &&
                victimColliderBuffer.Contains(pair.Victim);
            if (stillWanted) continue;
            grabbedIgnorePairs.RemoveAt(i);
            if (pair.Frog != null && pair.Victim != null)
                Physics.IgnoreCollision(pair.Frog, pair.Victim, false);
        }

        if (frogColliderBuffer.Count == 0 || victimColliderBuffer.Count == 0) return;
        for (int f = 0; f < frogColliderBuffer.Count; f++)
        {
            Collider frog = frogColliderBuffer[f];
            if (frog == null) continue;
            for (int v = 0; v < victimColliderBuffer.Count; v++)
            {
                Collider victim = victimColliderBuffer[v];
                if (victim == null || frog == victim) continue;
                if (ContainsIgnorePair(grabbedIgnorePairs, frog, victim)) continue;
                RemovePendingIgnorePair(frog, victim);
                Physics.IgnoreCollision(frog, victim, true);
                grabbedIgnorePairs.Add(new CollisionIgnorePair { Frog = frog, Victim = victim });
            }
        }
    }

    private static bool ContainsIgnorePair(List<CollisionIgnorePair> pairs, Collider frog, Collider victim)
    {
        for (int i = 0; i < pairs.Count; i++)
        {
            if (pairs[i].Frog == frog && pairs[i].Victim == victim) return true;
        }
        return false;
    }

    private void RemovePendingIgnorePair(Collider frog, Collider victim)
    {
        for (int i = pendingRestorePairs.Count - 1; i >= 0; i--)
        {
            if (pendingRestorePairs[i].Frog == frog && pendingRestorePairs[i].Victim == victim)
                pendingRestorePairs.RemoveAt(i);
        }
    }

    private void RestoreGrabbedCollisionIgnores(bool deferOverlapping)
    {
        if (grabbedIgnorePairs.Count == 0) return;
        for (int i = 0; i < grabbedIgnorePairs.Count; i++)
        {
            CollisionIgnorePair pair = grabbedIgnorePairs[i];
            if (pair.Frog == null || pair.Victim == null) continue;
            bool defer = deferOverlapping &&
                pair.Frog.enabled && pair.Victim.enabled &&
                pair.Frog.bounds.Intersects(pair.Victim.bounds);
            if (defer)
            {
                if (!ContainsIgnorePair(pendingRestorePairs, pair.Frog, pair.Victim))
                    pendingRestorePairs.Add(pair);
            }
            else
            {
                RemovePendingIgnorePair(pair.Frog, pair.Victim);
                Physics.IgnoreCollision(pair.Frog, pair.Victim, false);
            }
        }
        grabbedIgnorePairs.Clear();
    }

    private void RestorePendingCollisionIgnores()
    {
        for (int i = pendingRestorePairs.Count - 1; i >= 0; i--)
        {
            CollisionIgnorePair pair = pendingRestorePairs[i];
            if (pair.Frog == null || pair.Victim == null)
            {
                pendingRestorePairs.RemoveAt(i);
                continue;
            }
            bool overlapping = pair.Frog.enabled && pair.Victim.enabled &&
                pair.Frog.bounds.Intersects(pair.Victim.bounds);
            if (overlapping) continue;
            Physics.IgnoreCollision(pair.Frog, pair.Victim, false);
            pendingRestorePairs.RemoveAt(i);
        }
    }

    private void RestoreAllCollisionIgnoresImmediate()
    {
        for (int i = 0; i < grabbedIgnorePairs.Count; i++)
        {
            CollisionIgnorePair pair = grabbedIgnorePairs[i];
            if (pair.Frog != null && pair.Victim != null)
                Physics.IgnoreCollision(pair.Frog, pair.Victim, false);
        }
        grabbedIgnorePairs.Clear();
        for (int i = 0; i < pendingRestorePairs.Count; i++)
        {
            CollisionIgnorePair pair = pendingRestorePairs[i];
            if (pair.Frog != null && pair.Victim != null)
                Physics.IgnoreCollision(pair.Frog, pair.Victim, false);
        }
        pendingRestorePairs.Clear();
    }

    private bool GrabbedAlive()
    {
        if (grabbedIsPlayer)
        {
            if (grabbedHp == null || grabbedBody == null || grabbedVictimDead) return false;
            return !CapturedPlayerHasDied();
        }
        return grabbedRoller != null && grabbedRoller.gameObject.activeInHierarchy;
    }

    /// <param name="softRelease">
    /// True when another frog won this victim and is about to pull her herself:
    /// detach without kicking, teleporting or launching her away.
    /// </param>
    private void ReleaseGrab(bool victimDied, bool softRelease = false)
    {
        pullStuckTimer = 0f;
        Rigidbody releasedBody = grabbedRb;
        CharacterBody releasedCharacter = grabbedBody;
        CrystalRoller releasedRoller = grabbedRoller;
        if (victimDied && grabbedDeadCharacter == null && grabbedHp != null)
            grabbedDeadCharacter = grabbedHp.DeadCharacter;
        bool spitPlayer = grabbedIsPlayer && !isMother && !softRelease;
        float spitDirection = facingRight ? 1f : -1f;
        victimInsideMouth = false;
        if (releasedRoller != null && victimDied && !releasedRoller.gameObject.activeInHierarchy)
        {
            // MobHealth deactivates a dead roller. Restore its authored body as
            // a throw-able corpse while keeping the roller AI disabled.
            releasedRoller.gameObject.SetActive(true);
            releasedRoller.enabled = false;
        }
        RestoreGrabBody();
        if (grabbedBody != null)
            grabbedBody.tongueFrozen = false;
        if (grabbedModelObject != null)
            grabbedModelObject.SetActive(grabbedModelWasActive);
        if (spitPlayer && !victimDied && releasedBody != null && releasedBody.gameObject.activeInHierarchy)
        {
            // Escaping survivors are pushed clear of the mouth. A death body
            // is ejected separately by PlayerHealth using its own corpse rig.
            if (releasedCharacter != null)
                releasedCharacter.Teleport(releasedBody.position + new Vector3(spitDirection * 1.5f, 0.35f, 0f));
            if (!releasedBody.isKinematic)
                releasedBody.linearVelocity = new Vector3(spitDirection * 13f, 5f, 0f);
        }
        if (spitPlayer && victimDied && grabbedHp != null && releasedCharacter != null && grabbedDeadCharacter != null)
            EjectPlayerCorpse(releasedCharacter, grabbedDeadCharacter);
        if (releasedRoller != null && victimDied && releasedBody != null && releasedRoller.gameObject.activeInHierarchy &&
            !releasedBody.isKinematic)
            releasedBody.linearVelocity = new Vector3(spitDirection * 13f, 5f, 0f);
        if (grabbedRoller != null)
            grabbedRoller.tongueGrabbed = false;

        RestoreGrabbedCollisionIgnores(true);

        grabbedIsPlayer = false;
        grabbedVictimDead = false;
        grabbedLayout = ControlLayout.None;
        grabbedHp = null;
        grabbedBody = null;
        grabbedDeadCharacter = null;
        grabbedRoller = null;
        grabbedRb = null;
        grabbedCollider = null;
        grabbedRbGravityCached = false;
        grabbedModelObject = null;
        escapeCameraReturning = true;
        escapeCameraProgress = 0f;
    }

    // --- Single holder per victim ----------------------------------------------

    private bool IsHoldingVictim(CharacterBody body, PlayerHealth hp, CrystalRoller roller)
    {
        if (tongueState != TongueState.Pulling) return false;
        if (roller != null) return !grabbedIsPlayer && grabbedRoller == roller;
        if (body != null) return grabbedIsPlayer && grabbedBody == body;
        return grabbedIsPlayer && grabbedBody == null && hp != null && grabbedHp == hp;
    }

    /// <summary>
    /// Decides whether THIS frog may claim/pull a victim right now (true) or must
    /// stand down (false). One victim is held by at most ONE frog:
    /// - Nobody else holds her right now: this frog grabs her (true).
    /// - Someone already has her inside her mouth, or has been pulling her longer
    ///   than grabContestWindow: this latecomer forgets her and lets go (false).
    /// - Otherwise grabs are simultaneous: ONE RANDOM frog among current holders
    ///   and this frog pulls her to herself, and every other frog releases her
    ///   cleanly and forgets her (losers never kick her away from the winner).
    /// When this returns false, this frog has NOT grabbed the victim, so the
    /// caller simply calls StartRetract() on its own tongue.
    /// </summary>
    private bool TryClaimVictim(CharacterBody body, PlayerHealth hp, CrystalRoller roller)
    {
        if (IsTargetForgotten(body, roller, body != null ? body.transform : roller != null ? roller.transform : null))
        {
            ForgetVictim(body, roller);
            return false;
        }

        List<CrystalFrog> holders = new List<CrystalFrog>();
        for (int i = 0; i < FrogRegistry.Count; i++)
        {
            CrystalFrog f = FrogRegistry[i];
            if (f != null && f != this && f.gameObject.activeInHierarchy &&
                f.IsHoldingVictim(body, hp, roller))
                holders.Add(f);
        }

        if (holders.Count == 0)
        {
            ClearForgottenVictim();
            return true;
        }

        float window = Mathf.Max(0.01f, grabContestWindow);
        float now = Time.time;
        for (int i = 0; i < holders.Count; i++)
        {
            CrystalFrog h = holders[i];
            if (h.victimInsideMouth || now - h.grabStartTime > window)
            {
                ForgetVictim(body, roller);
                return false;
            }
        }

        // Simultaneous grab: ONE random winner out of (current holders + us).
        int pick = Random.Range(0, holders.Count + 1);
        CrystalFrog winner = pick < holders.Count ? holders[pick] : this;

        for (int i = 0; i < holders.Count; i++)
        {
            CrystalFrog h = holders[i];
            if (h != winner) h.LoseHoldToWinner();
        }

        if (winner != this)
        {
            // We never touched her body fields; just forget her and pull back.
            ForgetVictim(body, roller);
            return false;
        }

        ClearForgottenVictim();
        return true;
    }

    /// <summary>
    /// Releases a victim this frog IS currently holding (Pulling) for the random
    /// winner of a simultaneous grab, then retracts its tongue and forgets her.
    /// </summary>
    private void LoseHoldToWinner()
    {
        CharacterBody heldBody = grabbedBody;
        CrystalRoller heldRoller = grabbedRoller;

        ReleaseGrab(false, true); // soft release: never kick her out of winner's pull
        tongueRoot = MouthWorld();
        tongueState = TongueState.Retracting;
        mouthOpen = false;
        ClearEscapeMash();
        UnregisterParry();
        ForgetVictim(heldBody, heldRoller);
        UpdateTongueLine(true);
    }

    private void ForgetVictim(CharacterBody body, CrystalRoller roller)
    {
        forgottenBody = body;
        forgottenRoller = roller;
        forgottenTarget = body != null ? body.transform
                        : roller != null ? roller.transform : null;
        forgottenTimer = Mathf.Max(0.1f, forgetVictimDuration);

        target = null;
        channeling = false;
        channelTimer = 0f;
        tongueCooldown = Mathf.Max(tongueCooldown, tongueCooldownTime);
        StartReleaseCooldown();
        ClearPending();
    }

    private void ClearForgottenVictim()
    {
        forgottenTimer = 0f;
        forgottenBody = null;
        forgottenRoller = null;
        forgottenTarget = null;
    }

    private bool TargetMatchesForgotten(Transform candidate)
    {
        if (forgottenTimer <= 0f || candidate == null) return false;
        if (forgottenTarget != null && candidate == forgottenTarget) return true;
        if (forgottenBody != null && candidate == forgottenBody.transform) return true;
        if (forgottenRoller != null && candidate == forgottenRoller.transform) return true;
        return false;
    }

    private bool IsTargetForgotten(CharacterBody body, CrystalRoller roller, Transform candidate)
    {
        if (forgottenTimer <= 0f) return false;
        if (body != null && body == forgottenBody) return true;
        if (roller != null && roller == forgottenRoller) return true;
        return TargetMatchesForgotten(candidate);
    }

    private bool HeldByOtherFrog(CharacterBody body, CrystalRoller roller)
    {
        if (body == null && roller == null) return false;
        for (int i = 0; i < FrogRegistry.Count; i++)
        {
            CrystalFrog f = FrogRegistry[i];
            if (f != null && f != this && f.gameObject.activeInHierarchy &&
                f.IsHoldingVictim(body, null, roller))
                return true;
        }
        return false;
    }

    private void StartRetract()
    {
        // Once the victim is inside, retraction is forbidden. Only the WASD
        // escape handler may release a living player from the closed mouth.
        if (grabbedIsPlayer && victimInsideMouth && GrabbedAlive()) return;
        ClearPending();
        ReleaseGrab(false);
        UnregisterParry();
        tongueRoot = MouthWorld();
        tongueState = TongueState.Retracting;
    }

    private void ApplyMotherLandingDamage()
    {
        if (!isMother) return;
        Vector3 feet = (Vector3)transform.position + Vector3.down * 0.25f;
        int hitCount = DamageQueryFilter.OverlapSphereNonAlloc(feet,
            Mathf.Max(0.1f, motherLandingRadius), ref landingOverlapBuffer);
        if (landingPlayers == null) landingPlayers = new HashSet<PlayerHealth>();
        if (landingMobs == null) landingMobs = new HashSet<MobHealth>();
        landingPlayers.Clear();
        landingMobs.Clear();
        for (int i = 0; i < hitCount; i++)
        {
            Collider h = landingOverlapBuffer[i];
            if (h == null || h.isTrigger) continue;
            if (h.transform == transform || h.transform.IsChildOf(transform)) continue;

            PlayerHealth hp = h.GetComponentInParent<PlayerHealth>();
            if (hp != null && landingPlayers.Add(hp))
            {
                DeathLog.SetPendingCause(DeathLog.CrystalFrogMother);
                CharacterBody victim = h.GetComponentInParent<CharacterBody>();
                if (victim != null) hp.TakeDamageCharacter(victim, motherLandingDamage, transform.position);
                else hp.TakeDamage(motherLandingDamage, transform.position);
                continue;
            }

            if (h.GetComponentInParent<CrystalFrog>() == null)
            {
                MobHealth mh = h.GetComponentInParent<MobHealth>();
                if (mh != null && !mh.IsDead && landingMobs.Add(mh)
                    && MobScreenVisibility.CanDamageMob(this, mh))
                    mh.TakeDamage(motherLandingDamage);
            }
        }
        // Keep the allocated capacity for the next landing without retaining
        // dead mob references between attacks.
        landingPlayers.Clear();
        landingMobs.Clear();
    }

    private void SenseTarget()
    {
        if (CheatState.MobsIgnorePlayer)
        {
            target = null;
            return;
        }
        if (blockedEscapeTimer > 0f)
            return;

        target = null;

        Vector3 me = (Vector3)transform.position;
        int hitCount = DamageQueryFilter.OverlapSphereNonAlloc(me, senseRange,
            ref senseOverlapBuffer);

        Transform best = null;
        float bestSqr = float.MaxValue;

        for (int i = 0; i < hitCount; i++)
        {
            Collider h = senseOverlapBuffer[i];
            if (h == null || h.isTrigger) continue;
            GameObject go = h.gameObject;
            if (!go.activeInHierarchy) continue;
            if (h.transform == transform || h.transform.IsChildOf(transform)) continue;

            PlayerHealth hp = go.GetComponentInParent<PlayerHealth>();
            if (hp != null && !hp.BothDead)
            {
                CharacterBody cb = null;
                if (senseBodies == null) senseBodies = new List<CharacterBody>(4);
                senseBodies.Clear();
                hp.GetComponentsInChildren(true, senseBodies);
                for (int b = 0; b < senseBodies.Count; b++)
                {
                    CharacterBody body = senseBodies[b];
                    if (body.gameObject.activeInHierarchy)
                    {
                        cb = body;
                        break;
                    }
                }
                Transform aim = cb != null ? cb.transform : hp.transform;
                if (!isMother && (IsTargetForgotten(cb, null, aim) || HeldByOtherFrog(cb, null))) continue;
                if (!IsVisibleThreat(aim)) continue;
                float dSqr = ((Vector3)aim.position - me).sqrMagnitude;
                if (dSqr < bestSqr)
                {
                    bestSqr = dSqr;
                    best = aim;
                }
                continue;
            }

            CrystalRoller cr = go.GetComponentInParent<CrystalRoller>();
            if (cr != null && cr.gameObject.activeInHierarchy)
            {
                if (!isMother && (IsTargetForgotten(null, cr, cr.transform) || HeldByOtherFrog(null, cr))) continue;
                if (!IsVisibleThreat(cr.transform)) continue;
                float dSqr = ((Vector3)cr.transform.position - me).sqrMagnitude;
                if (dSqr < bestSqr)
                {
                    bestSqr = dSqr;
                    best = cr.transform;
                }
                continue;
            }

            // A mother reacts to any other mob species, but never to either frog
            // variant. Ordinary frogs only notice player characters and rollers.
            if (isMother && go.GetComponentInParent<CrystalFrog>() == null)
            {
                MobHealth mob = go.GetComponentInParent<MobHealth>();
                if (mob != null && mob.gameObject.activeInHierarchy && !mob.IsDead
                    && IsVisibleThreat(mob.transform))
                {
                    float dSqr = ((Vector3)mob.transform.position - me).sqrMagnitude;
                    if (dSqr < bestSqr)
                    {
                        bestSqr = dSqr;
                        best = mob.transform;
                    }
                }
            }
        }

        if (senseBodies != null) senseBodies.Clear();
        target = best;
    }

    private bool IsVisibleThreat(Transform candidate)
    {
        if (candidate == null || !candidate.gameObject.activeInHierarchy) return false;
        Vector3 delta = candidate.position - transform.position;
        if (delta.magnitude > senseRange) return false;
        return HasClearPathTo(candidate.position);
    }

    private bool TargetAlive()
    {
        if (target == null) return false;
        if (!target.gameObject.activeInHierarchy) return false;
        Transform root = target.root;
        return (root == null || root.gameObject.activeInHierarchy) && IsVisibleThreat(target);
    }

    private bool HasClearPathTo(Vector3 targetPos)
    {
        Vector3 me = (Vector3)transform.position;
        Vector3 to = targetPos - me;
        float dist = to.magnitude;
        if (dist < 0.05f) return true;

        Vector3 dir = to / dist;
        Vector3 perp = new Vector3(-dir.y, dir.x, 0f);
        float half = selfCollider != null ? selfCollider.bounds.extents.x : 0.4f;
        LayerMask mask = ScanMask();

        if (TryCastWall(me, dir, dist, mask, out _))
            return false;

        int blockedSides = 0;
        if (TryCastWall(me + perp * half, dir, dist, mask, out _)) blockedSides++;
        if (TryCastWall(me - perp * half, dir, dist, mask, out _)) blockedSides++;

        return blockedSides < 2;
    }

    private bool TryCastWall(Vector3 origin, Vector3 dir, float dist, LayerMask mask, out RaycastHit hit)
    {
        RaycastHit[] hits = wallProbeHits;
        int count = Physics.RaycastNonAlloc(origin, dir, hits, dist, mask);
        if (count == hits.Length)
        {
            hits = Physics.RaycastAll(origin, dir, dist, mask);
            count = hits.Length;
        }
        hit = default;
        bool found = false;
        float best = float.MaxValue;
        for (int i = 0; i < count; i++)
        {
            RaycastHit h = hits[i];
            if (h.collider == null || h.collider.isTrigger) continue;
            if (h.collider.transform == transform || h.collider.transform.IsChildOf(transform)) continue;
            if (h.collider.GetComponentInParent<CrystalRoller>() != null) continue;
            if (h.collider.GetComponentInParent<CrystalFrog>() != null) continue;
            if (h.collider.GetComponentInParent<PlayerHealth>() != null) continue;

            // RaycastAll is not distance-sorted; the 3D scene has stacked floor
            // colliders, so always use the nearest valid hit.
            if (!found || h.distance < best)
            {
                found = true;
                best = h.distance;
                hit = h;
            }
        }
        return found;
    }

    private LayerMask ScanMask()
    {
        LayerMask mask = wallMask | groundMask | obstacleMask;
        if (mask == 0) mask = ~0;
        return mask;
    }

    // In the 3D scene the gameplay root sits at the authored model transform,
    // while the collider is centred on the visible mesh. Navigation checks must
    // use the collider centre; using transform.position puts the floor probes
    // below the floor and makes every ledge look like a pit.
    private Vector3 BodyCenter()
    {
        return selfCollider != null ? selfCollider.bounds.center : (Vector3)transform.position;
    }

    private enum WallAction : byte { Clear, Jump, Turn, Back }

    private WallAction CheckJumpAhead(float dirX)
    {
        plannedHopDist = JumpDistance();
        if (!IsGrounded())
            return WallAction.Clear;
        if (IsPitAhead(dirX))
            return WallAction.Turn;

        LayerMask mask = ScanMask();
        Vector3 center = BodyCenter();
        float halfW = selfCollider != null ? selfCollider.bounds.extents.x : 0.4f;
        float halfH = selfCollider != null ? selfCollider.bounds.extents.y : 0.5f;
        Vector3 dir = new Vector3(Mathf.Sign(dirX), 0f, 0f);
        Vector3 feetOffset = Vector3.up * (-halfH + 0.15f);
        Vector3 headOffset = Vector3.up * (halfH - 0.08f);
        Vector3 front = center + dir * halfW;
        float length = JumpDistance();

        if (TryCastWall(front + headOffset, dir, length, mask, out _))
            return WallAction.Turn;

        bool feetBlocked = TryCastWall(front + feetOffset, dir, length, mask, out RaycastHit feetHit);
        if (feetBlocked && feetHit.collider != null
            && feetHit.collider.bounds.max.y > center.y + halfH - 0.05f)
            return WallAction.Turn;

        if (feetBlocked)
        {
            if (feetHit.collider != null)
            {
                float nearD = halfW + feetHit.distance;
                float farD = nearD + feetHit.collider.bounds.size.x;
                float cand = Mathf.Clamp(farD + halfW + 0.1f, 0f, JumpDistance());
                if (!ArcClearsObstacle(center, halfH, feetHit.collider, nearD, farD, cand))
                    return WallAction.Back;
                if (!LandingPointSolid(center, dir, cand, halfW, halfH, mask))
                    return WallAction.Back;
                plannedHopDist = cand;
            }
            return WallAction.Jump;
        }

        const int stations = 3;
        for (int s = 0; s < stations; s++)
        {
            float p = stations <= 1 ? 0f : (float)s / (stations - 1);
            Vector3 station = front + feetOffset + dir * (length * p);
            float remaining = Mathf.Max(0.05f, length * (1f - p));

            bool leftHit = TryCastWall(station + Vector3.left * halfW, dir, remaining, mask, out _);
            bool rightHit = TryCastWall(station + Vector3.right * halfW, dir, remaining, mask, out _);
            if ((leftHit ? 1 : 0) + (rightHit ? 1 : 0) >= 2)
                return WallAction.Turn;
        }

        float extent = MobNav.FloorExtent(center + feetOffset, dirX, length, maxFallDepth + 0.4f, mask);
        if (extent < length - 0.05f)
        {
            if (extent <= halfW + 0.2f)
                return WallAction.Turn;
            plannedHopDist = Mathf.Clamp(extent - halfW - 0.15f, 0.8f, length);
        }

        return WallAction.Clear;
    }

    private bool LandingPointSolid(Vector3 center, Vector3 dir, float dist, float halfW, float halfH, LayerMask mask)
    {
        Vector3 feetLevel = center + dir * dist;
        Vector3 basePoint = feetLevel + Vector3.down * (halfH - 0.05f);
        float depth = maxFallDepth + 0.4f;

        if (!MobNav.HasFloor(basePoint, depth, mask)) return false;
        if (!MobNav.HasFloor(basePoint + Vector3.left * halfW, depth, mask)) return false;
        if (!MobNav.HasFloor(basePoint + Vector3.right * halfW, depth, mask)) return false;
        return true;
    }

    private bool ObstacleAhead(float dir)
    {
        float halfWidth = selfCollider != null ? selfCollider.bounds.extents.x : 0.4f;
        float halfHeight = selfCollider != null ? selfCollider.bounds.extents.y : 0.5f;
        LayerMask mask = ScanMask();

        Vector3 center = BodyCenter();
        Vector3 wallOrigin = center + new Vector3(dir * (halfWidth + 0.05f), 0f, 0f);
        RaycastHit wall;
        if (TryCastWall(wallOrigin, Vector3.right * Mathf.Sign(dir), 0.35f, mask, out wall))
            return true;

        LayerMask pitMask = groundMask != 0 ? groundMask : mask;
        Vector3 pitOrigin = center + new Vector3(dir * halfWidth, -halfHeight + 0.15f, 0f);
        RaycastHit pit;
        if (!TryCastWall(pitOrigin, Vector3.down, maxFallDepth + 0.3f, pitMask, out pit))
            return true;
        return pit.distance > maxFallDepth;
    }

    private bool IsPitAhead(float dir)
    {
        float halfWidth = selfCollider != null ? selfCollider.bounds.extents.x : 0.4f;
        float halfHeight = selfCollider != null ? selfCollider.bounds.extents.y : 0.5f;
        LayerMask pitMask = groundMask != 0 ? groundMask : ScanMask();

        Vector3 pitOrigin = BodyCenter() + new Vector3(dir * halfWidth, -halfHeight + 0.15f, 0f);
        RaycastHit pit;
        if (!TryCastWall(pitOrigin, Vector3.down, maxFallDepth + 0.3f, pitMask, out pit))
            return true;
        return pit.distance > maxFallDepth;
    }

    private bool IsGrounded()
    {
        Vector3 down = Vector3.down;
        Vector3 origin;
        float dist = groundCheckDistance;

        if (setup3D)
        {
            origin = transform.TransformPoint(groundLocal);
        }
        else
        {
            float halfH = selfCollider != null ? selfCollider.bounds.extents.y : 0.5f;
            origin = (Vector3)transform.position + down * halfH;
            if (dist < 0.1f) dist = 0.25f;
        }

        LayerMask mask = groundMask;
        if (mask == 0)
            mask = ~0;

        RaycastHit[] hits = groundProbeHits;
        int count = Physics.RaycastNonAlloc(origin, down, hits, dist, mask);
        if (count == hits.Length)
        {
            hits = Physics.RaycastAll(origin, down, dist, mask);
            count = hits.Length;
        }
        for (int i = 0; i < count; i++)
        {
            RaycastHit h = hits[i];
            if (h.collider == null || h.collider.isTrigger) continue;

            Transform t = h.collider.transform;
            if (t == transform || t.IsChildOf(transform)) continue;
            if (h.collider.GetComponentInParent<CrystalRoller>() != null) continue;
            if (h.collider.GetComponentInParent<CrystalFrog>() != null) continue;
            if (h.collider.GetComponentInParent<PlayerHealth>() != null) continue;
            return true;
        }
        return false;
    }

    private void SpawnChildren()
    {
        // Version-2 playback recreates births from recorded SpawnChild actions.
        // Do not let the independently running AI produce a second child when
        // its timer differs slightly from the recorded run.
        if (ReplayManager.IsCommandPlayback) return;
        if (!CanGiveBirth()) return;

        GameObject prefab = ResolveChildPrefab();
        if (prefab == null) return;

        AnimTrigger(birthAnimParam);
        GameSfx.PlayAt(MouthWorld(), "FrogCroak", 0.55f, 1f, 30f, 0.04f,
            isMother ? 0.70f : 1f);

        // Exactly one child per birth cycle; spawnCount is retained for old
        // prefab compatibility but no longer controls a brood burst.
        for (int i = 0; i < 1; i++)
        {
            float offset = (i - (spawnCount - 1) * 0.5f) * spawnRadius;
            Vector3 pos = (Vector3)transform.position + new Vector3(offset, -0.3f, 0f);
            GameObject child = Instantiate(prefab, pos, prefab.transform.rotation);
            CrystalFrog childFrog = child.GetComponent<CrystalFrog>();
            if (childFrog != null) childFrog.MakeChild(childScale);
            IgnoreChildCollisions(child);
            ReplayManager.RegisterCommandReplayActor(child.transform);
            ReplayManager.RecordActorActionAtTarget(this, "SpawnChild", child.name,
                child.transform.position, child.transform.localScale.x);
        }
    }

    /// <summary>
    /// Recreates one previously born child while restoring a world snapshot.
    /// The save ID is retained so later captures match this instance rather
    /// than creating another child on every load.
    /// </summary>
    public CrystalFrog CreateRestoredChild(Vector3 position, Quaternion rotation,
        float scale, string saveId)
    {
        if (!isMother || string.IsNullOrEmpty(saveId)) return null;

        GameObject prefab = ResolveChildPrefab();
        if (prefab == null) return null;

        GameObject child = Instantiate(prefab, position, rotation);
        if (child == null) return null;

        CrystalFrog childFrog = child.GetComponent<CrystalFrog>();
        if (childFrog == null)
        {
            Debug.LogWarning("[CrystalFrog] Cannot restore spawned child: prefab has no CrystalFrog component.", child);
            Destroy(child);
            return null;
        }

        childFrog.MakeChild(scale, saveId);
        IgnoreChildCollisions(child);
        return childFrog;
    }

    /// <summary>
    /// Resolves the child prefab once. The direct reference is used first: the
    /// frog prefabs live in Assets/Prefabs, outside every Resources folder, so a
    /// Resources path can never find them. The inspector string stays as a
    /// fallback for projects that keep the child prefab under Resources. No
    /// prefab at all disables birth entirely, so the mother never clones herself.
    /// </summary>
    private GameObject ResolveChildPrefab()
    {
        if (childPrefabResolved) return childPrefab;
        childPrefabResolved = true;

        if (normalFrogPrefab != null)
        {
            childPrefab = normalFrogPrefab;
            return childPrefab;
        }

        string path = childPrefabPath == null ? string.Empty : childPrefabPath.Trim();
        if (path.Length == 0) return null;

        const string extension = ".prefab";
        if (path.EndsWith(extension, System.StringComparison.OrdinalIgnoreCase))
            path = path.Substring(0, path.Length - extension.Length);

        const string resourcesFolder = "Resources/";
        int resourcesIndex = path.IndexOf(resourcesFolder, System.StringComparison.OrdinalIgnoreCase);
        if (resourcesIndex >= 0)
            path = path.Substring(resourcesIndex + resourcesFolder.Length);

        childPrefab = Resources.Load<GameObject>(path);
        if (childPrefab == null)
            Debug.LogWarning("[CrystalFrog] Child prefab not found in Resources: " + childPrefabPath);
        return childPrefab;
    }

    private void MakeChild(float scale, string saveId = null)
    {
        isMother = false;
        spawnedChild = true;
        spawnedSaveId = string.IsNullOrEmpty(saveId)
            ? System.Guid.NewGuid().ToString("N")
            : saveId;
        transform.localScale = Vector3.one * Mathf.Max(0.01f, scale);
        spawnInterval = 0f;
        openMouthState = "MouthOpen";
        // The clone ran Setup3D while still marked as a mother, so fix its HP
        // now that it has become an ordinary crystal frog.
        ConfigureHealth();
        InitRuntime(true);
    }

    private bool CanGiveBirth()
    {
        // Without a child prefab there is no birth at all. The mother must never
        // fall back to cloning herself.
        if (ResolveChildPrefab() == null) return false;
        if (isJumping) return false;
        if (!IsGrounded()) return false;
        return body == null || body.linearVelocity.y <= 0.1f;
    }

    private bool IsAttackingTarget()
    {
        if (target == null || !TargetAlive()) return false;
        return Vector3.Distance((Vector3)transform.position, (Vector3)target.position) <= TongueReach();
    }

    private void IgnoreChildCollisions(GameObject child)
    {
        Collider[] childColliders = child.GetComponentsInChildren<Collider>(true);
        Collider[] motherColliders = GetComponentsInChildren<Collider>(true);
        foreach (Collider mc in motherColliders)
        {
            if (mc == null) continue;
            foreach (Collider cc in childColliders)
            {
                if (cc == null) continue;
                Physics.IgnoreCollision(mc, cc, true);
            }
        }
    }

    private void IgnoreAllFrogCollisions()
    {
        for (int i = 0; i < FrogRegistry.Count; i++)
        {
            CrystalFrog f = FrogRegistry[i];
            if (f == null || f == this) continue;
            IgnoreCollisionsBetween(this, f);
        }
    }

    private void IgnoreCollisionsBetween(CrystalFrog a, CrystalFrog b)
    {
        Collider[] ac = a.GetComponentsInChildren<Collider>(true);
        Collider[] bc = b.GetComponentsInChildren<Collider>(true);
        foreach (Collider ca in ac)
        {
            if (ca == null) continue;
            foreach (Collider cb in bc)
            {
                if (cb == null) continue;
                Physics.IgnoreCollision(ca, cb, true);
            }
        }
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(0f, 1f, 1f, 0.3f);
        Gizmos.DrawWireSphere(transform.position, senseRange);

        Gizmos.color = new Color(1f, 0f, 0f, 0.5f);
        Gizmos.DrawWireSphere(transform.position, tongueRange);

        Gizmos.color = new Color(1f, 1f, 0f, 0.4f);
        Gizmos.DrawWireSphere(transform.position, tongueMaxLength);

        if (setup3D)
        {
            Vector3 mouthPos = transform.TransformPoint(mouthLocal);
            Gizmos.color = new Color(1f, 0f, 1f, 0.6f);
            Gizmos.DrawWireSphere(mouthPos, tongueRadius);

            Vector3 groundPos = transform.TransformPoint(groundLocal);
            Gizmos.color = Color.green;
            Gizmos.DrawLine(groundPos, groundPos + Vector3.down * groundCheckDistance);
        }

        float dir = Application.isPlaying ? moveDirection : 1f;
            Vector3 center = (Vector3)transform.position;
            float halfH = selfCollider != null ? selfCollider.bounds.extents.y : 0.5f;
            float halfW = selfCollider != null ? selfCollider.bounds.extents.x : 0.4f;
            float len = JumpDistance();
            Vector3 fwd = new Vector3(dir * len, 0f, 0f);

            Gizmos.color = Color.white;
            Gizmos.DrawLine(center + new Vector3(0f, -halfH + 0.08f, 0f), center + new Vector3(0f, -halfH + 0.08f, 0f) + fwd);
            Gizmos.color = new Color(0.8f, 0.8f, 0.8f, 0.8f);
            Gizmos.DrawLine(center + new Vector3(-halfW, -halfH + 0.08f, 0f), center + new Vector3(-halfW, -halfH + 0.08f, 0f) + fwd);
            Gizmos.DrawLine(center + new Vector3(halfW, -halfH + 0.08f, 0f), center + new Vector3(halfW, -halfH + 0.08f, 0f) + fwd);

            Gizmos.color = Color.red;
            Gizmos.DrawLine(center + new Vector3(0f, halfH - 0.08f, 0f), center + new Vector3(0f, halfH - 0.08f, 0f) + fwd);

            Gizmos.color = new Color(0.3f, 0.8f, 0.3f, 0.6f);
            Gizmos.DrawLine(center, center + new Vector3(0f, JumpHeight(), 0f));

            if (Application.isPlaying && plannedHopDist > 0.01f && plannedHopDist < len - 0.05f)
            {
                Gizmos.color = new Color(0f, 1f, 0.5f, 0.9f);
                Gizmos.DrawLine(center + new Vector3(0f, -halfH + 0.08f, 0f),
                                center + new Vector3(dir * plannedHopDist, -halfH + 0.08f, 0f));
                Gizmos.DrawWireSphere(center + new Vector3(dir * plannedHopDist, -halfH + 0.08f, 0f), 0.12f);
            }

        DrawJumpTrajectory();
    }

    private void DrawJumpTrajectory()
    {
        if (!trjActive) return;

        Gizmos.color = new Color(0f, 1f, 1f, 0.9f);
        float dur = trjLandFound ? trjLandTime : trjDuration;
        const int pts = 24;
        Vector3 prev = trjStart;
        for (int i = 1; i <= pts; i++)
        {
            float t = dur * i / pts;
            float x = trjStart.x + trjVx * t;
            float y = trjStart.y + trjVy * t - 0.5f * trjG * t * t;
            Vector3 cur = new Vector3(x, y, 0f);
            Gizmos.DrawLine(prev, cur);
            prev = cur;
        }

        Gizmos.color = new Color(1f, 0f, 1f, 1f);
        Gizmos.DrawWireSphere(trjLandPoint, 0.18f);
    }
}



