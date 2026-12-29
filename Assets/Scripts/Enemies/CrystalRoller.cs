using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(Rigidbody))]
public class CrystalRoller : MonoBehaviour, IParryableProjectile
{
    private static PhysicsMaterial noStickMaterial;
    [Header("Режим (true = домашний, false = дикий)")]
    public bool Friendly;

    [Header("Цели")]
    [SerializeField] private string[] targetTags = { "Player" };

    [Header("Зоны")]
    [SerializeField] private Transform patrolCenter;
    [SerializeField] private float territoryRadius = 6f;
    [SerializeField] private float viewDistance = 7f;
    [Tooltip("Вплотную моб замечает игрока даже без проверки линии видимости.")]
    [SerializeField] private float closeSightRange = 2.5f;

    [Header("Скорости")]
    [SerializeField] private float patrolSpeed = 3.5f;
    [SerializeField] private float alertSpeed = 5f;
    [SerializeField] private float maxHorizontalSpeed = 10f;
    [SerializeField] private float maxUpwardSpeed = 12f;
    [SerializeField] private float maxFallSpeed = 18f;

    [Header("Случайность патруля")]
    [SerializeField] private float patrolIdleMin = 0.3f;
    [SerializeField] private float patrolIdleMax = 1.4f;

    [Header("Прыжок перемещения (дикий)")]
    [SerializeField] private float maxJumpHeight = 1.5f;

    [Header("Прыжок атаки (дикий)")]
    [SerializeField] private float attackJumpRange = 3f;
    [SerializeField] private float attackCooldown = 1.5f;

    [Header("Шипы (Spikes)")]
    [SerializeField] private Transform spikes;
    [SerializeField] private float spikeScalePatrol = 0.1f;
    [SerializeField] private float spikeScaleChase = 0.5f;
    [SerializeField] private float spikeScaleAttack = 1f;
    [SerializeField] private float spikeLerpSpeed = 14f;

    [Header("Урон")]
    [SerializeField] private int contactDamage = 1;
    [SerializeField] private float damageCooldown = 0.8f;
    [SerializeField] private float pauseAfterHit = 1f;
    [SerializeField] private float aggroOnContactMemory = 4f;

    [Header("Парирование")]
    [Tooltip("Parry = только голубая звезда, PerfectParry = добавляет зелёное окно.")]
    [SerializeField] private global::ParryType parryType = global::ParryType.Parry;
    [Tooltip("Дистанция, на которой атака роллера показывает парируемую звезду.")]
    [SerializeField] private float parryStarRange = 4f;

    [Header("Преследование (дикий)")]
    [SerializeField] private float maxChaseDistance = 12f;

    [Header("Территории (дикие)")]
    [SerializeField] private float territoryGrowthOnKill = 1.35f;
    [SerializeField] private float huntingGrowthOnKill = 1.25f;
    [SerializeField] private float rallyMemory = 6f;
    [SerializeField] private float packSeparation = 2f;

    [Header("Охота (дикие)")]
    [SerializeField] private float huntChanceRival = 0.35f;
    [SerializeField] private float huntCooldownMin = 7f;
    [SerializeField] private float huntCooldownMax = 14f;
    [SerializeField] private float huntRetryMin = 3f;
    [SerializeField] private float huntRetryMax = 6f;

    [Header("Страх (домашний)")]
    [SerializeField] private float fearSpeed = 5f;
    [SerializeField] private float fearDistance = 5f;
    [SerializeField] private float fearJumpForce = 8f;
    [SerializeField] private float staminaMax = 5f;
    [SerializeField] private float staminaDrainPerSec = 1f;
    [SerializeField] private float staminaRegenPerSec = 1f;
    [SerializeField] private float exhaustedSpeed = 1f;
    [SerializeField] private float threatMemoryTime = 3f;
    [SerializeField] private float avoidDuration = 6f;

    [Header("Препятствия")]
    [SerializeField] private float maxFallDepth = 0.8f;
    [Tooltip("Самый широкий разрыв, через который моб ещё может перепрыгнуть. Всё шире — обход или разворот.")]
    [SerializeField] private float maxCrossableGap = 0.45f;
    [Tooltip("Как далеко вперёд сканируется край пропасти, прежде чем моб решит, что перепрыгнуть нельзя.")]
    [SerializeField] private float pitScanDistance = 3.5f;
    [Tooltip("Сколько секунд моб отходит от края пропасти, прежде чем снова попробовать подойти.")]
    [SerializeField] private float pitBackoffTime = 0.4f;
    [SerializeField] private LayerMask wallMask;

    [Header("Проверка стен (двойной веер)")]
    [SerializeField] private Transform wallCheck;
    [SerializeField] private int wallRayCount = 5;
    [SerializeField] private float wallRayLength = 1.2f;
    [SerializeField] private int jumpRayCount = 5;
    [SerializeField] private float jumpRayLength = 2.4f;
    [SerializeField] private int wallHitsForTurn = 3;
    [SerializeField] private int wallHitsForJump = 2;

    [Header("Проверки")]
    [SerializeField] private Transform groundCheck;
    [SerializeField] private float groundCheckDistance = 0.15f;
    [SerializeField] private LayerMask groundMask;
    [SerializeField] private LayerMask obstacleMask;

    [Header("Мирный режим")]
    [SerializeField] private float keepDistance = 1.6f;
    [SerializeField] private float petRadius = 2f;

    [Header("Поглаживание")]
    [SerializeField] private InteractionSettings interactionSettings;
    [SerializeField] private Animator characterAnimator;
    [SerializeField] private string petTrigger = "Pet";
    [SerializeField] private float petDuration = 0.8f;
    [SerializeField] private float petAttractSpeed = 6f;
    [SerializeField] private float petAttractDistance = 0.5f;

    [Header("Характер (домашний)")]
    [SerializeField] private bool personalityTactile;
    [SerializeField] private bool personalitySociophobia;
    [SerializeField] private bool personalityCowardice;
    [SerializeField] private bool personalityBravery;
    [SerializeField] private bool personalityOverbravery;
    [SerializeField] private bool personalityJealousy;
    [SerializeField] private int tactileSleepPats = 4;
    [SerializeField] private float sociophobiaRadius = 5f;
    [SerializeField] private float braveryStrikeInterval = 2.2f;
    [SerializeField] private float braveryStrikeDuration = 1.1f;
    [SerializeField] private float jealousyRadius = 2.5f;
    [SerializeField] private float jealousyRetargetCooldown = 3f;
    [SerializeField] private float retaliationDuration = 5f;
    [SerializeField] private float dodgeCooldownTime = 2f;
    [SerializeField] private float dodgeBackSpeed = 3f;
    [SerializeField] private float dodgeJumpForce = 4f;
    [SerializeField] private float cowardicePatReduction = 0.5f;

    [Header("Память об игроке (домашний)")]
    [SerializeField] private float playerMemoryTime = 5f;

    [Header("Страх перед лягушками (домашний и дикий)")]
    [SerializeField] private float frogFearDistance = 10f;
    [SerializeField] private float frogFleeMemoryTime = 4f;
    [SerializeField] private float frogFleeSpeed = 6f;

    [Header("Внешний вид")]
    [SerializeField] private Transform visual;
    [SerializeField] private float rollRadius = 0.5f;

    // 3D model support: keep the authored model orientation/scale instead of
    // overwriting it with the sprite-era absolute values.
    private Quaternion visualBaseWorldRot = Quaternion.identity;
    private Vector3 spikeBaseScale = Vector3.one;

    [Header("Глаза (общие)")]
    [SerializeField] private Transform pupil;
    [SerializeField] private SpriteRenderer pupilRenderer;
    [SerializeField] private float pupilMaxOffset = 0.12f;
    [SerializeField] private float pupilMoveSpeed = 7f;

    [Header("Глаза (дикий)")]
    [SerializeField] private Sprite wildPupilNormal;
    [SerializeField] private Sprite wildPupilAggressive;
    [SerializeField] private float wildPupilSizeFear = 0.6f;

    [Header("Глаза (домашний)")]
    [SerializeField] private Sprite homePupilNormal;
    [SerializeField] private Sprite homePupilScared;
    [SerializeField] private Sprite homePupilHappy;
    [SerializeField] private float homePupilSizeNormal = 1f;
    [SerializeField] private float homePupilSizeScared = 0.6f;
    [SerializeField] private float homePupilSizeHappy = 1f;
    [SerializeField] private float homePupilTrembleAmount = 0.035f;
    [Header("Веки (домашний)")]
    [SerializeField] private Transform eyelidRoot;
    [SerializeField] private GameObject eyelidsHappyOpen;
    [SerializeField] private GameObject eyelidsHappyClosed;
    [SerializeField] private GameObject eyelidsClosed;

    [Header("Отступление и рейд (дикие)")]
    [SerializeField] private float lowHpRetreatThreshold = 1f;
    [SerializeField] private float raidDelayMin = 8f;
    [SerializeField] private float raidDelayMax = 18f;
    [SerializeField] private float raidTimeoutTime = 40f;

    [Header("Восстановление ХП")]
    [SerializeField] private float wildRegenInterval = 10f;
    [SerializeField] private float friendlyRegenInterval = 5f;

    [Header("Слои при прохождении")]
    [SerializeField] private int passSortingBoost = 2;

    [Header("Звуки")]
    [SerializeField] private AudioSource soundSource;
    [SerializeField] private AudioClip petSound;

    private static readonly List<CrystalRoller> Registry = new List<CrystalRoller>();

    public static CrystalRoller FindNearestPet(Vector3 pos, float maxDist)
    {
        CrystalRoller best = null;
        float bestSqr = maxDist * maxDist;
        for (int i = 0; i < Registry.Count; i++)
        {
            CrystalRoller roller = Registry[i];
            if (roller == null || !roller.Friendly || !roller.gameObject.activeInHierarchy) continue;
            float sqr = ((Vector3)roller.transform.position - pos).sqrMagnitude;
            if (sqr < bestSqr)
            {
                bestSqr = sqr;
                best = roller;
            }
        }
        return best;
    }

    // --- IParryableProjectile -------------------------------------------------
    // The roller is not a shot, but it uses the same shield contract so a fresh
    // RMB press inside the parry reach can stop its lunge/contact attack.

    public global::ParryType ParryType => parryType;
    public bool PerfectStarLit =>
        parryType == global::ParryType.PerfectParry && perfectStarTimer > 0f;
    public bool PerfectArmed { get; private set; }
    public Transform Source => transform;

    public bool IsWithinReach(Vector3 playerPosition, float reach)
    {
        if (Friendly || parryType == global::ParryType.NoParry || reach <= 0f) return false;
        if (myHealth != null && myHealth.IsDead || isCrashed || !parryRegistered ||
            !IsPlayerTargeted()) return false;

        Vector3 delta = transform.position - playerPosition;
        delta.z = 0f;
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
        if (parryType == global::ParryType.NoParry) return;
        playerParriedThisRoller = true;

        // A parried attack is interrupted and reflected back into the roller:
        // 2x its own contact damage, or 3x for a perfect parry.
        int parryDamage = contactDamage * (perfect ? 3 : 2);
        if (myHealth != null && !myHealth.IsDead)
            myHealth.TakeDamage(parryDamage);

        EndParryFeedback();

        // A parried crystal loses the attack and is left stunned on the ground.
        isJumping = false;
        wasAirborne = false;
        isAttackJump = false;
        attackTarget = null;
        wasGrounded = true;
        damageTimer = Mathf.Max(damageTimer, damageCooldown);
        pauseTimer = Mathf.Max(pauseTimer, 1f);
        isCrashed = true;
        crashSleepTimer = Mathf.Max(crashSleepTimer, 1f);
        if (body != null && !body.isKinematic)
        {
            body.linearVelocity = Vector3.zero;
            KnockAwayFromTarget(player != null ? player.position : transform.position - Vector3.right,
                3.2f);
        }
        GameplayFx.PlayAt(transform.position, "ThrowHit", 1f);
    }

    /// <summary>
    /// Cancels an accepted parry without dealing the reflected damage. Stop the
    /// lunge and give the roller a short damage/pause grace period so the next
    /// physics contact cannot immediately hit the player after a replay/disable.
    /// </summary>
    public void CancelPendingParry()
    {
        EndParryFeedback();
        isJumping = false;
        wasAirborne = false;
        isAttackJump = false;
        attackTarget = null;
        damageTimer = Mathf.Max(damageTimer, damageCooldown);
        pauseTimer = Mathf.Max(pauseTimer, 0.35f);
        if (body != null && !body.isKinematic)
            body.linearVelocity = new Vector3(0f, body.linearVelocity.y, 0f);
    }

    /// <summary>
    /// Keeps the parry markers on a live, hostile roller. Blue means the
    /// contact/lunge can be parried; green is the short perfect window during
    /// the jump attack.
    /// </summary>
    private void UpdateParryFeedback(float dt)
    {
        bool visible = ShouldShowParryStar();
        // Register only while this roller is actually telegraphing an attack.
        // A nearby idle/friendly roller must not consume the shield's fresh press.
        RefreshParryRegistration(visible);

        if (visible)
        {
            Vector3 point = ParryStarPoint();
            if (parryBlueStar == null)
            {
                parryBlueStar = GameplayFx.SpawnStar(point,
                    ParryableProjectile.BlueStarColor, 30f);
                GameplayFx.Play("ShieldStarIgniteBlue", 0.55f);
            }
            else
            {
                parryBlueStar.transform.position = point;
            }
            lastStarPoint = point;
        }
        else
        {
            ReleaseBlueStar();
        }

        if (parryType == global::ParryType.PerfectParry && visible && isAttackJump)
        {
            attackParryElapsed += dt;
            if (!perfectGreenSpawned && attackParryFlightTime > 0f &&
                attackParryElapsed >= attackParryFlightTime * 0.5f)
            {
                perfectGreenSpawned = true;
                perfectStarTimer = ParryableProjectile.PerfectParryWindow;
                ReleaseGreenStar();
                parryGreenStar = GameplayFx.SpawnStar(lastStarPoint,
                    ParryableProjectile.PerfectStarColor,
                    ParryableProjectile.PerfectParryWindow);
                GameplayFx.Play("ShieldStarIgnitePerfectGreen", 0.55f);
            }
        }
        else if (!isAttackJump)
        {
            attackParryElapsed = 0f;
            attackParryFlightTime = 0f;
            perfectGreenSpawned = false;
            perfectStarTimer = 0f;
            PerfectArmed = false;
            ReleaseGreenStar();
        }

        if (parryGreenStar != null)
            parryGreenStar.transform.position = ParryStarPoint();

        if (perfectStarTimer <= 0f) return;

        perfectStarTimer -= dt;
        if (perfectStarTimer > 0f) return;

        perfectStarTimer = 0f;
        ReleaseGreenStar();
        // A press made while the green star was lit stays armed until contact.
    }

    private bool ShouldShowParryStar()
    {
        if (parryType == global::ParryType.NoParry || Friendly || isCrashed) return false;
        if (myHealth != null && myHealth.IsDead) return false;
        if (player == null || !player.gameObject.activeInHierarchy) return false;
        // The star is a warning about an attack the player can get hit by. A
        // roller chasing a rival roller (or retreating to its home) must not
        // light it just because the player happens to be nearby.
        if (!IsPlayerTargeted()) return false;

        Vector3 delta = player.position - transform.position;
        delta.z = 0f;

        // Only light the marker for an attack that is actually happening: an
        // attack jump in flight, or a chase that already reached attack range
        // and is closing in. Previously every chase inside the wider parry
        // radius lit it, so rollers that could not jump (terrain, cooldown,
        // pit guard) looked like they were telegraphing an attack while simply
        // rolling at the player.
        float closing = body != null
            ? body.linearVelocity.x * Mathf.Sign(delta.x)
            : 0f;
        bool inAttackRange = Mathf.Abs(delta.x) <= attackJumpRange + 0.2f;
        if (!isAttackJump && !(inAttackRange && closing > 0.5f)) return false;

        return delta.sqrMagnitude <= parryStarRange * parryStarRange;
    }

    /// <summary>True when the roller's current hostile target is the player.</summary>
    private bool IsPlayerTargeted()
    {
        if (player == null) return false;
        if (attackTarget != null)
            return FindPlayerHealth(attackTarget.gameObject) != null;
        if (target != null) return FindPlayerHealth(target.gameObject) != null;
        return false;
    }

    private Vector3 ParryStarPoint()
    {
        return transform.position + Vector3.up * 0.75f;
    }

    private void RefreshParryRegistration(bool visible)
    {
        if (visible)
        {
            // HashSet registration is idempotent. Reassert it while the attack is
            // visible so a scene-wide ParryRegistry.Clear cannot leave a stale flag.
            parryRegistered = true;
            ParryRegistry.Register(this);
        }
        else if (parryRegistered)
        {
            UnregisterParry();
        }
    }

    private void UnregisterParry()
    {
        parryRegistered = false;
        ParryRegistry.Unregister(this);
    }

    private void EndParryFeedback()
    {
        UnregisterParry();
        PerfectArmed = false;
        perfectStarTimer = 0f;
        perfectGreenSpawned = false;
        attackParryElapsed = 0f;
        attackParryFlightTime = 0f;
        ReleaseBlueStar();
        ReleaseGreenStar();
    }

    private void ReleaseBlueStar()
    {
        if (parryBlueStar == null) return;
        Destroy(parryBlueStar);
        parryBlueStar = null;
    }

    private void ReleaseGreenStar()
    {
        if (parryGreenStar == null) return;
        Destroy(parryGreenStar);
        parryGreenStar = null;
    }

    private bool TryPlayerParry(Collider hitCollider, Vector3 contactPoint)
    {
        if (hitCollider == null || Friendly || isCrashed ||
            parryType == global::ParryType.NoParry ||
            (myHealth != null && myHealth.IsDead)) return false;
        if (hitCollider.GetComponentInParent<PlayerHealth>() == null) return false;
        PlayerShield shield = PlayerShield.Instance;
        return shield != null && shield.TryParry(this, contactPoint, transform.position);
    }

    private static Vector3 ContactPoint(Collision collision)
    {
        if (collision == null) return Vector3.zero;
        if (collision.contactCount > 0) return collision.GetContact(0).point;
        return collision.collider != null ? collision.collider.bounds.center : Vector3.zero;
    }

    private const float MaxJumpMargin = 1.2f;

    private Rigidbody body;
    private Collider selfCollider;
    [SerializeField] private float gravityScale = 1f;
    private SphereCollider visionTrigger;
    private GameObject visionTriggerObject;
    private Vector3 homePosition;
    private Transform player;

    private readonly List<Collider> inVision = new List<Collider>();

    private const int PupilNormal = 0;
    private const int PupilAggressive = 1;
    private const int PupilScared = 2;
    private const int PupilHappy = 3;
    private static Sprite[] runtimePupilSprites;
    private GameObject[] pupilStateObjects;
    private SpriteRenderer[] pupilStateRenderers;
    private Vector3 pupilBaseLocalPos;

    private readonly List<CrystalRoller> pack = new List<CrystalRoller>();
    private float baseTerritory;
    private float baseHunt;
    private float territoryGrowth = 1f;
    private float huntGrowth = 1f;
    private Vector3? packCenterOverride;

    private Vector3 rememberedThreat;
    private float threatMemoryTimer;

    private float rollAngle;
    private float yaw;
    private int facing = 1;

    private float huntCooldownTimer;
    private int avoidDirection = 1;
    private float avoidTimer;

    // Same-pack rollers must never freeze after bumping into each other. The
    // lower-id roller steps aside for a moment so the two pass instead of
    // grinding to a halt.
    private float packYieldTimer;
    private int packYieldDir = 1;
    private const float PackYieldDuration = 0.5f;

    private static float nextPairRefresh;
    private static readonly Dictionary<(UnityEngine.EntityId, UnityEngine.EntityId), bool> IgnoreCache =
        new Dictionary<(UnityEngine.EntityId, UnityEngine.EntityId), bool>();

    /// <summary>Seconds between whole-pack collision/depth passes.</summary>
    private const float PairRefreshInterval = 0.12f;

    /// <summary>Seconds between two player searches on the same roller.</summary>
    private const float PlayerSearchInterval = 0.2f;

    private float nextPlayerSearch;

    private SpriteRenderer[] modelRenderers;
    private int[] baseOrders;

    private MobHealth myHealth;
    private bool damageSubscribed;
    private AudioSource rollLoop;
    private GameObject rollLoopHost;
    private CrystalRoller raidTarget;
    private bool raidPending;
    private float raidCountdown;
    private bool raidActive;
    private float raidTimeout;
    private bool retreating;
    private float idleTimer;
    private float wildRegenTimer;
    private float friendlyRegenTimer;
    private Quaternion pupilBaseWorldRot = Quaternion.identity;

    private Transform target;
    private bool targetIsFriendly;
    private Transform forcedTarget;
    private float forcedTimer;

    private float attackTimer;
    private float pauseTimer;
    private float damageTimer;
    private bool wasGrounded = true;
    private bool isJumping;
    private bool wasAirborne;
    private bool isCrashed;
    private float crashSleepTimer;
    private bool isAttackJump;
    private float lastAttackJumpDirection = 1f;
    private float parryKnockbackTimer;
    private bool playerParriedThisRoller;
    private float jumpSafetyTimer;

    // Parry feedback: the blue marker follows a threatening roller, and a
    // PerfectParry attack also lights a short green marker mid-jump.
    private GameObject parryBlueStar;
    private GameObject parryGreenStar;
    private float perfectStarTimer;
    private bool perfectGreenSpawned;
    private float attackParryElapsed;
    private float attackParryFlightTime;
    private Vector3 lastStarPoint;
    private bool parryRegistered;

    private int moveDirection = 1;

    private bool staying;
    private int patCount;
    private float interactRadius;
    private bool petting;
    private float petTimer;
    private CharacterBody petSource;
    private float stamina;
    private float happyBlinkTimer;
    private EyelidState eyelidState;
    private Quaternion eyelidRootBaseWorldRot = Quaternion.identity;
    private AudioSource audioSource;

    private Personality personality;
    private bool sociophobiaHitOnce;
    private float cowardiceFear = 1f;
    private float braveStrikeTimer;
    private float jealousCooldown;
    private Transform homeAggroTarget;
    private Transform attackTarget;
    private bool homeAggroOnce;
    private Transform retaliateTarget;
    private float retaliateTimer;
    private float dodgeCooldown;
    private float bravePhaseTimer;
    private bool braveAttacking;
    private bool playerScared;
    private float playerMemoryTimer;
    private Vector3 frogThreatPos;
    private float frogFleeTimer;

    [HideInInspector] public bool tongueGrabbed;

    private readonly List<Vector3> lastScanHits = new List<Vector3>();
    private readonly List<Vector3> lastJumpHits = new List<Vector3>();
    private Vector3 pitProbeOrigin;
    private bool lastPitAhead;
    private float pitAvoidTimer;
    private float pitAvoidDir;
    private float nextGapScanTime;
    private float lastGapScanDir;
    private readonly RaycastHit[] pathProbeHits = new RaycastHit[12];
    private readonly RaycastHit[] wallProbeHits = new RaycastHit[32];
    private readonly RaycastHit[] groundProbeHits = new RaycastHit[32];

    private struct JumpTrajectory
    {
        public Vector3 start;
        public float vx;
        public float vy;
        public float gravity;
        public float duration;
        public Vector3 landPoint;
        public float landTime;
        public bool landFound;
        public bool active;
    }
    private JumpTrajectory trajectory;

    private Vector3 Center => packCenterOverride.HasValue
        ? packCenterOverride.Value
        : (patrolCenter != null ? (Vector3)patrolCenter.position : homePosition);

    private float PetDistance => Mathf.Max(petRadius, interactRadius);

    private bool PlayerNearForPet()
    {
        if (player == null) return false;
        return Vector3.Distance(player.position, transform.position) <= PetDistance;
    }

    private Vector3 ZoneSource() => patrolCenter != null ? (Vector3)patrolCenter.position : homePosition;

    private struct WallScanResult
    {
        public bool hit;
        public int hitCount;
        public float closestDist;
        public Collider hitCollider;
    }

    private enum RollerState
    {
        Patrol,
        Chase,
        Attack,
        Crashed,
        Staying
    }

    private enum EyelidState
    {
        None,
        HappyOpen,
        HappyClosed,
        Closed
    }

    [System.Flags]
    private enum Personality
    {
        None = 0,
        Tactile = 1 << 0,
        Sociophobia = 1 << 1,
        Cowardice = 1 << 2,
        Bravery = 1 << 3,
        Overbravery = 1 << 4,
        Jealousy = 1 << 5
    }
    private RollerState state = RollerState.Patrol;

    private float stuckProbeTimer;
    private Vector3 stuckProbePos;
    private bool breakingFree;

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        ApplyNoStickMaterial();
        // The 2D port moves strictly in the XY gameplay plane.
        body.constraints = RigidbodyConstraints.FreezeRotation | RigidbodyConstraints.FreezePositionZ;
        selfCollider = GetComponent<Collider>();
        homePosition = transform.position;
        audioSource = GetComponent<AudioSource>();
        if (audioSource == null && soundSource != null)
            audioSource = soundSource;
        stuckProbePos = transform.position;
        myHealth = GetComponent<MobHealth>();
        AlignGroundCheck();

        // Lets MobActivity hide this roller's model while it is off-screen. Its
        // AI keeps running, so it is never asleep when the player comes back.
        MobActivity.Register(this);

        ResolvePersonality();

        if (eyelidsHappyOpen != null) eyelidsHappyOpen.SetActive(false);
        if (eyelidsHappyClosed != null) eyelidsHappyClosed.SetActive(false);
        if (eyelidsClosed != null) eyelidsClosed.SetActive(false);

        if (visionTrigger == null)
        {
            // Keep the sensor outside the roller hierarchy. A trigger on the roller
            // root exposes MobHealth to every overlap query, so a sword swing could
            // kill this enemy from viewDistance metres away without contact.
            GameObject sensor = new GameObject("CrystalRollerVision_" + gameObject.GetEntityId());
            if (transform.parent != null) sensor.transform.SetParent(transform.parent, false);
            sensor.transform.position = transform.position;
            SphereCollider sensorCollider = sensor.AddComponent<SphereCollider>();
            sensorCollider.isTrigger = true;
            CrystalRollerVisionTrigger bridge = sensor.AddComponent<CrystalRollerVisionTrigger>();
            bridge.Owner = this;

            visionTriggerObject = sensor;
            visionTrigger = sensorCollider;
        }

        RefreshDerivedSetup();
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

    /// <summary>
    /// The authored ground anchor sits slightly below the resting collider, so a
    /// downward ray starts under the floor and never reports a landing. Lift it
    /// just above the collider bottom at runtime; model, tuning and scene data
    /// stay exactly as authored.
    /// </summary>
    private void AlignGroundCheck()
    {
        if (groundCheck == null || selfCollider == null) return;

        float scaleY = Mathf.Abs(transform.lossyScale.y);
        if (scaleY < 0.001f) scaleY = 1f;
        float bottomLocal = (selfCollider.bounds.min.y - transform.position.y) / scaleY;
        Vector3 local = groundCheck.localPosition;
        local.y = bottomLocal + (0.12f / scaleY);
        groundCheck.localPosition = local;
    }

    /// <summary>
    /// Recomputes everything derived from serialized tuning. Called by Awake and
    /// again by the runtime 3D setup after the wild-prefab values are applied.
    /// </summary>
    private void RefreshDerivedSetup()
    {
        baseTerritory = territoryRadius;
        baseHunt = maxChaseDistance;
        interactRadius = Mathf.Max(keepDistance + 0.4f, keepDistance * 1.2f);
        stamina = staminaMax;
        if (visionTrigger != null)
        {
            visionTrigger.radius = viewDistance;
            if (visionTriggerObject != null) visionTriggerObject.transform.position = transform.position;
        }

        if (pupil != null)
        {
            pupilBaseWorldRot = pupil.rotation;
            pupilBaseLocalPos = pupil.localPosition;
        }
        if (eyelidRoot != null) eyelidRootBaseWorldRot = eyelidRoot.rotation;

        if (visual != null)
        {
            Vector3 scale = visual.localScale;
            scale.x = Mathf.Abs(scale.x);
            visual.localScale = scale;
            rollAngle = visual.localEulerAngles.z;
            yaw = 0f;
            visualBaseWorldRot = visual.rotation;
        }
        if (spikes != null) spikeBaseScale = spikes.localScale;

        List<SpriteRenderer> renderers = new List<SpriteRenderer>();
        if (visual != null)
            renderers.AddRange(visual.GetComponentsInChildren<SpriteRenderer>(true));
        if (spikes != null)
        {
            SpriteRenderer sr = spikes.GetComponent<SpriteRenderer>();
            if (sr != null && !renderers.Contains(sr)) renderers.Add(sr);
        }
        if (pupilRenderer != null && !renderers.Contains(pupilRenderer)) renderers.Add(pupilRenderer);
        modelRenderers = renderers.ToArray();
        baseOrders = new int[modelRenderers.Length];
        for (int i = 0; i < modelRenderers.Length; i++)
            baseOrders[i] = modelRenderers[i].sortingOrder;
    }

    /// <summary>
    /// Applies the tuning from the original 2D WildCrystalRoller prefab and links
    /// the authored 3D model. Used by CrystalRoller3DBootstrap at scene load.
    /// </summary>
    public void ConfigureWild3D(Transform model, Transform groundPoint, Transform wallPoint,
        float bodyRadius, float sizeRatio)
    {
        Friendly = false;
        territoryRadius = 10f;
        viewDistance = 4f;
        patrolSpeed = 2.5f;
        alertSpeed = 4f;
        spikeScalePatrol = 0.46967f;
        spikeScaleChase = 0.7478086f;
        spikeScaleAttack = 1.018814f;
        spikeLerpSpeed = 10f;
        maxChaseDistance = 20f;
        packSeparation = 1.6f;
        // The 2D wild prefab uses all-layers masks; zero masks would make every
        // ground ray miss and every step look like a pit.
        groundMask = -1;
        wallMask = -1;
        obstacleMask = -1;
        fearSpeed = 4f;
        fearJumpForce = 7f;
        wallRayCount = 20;
        wallRayLength = 1.8f * sizeRatio;
        jumpRayCount = 7;
        jumpRayLength = 2.3f * sizeRatio;
        groundCheckDistance = 0.5f * sizeRatio;
        petRadius = 0.1f;
        rollRadius = Mathf.Max(0.01f, bodyRadius);

        visual = model;
        groundCheck = groundPoint;
        wallCheck = wallPoint;
        spikes = FindSpikes(model);

        // The 3D FBX has no sprite eyes/eyelids; keep those features inert.
        pupil = null;
        pupilRenderer = null;
        eyelidRoot = null;
        eyelidsHappyOpen = null;
        eyelidsHappyClosed = null;
        eyelidsClosed = null;

        RefreshDerivedSetup();
    }

    private static Transform FindSpikes(Transform root)
    {
        if (root == null) return null;
        if (root.name.IndexOf("spike", System.StringComparison.OrdinalIgnoreCase) >= 0) return root;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform found = FindSpikes(root.GetChild(i));
            if (found != null) return found;
        }
        return null;
    }

    private void ResolvePersonality()
    {
        Personality requested = Personality.None;
        if (personalityTactile) requested |= Personality.Tactile;
        if (personalitySociophobia) requested |= Personality.Sociophobia;
        if (personalityCowardice) requested |= Personality.Cowardice;
        if (personalityBravery) requested |= Personality.Bravery;
        if (personalityOverbravery) requested |= Personality.Overbravery;
        if (personalityJealousy) requested |= Personality.Jealousy;

        if (requested == Personality.None)
        {
            Personality[] randomTraits =
            {
                Personality.Tactile, Personality.Sociophobia, Personality.Cowardice,
                Personality.Bravery, Personality.Overbravery, Personality.Jealousy
            };
            requested = randomTraits[Random.Range(0, randomTraits.Length)];
        }

        Personality courageGroup = Personality.Cowardice | Personality.Bravery | Personality.Overbravery;
        requested = ResolveGroup(requested, courageGroup);

        if ((requested & Personality.Sociophobia) != 0 && (requested & (Personality.Tactile | Personality.Jealousy)) != 0)
            requested = ResolveGroup(requested, Personality.Sociophobia | Personality.Tactile | Personality.Jealousy);

        personality = requested;
        cowardiceFear = 1f;
        bravePhaseTimer = braveryStrikeInterval;
        braveAttacking = true;
    }

    private Personality ResolveGroup(Personality flags, Personality group)
    {
        Personality active = flags & group;
        if (active == Personality.None) return flags;
        int count = 0;
        Personality[] values = { Personality.Tactile, Personality.Sociophobia, Personality.Cowardice, Personality.Bravery, Personality.Overbravery, Personality.Jealousy };
        for (int i = 0; i < values.Length; i++)
            if ((active & values[i]) != 0) count++;
        if (count <= 1) return flags;

        Personality keep = Personality.None;
        int keepCount = 0;
        int pick = Random.Range(0, count);
        for (int i = 0; i < values.Length; i++)
        {
            if ((active & values[i]) == 0) continue;
            if (keepCount == pick)
            {
                keep = values[i];
                break;
            }
            keepCount++;
        }
        return (flags & ~group) | keep;
    }

    private bool HasPersonality(Personality p)
    {
        return (personality & p) != 0;
    }

    private void OnValidate()
    {
        if (visionTrigger != null)
            visionTrigger.radius = viewDistance;
    }

    private void OnEnable()
    {
        Registry.Add(this);
        IgnoreCache.Clear();
        // A nearby attacking roller must arm the shield's fresh-press parry
        // window just like a parryable projectile does. Contact is still required
        // to parry; idle rollers stay out of the registry.
        EndParryFeedback();
        RefreshParryRegistration(ShouldShowParryStar());
        MobHealth.Died += OnMobDied;
        if (myHealth != null) myHealth.Damaged += OnDamaged;
        damageSubscribed = myHealth != null;
        if (visionTriggerObject != null) visionTriggerObject.SetActive(true);
    }

    private void OnDisable()
    {
        Registry.Remove(this);
        IgnoreCache.Clear();
        UnregisterParry();
        EndParryFeedback();
        MobHealth.Died -= OnMobDied;
        if (damageSubscribed && myHealth != null) myHealth.Damaged -= OnDamaged;
        damageSubscribed = false;
        if (rollLoop != null && rollLoop.isPlaying) rollLoop.Stop();
        if (visionTriggerObject != null) visionTriggerObject.SetActive(false);
    }

    private void OnDestroy()
    {
        MobActivity.Unregister(this);
        if (visionTriggerObject != null) Destroy(visionTriggerObject);
    }

    private void OnMobDied(MobHealth died)
    {
        if (died == null || died != myHealth) return;
        // Friendly rollers are smaller pets and get a higher, lighter death.
        GameSfx.PlayAt(transform.position, "RollerDeath", 0.85f, 1f, 32f,
            0.05f, Friendly ? 1.18f : 0.92f);
        LoveShardDropper.Drop(transform.position);
    }

    private void OnDamaged(MobHealth health)
    {
        if (health == null || health != myHealth || health.IsDead) return;
        GameSfx.PlayAt(transform.position, "RollerHurt", 0.7f);
    }

    private void Start()
    {
        if (!Friendly)
            RebuildTerritories();
    }

    private void OnTriggerEnter(Collider other)
    {
        if (other.isTrigger) return;
        if (!inVision.Contains(other))
            inVision.Add(other);
    }

    private void OnTriggerExit(Collider other)
    {
        inVision.Remove(other);
    }

    internal void HandleVisionEnter(Collider other)
    {
        if (other == null || other.isTrigger) return;
        if (other == selfCollider || other.transform.IsChildOf(transform)) return;
        if (!inVision.Contains(other)) inVision.Add(other);
    }

    internal void HandleVisionExit(Collider other)
    {
        if (other != null) inVision.Remove(other);
    }

    private void Update()
    {
        if (EntityAnimationGroup.IsFrozen || PlayerShield.IsParrying) return;

        if (visionTriggerObject != null) visionTriggerObject.transform.position = transform.position;
        FindNearestPlayer();
        UpdateParryFeedback(Time.deltaTime);
        UpdateSpikes();
        UpdateVisual(Time.deltaTime);
        UpdatePupil(Time.deltaTime);
        UpdateEyelids(Time.deltaTime);
        StabilizeEyelidRoot();
        RegenHp(Time.deltaTime);
    }

    private void FindNearestPlayer()
    {
        if (CheatState.MobsAiDisabled || (CheatState.MobsIgnorePlayer && !Friendly))
        {
            player = null;
            homeAggroTarget = null;
            attackTarget = null;
            forcedTarget = null;
            return;
        }

        // Five searches per second are indistinguishable from a per-frame scan at
        // gameplay speed, and this used to be a scene-wide physics query for every
        // mob on every frame.
        if (Time.unscaledTime < nextPlayerSearch) return;
        nextPlayerSearch = Time.unscaledTime + PlayerSearchInterval;

        Transform nearest = null;
        float nearestSqr = float.MaxValue;

        // The party is one object: ask it directly instead of scanning physics.
        MergeController merge = MergeController.Instance;
        if (merge != null)
        {
            ConsiderPlayer(merge.Love, ref nearest, ref nearestSqr);
            ConsiderPlayer(merge.Blu, ref nearest, ref nearestSqr);
            ConsiderPlayer(merge.Rose, ref nearest, ref nearestSqr);
        }

        // Vision-trigger contacts cover anything else that carries PlayerHealth.
        for (int i = inVision.Count - 1; i >= 0; i--)
        {
            Collider col = inVision[i];
            if (col == null) { inVision.RemoveAt(i); continue; }
            ConsiderPlayer(col.gameObject, ref nearest, ref nearestSqr);
        }

        if (nearest != null)
        {
            player = nearest;
            if (Friendly)
                playerMemoryTimer = playerMemoryTime;
        }
        else if (Friendly && player != null)
        {
            playerMemoryTimer -= PlayerSearchInterval;
            if (playerMemoryTimer <= 0f)
                player = null;
        }
        else
        {
            player = null;
        }
    }

    private void ConsiderPlayer(CharacterBody body, ref Transform nearest, ref float nearestSqr)
    {
        if (body == null) return;
        ConsiderPlayer(body.gameObject, ref nearest, ref nearestSqr);
    }

    /// <summary>Accepts one candidate if it is alive, visible and inside the view range.</summary>
    private void ConsiderPlayer(GameObject candidate, ref Transform nearest, ref float nearestSqr)
    {
        if (candidate == null || !candidate.activeInHierarchy) return;

        PlayerHealth hp = FindPlayerHealth(candidate);
        if (hp == null) return;

        Vector3 position = candidate.transform.position;
        float sqr = (position - (Vector3)transform.position).sqrMagnitude;
        if (sqr >= nearestSqr) return;
        if (sqr > viewDistance * viewDistance) return;
        if (!CanSee(position)) return;

        nearestSqr = sqr;
        nearest = candidate.transform;
    }

    /// <summary>
    /// A corpse still sits under the party root, so its collider resolves to the
    /// living PlayerHealth through the parent chain. Corpses are not targets:
    /// rejecting them stops rollers from chasing or attacking a dropped body.
    /// </summary>
    private PlayerHealth FindPlayerHealth(GameObject go)
    {
        if (go == null) return null;
        if (go.GetComponentInParent<Corpse>() != null) return null;

        PlayerHealth hp = go.GetComponent<PlayerHealth>();
        if (hp == null) hp = go.GetComponentInParent<PlayerHealth>();
        if (hp == null || hp.BothDead) return null;
        return hp;
    }

    /// <summary>
    /// Line of sight plus a point-blank allowance. The old ray started from the
    /// patrol centre on the floor, so its side probes hit the ground immediately
    /// and the roller could not see a player standing right next to it.
    /// </summary>
    private bool CanSee(Vector3 targetPos)
    {
        float sqr = (targetPos - transform.position).sqrMagnitude;
        if (sqr <= closeSightRange * closeSightRange) return true;
        return HasClearPathTo(targetPos);
    }

    private void FixedUpdate()
    {
        // ACE, the common entity freeze and scripted cutscenes own transforms
        // and kinematic state. Never drive normal AI underneath them.
        if (EntityAnimationGroup.IsFrozen || PlayerShield.IsParrying ||
            body == null || body.isKinematic || ReplayManager.IsPlaying) return;

        if (Time.unscaledTime >= nextPairRefresh)
        {
            nextPairRefresh = Time.unscaledTime + PairRefreshInterval;
            RefreshCollisionPairs();
            RefreshPlayerCollision();
            ApplyDepthLayers();
        }

        float dt = Time.fixedDeltaTime;
        if (pitAvoidTimer > 0f) pitAvoidTimer -= dt;
        bool grounded = IsGrounded();

        if (CheatState.MobsAiDisabled)
        {
            if (body != null)
                body.linearVelocity = new Vector3(0f, body.linearVelocity.y, 0f);
            if (rollLoop != null && rollLoop.isPlaying) rollLoop.Stop();
            return;
        }

        if (isCrashed)
        {
            // Defensive cleanup: if a crash happened before the landing code ran,
            // the attack flags must not survive into the stunned state.
            isJumping = false;
            isAttackJump = false;
            attackTarget = null;
            wasAirborne = false;

            if (grounded)
            {
                crashSleepTimer -= dt;
                if (crashSleepTimer <= 0f)
                    isCrashed = false;
            }
            // A parry can happen while touching the floor. Keep the launch
            // impulse even on that first grounded frame so the next physics
            // step can lift the roller into its knockback arc.
            if (parryKnockbackTimer > 0f)
                parryKnockbackTimer -= dt;
            else
            {
                parryKnockbackTimer = 0f;
                body.linearVelocity = new Vector3(0f, body.linearVelocity.y, 0f);
            }
            return;
        }

        if (tongueGrabbed)
        {
            body.linearVelocity = Vector3.zero;
            return;
        }

        if (isJumping)
        {
            if (!grounded)
                wasAirborne = true;

            if (wasAirborne && grounded)
            {
                bool wasAttack = isAttackJump;
                isJumping = false;
                wasAirborne = false;
                isAttackJump = false;
                attackTarget = null;
                if (wasAttack)
                {
                    body.linearVelocity = new Vector3(body.linearVelocity.x * 0.3f, body.linearVelocity.y, 0f);
                    pauseTimer = pauseAfterHit * 0.3f;
                }
            }

            jumpSafetyTimer -= dt;
            if (jumpSafetyTimer <= 0f)
            {
                isJumping = false;
                wasAirborne = false;
                isAttackJump = false;
                attackTarget = null;
            }
        }
        else
        {
            wasAirborne = !grounded;

            float vx = Friendly ? FriendlyVx(dt, grounded) : WildVx(dt, grounded);
            if (!isJumping)
                body.linearVelocity = new Vector3(vx, body.linearVelocity.y, 0f);

            // If a collision shove ever pushes the roller into geometry, nudge
            // it straight back out. Its own wall scans then turn it away.
            if (selfCollider != null)
                WallSlide.Resolve(body, selfCollider, Vector3.zero, 0f, dt, false);
        }

        ClampBodyVelocity();
        wasGrounded = grounded;

        if (petting)
        {
            petTimer -= dt;
            if (petTimer <= 0f)
            {
                petting = false;
                petSource = null;
            }
        }

        if (damageTimer > 0f) damageTimer -= dt;
        if (attackTimer > 0f) attackTimer -= dt;

        UpdateRollSound(grounded);
    }

    private void UpdateRollSound(bool grounded)
    {
        if (body == null) return;

        float speed = Mathf.Abs(body.linearVelocity.x);
        bool rolling = grounded && !isJumping && !isCrashed && speed > 0.7f;

        if (!rolling)
        {
            if (rollLoop != null && rollLoop.isPlaying) rollLoop.Stop();
            return;
        }

        if (rollLoop == null)
        {
            if (rollLoopHost == null)
            {
                rollLoopHost = new GameObject("GameSfxLoop_Roller");
                rollLoopHost.transform.SetParent(transform, false);
            }
            rollLoop = GameSfx.AttachLoop(rollLoopHost, "RollerRoll", 0.3f, 1f, 26f);
            if (rollLoop == null) return;
        }

        float t = Mathf.Clamp01(speed / 10f);
        GameSettings.EnsureLoaded();
        rollLoop.volume = Mathf.Lerp(0.12f, 0.5f, t) * GameSettings.SfxVolume;
        GameAudio.SetSourcePitch(rollLoop, Mathf.Lerp(0.9f, 1.15f, t));
        if (!rollLoop.isPlaying) rollLoop.Play();
    }

    /// <summary>Never let a jump, flee impulse or collision shove the roller off-course.</summary>
    private void ClampBodyVelocity()
    {
        if (body == null || body.isKinematic) return;
        Vector3 v = body.linearVelocity;
        v.z = 0f;
        v.x = Mathf.Clamp(v.x, -maxHorizontalSpeed, maxHorizontalSpeed);
        v.y = Mathf.Clamp(v.y, -maxFallSpeed, maxUpwardSpeed);
        body.linearVelocity = v;
    }

    private void OnCollisionEnter(Collision collision)
    {
        // Cheats fully pause hostile reactions: no contact damage while AI is
        // off or while mobs are told to ignore the player.
        if (CheatState.MobsAiDisabled) return;
        if (CheatState.MobsIgnorePlayer && !Friendly &&
            collision.collider.GetComponentInParent<PlayerHealth>() != null) return;

        CrystalRoller collidedRoller = collision.collider.GetComponentInParent<CrystalRoller>();
        if (Friendly)
        {
            if (TryAttackHit(collision.collider, ContactPoint(collision)))
                return;

            if (collidedRoller != null && !collidedRoller.Friendly)
            {
                float side = Mathf.Sign(collidedRoller.transform.position.x - transform.position.x);
                avoidDirection = side >= 0f ? -1 : 1;
                avoidTimer = avoidDuration;
            }

            return;
        }

        if (isJumping)
        {
            PlayerHealth hitPlayerHp = collision.collider.GetComponentInParent<PlayerHealth>();
            CrystalRoller hitRoller = collision.collider.GetComponentInParent<CrystalRoller>();
            if (hitRoller != null && pack.Contains(hitRoller)) return;
            bool hitTarget = hitPlayerHp != null || (hitRoller != null && hitRoller.Friendly);
            ContactPoint contact = collision.contactCount > 0 ? collision.GetContact(0) : default;

            if (isAttackJump && hitTarget)
            {
                // A timed shield press stops the lunge before it can damage Love.
                if (hitPlayerHp != null && TryPlayerParry(collision.collider, contact.point))
                    return;

                if (damageTimer <= 0f && hitRoller != null)
                {
                    MobHealth otherHp = hitRoller.GetComponent<MobHealth>();
                    if (otherHp != null && !otherHp.IsDead)
                    {
                        if (MobScreenVisibility.CanDamageMob(this, otherHp)) otherHp.TakeDamage(contactDamage);
                        hitRoller.NotifyHitBy(this);
                        damageTimer = damageCooldown;
                    }
                }
                else if (damageTimer <= 0f)
                {
                    DeathLog.SetPendingCause(DeathLog.CrystalRoller);
                    hitPlayerHp.TakeDamage(contactDamage, transform.position);
                    damageTimer = damageCooldown;
                }

                pauseTimer = pauseAfterHit * 0.3f;
                if (hitPlayerHp == null) BounceAway(collision.transform.position);
                else RetreatAfterPlayerHit(hitPlayerHp.transform.position);
                if (hitRoller != null) hitRoller.BounceAway(transform.position);
                return;
            }

            if (contact.normal.y < 0.5f)
            {
                // A side impact aborts the jump. Clear the attack flags here as
                // well: the crashed branch of FixedUpdate returns before the
                // normal landing cleanup, so a leaked isAttackJump kept the
                // roller in its attack pose (extended spikes, aggressive eyes)
                // while it was lying on the ground and unable to move.
                isJumping = false;
                isAttackJump = false;
                attackTarget = null;
                wasAirborne = false;
                isCrashed = true;
                crashSleepTimer = 2f;
                return;
            }
            return;
        }

        PlayerHealth playerHp = collision.collider.GetComponentInParent<PlayerHealth>();
        if (playerHp != null && damageTimer <= 0f)
        {
            // Rolling contact is parryable too, not only the jump attack.
            if (TryPlayerParry(collision.collider, ContactPoint(collision)))
                return;

            DeathLog.SetPendingCause(DeathLog.CrystalRoller);
            playerHp.TakeDamage(contactDamage, transform.position);
            damageTimer = damageCooldown;
            pauseTimer = pauseAfterHit * 0.5f;
            RetreatAfterPlayerHit(playerHp.transform.position);
            return;
        }

        CrystalRoller otherRoller = collision.collider.GetComponentInParent<CrystalRoller>();
        if (otherRoller != null)
        {
            if (otherRoller.Friendly)
            {
                ForceAggro(otherRoller.transform);
                if (damageTimer <= 0f)
                {
                    MobHealth otherHp = otherRoller.GetComponent<MobHealth>();
                    if (otherHp != null && !otherHp.IsDead)
                    {
                        if (MobScreenVisibility.CanDamageMob(this, otherHp)) otherHp.TakeDamage(contactDamage);
                        otherRoller.NotifyHitBy(this);
                        damageTimer = damageCooldown;
                    }
                }
                pauseTimer = pauseAfterHit * 0.3f;
            }
            else if (!pack.Contains(otherRoller))
            {
                if (damageTimer <= 0f)
                {
                    MobHealth otherHp = otherRoller.GetComponent<MobHealth>();
                    if (otherHp != null && !otherHp.IsDead)
                    {
                        if (MobScreenVisibility.CanDamageMob(this, otherHp)) otherHp.TakeDamage(contactDamage);
                        damageTimer = damageCooldown;
                        if (otherHp.IsDead && !otherRoller.Friendly)
                            GrowTerritoryAfterKill(otherRoller);
                    }
                }

                // Different packs separate after every hit: both rollers hop
                // away from each other instead of grinding in place.
                pauseTimer = pauseAfterHit * 0.3f;
                SeparateFromRival(otherRoller);
            }
            else
            {
                // Never pause for a pack mate: otherwise two rollers of the same
                // pack simply stop as soon as they touch.
                YieldToPackMate(otherRoller);
            }
            return;
        }

        if (!otherRoller)
        {
            bool hitWall = collision.contacts.Length > 0 && collision.GetContact(0).normal.y < 0.5f;
            if (hitWall && !isJumping)
            {
                moveDirection = -moveDirection;
            }
        }
    }

    private bool TryAttackHit(Collider hitCollider, Vector3 contactPoint)
    {
        if (!Friendly || !isAttackJump || damageTimer > 0f) return false;
        if (homeAggroTarget == null && attackTarget == null) return false;

        PlayerHealth hitPlayerHp = hitCollider.GetComponentInParent<PlayerHealth>();
        CrystalRoller hitRoller = hitCollider.GetComponentInParent<CrystalRoller>();
        if (hitPlayerHp == null && hitRoller == null) return false;

        bool isAggroPlayer = hitPlayerHp != null &&
            (IsSameActor(homeAggroTarget, hitPlayerHp.transform) || IsSameActor(attackTarget, hitPlayerHp.transform));
        bool isAggroRoller = hitRoller != null &&
            (IsSameActor(homeAggroTarget, hitRoller.transform) || IsSameActor(attackTarget, hitRoller.transform));

        if (!isAggroPlayer && !isAggroRoller) return false;

        if (isAggroPlayer && TryPlayerParry(hitCollider, contactPoint))
            return true;

        if (isAggroRoller)
        {
            MobHealth otherHp = hitRoller.GetComponent<MobHealth>();
            if (otherHp != null && !otherHp.IsDead)
            {
                if (MobScreenVisibility.CanDamageMob(this, otherHp)) otherHp.TakeDamage(contactDamage);
                hitRoller.NotifyHitBy(this);
                damageTimer = damageCooldown;
            }
        }
        else if (hitPlayerHp != null)
        {
            DeathLog.SetPendingCause(DeathLog.CrystalRoller);
                    hitPlayerHp.TakeDamage(contactDamage, transform.position);
            damageTimer = damageCooldown;
        }

        pauseTimer = pauseAfterHit * 0.3f;
        BounceAway(hitCollider.transform.position);

        // The victim of a pet's attack is knocked away too, so a wild roller
        // does not stay glued to its attacker after the hit.
        if (isAggroRoller && hitRoller.body != null && !hitRoller.isJumping && !hitRoller.isCrashed)
            hitRoller.BounceAway(transform.position);

        if (homeAggroOnce)
            ClearHomeAggro();
        return true;
    }

    private void OnCollisionStay(Collision collision)
    {
        if (CheatState.MobsAiDisabled) return;
        if (Friendly)
        {
            if (isAttackJump)
                TryAttackHit(collision.collider, ContactPoint(collision));
            return;
        }

        // Enter fires once per touch, and two pack mates can stay welded
        // together far longer than that. Keep the sidestep alive while they are
        // pressed together, so they never freeze in a nose-to-nose pile.
        CrystalRoller other = collision.collider.GetComponentInParent<CrystalRoller>();
        if (other != null && other != this && pack.Contains(other))
            YieldToPackMate(other);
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
            if (h.collider.GetComponentInParent<PlayerHealth>() != null) continue;

            // RaycastAll returns hits in undefined order. Taking the first one made
            // a far-away floor/tile count as a wall and turned the roller "blind"
            // for no reason, so always use the nearest valid hit.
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
        if (mask == 0) mask = -1;
        return mask;
    }

    private bool HasClearPathTo(Vector3 targetPos)
    {
        // Cast from the roller's own body, not from the patrol centre: the
        // patrol point sits on the floor and its side probes start inside the
        // ground, which made the roller blind at close range.
        Vector3 me = selfCollider != null
            ? (Vector3)selfCollider.bounds.center
            : (Vector3)transform.position + Vector3.up * 0.5f;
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

    private Vector3 FanDirection(float dirX, int index)
    {
        float t = wallRayCount > 1 ? Mathf.Clamp01((float)index / (wallRayCount - 1)) : 0f;
        float reach = maxJumpHeight * MaxJumpMargin;
        float ratio = wallRayLength > 0.001f ? Mathf.Clamp(reach / wallRayLength, 0f, 1f) : 0f;
        float topRad = Mathf.Asin(ratio);
        float rad = topRad * t;
        return new Vector3(Mathf.Cos(rad) * dirX, Mathf.Sin(rad), 0f);
    }

    private WallScanResult ScanFan(float dirX, float length, int rayCount)
    {
        WallScanResult result = new WallScanResult();
        result.closestDist = float.MaxValue;
        if (!IsGrounded())
        {
            result.hitCount = 0;
            return result;
        }
        LayerMask mask = ScanMask();
        float halfWidth = selfCollider != null ? selfCollider.bounds.extents.x : 0.4f;
        Vector3 origin = wallCheck != null ? (Vector3)wallCheck.position : (Vector3)transform.position;
        origin += new Vector3(dirX * halfWidth, 0f, 0f);
        float reachAbove = maxJumpHeight * MaxJumpMargin + 0.3f;

        List<Vector3> debugList = Mathf.Approximately(length, wallRayLength) ? lastScanHits : lastJumpHits;
        debugList.Clear();

        int hitCount = 0;
        for (int i = 0; i < rayCount; i++)
        {
            Vector3 dir = FanDirection(dirX, i);
            RaycastHit hit;
            if (TryCastWall(origin, dir, length, mask, out hit))
            {
                if (Mathf.Abs(hit.normal.y) > 0.7f) continue;
                if (hit.point.y - origin.y > reachAbove) continue;
                if ((hit.point.x - origin.x) * dirX < -0.05f) continue;
                hitCount++;
                result.hit = true;
                if (hit.distance < result.closestDist)
                {
                    result.closestDist = hit.distance;
                    result.hitCollider = hit.collider;
                }

                debugList.Add(hit.point);
            }
        }

        result.hitCount = hitCount;
        return result;
    }

    private bool ShouldJumpOver(float dirX, out bool blocked, out float distToWall)
    {
        blocked = false;
        distToWall = 0f;
        if (!IsGrounded()) return false;

        WallScanResult turn = ScanFan(dirX, wallRayLength, wallRayCount);
        WallScanResult jump = ScanFan(dirX, jumpRayLength, jumpRayCount);

        if (turn.hitCount < wallHitsForTurn && jump.hitCount < wallHitsForJump)
            return false;

        WallScanResult best = jump.closestDist <= turn.closestDist ? jump : turn;

        float targetDist;
        if (!ComputeJumpClearance(best, out targetDist))
        {
            blocked = true;
            return false;
        }

        // A wall is safe to vault only if the far side has a real floor. This
        // rejects the "wall in front of a chasm" case, where the old code used
        // to leap over the wall straight into the pit.
        if (!HasLandingFloor(dirX, targetDist))
        {
            blocked = true;
            return false;
        }

        // The arc between the wall and the landing must not span a chasm: a
        // landing on the far side does not make the jump safe.
        float halfWidth = selfCollider != null ? selfCollider.bounds.extents.x : 0.4f;
        if (HasPitGapOnPath(dirX, halfWidth + 0.05f, targetDist - halfWidth))
        {
            blocked = true;
            return false;
        }

        distToWall = targetDist;
        return true;
    }

    private bool ComputeJumpClearance(WallScanResult scan, out float targetDist)
    {
        targetDist = scan.closestDist;
        if (scan.hitCollider == null) return false;

        float g = Mathf.Abs(Physics.gravity.y * gravityScale);
        if (g <= 0.001f) g = 9.81f;
        float riseTime = Mathf.Sqrt(2f * (maxJumpHeight + 0.1f) / g);
        float flightTime = Mathf.Max(2f * riseTime, 0.1f);

        float halfWidth = selfCollider != null ? selfCollider.bounds.extents.x : 0.4f;
        float halfHeight = selfCollider != null ? selfCollider.bounds.extents.y : 0.4f;

        Bounds b = scan.hitCollider.bounds;
        float obstacleTop = b.max.y;
        float feetY = transform.position.y - halfHeight;

        float needed = obstacleTop - feetY;
        if (needed > maxJumpHeight * 1.05f) return false;

        float thickness = Mathf.Abs(b.size.x);
        float centerX = scan.closestDist + thickness * 0.5f;
        float landDist = scan.closestDist + thickness + halfWidth + 0.3f;
        targetDist = Mathf.Min(Mathf.Max(2f * centerX, landDist), flightTime * 8f);
        return true;
    }

    /// <summary>
    /// True when a jump that clears an obstacle ends on real ground. The probes
    /// span the whole body width and require roughly the same height, so a thin
    /// lip on the far side of a chasm does not count as a landing.
    /// </summary>
    private bool HasLandingFloor(float dirX, float targetDist)
    {
        float halfWidth = selfCollider != null ? selfCollider.bounds.extents.x : 0.4f;
        float halfHeight = selfCollider != null ? selfCollider.bounds.extents.y : 0.4f;
        float feetY = transform.position.y - halfHeight;
        LayerMask mask = groundMask != 0 ? groundMask : ScanMask();

        float start = Mathf.Max(halfWidth + 0.1f, targetDist - halfWidth);
        float end = targetDist + halfWidth + 0.35f;
        int probes = Mathf.Clamp(Mathf.CeilToInt((end - start) / 0.25f), 3, 12);

        for (int i = 0; i <= probes; i++)
        {
            float d = Mathf.Lerp(start, end, i / (float)probes);
            Vector3 probe = (Vector3)transform.position + new Vector3(dirX * d, -halfHeight + 0.05f, 0f);
            RaycastHit hit;
            if (!TryCastWall(probe, Vector3.down, maxFallDepth + 0.6f, mask, out hit)) return false;
            if (hit.distance > maxFallDepth) return false;
            if (Mathf.Abs(hit.point.y - feetY) > 1f) return false;
        }

        return true;
    }

    /// <summary>
    /// True when the horizontal span of a jump contains a hole wider than a
    /// crossable crack. The mob is airborne there, so the height of the floor
    /// does not matter; anything deeper than <see cref="maxFallDepth"/> counts
    /// as a hole.
    /// </summary>
    private bool HasPitGapOnPath(float dirX, float fromDist, float toDist)
    {
        if (toDist <= fromDist) return false;

        float halfHeight = selfCollider != null ? selfCollider.bounds.extents.y : 0.4f;
        float feetY = transform.position.y - halfHeight;
        LayerMask mask = groundMask != 0 ? groundMask : ScanMask();
        const float step = 0.15f;

        // Scan from above with horizontal-only hits: wall tops and raised
        // platforms count as solid, while a real hole has no horizontal floor.
        float originOffsetY = feetY + 1.5f - transform.position.y;
        float length = 1.5f + maxFallDepth + 0.6f;
        float gap = 0f;

        for (float d = fromDist; d <= toDist; d += step)
        {
            Vector3 origin = (Vector3)transform.position + new Vector3(dirX * d, originOffsetY, 0f);
            if (HasHorizontalGround(origin, length, feetY, mask))
            {
                gap = 0f;
                continue;
            }

            gap += step;
            if (gap > maxCrossableGap) return true;
        }

        return false;
    }

    private bool HasHorizontalGround(Vector3 origin, float length, float feetY, LayerMask mask)
    {
        int count = Physics.RaycastNonAlloc(origin, Vector3.down, pathProbeHits, length, mask,
            QueryTriggerInteraction.Ignore);

        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = pathProbeHits[i];
            if (hit.collider == null || hit.collider.isTrigger) continue;
            if (hit.collider.transform == transform || hit.collider.transform.IsChildOf(transform)) continue;
            if (hit.collider.GetComponentInParent<CrystalRoller>() != null) continue;
            if (hit.normal.y < 0.5f) continue;
            if (hit.point.y < feetY - maxFallDepth) continue;
            return true;
        }

        return false;
    }

    /// <summary>Reapplies one recorded decision when replayed AI timing differs slightly.</summary>
    public bool ApplyReplayAction(ReplayEvent replayEvent)
    {
        if (replayEvent == null) return false;
        float direction = replayEvent.detail == "Right" ? 1f : -1f;
        switch (replayEvent.action)
        {
            case "RollerJump":
                LaunchJump(direction, Mathf.Max(0f, replayEvent.value), true);
                return true;
            case "RollerDodgeHop":
                DodgeHop(direction, true);
                return true;
            case "RollerAttackJump":
                if (replayEvent.hasTargetPosition)
                    AttackJump(replayEvent.targetPosition, true);
                return true;
            case "RollerKnockback":
                if (replayEvent.hasTargetPosition)
                    KnockAwayFromTarget(replayEvent.targetPosition, Mathf.Max(0.01f, replayEvent.value));
                return true;
            case "RollerBounce":
                if (replayEvent.hasTargetPosition)
                    BounceAway(replayEvent.targetPosition, true, direction);
                return true;
            default:
                return false;
        }
    }

    private void LaunchJump(float dirX, float targetDist, bool replayForce = false)
    {
        if (body == null || body.isKinematic) return;
        if (!replayForce &&
            (isJumping || !IsGrounded() || wasAirborne || body.linearVelocity.y > 0.01f)) return;
        float g = Mathf.Abs(Physics.gravity.y * gravityScale);
        if (g <= 0.001f) g = 9.81f;

        float clearHeight = maxJumpHeight + 0.1f;
        float riseTime = Mathf.Sqrt(2f * clearHeight / g);
        float flightTime = Mathf.Max(2f * riseTime, 0.1f);
        float vx = Mathf.Clamp(targetDist / flightTime, 0f, 8f) * dirX;
        float vy = riseTime * g;

        ReplayManager.RecordActorAction(this, "RollerJump",
            dirX >= 0f ? "Right" : "Left", targetDist);
        RecordJumpTrajectory(vx, vy, flightTime);
        body.linearVelocity = new Vector3(vx, vy, 0f);
        isJumping = true;
        wasAirborne = false;
        isAttackJump = false;
        jumpSafetyTimer = flightTime + 0.5f;
    }

    private void DodgeHop(float dirX, bool replayForce = false)
    {
        if (body == null || body.isKinematic) return;
        if (!replayForce &&
            (isJumping || !IsGrounded() || wasAirborne || body.linearVelocity.y > 0.01f)) return;

        // A dodge is still a jump: do not dodge away from an attacker straight
        // into a pit. Try the opposite side, otherwise stay put.
        if (!replayForce && CheckPit(dirX))
        {
            if (CheckPit(-dirX))
            {
                dodgeCooldown = dodgeCooldownTime;
                return;
            }
            dirX = -dirX;
        }

        ReplayManager.RecordActorAction(this, "RollerDodgeHop",
            dirX >= 0f ? "Right" : "Left", dodgeJumpForce);
        body.linearVelocity = new Vector3(dirX * dodgeBackSpeed, dodgeJumpForce, 0f);
        isJumping = true;
        wasAirborne = false;
        isAttackJump = false;
        jumpSafetyTimer = 0.7f;
    }

    private void KnockAwayFromTarget(Vector3 targetPosition, float multiplier)
    {
        if (body == null || body.isKinematic) return;
        int away = (int)Mathf.Sign(transform.position.x - targetPosition.x);
        if (away == 0) away = -(int)Mathf.Sign(lastAttackJumpDirection);
        if (away == 0) away = -moveDirection;
        ReplayManager.RecordActorActionAtTarget(this, "RollerKnockback", "",
            targetPosition, multiplier);
        body.linearVelocity = new Vector3(away * dodgeBackSpeed * multiplier * 2f,
            dodgeJumpForce * multiplier, 0f);
        parryKnockbackTimer = 1.2f;
        isJumping = true;
        wasAirborne = false;
        isAttackJump = false;
        attackTarget = null;
        jumpSafetyTimer = 1f;
    }

    private void BounceAway(Vector3 fromPos, bool replayForce = false, float forcedDirection = 0f)
    {
        if (body == null || body.isKinematic) return;
        float dirX = Mathf.Abs(forcedDirection) > 0.01f
            ? Mathf.Sign(forcedDirection)
            : (transform.position.x >= fromPos.x ? 1f : -1f);
        if (Mathf.Abs(forcedDirection) <= 0.01f &&
            Mathf.Abs(fromPos.x - transform.position.x) < 0.15f)
            dirX = Random.value < 0.5f ? 1f : -1f;

        // A collision bounce must not throw the roller into a pit either.
        if (!replayForce && CheckPit(dirX))
        {
            if (CheckPit(-dirX)) return;
            dirX = -dirX;
        }

        ReplayManager.RecordActorActionAtTarget(this, "RollerBounce",
            dirX >= 0f ? "Right" : "Left", fromPos);
        body.linearVelocity = new Vector3(dirX * dodgeBackSpeed * 1.8f, dodgeJumpForce * 1.15f, 0f);
        isJumping = true;
        wasAirborne = false;
        isAttackJump = false;
        attackTarget = null;
        jumpSafetyTimer = 0.7f;
    }

    private void RetreatAfterPlayerHit(Vector3 victimPosition)
    {
        if (body == null || body.isKinematic) return;
        int away = (int)Mathf.Sign(transform.position.x - victimPosition.x);
        if (away == 0) away = -(int)Mathf.Sign(lastAttackJumpDirection);
        if (away == 0) away = -moveDirection;
        moveDirection = away;
        isAttackJump = false;
        attackTarget = null;
        body.linearVelocity = new Vector3(away * dodgeBackSpeed * 2.2f,
            Mathf.Max(body.linearVelocity.y, dodgeJumpForce * 1.1f), 0f);
        isJumping = true;
        wasAirborne = false;
        jumpSafetyTimer = 0.75f;
        pauseTimer = Mathf.Max(pauseTimer, 0.2f);
        // Keep some distance before the next jump attack is allowed.
        attackTimer = Mathf.Max(attackTimer, 0.8f);
    }

    /// <summary>
    /// A pack mate is not an obstacle: bumping into one never pauses the mob.
    /// Only one of the pair sidesteps (the one on the left), so the two
    /// separate instead of standing nose to nose and pushing forever. Both
    /// callers agree on the choice without any shared state.
    /// </summary>
    private void YieldToPackMate(CrystalRoller mate)
    {
        if (mate == null || mate == this) return;
        if (isJumping || isCrashed) return;
        if (transform.position.x > mate.transform.position.x) return;

        float dx = transform.position.x - mate.transform.position.x;
        packYieldDir = dx >= 0f ? 1 : -1;
        packYieldTimer = PackYieldDuration;
    }

    /// <summary>
    /// Rollers from different packs leap away from each other on every hit, so
    /// two territories do not stay locked in a shoving match after an attack.
    /// </summary>
    private void SeparateFromRival(CrystalRoller other)
    {
        if (other == null || other == this) return;

        int side = transform.position.x >= other.transform.position.x ? 1 : -1;
        avoidDirection = side;
        avoidTimer = Mathf.Max(avoidTimer, 0.6f);

        if (body != null && !isJumping && !isCrashed)
            BounceAway(other.transform.position);

        if (other.body != null && !other.isJumping && !other.isCrashed)
            other.BounceAway(transform.position);
    }

    private void RecordJumpTrajectory(float vx, float vy, float duration)
    {
        if (!IsGrounded()) return;
        float g = Mathf.Abs(Physics.gravity.y * gravityScale);
        if (g <= 0.001f) g = 9.81f;

        trajectory.start = body.position;
        trajectory.vx = vx;
        trajectory.vy = vy;
        trajectory.gravity = g;
        trajectory.duration = duration;
        trajectory.active = true;
        trajectory.landFound = SimulateLanding(body.position, vx, vy, g, out trajectory.landPoint, out trajectory.landTime);
    }

    private bool SimulateLanding(Vector3 start, float vx, float vy, float g, out Vector3 landPoint, out float landTime)
    {
        landPoint = start;
        landTime = 0f;

        LayerMask mask = groundMask | obstacleMask | wallMask;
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

        float endT = steps * simDt;
        landPoint = new Vector3(start.x + vx * endT, start.y - 2f, 0f);
        landTime = endT;
        return false;
    }

    private void ObstacleJump(float dirX, float targetDist)
    {
        LaunchJump(dirX, targetDist);
    }

    private bool CheckPit(float dirX)
    {
        float halfWidth = selfCollider != null ? selfCollider.bounds.extents.x : 0.4f;
        float halfHeight = selfCollider != null ? selfCollider.bounds.extents.y : 0.4f;

        // Probe from the body centre, not from under the soles. The old origin
        // sat 0.05 below the collider bottom, i.e. inside the floor collider;
        // a downward ray does not hit an unlit backface from inside, so solid
        // ground was reported as a pit. The mob then backed away from the
        // player and refused attack jumps.
        Vector3 origin = (Vector3)transform.position + new Vector3(dirX * (halfWidth + 0.05f), 0f, 0f);
        LayerMask mask = ScanMask();

        RaycastHit floor;
        float probeDistance = halfHeight + maxFallDepth + 0.3f;
        bool floorHit = TryCastWall(origin, Vector3.down, probeDistance, groundMask, out floor);
        if (!floorHit)
            TryCastWall(origin, Vector3.down, probeDistance, mask, out floor);

        pitProbeOrigin = origin;
        lastPitAhead = !floorHit || floor.distance > halfHeight + maxFallDepth;
        return lastPitAhead;
    }

    /// <summary>
    /// True while the mob is deliberately stepping back from a pit edge. This
    /// keeps it from jittering on the lip and walking straight back in.
    /// </summary>
    private bool TryPitAvoid(float speed, out float vx)
    {
        if (pitAvoidTimer <= 0f)
        {
            vx = 0f;
            return false;
        }

        vx = pitAvoidDir * speed;
        return true;
    }

    private float StartPitAvoid(float dirX, float speed)
    {
        pitAvoidDir = dirX >= 0f ? -1f : 1f;
        pitAvoidTimer = Mathf.Max(0.1f, pitBackoffTime);
        moveDirection = (int)pitAvoidDir;
        return pitAvoidDir * speed;
    }

    /// <summary>
    /// Pits are not obstacles to vault over: even when there is something to land
    /// on, a roller that leaps a chasm is usually lost for the rest of the run.
    /// The only allowed crossing is a very narrow crack that has a solid landing
    /// at the same height. Everything wider makes the mob turn away from the edge.
    /// </summary>
    private bool TryCrossSmallGap(float dirX, out float targetDist)
    {
        targetDist = 0f;

        // Wide pits are measured on a short cooldown: the mob will be backing
        // away anyway, and the scan is several raycasts. Narrow gaps are still
        // tested immediately, so the allowed hop is never delayed.
        float now = Time.time;
        if (now < nextGapScanTime && Mathf.Sign(dirX) == lastGapScanDir) return false;
        nextGapScanTime = now + 0.25f;
        lastGapScanDir = Mathf.Sign(dirX);

        float halfWidth = selfCollider != null ? selfCollider.bounds.extents.x : 0.4f;
        float halfHeight = selfCollider != null ? selfCollider.bounds.extents.y : 0.4f;
        float feetY = transform.position.y - halfHeight;
        LayerMask mask = groundMask != 0 ? groundMask : ScanMask();

        float start = halfWidth + 0.05f;
        float end = start + Mathf.Max(1.2f, pitScanDistance);
        float firstGap = -1f;

        for (float d = start; d <= end; d += 0.1f)
        {
            // Start just above the soles (not below them) so the ray is not
            // born inside the floor collider and can actually hit the floor.
            Vector3 probe = (Vector3)transform.position + new Vector3(dirX * d, -halfHeight + 0.05f, 0f);
            RaycastHit hit;
            bool floor = TryCastWall(probe, Vector3.down, maxFallDepth + 0.25f, mask, out hit)
                         && hit.distance <= maxFallDepth + 0.05f
                         && hit.point.y <= feetY + 0.35f;

            if (!floor)
            {
                if (firstGap < 0f) firstGap = d;
                continue;
            }

            if (firstGap < 0f) continue;

            float gapWidth = d - firstGap;
            if (gapWidth > maxCrossableGap) return false;
            if (!HasSolidLanding(d, dirX, feetY, halfHeight, mask)) return false;

            targetDist = Mathf.Clamp(d + halfWidth + 0.3f, 0.6f, 2.2f);
            return true;
        }

        return false;
    }

    private bool HasSolidLanding(float fromDist, float dirX, float feetY, float halfHeight, LayerMask mask)
    {
        // The landing must exist for a body's width, not just be a thin lip.
        for (int i = 0; i < 4; i++)
        {
            float d = fromDist + 0.18f + i * 0.22f;
            Vector3 probe = (Vector3)transform.position + new Vector3(dirX * d, -halfHeight + 0.05f, 0f);
            RaycastHit hit;
            if (!TryCastWall(probe, Vector3.down, maxFallDepth + 0.25f, mask, out hit)) return false;
            if (hit.distance > maxFallDepth + 0.05f) return false;
            if (Mathf.Abs(hit.point.y - feetY) > 0.75f) return false;
        }

        return true;
    }

    private float WildVx(float dt, bool grounded)
    {
        if (pauseTimer > 0f)
        {
            pauseTimer -= dt;
            return 0f;
        }

        // Sidestep a pack mate instead of stopping dead in front of it. The
        // yield is short; hostile targeting resumes right after.
        if (packYieldTimer > 0f)
        {
            packYieldTimer -= dt;
            if (grounded)
            {
                if (ObstacleAhead(packYieldDir) && !ObstacleAhead(-packYieldDir))
                    packYieldDir = -packYieldDir;
                if (CheckPit(packYieldDir) && !CheckPit(-packYieldDir))
                    packYieldDir = -packYieldDir;
            }
            moveDirection = packYieldDir;
            return packYieldDir * patrolSpeed;
        }

        if (CrystalFrog.TryFrogThreat((Vector3)transform.position, frogFearDistance, out Vector3 wildFrogThreat))
        {
            frogThreatPos = wildFrogThreat;
            frogFleeTimer = frogFleeMemoryTime;
        }
        if (frogFleeTimer > 0f)
        {
            frogFleeTimer -= dt;
            return FrogFleeVx(dt, grounded);
        }

        UpdateTargeting(dt);

        if (retreating)
            return RetreatVx(dt, grounded);

        if (raidActive && raidTarget != null && raidTarget.gameObject.activeInHierarchy)
            return RaidVx(grounded);

        if (target != null)
        {
            float dx = target.position.x - transform.position.x;
            float dirX = dx > 0.15f ? 1f : (dx < -0.15f ? -1f : (float)moveDirection);
            float absDx = Mathf.Abs(dx);

            bool targetIsPlayer = FindPlayerHealth(target.gameObject) != null;
            float preferredAttackDistance = attackJumpRange + 0.65f;
            if (targetIsPlayer && grounded && attackTimer > 0f && absDx <= preferredAttackDistance)
            {
                if (absDx >= preferredAttackDistance - 0.05f) return 0f;
                float retreatDir = dx >= 0f ? -1f : 1f;
                if (CheckPit(retreatDir)) return 0f;
                return retreatDir * Mathf.Min(alertSpeed * 0.65f, (preferredAttackDistance - absDx) * 2f);
            }
            if (attackTimer <= 0f && targetIsPlayer && absDx <= attackJumpRange && grounded
                && !CheckPit(dirX))
            {
                AttackJump(AttackAim(target));
                return 0f;
            }

            return PursueVx(dirX, grounded);
        }

        TryMoveJump(grounded);
        UpdateStuckTracking(dt);
        if (breakingFree)
            return PatrolVxFree(grounded);
        float avoidVx;
        if (TryPackAvoidanceVx(out avoidVx))
            return avoidVx;
        return PatrolVx(dt, grounded);
    }

    private float RaidVx(bool grounded)
    {
        float dirX = raidTarget.Center.x - transform.position.x;
        if (Mathf.Abs(dirX) < 0.25f) dirX = moveDirection;
        else dirX = Mathf.Sign(dirX);
        moveDirection = (int)Mathf.Sign(dirX);

        if (grounded)
        {
            if (TryPitAvoid(alertSpeed * 0.6f, out float avoidVx))
                return avoidVx;

            bool blocked;
            float distToWall;
            if (ShouldJumpOver(dirX, out blocked, out distToWall))
            {
                ObstacleJump(dirX, distToWall);
            }
            else if (CheckPit(dirX))
            {
                if (TryCrossSmallGap(dirX, out float gapJump))
                    ObstacleJump(dirX, gapJump);
                else
                    return StartPitAvoid(dirX, alertSpeed * 0.6f);
            }
        }

        return dirX * alertSpeed;
    }

    private float RetreatVx(float dt, bool grounded)
    {
        Vector3 home = Center;
        if (Vector3.Distance(transform.position, home) <= 2f)
        {
            retreating = false;
            return RetreatPatrolVx(grounded);
        }

        float dirX = home.x - transform.position.x;
        if (Mathf.Abs(dirX) < 0.2f) dirX = 1f;
        else dirX = Mathf.Sign(dirX);
        moveDirection = (int)Mathf.Sign(dirX);

        if (grounded)
        {
            if (TryPitAvoid(fearSpeed * 0.6f, out float avoidVx))
                return avoidVx;

            bool blocked;
            float distToWall;
            if (ShouldJumpOver(dirX, out blocked, out distToWall))
            {
                ObstacleJump(dirX, distToWall);
            }
            else if (CheckPit(dirX))
            {
                if (TryCrossSmallGap(dirX, out float gapJump))
                    ObstacleJump(dirX, gapJump);
                else
                    return StartPitAvoid(dirX, fearSpeed * 0.6f);
            }
        }

        return dirX * fearSpeed;
    }

    private float RetreatPatrolVx(bool grounded)
    {
        if (grounded && ObstacleAhead(moveDirection))
            moveDirection = -moveDirection;

        if (grounded && CheckPit(moveDirection) && !CheckPit(-moveDirection))
            moveDirection = -moveDirection;

        Vector3 center = Center;
        if (transform.position.x > center.x + territoryRadius) moveDirection = -1;
        else if (transform.position.x < center.x - territoryRadius) moveDirection = 1;

        if (idleTimer <= 0f)
        {
            if (Random.value < Time.deltaTime * 0.1f)
                idleTimer = Random.Range(patrolIdleMin, patrolIdleMax);
        }
        else
        {
            idleTimer -= Time.deltaTime;
            return 0f;
        }

        return moveDirection * fearSpeed;
    }

    private void RegenHp(float dt)
    {
        if (myHealth == null || myHealth.IsDead) return;

        if (!Friendly)
        {
            bool resting = target == null && !raidActive && !raidPending &&
                           Vector3.Distance((Vector3)transform.position, Center) <= territoryRadius;
            if (!resting)
            {
                wildRegenTimer = 0f;
                return;
            }
            wildRegenTimer += dt;
            if (wildRegenTimer >= wildRegenInterval)
            {
                wildRegenTimer = 0f;
                myHealth.Heal(1);
            }
        }
        else
        {
            bool nearPlayer = player != null &&
                              Vector3.Distance(player.position, transform.position) <= PetDistance;
            if (!nearPlayer)
            {
                friendlyRegenTimer = 0f;
                return;
            }
            friendlyRegenTimer += dt;
            if (friendlyRegenTimer >= friendlyRegenInterval)
            {
                friendlyRegenTimer = 0f;
                myHealth.Heal(1);
            }
        }
    }

    private bool PackMateNear(float range)
    {
        for (int i = 0; i < pack.Count; i++)
        {
            CrystalRoller p = pack[i];
            if (p == null || p == this || !p.gameObject.activeInHierarchy) continue;
            if (Vector3.Distance((Vector3)p.transform.position, (Vector3)transform.position) < range)
                return true;
        }
        return false;
    }

    private void UpdateStuckTracking(float dt)
    {
        float moved = Vector3.Distance(transform.position, stuckProbePos);

        if (breakingFree)
        {
            if (moved > 3f)
            {
                breakingFree = false;
                stuckProbeTimer = 0f;
                stuckProbePos = transform.position;
            }
            return;
        }

        stuckProbeTimer += dt;
        if (stuckProbeTimer >= 2.5f)
        {
            if (moved < 0.6f)
                breakingFree = true;
            stuckProbeTimer = 0f;
            stuckProbePos = transform.position;
        }
        else if (moved > 1f)
        {
            stuckProbeTimer = 0f;
            stuckProbePos = transform.position;
        }
    }

    private float PatrolVxFree(bool grounded)
    {
        if (grounded)
        {
            if (ObstacleAhead(moveDirection))
                moveDirection = -moveDirection;

            // Breaking free must not walk the roller off a ledge.
            if (CheckPit(moveDirection) && !CheckPit(-moveDirection))
                moveDirection = -moveDirection;
        }

        return moveDirection * patrolSpeed;
    }

    private float PursueVx(float dirX, bool grounded)
    {
        if (grounded)
        {
            if (TryPitAvoid(alertSpeed * 0.6f, out float avoidVx))
                return avoidVx;

            if (CheckPit(dirX))
            {
                if (TryCrossSmallGap(dirX, out float gapJump))
                {
                    ObstacleJump(dirX, gapJump);
                    return 0f;
                }

                return StartPitAvoid(dirX, alertSpeed * 0.6f);
            }

            bool blocked;
            float distToWall;
            if (ShouldJumpOver(dirX, out blocked, out distToWall))
            {
                ObstacleJump(dirX, distToWall);
                return 0f;
            }
            if (blocked)
                return -dirX * alertSpeed * 0.6f;
        }
        return dirX * alertSpeed;
    }

    private void TryMoveJump(bool grounded)
    {
        if (!grounded || isJumping) return;

        float dirX = moveDirection;

        if (CheckPit(dirX))
        {
            if (TryCrossSmallGap(dirX, out float gapJump))
            {
                ObstacleJump(dirX, gapJump);
                return;
            }

            // Turn away from the edge instead of vaulting into the void.
            moveDirection = -moveDirection;
            pitAvoidDir = moveDirection;
            pitAvoidTimer = Mathf.Max(0.1f, pitBackoffTime);
            return;
        }

        bool blocked;
        float distToWall;
        if (ShouldJumpOver(dirX, out blocked, out distToWall))
            ObstacleJump(dirX, distToWall);
        else if (blocked)
            moveDirection = -moveDirection;
    }

    private void AttackJump(Vector3 targetPos, bool replayForce = false)
    {
        if (body == null || body.isKinematic) return;
        // A small upward velocity is normal when rolling over block edges. The
        // old 0.01 threshold cancelled attack jumps for frames at a time, so
        // the roller kept rolling into the player while its marker was up.
        if (!replayForce &&
            (isJumping || !IsGrounded() || wasAirborne || body.linearVelocity.y > 0.5f)) return;
        Vector3 start = body.position;
        Vector3 delta = targetPos - start;
        float dirX = delta.x >= 0f ? 1f : -1f;
        lastAttackJumpDirection = dirX;
        // Aim at the player, but never launch a ballistic jump farther than the
        // authored attack range. This is what keeps the roller from sailing away.
        float absDist = Mathf.Clamp(Mathf.Abs(delta.x), 0.3f, attackJumpRange + 0.4f);

        // An attack jump is still a jump. Refuse it when the arc would cross a
        // pit wider than a crossable crack; the movement code will turn away
        // from the edge on the next frames instead.
        float halfWidth = selfCollider != null ? selfCollider.bounds.extents.x : 0.4f;
        if (!replayForce && HasPitGapOnPath(dirX, halfWidth + 0.05f, absDist + halfWidth))
        {
            attackTimer = 0.35f;
            return;
        }

        float g = Mathf.Abs(Physics.gravity.y * gravityScale);
        if (g <= 0.001f) g = 9.81f;

        float speed = Mathf.Max(1f, alertSpeed);
        float flightTime = Mathf.Clamp(absDist / speed, 0.3f, 0.65f);
        float vx = Mathf.Clamp(absDist / flightTime, 0f, speed * 1.25f) * dirX;
        float vy = Mathf.Clamp((delta.y + 0.5f * g * flightTime * flightTime) / flightTime, 0f, maxUpwardSpeed);

        ReplayManager.RecordActorActionAtTarget(this, "RollerAttackJump", "",
            targetPos, absDist);
        RecordJumpTrajectory(vx, vy, flightTime);
        body.linearVelocity = new Vector3(vx, vy, 0f);
        isJumping = true;
        wasAirborne = false;
        isAttackJump = true;
        GameSfx.PlayAt(transform.position, "RollerCharge", 0.7f);
        // Home-agro attacks (scared/sociophobia rollers) have no regular
        // target, so record the actual victim. Otherwise the parry marker and
        // the hit filter cannot tell that this jump is aimed at the player.
        attackTarget = target != null ? target : homeAggroTarget;
        attackTimer = attackCooldown;
        jumpSafetyTimer = flightTime + 0.25f;
        attackParryElapsed = 0f;
        attackParryFlightTime = flightTime;
        perfectGreenSpawned = false;
        PerfectArmed = false;
    }

    /// <summary>
    /// Aim for a jump attack. The target's velocity is led, but the lead can
    /// never put the aim on the far side of the roller: a player dashing
    /// through it used to drag the aim point behind the roller, so the jump
    /// launched away from the player.
    /// </summary>
    private Vector3 AttackAim(Transform targetTransform)
    {
        if (targetTransform == null) return transform.position;

        Vector3 aim = targetTransform.position;
        Rigidbody targetBody = targetTransform.GetComponent<Rigidbody>();
        if (targetBody == null) return aim;

        float dx = aim.x - transform.position.x;
        if (Mathf.Abs(dx) < 0.01f) return aim;

        float leadTime = Mathf.Clamp(Mathf.Abs(dx) / Mathf.Max(1f, alertSpeed), 0.15f, 0.5f);
        float lead = Mathf.Clamp(targetBody.linearVelocity.x * leadTime, -1.2f, 1.2f);
        aim.x += lead;

        // Keep the launch point on the target's side of the roller at all times.
        float side = Mathf.Sign(dx);
        float nearestToRoller = transform.position.x + side * 0.1f;
        aim.x = side > 0f ? Mathf.Max(aim.x, nearestToRoller) : Mathf.Min(aim.x, nearestToRoller);
        return aim;
    }

    private void UpdateTargeting(float dt)
    {
        forcedTimer -= dt;

        if (LowOnHealth() && !playerParriedThisRoller)
        {
            CrystalRoller seenRival;
            if (FindRival(out seenRival))
            {
                if (raidActive) EndRaid();
                raidPending = false;
                retreating = false;
                target = seenRival.transform;
                targetIsFriendly = false;
                return;
            }

            if (raidActive) EndRaid();
            target = null;
            targetIsFriendly = false;
            forcedTarget = null;
            forcedTimer = 0f;
            retreating = true;
            return;
        }
        retreating = false;

        // The player outranks every feud: as soon as a roller sees them, raids
        // and pack-vs-pack fights stop and the player becomes the only target.
        if (player != null)
        {
            if (raidActive || raidPending) EndRaid();
            forcedTarget = null;
            forcedTimer = 0f;
            target = player;
            targetIsFriendly = false;
            return;
        }

        if (!raidActive && TargetOutOfHuntingZone())
        {
            if (target != null && !targetIsFriendly && IsWildRival(target))
                TrackRivalEscape(target.GetComponentInParent<CrystalRoller>());
            target = null;
            targetIsFriendly = false;
            forcedTarget = null;
            forcedTimer = 0f;
        }

        if (forcedTimer > 0f && forcedTarget != null && forcedTarget.gameObject.activeInHierarchy)
        {
            target = forcedTarget;
            CrystalRoller fc = forcedTarget.GetComponentInParent<CrystalRoller>();
            targetIsFriendly = fc != null && fc.Friendly;
            return;
        }

        if (target != null && !target.gameObject.activeInHierarchy)
        {
            if (raidTarget != null && target == raidTarget.transform)
                EndRaid();
            target = null;
            targetIsFriendly = false;
            forcedTarget = null;
            forcedTimer = 0f;
        }

        if (raidActive)
        {
            raidTimeout -= dt;
            if (raidTimeout <= 0f || raidTarget == null || !raidTarget.gameObject.activeInHierarchy || raidTarget.Friendly)
            {
                EndRaid();
            }
            else
            {
                target = raidTarget.transform;
                targetIsFriendly = false;
                return;
            }
        }

        if (raidPending)
        {
            if (raidTarget == null || !raidTarget.gameObject.activeInHierarchy || raidTarget.Friendly)
            {
                raidPending = false;
                raidTarget = null;
            }
            else
            {
                raidCountdown -= dt;
                if (raidCountdown <= 0f)
                    StartRaid();
            }
        }

        if (target != null)
            return;

        if (player != null)
        {
            target = player;
            targetIsFriendly = false;
            return;
        }

        CrystalRoller inZone = FindFriendlyInTerritory();
        if (inZone != null)
        {
            target = inZone.transform;
            targetIsFriendly = true;
            RallyPackTo(target, target.position);
            return;
        }

        CrystalRoller rival;
        if (FindRival(out rival))
        {
            target = rival.transform;
            targetIsFriendly = false;
            RallyPackTo(target, target.position);
            return;
        }
    }

    private bool IsWildRival(Transform t)
    {
        if (t == null) return false;
        CrystalRoller c = t.GetComponentInParent<CrystalRoller>();
        return c != null && c != this && !c.Friendly && !pack.Contains(c);
    }

    private bool Sees(CrystalRoller r)
    {
        if (r == null || r.selfCollider == null) return false;
        return inVision.Contains(r.selfCollider);
    }

    private bool LowOnHealth()
    {
        if (myHealth == null) return false;
        return myHealth.Hp <= lowHpRetreatThreshold && myHealth.Hp > 0;
    }

    private void TrackRivalEscape(CrystalRoller rival)
    {
        if (rival == null || !rival.gameObject.activeInHierarchy) return;

        float atCenter = Vector3.Distance((Vector3)rival.transform.position, Center);
        if (atCenter > maxChaseDistance + 4f) return;

        if (raidTarget == null && !raidPending)
        {
            raidTarget = rival;
            raidPending = true;
            raidCountdown = Random.Range(raidDelayMin, raidDelayMax);
        }
    }

    private void StartRaid()
    {
        raidPending = false;
        raidActive = true;
        raidTimeout = raidTimeoutTime;
        BroadcastRaid();
    }

    private void BroadcastRaid()
    {
        for (int i = 0; i < pack.Count; i++)
        {
            CrystalRoller p = pack[i];
            if (p == null || !p.gameObject.activeInHierarchy) continue;
            if (p.gameObject.activeSelf && raidTarget != null)
            {
                p.raidPending = false;
                p.raidActive = true;
                p.raidTarget = raidTarget;
                p.raidTimeout = raidTimeout;
                p.target = raidTarget.transform;
                p.targetIsFriendly = false;
            }
        }
        if (raidTarget != null)
            RallyPackTo(raidTarget.transform, raidTarget.Center);
    }

    private void EndRaid()
    {
        if (raidTarget != null && target == raidTarget.transform)
        {
            target = null;
            targetIsFriendly = false;
        }
        raidActive = false;
        raidPending = false;
        raidTarget = null;
        retreating = false;
    }

    private CrystalRoller FindFriendlyInTerritory()
    {
        float terrSqr = territoryRadius * territoryRadius;
        CrystalRoller best = null;
        float bestSqr = float.MaxValue;
        Vector3 me = (Vector3)transform.position;

        for (int i = 0; i < Registry.Count; i++)
        {
            CrystalRoller r = Registry[i];
            if (r == null || r == this || !r.Friendly) continue;
            if (!r.gameObject.activeInHierarchy) continue;

            if (((Vector3)r.transform.position - Center).sqrMagnitude > terrSqr) continue;

            float toMeSqr = ((Vector3)r.transform.position - me).sqrMagnitude;
            if (toMeSqr < bestSqr)
            {
                bestSqr = toMeSqr;
                best = r;
            }
        }
        return best;
    }

    private bool HasHuntTarget()
    {
        if (target == null) return false;
        if (targetIsFriendly) return true;
        return target.GetComponentInParent<CrystalRoller>() != null;
    }

    private bool PackHasHunter()
    {
        for (int i = 0; i < pack.Count; i++)
        {
            CrystalRoller p = pack[i];
            if (p == null || p == this || !p.gameObject.activeInHierarchy) continue;
            if (p.HasHuntTarget()) return true;
        }
        return false;
    }

    private bool TargetOutOfHuntingZone()
    {
        if (raidActive) return false;
        if (target == null) return false;
        if (Vector3.Distance((Vector3)transform.position, Center) > maxChaseDistance) return true;

        float toTarget = Vector3.Distance(target.position, Center);
        if (targetIsFriendly)
        {
            bool inPatrol = toTarget <= territoryRadius;
            bool inHunt = toTarget <= maxChaseDistance;
            return !inPatrol && !inHunt;
        }
        return toTarget > maxChaseDistance;
    }

    private void RebuildTerritories()
    {
        pack.Clear();
        for (int i = 0; i < Registry.Count; i++)
        {
            CrystalRoller r = Registry[i];
            if (r == null || r == this || r.Friendly) continue;

            float homeDist = Vector3.Distance(homePosition, r.homePosition);
            if (homeDist <= baseTerritory + r.baseTerritory)
            {
                if (!pack.Contains(r)) pack.Add(r);
            }
        }

        if (pack.Count > 0)
        {
            Vector3 sum = ZoneSource();
            for (int i = 0; i < pack.Count; i++)
                sum += pack[i].ZoneSource();
            Vector3 sharedCenter = sum / (pack.Count + 1f);

            float radius = baseTerritory * territoryGrowth;
            float hunt = baseHunt * huntGrowth;
            for (int i = 0; i < pack.Count; i++)
            {
                float d = Vector3.Distance(sharedCenter, pack[i].ZoneSource());
                radius = Mathf.Max(radius, d + pack[i].baseTerritory * pack[i].territoryGrowth);
                hunt = Mathf.Max(hunt, d + pack[i].baseHunt * pack[i].huntGrowth);
            }

            packCenterOverride = sharedCenter;
            territoryRadius = radius;
            maxChaseDistance = hunt;
            for (int i = 0; i < pack.Count; i++)
            {
                pack[i].packCenterOverride = sharedCenter;
                pack[i].territoryRadius = radius;
                pack[i].maxChaseDistance = hunt;
            }
        }
        else
        {
            packCenterOverride = null;
            territoryRadius = baseTerritory * territoryGrowth;
            maxChaseDistance = baseHunt * huntGrowth;
        }
    }

    private bool FindRival(out CrystalRoller rival)
    {
        rival = null;
        float bestDist = float.MaxValue;
        Vector3 me = (Vector3)transform.position;

        for (int i = 0; i < Registry.Count; i++)
        {
            CrystalRoller r = Registry[i];
            if (r == null || r == this || r.Friendly) continue;
            if (pack.Contains(r)) continue;
            if (!Sees(r)) continue;
            if (!HasClearPathTo((Vector3)r.transform.position)) continue;

            float d = Vector3.Distance(me, r.transform.position);
            if (d < bestDist)
            {
                bestDist = d;
                rival = r;
            }
        }
        return rival != null;
    }

    private void RallyPackTo(Transform threat, Vector3 threatPos)
    {
        for (int i = 0; i < pack.Count; i++)
        {
            CrystalRoller p = pack[i];
            if (p == null || p == this || !p.gameObject.activeInHierarchy) continue;
            if (!p.gameObject.activeSelf) continue;

            if (Vector3.Distance((Vector3)p.transform.position, threatPos) <= p.maxChaseDistance)
            {
                p.forcedTimer = Mathf.Max(p.forcedTimer, rallyMemory);
                p.forcedTarget = threat;
            }
        }
    }

    private void GrowTerritoryAfterKill(CrystalRoller victim)
    {
        territoryGrowth *= territoryGrowthOnKill;
        huntGrowth *= huntingGrowthOnKill;

        if (victim != null)
        {
            float meanDist = Vector3.Distance(Center, victim.Center);
            float needTerr = meanDist + victim.territoryRadius;
            if (baseTerritory > 0.001f)
                territoryGrowth = Mathf.Max(territoryGrowth, needTerr / baseTerritory);
            float needHunt = meanDist + victim.maxChaseDistance;
            if (baseHunt > 0.001f)
                huntGrowth = Mathf.Max(huntGrowth, needHunt / baseHunt);
        }

        RebuildTerritories();
    }

    private void ForceAggro(Transform newTarget)
    {
        forcedTarget = newTarget;
        forcedTimer = aggroOnContactMemory;
        target = newTarget;
        CrystalRoller fc = newTarget.GetComponentInParent<CrystalRoller>();
        targetIsFriendly = fc != null && fc.Friendly;
    }

    private float FriendlyVx(float dt, bool grounded)
    {
        if (petting) return PetPullVx();
        if (staying) return 0f;

        playerScared = false;

        if (CrystalFrog.TryFrogThreat((Vector3)transform.position, frogFearDistance, out Vector3 frogThreat))
        {
            frogThreatPos = frogThreat;
            frogFleeTimer = frogFleeMemoryTime;
        }
        if (frogFleeTimer > 0f)
        {
            frogFleeTimer -= dt;
            return FrogFleeVx(dt, grounded);
        }

        if (retaliateTimer > 0f && retaliateTarget != null)
        {
            retaliateTimer -= dt;
            if (!retaliateTarget.gameObject.activeInHierarchy || retaliateTimer <= 0f)
                retaliateTarget = null;
            else
            {
                StartHomeAggro(retaliateTarget, false);
                return HomeAggroVx(dt, grounded);
            }
        }

        if (dodgeCooldown > 0f) dodgeCooldown -= dt;

        if (grounded && !isJumping && dodgeCooldown <= 0f)
        {
            CrystalRoller incoming = FindIncomingAttacker();
            if (incoming != null)
            {
                float dist = Vector3.Distance((Vector3)transform.position, (Vector3)incoming.transform.position);
                if (dist <= attackJumpRange + 0.6f)
                {
                    float awayDir = incoming.transform.position.x >= transform.position.x ? -1f : 1f;
                    DodgeHop(awayDir);
                    dodgeCooldown = dodgeCooldownTime;
                    return 0f;
                }
            }
        }

        if (HasPersonality(Personality.Bravery))
        {
            bravePhaseTimer -= dt;
            if (bravePhaseTimer <= 0f)
            {
                braveAttacking = !braveAttacking;
                bravePhaseTimer = braveAttacking ? braveryStrikeInterval : braveryStrikeDuration;
            }
        }

        if (HasPersonality(Personality.Jealousy))
        {
            Transform jealousTarget = FindJealousyTarget();
            if (homeAggroTarget == null)
            {
                jealousCooldown -= dt;
                if (jealousTarget != null && jealousCooldown <= 0f)
                {
                    StartHomeAggro(jealousTarget, false);
                    jealousCooldown = jealousyRetargetCooldown;
                }
            }
            else if (!(isJumping && isAttackJump && homeAggroTarget != null) &&
                     (jealousTarget == null || homeAggroTarget != jealousTarget))
            {
                ClearHomeAggro();
            }
        }

        if (homeAggroTarget != null)
        {
            bool stop = false;
            CrystalRoller aggroRoller = homeAggroTarget.GetComponentInParent<CrystalRoller>();
            if (!homeAggroTarget.gameObject.activeInHierarchy)
                stop = true;
            else if (homeAggroOnce && aggroRoller == null &&
                     Vector3.Distance((Vector3)transform.position, (Vector3)homeAggroTarget.position) > maxChaseDistance)
                stop = true;
            else if (HasPersonality(Personality.Bravery) && !braveAttacking && aggroRoller != null && !aggroRoller.Friendly)
                stop = true;
            if (stop)
                ClearHomeAggro();
            else
                return HomeAggroVx(dt, grounded);
        }

        Transform fearFrom = FindFearSource();
        if (fearFrom != null)
        {
            rememberedThreat = (Vector3)fearFrom.position;
            threatMemoryTimer = threatMemoryTime;

            if (HasPersonality(Personality.Overbravery))
            {
                StartHomeAggro(fearFrom, false);
                return HomeAggroVx(dt, grounded);
            }

            if (HasPersonality(Personality.Bravery))
            {
                if (braveAttacking)
                {
                    StartHomeAggro(fearFrom, false);
                    return HomeAggroVx(dt, grounded);
                }
                return FleeFromThreat(dt, grounded, false);
            }

            float dirX = transform.position.x - rememberedThreat.x;
            if (Mathf.Abs(dirX) > 0.1f)
                moveDirection = dirX >= 0f ? 1 : -1;
            return FleeFromThreat(dt, grounded, false);
        }
        if (homeAggroTarget != null && (HasPersonality(Personality.Bravery) || HasPersonality(Personality.Overbravery)))
            ClearHomeAggro();

        if (HasPersonality(Personality.Cowardice) && player != null && cowardiceFear > 0f)
        {
            float fearDist = Vector3.Distance((Vector3)transform.position, (Vector3)player.position);
            if (fearDist <= fearDistance)
            {
                playerScared = true;
                rememberedThreat = (Vector3)player.position;
                threatMemoryTimer = threatMemoryTime;
                return FleeFromThreat(dt, grounded, false);
            }
        }

        if (HasPersonality(Personality.Sociophobia))
        {
            Transform nearby = FindNearbyLiving();
            if (nearby != null)
            {
                playerScared = true;
                float d = Vector3.Distance((Vector3)transform.position, (Vector3)nearby.position);
                if (d <= PetDistance)
                {
                    rememberedThreat = (Vector3)nearby.position;
                    threatMemoryTimer = threatMemoryTime;
                    return FleeFromThreat(dt, grounded, false);
                }
                return 0f;
            }
        }

        if (threatMemoryTimer > 0f)
        {
            threatMemoryTimer -= dt;
            return FleeFromThreat(dt, grounded, true);
        }

        stamina = Mathf.Min(staminaMax, stamina + dt * staminaRegenPerSec);

        if (player != null)
        {
            float dx = player.position.x - transform.position.x;
            float dirX = dx >= 0f ? 1f : -1f;
            if (Mathf.Abs(dx) <= interactRadius) return 0f;

            return PursueVx(dirX, grounded);
        }

        if (avoidTimer > 0f)
        {
            avoidTimer -= dt;
            if (grounded && ObstacleAhead(avoidDirection))
                avoidDirection = -avoidDirection;
            moveDirection = avoidDirection;
        }

        TryMoveJump(grounded);
        return moveDirection * patrolSpeed;
    }

    private bool IsSameActor(Transform a, Transform b)
    {
        if (a == null || b == null) return false;
        return a == b || a.IsChildOf(b) || b.IsChildOf(a);
    }

    private void StartHomeAggro(Transform target, bool once)
    {
        if (target == null) return;
        homeAggroTarget = target;
        homeAggroOnce = once;
    }

    private void ClearHomeAggro()
    {
        homeAggroTarget = null;
        homeAggroOnce = false;
    }

    private void NotifyHitBy(CrystalRoller attacker)
    {
        if (!Friendly || attacker == null || attacker == this) return;
        retaliateTarget = attacker.transform;
        retaliateTimer = retaliationDuration;
    }

    private CrystalRoller FindIncomingAttacker()
    {
        float closest = attackJumpRange + 1f;
        CrystalRoller found = null;
        for (int i = 0; i < Registry.Count; i++)
        {
            CrystalRoller r = Registry[i];
            if (r == null || r == this) continue;
            if (!r.gameObject.activeInHierarchy) continue;

            bool aimsAtMe = r.isAttackJump &&
                ((r.attackTarget != null && IsSameActor(r.attackTarget, transform)) ||
                 (r.target != null && IsSameActor(r.target, transform)));
            bool targetsMe = r.homeAggroTarget != null && IsSameActor(r.homeAggroTarget, transform);
            if (!aimsAtMe && !targetsMe) continue;

            float d = Vector3.Distance((Vector3)transform.position, (Vector3)r.transform.position);
            if (d < closest)
            {
                closest = d;
                found = r;
            }
        }
        return found;
    }

    private Transform FindJealousyTarget()
    {
        if (player == null) return null;
        Transform closest = null;
        float closestDist = float.MaxValue;
        Vector3 playerPos = (Vector3)player.position;
        for (int i = 0; i < Registry.Count; i++)
        {
            CrystalRoller r = Registry[i];
            if (r == null || r == this || !r.Friendly) continue;
            if (!r.gameObject.activeInHierarchy) continue;
            float dPlayer = Vector3.Distance((Vector3)r.transform.position, playerPos);
            if (dPlayer > jealousyRadius) continue;
            float d = Vector3.Distance((Vector3)transform.position, (Vector3)r.transform.position);
            if (d < closestDist)
            {
                closestDist = d;
                closest = r.transform;
            }
        }
        return closest;
    }

    private Transform FindNearbyLiving()
    {
        Transform closest = null;
        float closestDist = float.MaxValue;
        Vector3 pos = (Vector3)transform.position;

        if (player != null)
        {
            float d = Vector3.Distance(pos, (Vector3)player.position);
            if (d <= sociophobiaRadius)
            {
                closestDist = d;
                closest = player;
            }
        }

        for (int i = 0; i < Registry.Count; i++)
        {
            CrystalRoller r = Registry[i];
            if (r == null || r == this) continue;
            if (!r.gameObject.activeInHierarchy) continue;
            float d = Vector3.Distance(pos, (Vector3)r.transform.position);
            if (d <= sociophobiaRadius && d < closestDist)
            {
                closestDist = d;
                closest = r.transform;
            }
        }
        return closest;
    }

    private float HomeAggroVx(float dt, bool grounded)
    {
        if (homeAggroTarget == null)
        {
            ClearHomeAggro();
            return 0f;
        }

        float dx = homeAggroTarget.position.x - transform.position.x;
        float dirX = dx >= 0f ? 1f : -1f;
        float absDx = Mathf.Abs(dx);

        if (grounded)
        {
            if (TryPitAvoid(alertSpeed * 0.6f, out float avoidVx))
                return avoidVx;

            // Never launch an attack jump across a chasm: the player may be
            // reachable, but the roller would drop out of the level.
            if (CheckPit(dirX))
            {
                if (TryCrossSmallGap(dirX, out float gapJump))
                {
                    ObstacleJump(dirX, gapJump);
                    return 0f;
                }

                return StartPitAvoid(dirX, alertSpeed * 0.6f);
            }
        }

        if (grounded && attackTimer <= 0f && absDx <= attackJumpRange)
        {
            AttackJump(AttackAim(homeAggroTarget));
            return dirX * alertSpeed;
        }

        bool blocked = false;
        float distToWall = 0f;
        if (grounded && ShouldJumpOver(dirX, out blocked, out distToWall))
        {
            ObstacleJump(dirX, distToWall);
            return 0f;
        }
        if (blocked && grounded)
            return -dirX * alertSpeed * 0.6f;
        return dirX * alertSpeed;
    }

    private float FleeFromThreat(float dt, bool grounded, bool mayStopOnDistance)
    {
        float dx = transform.position.x - rememberedThreat.x;
        float dirX = dx >= 0f ? 1f : -1f;

        float dist = Vector3.Distance(transform.position, rememberedThreat);
        if (mayStopOnDistance && dist > fearDistance)
            return 0f;

        stamina = Mathf.Max(0f, stamina - dt * staminaDrainPerSec);
        float runSpeed = stamina > 0f ? fearSpeed : exhaustedSpeed;

        if (grounded)
        {
            bool blocked;
            float distToWall;
            if (ShouldJumpOver(dirX, out blocked, out distToWall) && !wasAirborne && body.linearVelocity.y <= 0.01f)
            {
                body.linearVelocity = new Vector3(body.linearVelocity.x * 0.5f, fearJumpForce, 0f);
                isJumping = true;
                wasAirborne = false;
                jumpSafetyTimer = 1f;
                return 0f;
            }

            bool pathBlocked = blocked || CheckPit(dirX);
            if (pathBlocked)
            {
                float escapeDir = -dirX;
                if (CheckPit(escapeDir))
                    return 0f; // A wall ahead and a pit behind: stay on the ledge.

                // Do not vault blindly: a fixed 3-4 m hop can end in another
                // chasm. Run back along the ledge instead.
                moveDirection = escapeDir >= 0f ? 1 : -1;
                return escapeDir * runSpeed;
            }
        }

        return dirX * runSpeed;
    }

    private float FrogFleeVx(float dt, bool grounded)
    {
        float dx = transform.position.x - frogThreatPos.x;
        float dirX = dx >= 0f ? 1f : -1f;

        if (grounded)
        {
            if (TryPitAvoid(frogFleeSpeed, out float avoidVx))
                return avoidVx;

            if (CheckPit(dirX))
            {
                if (TryCrossSmallGap(dirX, out float gapJump))
                {
                    ObstacleJump(dirX, gapJump);
                    return 0f;
                }

                return StartPitAvoid(dirX, frogFleeSpeed);
            }

            bool blocked;
            float distToWall;
            if (ShouldJumpOver(dirX, out blocked, out distToWall) && !wasAirborne && body.linearVelocity.y <= 0.01f)
            {
                body.linearVelocity = new Vector3(body.linearVelocity.x * 0.5f, fearJumpForce, 0f);
                isJumping = true;
                wasAirborne = false;
                jumpSafetyTimer = 1f;
                return 0f;
            }
        }

        return dirX * frogFleeSpeed;
    }

    private Transform FindFearSource()
    {
        Transform closest = null;
        float closestDist = float.MaxValue;
        Transform selfTr = transform;

        for (int i = 0; i < Registry.Count; i++)
        {
            CrystalRoller r = Registry[i];
            if (r == null || r == this || r.Friendly) continue;
            if (r.target != selfTr || !r.targetIsFriendly) continue;
            if (!HasClearPathTo((Vector3)r.transform.position)) continue;

            float dist = Vector3.Distance(transform.position, r.transform.position);
            if (dist <= fearDistance && dist < closestDist)
            {
                closestDist = dist;
                closest = r.transform;
            }
        }
        return closest;
    }

    private float PatrolVx(float dt, bool grounded)
    {
        if (grounded && ObstacleAhead(moveDirection))
            moveDirection = -moveDirection;

        Vector3 center = Center;
        float bound = HasPatrolRival() ? maxChaseDistance : territoryRadius;
        if (transform.position.x > center.x + bound) moveDirection = -1;
        else if (transform.position.x < center.x - bound) moveDirection = 1;

        if (idleTimer <= 0f)
        {
            if (Random.value < dt * 0.25f)
            {
                idleTimer = Random.Range(patrolIdleMin, patrolIdleMax);
            }
            else if (Random.value < dt * 0.04f && !PackMateNear(packSeparation))
            {
                moveDirection = -moveDirection;
            }
        }
        else
        {
            idleTimer -= dt;
            return 0f;
        }

        return moveDirection * patrolSpeed;
    }

    private bool HasPatrolRival()
    {
        CrystalRoller dummy;
        return FindRival(out dummy);
    }

    private bool TryPackAvoidanceVx(out float vx)
    {
        vx = 0f;
        float bestD = packSeparation;
        CrystalRoller nearest = null;
        Vector3 pos = (Vector3)transform.position;

        for (int i = 0; i < pack.Count; i++)
        {
            CrystalRoller p = pack[i];
            if (p == null || p == this || !p.gameObject.activeInHierarchy) continue;
            float d = Vector3.Distance((Vector3)p.transform.position, pos);
            if (d < bestD)
            {
                bestD = d;
                nearest = p;
            }
        }

        if (nearest == null) return false;

        float dx = transform.position.x - nearest.transform.position.x;
        float dy = Mathf.Abs(transform.position.y - nearest.transform.position.y);
        if (dy > 1.5f) return false;
        if (Mathf.Abs(dx) < 0.25f) return false;

        float dir = dx >= 0f ? 1f : -1f;

        // Separation must not push a roller over an edge either.
        if (CheckPit(dir))
        {
            if (CheckPit(-dir)) return false;
            dir = -dir;
        }

        moveDirection = dir >= 0f ? 1 : -1;
        vx = dir * (patrolSpeed + (packSeparation - bestD) * 3f);
        return true;
    }

    private void UpdateSpikes()
    {
        if (spikes == null) return;

        RollerState newState = CurrentRollerState();
        if (newState != state)
            state = newState;

        float targetScale;
        switch (state)
        {
            case RollerState.Attack:
                targetScale = spikeScaleAttack;
                break;
            case RollerState.Chase:
                targetScale = spikeScaleChase;
                break;
            default:
                targetScale = spikeScalePatrol;
                break;
        }

        float current = spikeBaseScale.x > 0.001f ? spikes.localScale.x / spikeBaseScale.x : spikes.localScale.x;
        float next = Mathf.Lerp(current, targetScale, spikeLerpSpeed * Time.deltaTime);
        spikes.localScale = Vector3.Scale(spikeBaseScale, new Vector3(next, next, next));
    }

    private RollerState CurrentRollerState()
    {
        if (isAttackJump) return RollerState.Attack;
        if (target != null || homeAggroTarget != null) return RollerState.Chase;
        if (isCrashed) return RollerState.Crashed;
        if (Friendly && staying) return RollerState.Staying;
        return RollerState.Patrol;
    }

    private bool ObstacleAhead(int dirX)
    {
        float halfWidth = selfCollider != null ? selfCollider.bounds.extents.x : 0.4f;
        float halfHeight = selfCollider != null ? selfCollider.bounds.extents.y : 0.4f;
        Vector3 position = transform.position;
        LayerMask mask = ScanMask();

        Vector3 wallOrigin = position + new Vector3(dirX * (halfWidth + 0.05f), 0f, 0f);
        RaycastHit wall;
        if (TryCastWall(wallOrigin, Vector3.right * dirX, 0.3f, mask, out wall))
            return true;

        Vector3 pitOrigin = position + new Vector3(dirX * halfWidth, 0f, 0f);
        RaycastHit pit;
        // Same centre-height probe as CheckPit: starting below the soles put the
        // ray inside the floor and made every flat tile look like a ledge.
        if (!TryCastWall(pitOrigin, Vector3.down, halfHeight + maxFallDepth + 0.1f, groundMask, out pit))
            return true;
        return pit.distance > halfHeight + maxFallDepth;
    }

    private bool IsGrounded()
    {
        if (groundCheck == null) return false;

        RaycastHit[] hits = groundProbeHits;
        int count = Physics.RaycastNonAlloc(groundCheck.position, Vector3.down, hits,
            groundCheckDistance, groundMask);
        if (count == hits.Length)
        {
            hits = Physics.RaycastAll(groundCheck.position, Vector3.down, groundCheckDistance, groundMask);
            count = hits.Length;
        }
        for (int i = 0; i < count; i++)
        {
            RaycastHit h = hits[i];
            if (h.collider == null || h.collider.isTrigger) continue;
            Transform t = h.collider.transform;
            if (t == transform || t.IsChildOf(transform)) continue;
            if (h.collider.GetComponentInParent<CrystalRoller>() != null) continue;
            if (h.collider.GetComponentInParent<PlayerHealth>() != null) continue;
            return true;
        }
        return false;
    }

    public bool TryBeginPet(CharacterBody body)
    {
        if (!Friendly || body == null) return false;
        if (!BodyNearForPet(body)) return false;

        if (interactionSettings != null && !interactionSettings.Allows(body, MergeController.Instance))
            return false;

        if (HasPersonality(Personality.Sociophobia))
        {
            if (!sociophobiaHitOnce)
            {
                sociophobiaHitOnce = true;
                StartHomeAggro(body.transform, true);
            }
            return false;
        }

        if (audioSource != null && petSound != null)
            audioSource.PlayOneShot(petSound);
        happyBlinkTimer = 1f;

        if (HasPersonality(Personality.Cowardice))
            cowardiceFear = Mathf.Max(0f, cowardiceFear - cowardicePatReduction);

        if (staying)
        {
            staying = false;
            patCount = 0;
        }
        else
        {
            patCount++;
            int sleepPats = HasPersonality(Personality.Tactile) ? tactileSleepPats : 2;
            if (patCount >= sleepPats)
            {
                staying = true;
                patCount = 0;
            }
        }

        petSource = body;
        petting = true;
        petTimer = petDuration;

        if (characterAnimator != null)
            AnimatorSafety.SetTrigger(characterAnimator, petTrigger, true);

        return true;
    }

    private bool BodyNearForPet(CharacterBody body)
    {
        if (body == null) return false;
        return Vector3.Distance(body.Position, transform.position) <= PetDistance;
    }

    private float PetPullVx()
    {
        if (petSource == null || !petSource.gameObject.activeInHierarchy)
        {
            petting = false;
            petSource = null;
            return 0f;
        }
        float dx = petSource.Position.x - transform.position.x;
        if (Mathf.Abs(dx) <= petAttractDistance) return 0f;

        float dir = Mathf.Sign(dx);
        if (CheckPit(dir))
        {
            if (TryCrossSmallGap(dir, out float gapJump))
            {
                ObstacleJump(dir, gapJump);
                return 0f;
            }

            // Stop at the edge instead of rolling into a chasm while petted.
            return 0f;
        }

        return dir * petAttractSpeed;
    }

    private void UpdateVisual(float dt)
    {
        if (visual == null) return;

        float vx = body.linearVelocity.x;
        int newFacing = facing;
        if (vx > 0.05f) newFacing = 1;
        else if (vx < -0.05f) newFacing = -1;

        if (newFacing != facing)
        {
            yaw += 180f;
            facing = newFacing;
        }

        if (rollRadius > 0.001f && Mathf.Abs(vx) > 0.05f)
        {
            float worldDeg = (-(vx / rollRadius) * Mathf.Rad2Deg) * dt;
            if (facing < 0) worldDeg = -worldDeg;
            rollAngle += worldDeg;
        }

        // Keep the authored model orientation (the FBX is rotated in the scene)
        // and apply the roll in world space so a side-scrolling roll looks right.
        visual.rotation = Quaternion.Euler(0f, yaw, rollAngle) * visualBaseWorldRot;
    }

    /// <summary>
    /// The 3D FBX has no authored sprite eyes. Build a small set of pupil objects
    /// once and switch the active one, so the eye states remain visible objects
    /// instead of a single sprite whose image is overwritten.
    /// </summary>
    private void EnsureRuntimePupil()
    {
        if (pupil != null) return;

        GameObject root = new GameObject("RuntimePupil");
        root.transform.SetParent(transform, false);

        Vector3 localCenter = new Vector3(0f, 0.4f, 0.55f);
        if (visual != null)
        {
            Renderer[] renderers = visual.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length > 0)
            {
                Bounds bounds = renderers[0].bounds;
                for (int i = 1; i < renderers.Length; i++) bounds.Encapsulate(renderers[i].bounds);
                localCenter = transform.InverseTransformPoint(bounds.center);
                Vector3 localExtent = transform.InverseTransformVector(bounds.extents);
                localCenter.y += Mathf.Abs(localExtent.y) * 0.25f;
                localCenter.z += Mathf.Abs(localExtent.z) + 0.05f;
            }
        }
        root.transform.localPosition = localCenter;
        root.transform.localRotation = Quaternion.identity;
        root.transform.localScale = Vector3.one * 0.28f;

        Sprite[] sprites = GetRuntimePupilSprites();
        pupilStateObjects = new GameObject[sprites.Length];
        pupilStateRenderers = new SpriteRenderer[sprites.Length];
        string[] names = { "PupilNormal", "PupilAggressive", "PupilScared", "PupilHappy" };
        for (int i = 0; i < sprites.Length; i++)
        {
            GameObject stateObject = new GameObject(names[i], typeof(SpriteRenderer));
            stateObject.transform.SetParent(root.transform, false);
            stateObject.transform.localScale = Vector3.one;
            SpriteRenderer renderer = stateObject.GetComponent<SpriteRenderer>();
            renderer.sprite = sprites[i];
            renderer.sortingOrder = 100;
            pupilStateObjects[i] = stateObject;
            pupilStateRenderers[i] = renderer;
        }

        pupil = root.transform;
        pupilBaseWorldRot = pupil.rotation;
        pupilBaseLocalPos = pupil.localPosition;
        SetPupilState(PupilNormal);
    }

    private static Sprite[] GetRuntimePupilSprites()
    {
        if (runtimePupilSprites != null) return runtimePupilSprites;

        Color[] colors =
        {
            new Color(0.84f, 0.78f, 1f, 1f),
            new Color(1f, 0.28f, 0.38f, 1f),
            new Color(0.55f, 0.55f, 0.8f, 1f),
            new Color(1f, 0.72f, 0.86f, 1f)
        };
        runtimePupilSprites = new Sprite[colors.Length];

        const int size = 32;
        for (int s = 0; s < colors.Length; s++)
        {
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "RuntimePupil_" + s,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            Color[] pixels = new Color[size * size];
            Vector2 center = new Vector2((size - 1) * 0.5f, (size - 1) * 0.5f);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float d = Vector2.Distance(new Vector2(x, y), center);
                    if (d <= size * 0.42f) pixels[y * size + x] = colors[s];
                    else if (d <= size * 0.48f) pixels[y * size + x] = new Color(0.12f, 0.08f, 0.16f, 1f);
                    else pixels[y * size + x] = Color.clear;
                }
            }
            texture.SetPixels(pixels);
            texture.Apply(false, true);
            runtimePupilSprites[s] = Sprite.Create(texture, new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f), size);
        }
        return runtimePupilSprites;
    }

    private void SetPupilState(int state)
    {
        if (pupilStateObjects == null || pupilStateObjects.Length == 0) return;
        int clamped = Mathf.Clamp(state, 0, pupilStateObjects.Length - 1);
        for (int i = 0; i < pupilStateObjects.Length; i++)
        {
            bool active = i == clamped;
            if (pupilStateObjects[i] != null && pupilStateObjects[i].activeSelf != active)
                pupilStateObjects[i].SetActive(active);
        }
        pupilRenderer = pupilStateRenderers != null && clamped < pupilStateRenderers.Length
            ? pupilStateRenderers[clamped]
            : null;
    }

    private void UpdatePupil(float dt)
    {
        EnsureRuntimePupil();
        if (pupil == null) return;

        pupil.rotation = pupilBaseWorldRot;

        Vector3 aimWorld = ComputePupilAim();
        Vector3 offset = aimWorld.sqrMagnitude > 0.0001f ? aimWorld * pupilMaxOffset : Vector3.zero;

        Quaternion parentRot = pupil.parent != null ? pupil.parent.rotation : transform.rotation;
        Vector3 localTarget = pupilBaseLocalPos + Quaternion.Inverse(parentRot) * (Vector3)offset;

        pupil.localPosition = Vector3.Lerp((Vector3)pupil.localPosition, (Vector3)localTarget, pupilMoveSpeed * dt);

        if (pupilRenderer == null) return;

        bool scared = Friendly && (IsFleeing() || playerScared || homeAggroTarget != null || frogFleeTimer > 0f);
        bool aggressive = !Friendly && target != null;
        bool happy = Friendly && player != null && !scared && !staying;

        int pupilState = Friendly
            ? (scared ? PupilScared : happy ? PupilHappy : PupilNormal)
            : (aggressive ? PupilAggressive : PupilNormal);
        SetPupilState(pupilState);

        float targetScale = Friendly
            ? (scared ? homePupilSizeScared : happy ? homePupilSizeHappy : homePupilSizeNormal)
            : (LowOnHealth() || frogFleeTimer > 0f ? wildPupilSizeFear : 1f);

        float scale = Mathf.Lerp(pupilRenderer.transform.localScale.x, targetScale, pupilMoveSpeed * dt);
        pupilRenderer.transform.localScale = new Vector3(scale, scale, scale);

        Sprite desired = null;
        if (Friendly)
        {
            if (scared && homePupilScared != null) desired = homePupilScared;
            else if (happy && homePupilHappy != null) desired = homePupilHappy;
            else desired = homePupilNormal;
        }
        else
        {
            if (aggressive && wildPupilAggressive != null) desired = wildPupilAggressive;
            else desired = wildPupilNormal;
        }
        if (desired != null && pupilRenderer.sprite != desired)
            pupilRenderer.sprite = desired;

        if (scared && homePupilTrembleAmount > 0f)
        {
            float tx = Mathf.Sin(Time.time * 42f) * homePupilTrembleAmount;
            float ty = Mathf.Sin(Time.time * 51f + 1.7f) * homePupilTrembleAmount;
            Vector3 p = (Vector3)pupil.localPosition + new Vector3(tx, ty, 0f);
            Vector3 relative = p - pupilBaseLocalPos;
            pupil.localPosition = pupilBaseLocalPos + Vector3.ClampMagnitude(relative, pupilMaxOffset);
        }
    }

    private Vector3 ComputePupilAim()
    {
        Vector3 me = (Vector3)transform.position;

        if (isJumping && trajectory.active)
        {
            Vector3 land = trajectory.landFound ? trajectory.landPoint : me + body.linearVelocity;
            Vector3 d = land - me;
            if (d.sqrMagnitude > 0.0001f) return d.normalized;
        }

        if (target != null)
        {
            Vector3 d = (Vector3)target.position - me;
            if (d.sqrMagnitude > 0.0001f) return d.normalized;
        }

        if (Friendly && homeAggroTarget != null)
        {
            Vector3 d = (Vector3)homeAggroTarget.position - me;
            if (d.sqrMagnitude > 0.0001f) return d.normalized;
        }

        if (Friendly && player != null)
        {
            Vector3 d = (Vector3)player.position - me;
            if (d.sqrMagnitude > 0.0001f) return d.normalized;
        }

        if (Mathf.Abs(body.linearVelocity.x) > 0.05f)
            return new Vector3(Mathf.Sign(body.linearVelocity.x), 0f, 0f);

        return Vector3.zero;
    }

    private bool IsFleeing()
    {
        if (!Friendly) return false;
        Transform fearFrom = FindFearSource();
        return fearFrom != null &&
               Vector3.Distance(transform.position, fearFrom.position) <= fearDistance;
    }

    private void UpdateEyelids(float dt)
    {
        EyelidState desired = EyelidState.None;

        if (Friendly)
        {
            if (staying)
                desired = EyelidState.Closed;
            else if (happyBlinkTimer > 0f)
            {
                happyBlinkTimer -= dt;
                desired = EyelidState.HappyClosed;
            }
            else if (PlayerNearForPet())
                desired = EyelidState.HappyOpen;
        }

        ApplyEyelidState(desired);
    }

    private void ApplyEyelidState(EyelidState desired)
    {
        if (eyelidState == desired) return;
        eyelidState = desired;

        SetEyelid(desired == EyelidState.None ? null :
                  desired == EyelidState.HappyOpen ? eyelidsHappyOpen :
                  desired == EyelidState.HappyClosed ? eyelidsHappyClosed :
                  eyelidsClosed);
    }

    private void SetEyelid(GameObject active)
    {
        if (eyelidsHappyOpen != null && eyelidsHappyOpen != active)
            eyelidsHappyOpen.SetActive(false);
        if (eyelidsHappyClosed != null && eyelidsHappyClosed != active)
            eyelidsHappyClosed.SetActive(false);
        if (eyelidsClosed != null && eyelidsClosed != active)
            eyelidsClosed.SetActive(false);

        if (active != null)
            active.SetActive(true);
    }

    private void StabilizeEyelidRoot()
    {
        if (eyelidRoot == null) return;
        eyelidRoot.rotation = eyelidRootBaseWorldRot;
    }

    private void RefreshCollisionPairs()
    {
        for (int i = 0; i < Registry.Count; i++)
        {
            CrystalRoller a = Registry[i];
            if (a == null || a.selfCollider == null) continue;
            for (int j = i + 1; j < Registry.Count; j++)
            {
                CrystalRoller b = Registry[j];
                if (b == null || b.selfCollider == null) continue;

                bool hostile = a.IsHostileWith(b) || b.IsHostileWith(a);
                hostile = hostile || a.HasAggroOn(b) || b.HasAggroOn(a);
                SetIgnore(a.selfCollider, b.selfCollider, !hostile);
            }
        }
    }

    private bool HasAggroOn(CrystalRoller other)
    {
        if (other == null || other == this) return false;
        if (homeAggroTarget != null && IsSameActor(homeAggroTarget, other.transform)) return true;
        if (isAttackJump && attackTarget != null && IsSameActor(attackTarget, other.transform)) return true;
        return false;
    }

    private void RefreshPlayerCollision()
    {
        for (int i = 0; i < Registry.Count; i++)
        {
            CrystalRoller c = Registry[i];
            if (c == null || c.selfCollider == null) continue;

            for (int k = c.inVision.Count - 1; k >= 0; k--)
            {
                Collider col = c.inVision[k];
                if (col == null) { c.inVision.RemoveAt(k); continue; }

                PlayerHealth hp = c.FindPlayerHealth(col.gameObject);
                if (hp == null) continue;

                bool ignore = c.Friendly;
                if (c.Friendly && c.staying) ignore = false;
                if (c.Friendly && c.homeAggroTarget != null && IsSameActor(c.homeAggroTarget, col.transform)) ignore = false;

                SetIgnore(c.selfCollider, col, ignore);
            }
        }
    }

    /// <summary>
    /// URP's physics world stores ignore pairs, so re-applying the same state
    /// thousands of times per second was pure overhead. Only real changes reach
    /// Physics, and the cache is dropped whenever a roller joins or leaves.
    /// </summary>
    private static void SetIgnore(Collider a, Collider b, bool ignore)
    {
        if (a == null || b == null) return;

        (UnityEngine.EntityId, UnityEngine.EntityId) pair = (a.GetEntityId(), b.GetEntityId());
        bool previous;
        if (IgnoreCache.TryGetValue(pair, out previous) && previous == ignore) return;

        IgnoreCache[pair] = ignore;
        Physics.IgnoreCollision(a, b, ignore);
    }

    private bool IsHostileWith(CrystalRoller other)
    {
        if (other == null || other == this) return false;

        if (Friendly && other.Friendly) return false;

        if (!Friendly && !other.Friendly)
            return !pack.Contains(other);

        return true;
    }

    private void ApplyDepthLayers()
    {
        for (int i = 0; i < Registry.Count; i++)
        {
            CrystalRoller a = Registry[i];
            if (a == null) continue;
            a.ResetDepthBase();
        }

        for (int i = 0; i < Registry.Count; i++)
        {
            CrystalRoller a = Registry[i];
            if (a == null || a.selfCollider == null) continue;
            for (int j = i + 1; j < Registry.Count; j++)
            {
                CrystalRoller b = Registry[j];
                if (b == null || b.selfCollider == null) continue;

                bool hostile = a.IsHostileWith(b) || b.IsHostileWith(a);
                if (hostile) continue;
                if (!Overlapping(a, b)) continue;

                CrystalRoller front = a.transform.position.y >= b.transform.position.y ? a : b;
                front.ApplyFrontBoost();
            }
        }
    }

    private void ResetDepthBase()
    {
        if (modelRenderers != null)
            for (int i = 0; i < modelRenderers.Length; i++)
                if (modelRenderers[i] != null)
                    modelRenderers[i].sortingOrder = baseOrders[i];
    }

    private void ApplyFrontBoost()
    {
        if (modelRenderers != null)
            for (int i = 0; i < modelRenderers.Length; i++)
                if (modelRenderers[i] != null)
                    modelRenderers[i].sortingOrder += passSortingBoost;
    }

    private bool Overlapping(CrystalRoller a, CrystalRoller b)
    {
        float halfA = a.selfCollider.bounds.extents.x;
        float halfB = b.selfCollider.bounds.extents.x;
        float dist = Vector3.Distance(a.transform.position, b.transform.position);
        return dist < halfA + halfB;
    }

    private void OnDrawGizmosSelected()
    {
        Vector3 center = Application.isPlaying
            ? Center
            : (Vector3)(patrolCenter != null ? patrolCenter.position : transform.position);

        if (!Friendly)
        {
            Gizmos.color = Color.yellow;
            DrawWireCircle(center, territoryRadius);

            Gizmos.color = Color.red;
            DrawWireCircle(transform.position, attackJumpRange);

            Gizmos.color = new Color(1f, 0.3f, 0f, 0.2f);
            DrawWireCircle(center, maxChaseDistance);
        }

        Gizmos.color = Color.cyan;
        DrawWireCircle(transform.position, viewDistance);

        float dir = Application.isPlaying ? moveDirection : 1f;
        Vector3 wCheckPos = wallCheck != null ? (Vector3)wallCheck.position : (Vector3)transform.position;

        for (int i = 0; i < wallRayCount; i++)
        {
            Vector3 rayDir = FanDirection(dir, i);
            Gizmos.color = i >= wallRayCount - 1 ? Color.green : Color.white;
            Gizmos.DrawLine(wCheckPos, wCheckPos + rayDir * wallRayLength);
            Gizmos.DrawLine(wCheckPos, wCheckPos + new Vector3(-rayDir.x, rayDir.y, 0f) * wallRayLength);
        }

        for (int i = 0; i < jumpRayCount; i++)
        {
            Vector3 rayDir = FanDirection(dir, i);
            Gizmos.color = Color.yellow;
            Gizmos.DrawLine(wCheckPos, wCheckPos + rayDir * jumpRayLength);
            Gizmos.DrawLine(wCheckPos, wCheckPos + new Vector3(-rayDir.x, rayDir.y, 0f) * jumpRayLength);
        }

        Gizmos.color = new Color(0.3f, 0.8f, 0.3f, 0.6f);
        Gizmos.DrawLine(wCheckPos, wCheckPos + new Vector3(0f, maxJumpHeight, 0f));

        if (groundCheck != null)
        {
            bool grounded = IsGrounded();
            Gizmos.color = grounded ? Color.green : Color.red;
            Vector3 start = groundCheck.position;
            Vector3 end = start + Vector3.down * groundCheckDistance;
            Gizmos.DrawLine(start, end);
            Gizmos.DrawWireCube(start, Vector3.one * 0.12f);
            Gizmos.DrawWireSphere(end, 0.1f);
        }

        if (Application.isPlaying)
        {
            if (trajectory.active)
            {
                Gizmos.color = new Color(0f, 1f, 1f, 0.9f);
                const int pts = 24;
                float dur = trajectory.landFound ? trajectory.landTime : trajectory.duration;
                Vector3 prev = trajectory.start;
                Vector3 last = prev;
                for (int i = 1; i <= pts; i++)
                {
                    float t = i / (float)pts * dur;
                    float x = trajectory.start.x + trajectory.vx * t;
                    float y = trajectory.start.y + trajectory.vy * t - 0.5f * trajectory.gravity * t * t;
                    last = new Vector3(x, y, 0f);
                    Gizmos.DrawLine(prev, last);
                    prev = last;
                }

                Gizmos.color = new Color(1f, 0f, 1f, 1f);
                Gizmos.DrawWireSphere(trajectory.landPoint, 0.18f);
                Gizmos.DrawLine(last, trajectory.landPoint);
            }

            if (lastPitAhead)
            {
                Gizmos.color = Color.magenta;
                Gizmos.DrawLine(pitProbeOrigin, pitProbeOrigin + Vector3.down * (maxFallDepth + 0.3f));
                Gizmos.DrawWireSphere(pitProbeOrigin, 0.1f);
            }

            Gizmos.color = Color.red;
            for (int k = 0; k < lastScanHits.Count; k++)
                Gizmos.DrawWireSphere(lastScanHits[k], 0.08f);

            Gizmos.color = new Color(1f, 0.55f, 0f);
            for (int k = 0; k < lastJumpHits.Count; k++)
                Gizmos.DrawWireSphere(lastJumpHits[k], 0.08f);
        }

        if (Friendly)
        {
            Gizmos.color = Color.magenta;
            DrawWireCircle(transform.position, interactRadius);

            Gizmos.color = new Color(1f, 0.5f, 0f);
            DrawWireCircle(transform.position, petRadius);

            Gizmos.color = new Color(1f, 0f, 0f, 0.3f);
            DrawWireCircle(transform.position, fearDistance);
        }
    }

    private static void DrawWireCircle(Vector3 center, float radius)
    {
        const int segments = 40;
        Vector3 previous = center + new Vector3(radius, 0f, 0f);
        for (int i = 1; i <= segments; i++)
        {
            float angle = i / (float)segments * Mathf.PI * 2f;
            Vector3 point = center + new Vector3(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius, 0f);
            Gizmos.DrawLine(previous, point);
            previous = point;
        }
    }
}


