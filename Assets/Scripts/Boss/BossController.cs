using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// MechaLove boss brain. He shares the player's CharacterBody physics, animation
/// controller and weapon set, but is deliberately faster and reacts to what the
/// player is doing. Every weapon hit on him is parried; the only damage he takes
/// comes from the player parrying one of his attacks (handled by BossHealth).
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(CharacterBody))]
[RequireComponent(typeof(PlayerAnimator))]
[RequireComponent(typeof(BossHealth))]
public class BossController : MonoBehaviour
{
    [Header("Movement (faster than the player)")]
    [SerializeField] private float walkSpeed = 7f;
    [SerializeField] private float runSpeed = 12.5f;
    [SerializeField] private float jumpForce = 10.5f;
    [SerializeField] private float dashSpeed = 26f;
    [SerializeField] private float dashDuration = 0.19f;
    [SerializeField] private float dashCooldown = 0.7f;
    [SerializeField] private float coyoteTime = 0.12f;
    [SerializeField] private float fallMultiplier = 4.5f;
    [SerializeField] private LayerMask groundMask = ~0;
    [SerializeField] private float groundCheckDistance = 0.35f;

    [Header("AI")]
    [SerializeField] private float thinkInterval = 0.12f;
    [SerializeField] private float predictionTime = 0.35f;
    [SerializeField] private float attackCooldownScale = 0.72f;
    [SerializeField] private float dodgeChance = 0.55f;

    [Header("Parry stun (successful player counter)")]
    [SerializeField] private float parryStunDuration = 3f;
    [SerializeField] private float stunKnockbackSpeed = 12f;
    [SerializeField] private float stunKnockbackLift = 6f;

    [Header("Arena movement / leaps")]
    [SerializeField] private float orbitSpacing = 3.6f;
    [SerializeField] private float strafeFlipMin = 1.1f;
    [SerializeField] private float strafeFlipMax = 2.4f;
    [SerializeField] private float hopIntervalMin = 1.1f;
    [SerializeField] private float hopIntervalMax = 2.2f;
    [SerializeField] private float riseGravityScale = 0.85f;

    [Header("Sword shockwave / combat spacing")]
    [Tooltip("How long the boss holds the sword raised before the actual swing.")]
    [SerializeField] private float swordWindup = 0.26f;
    [Tooltip("Delay before the sword shockwave starts travelling (the visual grows meanwhile).")]
    [SerializeField] private float swordShockwaveDelay = 0.25f;
    [Tooltip("How long the boss backs away after every attack.")]
    [SerializeField] private float retreatDuration = 0.4f;
    [Tooltip("How long the boss backs away when the player spams the shield.")]
    [SerializeField] private float shieldRetreatDuration = 0.55f;
    [Tooltip("The boss only reacts to shield spam within this distance.")]
    [SerializeField] private float shieldRetreatRange = 7f;
    [SerializeField] private float dashIntervalMin = 1.6f;
    [SerializeField] private float dashIntervalMax = 3.2f;

    private CharacterBody body;
    private PlayerAnimator anim;
    private BossHealth health;
    private Rigidbody rb;
    private BossArena arena;

    private CharacterBody playerBody;
    private PlayerAnimator playerAnim;
    private PlayerHealth playerHealth;
    private MergeController merge;
    private PlayerInventory inventory;

    private float coyoteCounter;
    private float thinkTimer;
    private float cooldownLeft;
    private float moveAxis;
    private bool runIntent;
    private bool jumpIntent;
    private bool fightActive;
    private bool attacking;
    private bool escaping;

    private float stunnedUntil;
    private bool stunAnimActive;
    private float strafeTimer;
    private float strafeDirection = 1f;
    private float hopTimer;
    private float retreatUntil;
    private float retreatDirection;
    private bool retreatHop;
    private float aiDashTimer;

    private readonly HashSet<ParryableProjectile> countedParries = new HashSet<ParryableProjectile>();
    private int lastMeleeParryFrame = -1;

    private GameObject shieldVisual;
    private Collider[] swordOverlapBuffer = new Collider[32];
    private Coroutine attackRoutine;
    private Coroutine shieldFlashRoutine;
    private Coroutine escapeRoutine;
    private bool hammerJumpActive;
    private float hammerJumpTargetX;
    private WeaponDefinition fallbackWeapon;

    // Gameplay contacts stop for menus, replay and a live parry freeze. AI and
    // attack routines also hold during the parry camera pullback, after the
    // world clock has resumed but before the shield sequence has finished.
    private static bool GameplaySuspended =>
        ReplayManager.IsPlaying || GameFlow.Paused || GameFlow.PhotoModePaused ||
        EntityAnimationGroup.IsFrozen || PlayerShield.WorldFrozen || Time.timeScale <= 0f;
    private static bool AiSuspended => GameplaySuspended || PlayerShield.IsParrying;

    public CharacterBody Body => body;
    public bool IsEscaping => escaping;
    public bool FightActive => fightActive;
    public bool IsStunned => Time.time < stunnedUntil;
    public Vector3 Position => body != null ? body.Position : transform.position;

    private void Awake()
    {
        body = GetComponent<CharacterBody>();
        anim = GetComponent<PlayerAnimator>();
        health = GetComponent<BossHealth>();
        rb = body != null ? body.Body : GetComponent<Rigidbody>();
        arena = FindAnyObjectByType<BossArena>();
        shieldVisual = FindShieldVisual();
        fallbackWeapon = Resources.Load<WeaponDefinition>("Weapons/Sword");
    }

    private void OnEnable()
    {
        ReplayManager.RegisterCommandReplayActor(transform);
        PlayerShield.ShieldPressedWithoutAttack += OnShieldSpamPressed;
    }

    private void OnDisable()
    {
        PlayerShield.ShieldPressedWithoutAttack -= OnShieldSpamPressed;

        // Disabling a behaviour does not stop its coroutines. In particular, an
        // attack must never spawn a projectile after ACE has taken over the
        // scene. Cutscene/escape routines are different: they remain alive during
        // replay and use CutsceneFrame to resume from the archived pose.
        StopAttackRoutine();
        if (!ReplayManager.IsPlaying)
        {
            if (escapeRoutine != null)
            {
                StopCoroutine(escapeRoutine);
                escapeRoutine = null;
            }
            if (shieldFlashRoutine != null)
            {
                StopCoroutine(shieldFlashRoutine);
                shieldFlashRoutine = null;
            }
            if (shieldVisual != null) shieldVisual.SetActive(false);
        }

        moveAxis = 0f;
        runIntent = false;
        jumpIntent = false;
        CancelHammerMotion();
    }

    private void StopAttackRoutine()
    {
        if (attackRoutine != null) StopCoroutine(attackRoutine);
        attackRoutine = null;
        attacking = false;
    }

    /// <summary>
    /// The player pressed the shield with no attack to parry. Standing still and
    /// mashing guard must not stall the fight, so every such press makes the
    /// boss give himself space (and sometimes hop back).
    /// </summary>
    private void OnShieldSpamPressed()
    {
        if (!fightActive || escaping || attacking || IsStunned || AiSuspended) return;
        if (playerBody == null) return;

        float dx = playerBody.Position.x - Position.x;
        if (Mathf.Abs(dx) > Mathf.Max(0.1f, shieldRetreatRange)) return;

        retreatUntil = Mathf.Max(retreatUntil, Time.time + Mathf.Max(0.1f, shieldRetreatDuration));
        retreatDirection = dx >= 0f ? -1f : 1f;
        retreatHop = body != null && body.groundedNow && Random.value < 0.45f;
    }

    private void Update()
    {
        if (!fightActive || escaping || AiSuspended) return;
        // The stun loop has no transition out of itself; leave it explicitly the
        // first frame the timer has run out.
        if (stunAnimActive && !IsStunned) EndStunAnimation();
        if (PlayerShield.WorldFrozen) return;

        ResolvePlayer();

        float dt = Time.deltaTime;
        if (cooldownLeft > 0f) cooldownLeft -= dt;

        // While stunned the boss is a passive punching bag (and invulnerable),
        // so shield mashing cannot chain-stun him.
        if (IsStunned)
        {
            moveAxis = 0f;
            runIntent = false;
            jumpIntent = false;
            return;
        }

        if (playerBody == null || playerHealth == null || playerHealth.BothDead)
        {
            moveAxis = 0f;
            runIntent = false;
            return;
        }

        strafeTimer -= dt;
        hopTimer -= dt;
        if (aiDashTimer > 0f) aiDashTimer -= dt;
        if (strafeTimer <= 0f)
        {
            strafeDirection = -strafeDirection;
            strafeTimer = Random.Range(strafeFlipMin, strafeFlipMax);
        }

        thinkTimer -= dt;
        if (!attacking && thinkTimer <= 0f)
        {
            Think();
            thinkTimer = Mathf.Max(0.04f, thinkInterval * Random.Range(0.82f, 1.18f));
        }
    }

    // --------------------------------------------------------------- setup ---

    public void SpawnAt(Vector3 position)
    {
        if (body == null) return;

        StopAttackRoutine();
        CancelHammerMotion();
        if (rb == null) return;
        rb.isKinematic = false;
        body.Teleport(position);
        body.FacingDirection = 1f;
        body.ApplyFacing();
        stunAnimActive = false;
        if (anim != null) anim.ResetForRespawn();
    }

    public void BeginCombat()
    {
        StopAttackRoutine();
        CancelHammerMotion();
        ResolvePlayer();
        fightActive = true;
        attacking = false;
        escaping = false;
        moveAxis = 0f;
        jumpIntent = false;
        cooldownLeft = 0.8f;
        thinkTimer = 0.1f;
        stunnedUntil = 0f;
        strafeDirection = Random.value < 0.5f ? -1f : 1f;
        strafeTimer = Random.Range(strafeFlipMin, strafeFlipMax);
        hopTimer = Random.Range(hopIntervalMin, hopIntervalMax);
        aiDashTimer = Random.Range(dashIntervalMin, dashIntervalMax);
        stunAnimActive = false;
        countedParries.Clear();
        lastMeleeParryFrame = -1;
        if (anim != null) anim.ResetForRespawn();
        if (body != null) body.Body.isKinematic = false;
    }

    public void StopCombat()
    {
        StopAttackRoutine();
        if (shieldFlashRoutine != null)
        {
            StopCoroutine(shieldFlashRoutine);
            shieldFlashRoutine = null;
        }
        if (shieldVisual != null) shieldVisual.SetActive(false);
        CancelHammerMotion();
        countedParries.Clear();
        lastMeleeParryFrame = -1;
        fightActive = false;
        moveAxis = 0f;
        runIntent = false;
        jumpIntent = false;
        if (stunAnimActive) EndStunAnimation();
    }

    // ------------------------------------------------------------- tracking ---

    /// <summary>
    /// Called only when a reflected attack actually overlaps Mecha Love. The
    /// shield-parry event itself never damages or stuns the boss.
    /// </summary>
    public void OnReflectedProjectileHit(ParryableProjectile attack)
    {
        if (attack == null || escaping || health == null || !health.FightStarted ||
            GameplaySuspended) return;
        if (attack.ParriedByBoss || attack.Source != transform) return;

        // His stun grants invulnerability, so a parry that lands during it must
        // not advance the fixed pink/blue/pink damage sequence. Check before
        // marking the contact as counted; the hit is still consumed by the
        // projectile, but it must not poison later contact bookkeeping.
        if (health.IsInvulnerable) return;
        if (!countedParries.Add(attack)) return;
        OnPlayerParried(attack);
    }

    /// <summary>Catches a thrown player weapon and returns it to its thrower.</summary>
    public bool TryParryProjectile(ParryableProjectile attack)
    {
        if (!CanParry() || attack == null || attack.IsParried || attack.Source == transform)
            return false;

        PlayBossParry(false);
        attack.ApplyBossParry(false);
        return true;
    }

    /// <summary>
    /// Parries a melee blow without routing it into BossHealth. The counter is
    /// always exactly one player HP, never the weapon/parry damage multiplier.
    /// </summary>
    public bool TryParryMelee()
    {
        if (!CanParry()) return false;

        // Several colliders can belong to one sword/hammer swing. One parry and
        // one counter per frame, while every collider is still consumed.
        if (lastMeleeParryFrame == Time.frameCount) return true;
        lastMeleeParryFrame = Time.frameCount;
        PlayBossParry(false);

        ResolvePlayer();
        if (playerHealth != null)
        {
            DeathLog.SetPendingCause(DeathLog.MechaLove);
            playerHealth.TakeDamage(1, Position);
        }
        return true;
    }

    private bool CanParry()
    {
        return fightActive && !escaping && !IsStunned && !AiSuspended &&
               health != null && health.FightStarted && !health.Defeated;
    }

    private void PlayBossParry(bool perfect)
    {
        // A parry takes ownership of the boss animation and cancels the attack
        // that was in progress instead of letting both routines write the rig.
        StopAttackRoutine();
        CancelHammerMotion();
        moveAxis = 0f;
        runIntent = false;
        jumpIntent = false;

        string parryState = perfect ? "ShieldPerfectParry" : "ShieldParry";
        float recovery = anim != null ? anim.AnimationLength(parryState) : 0.35f;
        recovery = Mathf.Max(0.35f, recovery);
        cooldownLeft = Mathf.Max(cooldownLeft, recovery);
        if (body != null) body.StopForAttack(recovery);

        ResolvePlayer();
        if (playerBody != null)
            FaceDirection(Mathf.Sign(playerBody.Position.x - Position.x));
        if (anim != null)
        {
            // These are the same authored states used by PlayerShield. Keep the
            // direct state alive for the whole clip instead of cutting it after
            // the damage window.
            anim.PlayStateNow(parryState);
            anim.LockAnimationFor(recovery);
        }
    }

    private void OnPlayerParried(ParryableProjectile attack)
    {
        if (health == null || health.IsInvulnerable || GameplaySuspended) return;

        // The reflected strike is the only thing that can hurt the boss.
        Vector3 point = Position + Vector3.up * 1.35f;
        GameplayFx.SpawnRing(point, ParryableProjectile.BlueStarColor, 0.3f, 3f, 0.38f);
        GameplayFx.SpawnSpark(point, Color.white, 1.1f);
        GameplayFx.Play("ShieldParryNormal", 0.9f);

        int parriesBefore = health.ParriesTaken;
        health.RegisterPlayerParry();
        // RegisterPlayerParry is the authoritative damage entry. If it rejected
        // the hit (for example because the fight state changed), do not stun the
        // boss as though a successful counter had landed.
        if (health.ParriesTaken == parriesBefore) return;

        // Entering the final HP starts the escape cutscene; do not stun him then.
        if (health.Defeated || escaping) return;

        health.BeginStun(parryStunDuration);
        BeginStun();
    }

    /// <summary>Knockback + three-second stagger after a successful player parry.</summary>
    private void BeginStun()
    {
        // A reflected hit may arrive during the parry camera pullback. The
        // world clock is running then, so the counter must still stagger the
        // boss; only a real world/replay/menu freeze suppresses the stun.
        if (GameplaySuspended) return;
        ReplayManager.RecordActorAction(this, "BossStunned", "", parryStunDuration);
        stunnedUntil = Mathf.Max(stunnedUntil, Time.time + parryStunDuration);
        CancelHammerMotion();

        StopAttackRoutine();
        moveAxis = 0f;
        runIntent = false;
        jumpIntent = false;

        if (body != null)
        {
            body.dashing = false;
            body.dashTimer = 0f;
            body.StopForAttack(parryStunDuration);
        }

        float away = playerBody != null ? Mathf.Sign(Position.x - playerBody.Position.x) : 1f;
        if (Mathf.Abs(away) < 0.01f && body != null) away = -body.FacingDirection;
        if (body != null && body.Body != null && !body.Body.isKinematic)
        {
            body.Body.linearVelocity =
                new Vector3(away * stunKnockbackSpeed, stunKnockbackLift, 0f);
        }

        if (anim != null)
        {
            // MechaLoveStanned is a dedicated loop with no transitions; play it
            // directly and leave it when the stagger timer expires.
            stunAnimActive = anim.PlayStunned();
            if (!stunAnimActive) anim.PlayStateNow("ShieldParry");
        }

        GameplayFx.SpawnStar(Position + Vector3.up * 2.4f,
            new Color(1f, 0.86f, 0.3f, 1f), parryStunDuration);
        GameplayFx.SpawnRing(Position + Vector3.up * 1.25f,
            ParryableProjectile.BlueStarColor, 0.3f, 4f, 0.5f);

        if (shieldVisual != null)
        {
            if (shieldFlashRoutine != null) StopCoroutine(shieldFlashRoutine);
            shieldFlashRoutine = StartCoroutine(StunShield());
        }
    }

    private IEnumerator StunShield()
    {
        shieldVisual.SetActive(true);
        yield return new WaitForSeconds(parryStunDuration);
        if (shieldVisual != null) shieldVisual.SetActive(false);
        shieldFlashRoutine = null;
    }

    private void EndStunAnimation()
    {
        stunAnimActive = false;
        if (anim != null) anim.EndStunned();
    }

    // ------------------------------------------------------------------ AI ---

    private void Think()
    {
        if (playerBody == null) return;

        Vector3 playerPos = playerBody.Position;
        Vector3 myPos = Position;
        float dx = playerPos.x - myPos.x;
        float distance = Mathf.Abs(dx);
        float dy = playerPos.y - myPos.y;

        // After every attack the boss gives himself space instead of pressing.
        if (Time.time < retreatUntil)
        {
            moveAxis = retreatDirection;
            runIntent = false;
            jumpIntent = retreatHop;
            retreatHop = false;
            FaceDirection(Mathf.Abs(dx) > 0.05f ? Mathf.Sign(dx)
                : (body != null ? body.FacingDirection : 1f));
            return;
        }

        WeaponDefinition weapon = ChooseWeapon(distance);
        float preferred = weapon != null ? PreferredRange(weapon) : 5f;
        float engage = weapon != null ? EngageRange(weapon) : 5f;

        bool canDash = body != null && body.dashCooldownTimer <= 0f &&
                       body.attackMoveLock <= 0f && !body.dashing;

        // Smart dodge: if the player is swinging close by, or a live player shot
        // is about to reach the boss, sidestep/jump out of its path.
        bool incomingThreat = ThreatNearby();
        if ((incomingThreat || (playerAnim != null && playerAnim.IsAttackLocked && distance < 5f)) &&
            canDash && Random.value < dodgeChance)
        {
            StartDash(-Mathf.Sign(dx));
            if (body != null && body.groundedNow) jumpIntent = true;
            return;
        }

        // A raised shield only covers the player's front. Dash through it and
        // attack from the other side instead of wasting hits on the guard.
        if (PlayerShield.IsShieldHeld && distance < 6.5f && Mathf.Abs(dy) < 2.5f &&
            canDash && Random.value < 0.65f)
        {
            StartDash(Mathf.Sign(dx) != 0f ? Mathf.Sign(dx) : 1f);
            moveAxis = Mathf.Sign(dx);
            return;
        }

        // Attack when a weapon is ready and the player is in its useful range.
        // Hammer can leap to a player well above or below the arena floor.
        float verticalReach = weapon != null && weapon.kind == WeaponKind.Hammer ? 12f : 4f;
        if (cooldownLeft <= 0f && !attacking && distance <= engage && Mathf.Abs(dy) <= verticalReach &&
            !PlayerShield.IsParrying)
        {
            StartAttack(weapon);
            return;
        }

        // Occasional repositioning dash: strafe-dash most of the time, sometimes
        // close the gap. This keeps him visibly mobile between attacks.
        if (aiDashTimer <= 0f && canDash)
        {
            aiDashTimer = Random.Range(dashIntervalMin, dashIntervalMax);
            float dashDir = Random.value < 0.7f
                ? strafeDirection
                : (Mathf.Abs(dx) > 0.01f ? Mathf.Sign(dx) : 1f);
            StartDash(dashDir);
            moveAxis = dashDir;
            runIntent = true;
            return;
        }

        // Orbit the player instead of walking straight at them: alternate sides
        // of the arena and keep a weapon-friendly distance.
        float half = arena != null ? arena.ArenaHalfWidth : 20f;
        Vector3 center = arena != null ? arena.ArenaCenter : Position;
        float spacing = Mathf.Min(orbitSpacing, Mathf.Max(2.2f, engage - 0.6f));
        float desiredX = playerPos.x + strafeDirection * spacing;
        desiredX = Mathf.Clamp(desiredX, center.x - half + 1.6f, center.x + half - 1.6f);

        float axis = 0f;
        if (Mathf.Abs(desiredX - myPos.x) > 0.45f)
            axis = Mathf.Sign(desiredX - myPos.x);
        if (distance < 2.1f) axis = -Mathf.Sign(dx);
        if (axis == 0f) axis = strafeDirection;

        // Grounded hops keep him hard to pin down. There is deliberately no
        // mid-air jump: a second jump in the air read as a bug, not a leap.
        jumpIntent = false;
        float hopAxis = axis;
        if (body != null && body.groundedNow && hopTimer <= 0f && !attacking)
        {
            jumpIntent = true;
            hopTimer = Random.Range(hopIntervalMin, hopIntervalMax);
            if (Random.value < 0.6f) hopAxis = Mathf.Sign(dx);
            strafeDirection = Random.value < 0.5f ? -1f : 1f;
        }
        if (dy > 2.2f && body != null && body.groundedNow) jumpIntent = true;

        // Long approach: use the boss's speed advantage.
        if (distance > 9f && canDash && Random.value < 0.35f)
            StartDash(Mathf.Sign(dx));

        moveAxis = hopAxis;
        runIntent = distance > 5.5f || Mathf.Abs(hopAxis) > 0.01f;

        FaceDirection(Mathf.Abs(dx) > 0.05f ? Mathf.Sign(dx)
            : (body != null ? body.FacingDirection : 1f));
    }

    private bool ThreatNearby()
    {
        return WeaponProjectile.AnyThreatNear(Position, 5f, transform);
    }

    private WeaponDefinition ChooseWeapon(float distance)
    {
        WeaponDefinition best = null;
        float bestScore = float.MaxValue;
        float vertical = playerBody != null ? playerBody.Position.y - Position.y : 0f;

        if (inventory == null) inventory = FindAnyObjectByType<PlayerInventory>();
        if (inventory != null)
        {
            for (int i = 0; i < 3; i++)
            {
                WeaponDefinition candidate = inventory.QuickSlotWeapon(i);
                if (candidate == null) continue;

                float score = Mathf.Abs(distance - PreferredRange(candidate)) + Random.value * 0.35f;
                switch (candidate.kind)
                {
                    case WeaponKind.Hammer:
                        // A hammer is a close/vertical commitment, not a long-range
                        // answer. The attack routine itself jumps above the player.
                        if (distance > 7f) score += 5f;
                        if (vertical > 1f) score -= 1.5f;
                        if (vertical < -3f) score += 0.75f;
                        break;
                    case WeaponKind.Knife:
                        // Knives are reliable only at their intended close range.
                        score += Mathf.Max(0f, distance - 5f) * 1.5f;
                        if (Mathf.Abs(vertical) > 3f) score += 2f;
                        break;
                    case WeaponKind.Scythe:
                        // Keep the returning blade at mid range instead of using it
                        // in the player's face.
                        score += Mathf.Max(0f, 5f - distance) * 1.5f;
                        break;
                    case WeaponKind.Sword:
                        score += Mathf.Max(0f, distance - 4f) * 1.5f;
                        break;
                }

                if (score < bestScore)
                {
                    bestScore = score;
                    best = candidate;
                }
            }
        }

        if (best == null && fallbackWeapon != null) best = fallbackWeapon;
        return best;
    }

    private static float PreferredRange(WeaponDefinition weapon)
    {
        switch (weapon.kind)
        {
            case WeaponKind.Sword: return 2.7f;
            case WeaponKind.Knife: return 3.8f;
            case WeaponKind.Hammer: return 3.4f;
            case WeaponKind.Frisbee: return 9.5f;
            case WeaponKind.Scythe: return 8f;
            case WeaponKind.Acid: return 9f;
            default: return 5f;
        }
    }

    private static float EngageRange(WeaponDefinition weapon)
    {
        switch (weapon.kind)
        {
            case WeaponKind.Sword: return 4.4f;
            case WeaponKind.Knife: return 7f;
            case WeaponKind.Hammer: return 4.8f;
            case WeaponKind.Frisbee: return 16f;
            case WeaponKind.Scythe: return 13f;
            case WeaponKind.Acid: return 12f;
            default: return 5f;
        }
    }

    // -------------------------------------------------------------- attacks ---

    public bool ApplyReplayAction(ReplayEvent replayEvent)
    {
        if (replayEvent == null) return false;
        switch (replayEvent.action)
        {
            case "BossAttackStarted":
                WeaponDefinition weapon = FindReplayWeapon(replayEvent.detail);
                if (weapon != null)
                {
                    StopAttackRoutine();
                    StartAttack(weapon);
                }
                return true;
            case "BossDash":
                StartDash(replayEvent.detail == "Right" ? 1f : -1f, true);
                return true;
            case "BossStunned":
                BeginStun();
                return true;
            default:
                return false;
        }
    }

    private WeaponDefinition FindReplayWeapon(string kindName)
    {
        if (!System.Enum.TryParse(kindName, out WeaponKind kind)) return null;
        if (inventory == null) inventory = FindAnyObjectByType<PlayerInventory>();
        if (inventory != null)
        {
            for (int i = 0; i < 3; i++)
            {
                WeaponDefinition candidate = inventory.QuickSlotWeapon(i);
                if (candidate != null && candidate.kind == kind) return candidate;
            }
        }
        return fallbackWeapon != null && fallbackWeapon.kind == kind ? fallbackWeapon : null;
    }

    private void StartAttack(WeaponDefinition weapon)
    {
        if (weapon == null || attacking || !fightActive || escaping || IsStunned || AiSuspended)
            return;
        StopAttackRoutine();
        ReplayManager.RecordActorAction(this, "BossAttackStarted", weapon.kind.ToString());
        attacking = true;
        moveAxis = 0f;
        runIntent = false;
        jumpIntent = false;
        cooldownLeft = Mathf.Max(0.45f, weapon.cooldown * attackCooldownScale);

        attackRoutine = StartCoroutine(AttackRoutine(weapon));
    }

    private IEnumerator AttackRoutine(WeaponDefinition weapon)
    {
        Vector3 target = PredictPlayer(predictionTime);

        // The boss is a side-view fighter, so he always turns and aims strictly
        // towards the player's current side. Aiming at the predicted point used
        // to add a vertical component (and, when the player was almost directly
        // above/below, a near-zero X), so he sometimes swung with his back to the
        // player or launched a diagonal shockwave that could not be mirrored with
        // the sword.
        Vector3 direction = CurrentAimDirection();

        switch (weapon.kind)
        {
            case WeaponKind.Sword:
                if (anim != null) anim.PlaySwordAttack(direction, 0.35f);
                body.StopForAttack(swordWindup + 0.4f);
                yield return WaitForGameplaySeconds(swordWindup);
                // The player may have crossed to the other side during the
                // windup: re-aim so the actual swing never lands back-turned.
                direction = CurrentAimDirection();
                // The swing is a real close-range hitbox, exactly like the player's
                // sword. The long-range part is the visible, parryable shockwave.
                PerformSwordSwing(direction, weapon);
                yield return WaitForGameplaySeconds(0.16f);
                break;

            case WeaponKind.Knife:
                if (anim != null) anim.PlayAttack(weapon.animatorTrigger);
                StartDash(Mathf.Sign(direction.x) == 0f ? 1f : Mathf.Sign(direction.x));
                body.StopForAttack(0.35f);
                yield return WaitForGameplaySeconds(0.2f);

                // Aim in the side-view XY plane, not just horizontally. A jumping
                // player must not make the knife sail underneath them.
                Vector3 knifeTarget = PredictPlayer(0.1f);
                Vector3 knifeOrigin = Position + Vector3.up * 0.95f;
                Vector3 knifeDirection = knifeTarget - knifeOrigin;
                knifeDirection.z = 0f;
                if (knifeDirection.sqrMagnitude < 0.001f) knifeDirection = CurrentAimDirection();
                SpawnMelee(knifeDirection, 14f, 0.85f,
                    weapon != null ? weapon.damage : 1, false, 0.08f, true);
                break;

            case WeaponKind.Hammer:
                yield return HammerAttackRoutine(weapon);
                break;

            default:
                if (anim != null) anim.PlayAttack(weapon.animatorTrigger);
                body.StopForAttack(0.28f);
                yield return WaitForGameplaySeconds(0.12f);
                direction = CurrentAimDirection();
                SpawnProjectile(weapon, direction, target);
                break;
        }

        if (!fightActive || escaping || IsStunned)
        {
            attacking = false;
            attackRoutine = null;
            yield break;
        }

        yield return WaitForGameplaySeconds(Mathf.Max(0.22f, weapon.cooldown * 0.35f));
        if (!fightActive || escaping || IsStunned)
        {
            attacking = false;
            attackRoutine = null;
            yield break;
        }
        attacking = false;
        attackRoutine = null;

        // Step back after every attack, even if the player is still close.
        BeginRetreat();
    }

    private IEnumerator HammerAttackRoutine(WeaponDefinition weapon)
    {
        if (body == null || rb == null || playerBody == null ||
            rb.isKinematic || ReplayManager.IsPlaying) yield break;

        body.StopForAttack(1.4f);
        body.dashing = false;
        if (anim != null) anim.PlayHammerStart();
        yield return WaitForGameplaySeconds(0.35f);
        // Time.timeScale is restored before the parry camera pullback ends. Wait
        // for the complete parry, not only for WorldFrozen, before jumping.
        while (AiSuspended) yield return null;
        if (!fightActive || escaping || IsStunned || playerBody == null || body == null || rb == null ||
            rb.isKinematic || ReplayManager.IsPlaying)
            yield break;

        // Use the same authored jump impulse as the player's hammer. Unlike the
        // old horizontal melee arc, this is a real independent leap: FixedUpdate
        // supplies gravity and a small air-control toward the player while the
        // hammer is airborne. Never turn a kinematic replay/cutscene body dynamic.
        hammerJumpTargetX = playerBody.Position.x;
        hammerJumpActive = true;
        float jumpVelocity = weapon != null && weapon.hammerJump
            ? weapon.hammerJumpVelocity
            : jumpForce;
        if (jumpVelocity <= 0.01f) jumpVelocity = jumpForce;
        body.Jump(jumpVelocity);
        body.groundedNow = false;

        float fallDuration = 0f;
        float timeout = 3f;
        bool falling = false;
        bool slammed = false;
        while (timeout > 0f && fightActive && !escaping && !IsStunned &&
               playerBody != null && body != null && rb != null)
        {
            // ACE can make the body kinematic and disable this script without
            // stopping its coroutine. Wait for replay/menus instead of running
            // gameplay logic against the archived pose.
            if (AiSuspended)
            {
                yield return null;
                continue;
            }
            if (rb.isKinematic) break;
            // A parry freezes gameplay time. Do not let the hammer coroutine
            // inspect or spawn its slam while that freeze is active.
            if (PlayerShield.IsParrying || PlayerShield.WorldFrozen)
            {
                yield return null;
                continue;
            }

            float dt = Time.deltaTime;
            timeout -= dt;
            hammerJumpTargetX = playerBody.Position.x;

            if (rb.linearVelocity.y < -0.1f)
            {
                if (!falling)
                {
                    falling = true;
                    if (anim != null) anim.PlayHammerFalling();
                }
                fallDuration += dt;
            }

            float height = Position.y - playerBody.Position.y;
            float horizontal = Mathf.Abs(Position.x - playerBody.Position.x);
            if (falling && height > 0.65f && height < 4f && horizontal < 3.5f &&
                !PlayerShield.IsParrying)
            {
                hammerJumpActive = false;
                PerformHammerSlam(weapon, fallDuration);
                slammed = true;
                break;
            }
            if (falling && body.groundedNow) break;
            yield return null;
        }

        hammerJumpActive = false;
        if (!GameplaySuspended && anim != null)
        {
            anim.ReleaseHammerFall();
            if (slammed) anim.PlayHammerAttack();
            else anim.EndHammerPose();
        }
    }

    private void PerformHammerSlam(WeaponDefinition weapon, float fallDuration)
    {
        if (AiSuspended) return;
        int baseDamage = weapon != null ? weapon.damage : 2;
        float damageRate = weapon != null ? weapon.slamDamagePerSecond : 10f;
        int damage = Mathf.Max(1, Mathf.RoundToInt(
            baseDamage + damageRate * Mathf.Max(0f, fallDuration)));

        // The strike starts at the airborne boss and homes only slightly toward
        // the predicted player, so it remains a downward slam rather than a
        // generic horizontal melee arc.
        SpawnMelee(Vector3.down, 14f, 0.75f, damage, true, 0.08f, true);
        GameSfx.PlayAt(Position, "HammerImpact", 0.85f, 0.8f, 35f);
    }

    // ------------------------------------------------------- sword swing ---

    /// <summary>
    /// A real sword hitbox: the same tall side-view box the player's sword uses.
    /// It only damages when the player is actually inside the swing. A parryable
    /// shockwave is launched along the same direction afterwards.
    /// </summary>
    private void PerformSwordSwing(Vector3 direction, WeaponDefinition weapon)
    {
        if (AiSuspended) return;
        direction.z = 0f;
        if (direction.sqrMagnitude < 0.0001f)
            direction = body != null ? body.FacingVector : Vector3.right;
        direction.Normalize();

        Vector3 origin = Position;
        float reach = weapon != null ? weapon.swingReach : 0.7f;
        Vector3 center = origin + direction * (0.45f + reach);
        center.y -= 1.2f;
        center.z = origin.z;

        float halfReach = Mathf.Max(0.75f, 0.6f + reach * 0.6f);
        Vector3 halfExtents = new Vector3(halfReach, 2.2f, 3f);

        int hitCount = DamageQueryFilter.OverlapSideView(center, halfExtents, ref swordOverlapBuffer);
        for (int i = 0; i < hitCount; i++)
        {
            Collider hit = swordOverlapBuffer[i];
            if (hit == null || DamageQueryFilter.IsIgnored(hit)) continue;
            if (hit.transform.IsChildOf(transform)) continue;

            PlayerHealth player = hit.GetComponentInParent<PlayerHealth>();
            if (player == null) continue;

            // A shield facing the boss absorbs the swing; a fresh press opens the
            // parry for the shockwave that follows.
            if (PlayerShield.Instance != null && PlayerShield.Instance.BlocksFrontal(origin))
                break;

            DeathLog.SetPendingCause(DeathLog.MechaLove);
            player.TakeDamage(1, origin);
            break;
        }

        GameplayFx.SpawnSpark(center, new Color(1f, 0.86f, 0.55f, 1f), 0.9f);
        SpawnSwordShockwave(center, direction, weapon);
    }

    private void SpawnSwordShockwave(Vector3 center, Vector3 direction, WeaponDefinition weapon)
    {
        if (AiSuspended || weapon == null || weapon.shockwavePrefab == null) return;

        GameObject wave = Instantiate(weapon.shockwavePrefab, center, Quaternion.identity);
        Shockwave shockwave = wave.GetComponent<Shockwave>();
        if (shockwave == null) shockwave = wave.AddComponent<Shockwave>();

        // Hostile + parryable: the player can counter it for the only damage the
        // boss takes. A short delay lets the swing read before the wave travels.
        shockwave.Initialize(gameObject, direction, 1, swordShockwaveDelay, true, ParryType.Parry);
        GameplayFx.Play("HammerSwing", 0.55f);
    }

    /// <summary>Small step back (and sometimes a hop) after an attack.</summary>
    private void BeginRetreat()
    {
        float dx = playerBody != null ? playerBody.Position.x - Position.x : 0f;
        retreatDirection = Mathf.Abs(dx) > 0.05f
            ? -Mathf.Sign(dx)
            : (body != null ? -body.FacingDirection : -1f);
        retreatHop = body != null && body.groundedNow && Random.value < 0.4f;

        // The shared sword clip locks movement for its whole length, which is
        // longer than the attack routine. Clear that lock now: otherwise the
        // step back is silently swallowed and he keeps standing in the player's
        // face for the rest of the swing.
        if (body != null) body.attackMoveLock = 0f;

        retreatUntil = Time.time + Mathf.Max(0.05f, retreatDuration);
    }

    private void SpawnMelee(Vector3 direction, float speed, float lifetime,
        int damage = 1, bool applyAmount = false, float windup = 0.28f, bool homing = false)
    {
        if (AiSuspended) return;
        direction.z = 0f;
        if (direction.sqrMagnitude < 0.0001f) direction = body != null ? body.FacingVector : Vector3.right;
        direction.Normalize();

        Vector3 spawn = Position + Vector3.up * 0.95f + direction * 1.05f;
        spawn.z = Position.z;

        GameObject go = new GameObject("BossMeleeStrike");
        go.transform.position = spawn;
        BossMeleeStrike strike = go.AddComponent<BossMeleeStrike>();
        strike.Initialize(direction, gameObject, damage, lifetime, speed, ParryType.Parry,
            PredictPlayer(0.3f), windup, applyAmount, homing, homing ? playerBody : null);

        GameplayFx.SpawnSpark(spawn, new Color(1f, 0.86f, 0.55f, 1f), 0.9f);
    }

    private void SpawnProjectile(WeaponDefinition weapon, Vector3 direction, Vector3 memorizedTarget)
    {
        if (AiSuspended || weapon == null) return;
        if (weapon.projectilePrefab == null)
        {
            SpawnMelee(direction, 13f, 0.36f);
            return;
        }

        if (weapon.kind == WeaponKind.Scythe && !WeaponProjectile.TryRegisterScythe()) return;

        Vector3 spawn = Position + Vector3.up * 1.05f + direction * 0.8f;
        spawn.z = Position.z;

        GameObject go = Instantiate(weapon.projectilePrefab, spawn,
            Quaternion.LookRotation(direction, Vector3.up));
        go.transform.localScale = Vector3.one * Mathf.Max(0.01f, weapon.projectileScale);

        Collider collider = go.GetComponent<Collider>();
        if (collider == null) collider = go.AddComponent<SphereCollider>();
        collider.isTrigger = false;

        Rigidbody projectileBody = go.GetComponent<Rigidbody>();
        if (projectileBody == null) projectileBody = go.AddComponent<Rigidbody>();
        projectileBody.useGravity = false;
        projectileBody.isKinematic = true;

        WeaponProjectile projectile = go.GetComponent<WeaponProjectile>();
        if (projectile == null) projectile = go.AddComponent<WeaponProjectile>();

        float speed = weapon.projectileSpeed;
        if (weapon.kind == WeaponKind.Acid)
            speed = weapon.maxThrowSpeed > 0.1f ? weapon.maxThrowSpeed : Mathf.Max(8f, speed);
        if (speed <= 0.1f) speed = 10f;

        projectile.Initialize(direction * speed, gameObject, weapon, ParryType.Parry,
            memorizedTarget, weapon.kind == WeaponKind.Scythe);

        GameplayFx.Play("ThrowWhoosh", 0.55f);
        GameplayFx.SpawnSpark(spawn, new Color(0.8f, 0.9f, 1f, 1f), 0.7f);
    }

    // ------------------------------------------------------------- movement ---

    private void FixedUpdate()
    {
        // Replay and cutscene kinematic bodies are owned by their owners; the
        // normal AI must not write velocity or ground motion into them.
        if (body == null || rb == null || escaping || AiSuspended || rb.isKinematic) return;

        float dt = Time.fixedDeltaTime;

        bool grounded = body.IsGrounded(groundCheckDistance, groundMask);
        body.groundedNow = grounded;
        coyoteCounter = grounded ? coyoteTime : coyoteCounter - dt;
        body.ApplyGroundMotion();

        if (body.attackMoveLock > 0f) body.attackMoveLock -= dt;
        if (body.attackFacingLock > 0f) body.attackFacingLock -= dt;
        if (body.dashCooldownTimer > 0f) body.dashCooldownTimer -= dt;

        // Stunned: keep the knockback/gravity, bleed off horizontal speed, and
        // ignore all movement input so he cannot shrug the stagger off instantly.
        if (IsStunned)
        {
            body.dashing = false;
            float stunVx = Mathf.MoveTowards(rb.linearVelocity.x, 0f, 16f * dt);
            float stunVy = rb.linearVelocity.y + Physics.gravity.y * dt;
            if (!rb.isKinematic) rb.linearVelocity = new Vector3(stunVx, stunVy, 0f);
            WallSlide.Resolve(rb, body.ActiveCollider, new Vector3(stunVx, 0f, 0f),
                Mathf.Abs(stunVx), dt, true);
            body.jumpQueued = false;
            body.dashQueued = false;
            jumpIntent = false;
            return;
        }

        float vy = rb.linearVelocity.y;
        float vx = 0f;
        bool hammerJump = hammerJumpActive && !rb.isKinematic;

        if (hammerJump)
        {
            // Air-control is deliberately limited: the hammer still comes from
            // a real jump, but the boss cannot drift away from its target.
            float dx = hammerJumpTargetX - Position.x;
            vx = Mathf.Clamp(dx * 4f, -runSpeed, runSpeed);
            if (Mathf.Abs(dx) < 0.15f) vx = 0f;
            jumpIntent = false;
            if (Mathf.Abs(dx) > 0.05f) FaceDirection(Mathf.Sign(dx));
        }
        else if (body.dashing)
        {
            vx = body.FacingDirection * dashSpeed;
            vy = 0f;
            body.dashTimer -= dt;
            if (body.dashTimer <= 0f) body.dashing = false;
        }
        else
        {
            if (!attacking && body.attackMoveLock <= 0f)
            {
                float speed = runIntent ? runSpeed : walkSpeed;
                vx = moveAxis * speed;
            }

            if (jumpIntent && coyoteCounter > 0f)
            {
                vy = jumpForce;
                coyoteCounter = 0f;
            }
        }
        jumpIntent = false;

        if (!body.dashing)
        {
            float gravityScale = 1f;
            if (vy < 0f) gravityScale = fallMultiplier;
            else if (vy > 0f) gravityScale = riseGravityScale;
            vy += Physics.gravity.y * gravityScale * dt;
        }

        if (!rb.isKinematic) rb.linearVelocity = new Vector3(vx, vy, 0f);

        // He is a mob too: never let a dash or a charge wedge him into the
        // arena geometry. The step is projected so he slides along the wall.
        WallSlide.Resolve(rb, body.ActiveCollider, new Vector3(vx, 0f, 0f),
            Mathf.Abs(vx), dt, true);

        if (Mathf.Abs(moveAxis) > 0.01f && body.attackMoveLock <= 0f && body.attackFacingLock <= 0f)
            body.FaceTowards(new Vector3(moveAxis, 0f, 0f));

        body.jumpQueued = false;
        body.dashQueued = false;
    }

    private void StartDash(float direction, bool replayForce = false)
    {
        if (body == null || AiSuspended || (body.dashing && !replayForce)) return;
        if (!replayForce && (body.dashCooldownTimer > 0f || body.attackMoveLock > 0f)) return;

        ReplayManager.RecordActorAction(this, "BossDash",
            direction >= 0f ? "Right" : "Left", dashDuration);
        body.FaceTowards(new Vector3(direction == 0f ? 1f : direction, 0f, 0f));
        body.dashing = true;
        body.dashTimer = dashDuration;
        body.dashCooldownTimer = dashCooldown;
        GameSfx.PlayAt(Position, "Dash", 0.45f, 0.9f, 22f);
    }

    private void FaceDirection(float direction)
    {
        if (body == null || Mathf.Abs(direction) < 0.01f) return;
        body.FaceTowards(new Vector3(direction, 0f, 0f));
    }

    /// <summary>
    /// Horizontal side-view aim at wherever the player currently is. Attacks use
    /// this so the boss always faces the player and every shockwave/swing travels
    /// flat along the ground plane instead of diagonally towards a predicted
    /// point.
    /// </summary>
    private Vector3 CurrentAimDirection()
    {
        float playerX = playerBody != null ? playerBody.Position.x : Position.x;
        float side = playerX - Position.x;
        if (Mathf.Abs(side) < 0.05f)
            side = body != null ? body.FacingDirection : 1f;

        float dirX = side >= 0f ? 1f : -1f;
        FaceDirection(dirX);
        return new Vector3(dirX, 0f, 0f);
    }

    private Vector3 PredictPlayer(float time)
    {
        if (playerBody == null) return Position + (body != null ? body.FacingVector : Vector3.right) * 5f;
        Vector3 predicted = playerBody.Position + playerBody.Velocity * Mathf.Max(0f, time);
        predicted.y += 0.8f;
        predicted.z = playerBody.Position.z;
        return predicted;
    }

    // --------------------------------------------------------------- parry ---

    /// <summary>
    /// Feedback for a weapon hit that removes a mech point. It deliberately does
    /// NOT touch the animator: the old parry-deflect version raised the
    /// ShieldParry trigger, and the AnyState -> ShieldParry transition cut the
    /// authored MechaLoveStanned loop short, so a hit during the stagger made the
    /// stun animation pop back to idle.
    /// </summary>
    public void PlayWeaponHit(Vector3 hitDirection)
    {
        if (escaping || GameplaySuspended) return;

        Vector3 point = Position + Vector3.up * 1.2f;
        if (hitDirection.sqrMagnitude > 0.001f) point += hitDirection.normalized * 0.35f;

        GameplayFx.SpawnHit(point, 1.15f);
        GameplayFx.SpawnSpark(point, new Color(0.72f, 0.9f, 1f, 1f), 0.65f);
        GameplayFx.Play("HitBurst", 0.55f);
    }

    private GameObject FindShieldVisual()
    {
        Transform[] all = GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] == null || all[i].name != "Shield") continue;
            if (all[i].parent != null && all[i].parent.name == "WeaponMount")
                return all[i].gameObject;
        }
        return null;
    }

    // -------------------------------------------------------------- escape ---

    /// <summary>
    /// Cutscene charge used by the arena intro: run kinematically along the floor
    /// towards a point and stop there. The normal AI is frozen for the whole run
    /// (it reuses the <see cref="escaping"/> gate) so he cannot attack or be
    /// attacked while the dialogue plays.
    /// </summary>
    private IEnumerator CutsceneFrame()
    {
        // A disabled behaviour keeps its coroutines alive. Check on both sides
        // of the yield so ACE, pause, photo mode and a parry cannot be
        // overwritten by another cutscene transform/Animator write.
        while (AiSuspended) yield return null;
        yield return null;
        while (AiSuspended) yield return null;
    }

    private IEnumerator WaitForGameplaySeconds(float seconds)
    {
        float remaining = Mathf.Max(0f, seconds);
        while (remaining > 0f)
        {
            if (AiSuspended)
            {
                yield return null;
                continue;
            }
            remaining -= Time.deltaTime;
            yield return null;
        }
    }

    public IEnumerator IntroChargeTo(Vector3 destination, float speed)
    {
        while (AiSuspended) yield return null;
        if (body == null) yield break;

        CancelHammerMotion();
        escaping = true;
        fightActive = false;
        attacking = false;
        moveAxis = 0f;
        runIntent = false;
        jumpIntent = false;
        stunAnimActive = false;

        StopAttackRoutine();

        if (rb == null) yield break;
        rb.isKinematic = true;
        body.groundedNow = true;

        destination.z = Position.z;
        speed = Mathf.Max(2f, speed);
        bool runStarted = false;

        while ((Position - destination).sqrMagnitude > 0.04f)
        {
            if (AiSuspended)
            {
                yield return CutsceneFrame();
                continue;
            }
            Vector3 dir = destination - Position;
            dir.z = 0f;
            Vector3 step = Vector3.MoveTowards(Position, destination, speed * Time.deltaTime);
            MoveEscape(step);
            if (Mathf.Abs(dir.x) > 0.01f) FaceDirection(dir.x);

            body.groundedNow = true;
            if (!runStarted && anim != null)
            {
                anim.PlayStateNow("Run");
                runStarted = true;
            }
            if (anim != null) anim.SetCutsceneLocomotion(speed, true, 0f);
            yield return CutsceneFrame();
        }

        while (AiSuspended) yield return null;
        MoveEscape(destination);
        if (anim != null) anim.SetCutsceneLocomotion(0f, true, 0f);
    }

    /// <summary>Starts the post-fight cutscene: run the route and leap into the pit.</summary>
    public void BeginEscape(Vector3[] waypoints, Vector3 pitPoint, float speed)
    {
        if (escaping) return;

        CancelHammerMotion();
        escaping = true;
        fightActive = false;
        attacking = false;
        moveAxis = 0f;
        runIntent = false;
        jumpIntent = false;
        stunAnimActive = false;

        StopAttackRoutine();
        if (shieldFlashRoutine != null) StopCoroutine(shieldFlashRoutine);
        shieldFlashRoutine = null;
        if (shieldVisual != null) shieldVisual.SetActive(false);

        countedParries.Clear();

        if (escapeRoutine != null) StopCoroutine(escapeRoutine);
        escapeRoutine = StartCoroutine(EscapeRoutine(waypoints, pitPoint, Mathf.Max(2f, speed)));
    }

    private IEnumerator EscapeRoutine(Vector3[] waypoints, Vector3 pitPoint, float speed)
    {
        while (AiSuspended) yield return null;
        if (body == null || rb == null)
        {
            escapeRoutine = null;
            yield break;
        }
        rb.isKinematic = true;
        body.groundedNow = true;

        if (waypoints != null)
        {
            for (int i = 0; i < waypoints.Length; i++)
            {
                Vector3 point = waypoints[i];
                point.z = Position.z;

                // Explicitly enter the authored run state so the cutscene shows
                // real locomotion instead of a sliding idle pose.
                bool runStarted = false;

                while ((Position - point).sqrMagnitude > 0.02f)
                {
                    if (AiSuspended)
                    {
                        yield return CutsceneFrame();
                        continue;
                    }
                    Vector3 dir = point - Position;
                    dir.z = 0f;
                    Vector3 step = Vector3.MoveTowards(Position, point, speed * Time.deltaTime);
                    MoveEscape(step);
                    FaceDirection(dir.x);

                    body.groundedNow = true;
                    if (!runStarted && anim != null)
                    {
                        anim.PlayStateNow("Run");
                        runStarted = true;
                    }
                    if (anim != null) anim.SetCutsceneLocomotion(speed, true, 0f);
                    yield return CutsceneFrame();
                }
                while (AiSuspended) yield return null;
                MoveEscape(point);
            }
        }

        while (AiSuspended) yield return null;
        // Final leap into the pit marker. Explicit Jump -> Fall states make the
        // cutscene read as a real leap even though the body is kinematic.
        Vector3 start = Position;
        Vector3 target = new Vector3(pitPoint.x, pitPoint.y, start.z);
        float duration = Mathf.Clamp(Vector3.Distance(start, target) / Mathf.Max(4f, speed * 0.8f), 0.5f, 1.4f);
        float elapsed = 0f;
        bool fallStarted = false;

        if (anim != null)
        {
            anim.PlayStateNow("Jump");
            // Tell the animator he is airborne before its next update, otherwise
            // the stale Grounded=true from the run phase cuts the jump instantly.
            anim.SetCutsceneLocomotion(speed, false, 5f);
        }

        while (elapsed < duration)
        {
            if (AiSuspended)
            {
                yield return CutsceneFrame();
                continue;
            }
            elapsed += Time.deltaTime;
            float k = Mathf.Clamp01(elapsed / duration);
            Vector3 pos = Vector3.Lerp(start, target, k);
            pos.y += Mathf.Sin(k * Mathf.PI) * 4f;
            Vector3 delta = pos - Position;
            MoveEscape(pos);

            body.groundedNow = false;
            float leapVy = delta.y / Mathf.Max(0.001f, Time.deltaTime);
            // The pit is far below, so the real path dives almost immediately.
            // Keep the animator in the rising Jump pose for the first half of the
            // leap, then hand it to Fall, so the cutscene reads as jump + plunge.
            float animVy = k < 0.55f ? 5f : Mathf.Min(-1f, leapVy);

            if (anim != null)
                anim.SetCutsceneLocomotion(Mathf.Abs(delta.x) / Mathf.Max(0.001f, Time.deltaTime), false, animVy);

            if (!fallStarted && k >= 0.55f && anim != null)
            {
                anim.PlayStateNow("Fall");
                fallStarted = true;
            }
            yield return CutsceneFrame();
        }

        while (AiSuspended) yield return null;
        MoveEscape(target);
        yield return WaitForGameplaySeconds(0.35f);

        // Complete the hand-off only after every suspension owner has released
        // the world; otherwise the arena can restore input/camera underneath
        // ACE or a paused cutscene.
        while (AiSuspended) yield return null;
        if (arena != null) arena.OnBossEscaped();
        yield return WaitForGameplaySeconds(0.15f);
        escapeRoutine = null;
        gameObject.SetActive(false);
    }

    private void CancelHammerMotion()
    {
        bool wasActive = hammerJumpActive;
        hammerJumpActive = false;
        // ACE owns the archived Animator and kinematic body during replay.
        if (anim != null && !GameplaySuspended) anim.CancelHammerFall();
        if (!wasActive) return;
        if (rb != null && !rb.isKinematic && !GameplaySuspended)
            rb.linearVelocity = Vector3.zero;
        if (body != null && !GameplaySuspended) body.ResetGroundSupport();
    }

    private void MoveEscape(Vector3 position)
    {
        position.z = Position.z;
        transform.position = position;
        rb.position = position;
    }

    // --------------------------------------------------------------- player ---

    private void ResolvePlayer()
    {
        if (merge == null) merge = MergeController.Instance;

        if (merge != null)
        {
            if (merge.IsMerged)
            {
                playerBody = merge.Love;
            }
            else
            {
                CharacterBody blu = merge.Blu;
                CharacterBody rose = merge.Rose;
                bool bluAlive = blu != null && blu.gameObject.activeInHierarchy;
                bool roseAlive = rose != null && rose.gameObject.activeInHierarchy;

                if (bluAlive && roseAlive)
                {
                    float bluDistance = Mathf.Abs(blu.Position.x - Position.x);
                    float roseDistance = Mathf.Abs(rose.Position.x - Position.x);
                    playerBody = bluDistance <= roseDistance ? blu : rose;
                }
                else if (bluAlive) playerBody = blu;
                else if (roseAlive) playerBody = rose;
                else playerBody = null;
            }
        }

        if (playerHealth == null) playerHealth = PlayerHealth.Instance;
        if (playerHealth == null) playerHealth = FindAnyObjectByType<PlayerHealth>();
        if (playerBody == null && playerHealth != null && merge != null)
            playerBody = merge.Love;

        if (playerBody != null)
            playerAnim = playerBody.GetComponent<PlayerAnimator>();
    }
}
