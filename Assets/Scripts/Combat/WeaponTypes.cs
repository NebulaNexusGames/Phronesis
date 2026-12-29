using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Runtime link between a weapon definition and its instance.
/// All six weapons share this behaviour; definition data controls the mode.
/// It never shows or moves the held model: AnimationClips own those visuals.
/// </summary>
[DisallowMultipleComponent]
public class WeaponBehaviour : MonoBehaviour
{
    [Header("Runtime (set by PlayerCombat)")]
    [SerializeField] private WeaponDefinition definition;
    [SerializeField] private PlayerCombat owner;
    [SerializeField] private CharacterBody body;
    [SerializeField] private Camera viewCamera;
    [SerializeField] private PlayerAnimator playerAnimator;

    private Vector3 aimDirection = Vector3.right;
    private Vector3 cameraForward = Vector3.forward;
    private float holdTime;
    private float cooldownLeft;
    private bool charging;

    // Thrown flight models are released when the attack clip hides the held model,
    // so both versions are never on screen at the same time.
    private bool pendingThrow;
    private float pendingThrowTimer;
    private Vector3 pendingThrowDirection;
    private Transform pendingHeldModel;
    private bool pendingHeldSeen;

    private bool knifeDashActive;
    private float knifeDashAge;
    private readonly HashSet<GameObject> knifeTargets = new HashSet<GameObject>();
    private readonly HashSet<GameObject> swordTargets = new HashSet<GameObject>();
    private readonly HashSet<GameObject> hammerTargets = new HashSet<GameObject>();
    private readonly List<MonoBehaviour> behaviours = new List<MonoBehaviour>(16);
    private readonly List<Renderer> hammerRenderers = new List<Renderer>(8);
    private readonly List<Transform> mountSearch = new List<Transform>(16);
    private Collider[] swordOverlapBuffer = new Collider[32];
    private Collider[] knifeOverlapBuffer = new Collider[32];
    private Collider[] hammerOverlapBuffer = new Collider[32];
    private TrailEmitter knifeTrail;

    private enum HammerStage { None, Start, Falling, Attack }

    private bool hammerSlamActive;
    private bool bossParriedThisSwing;
    private float hammerCharge;
    private float hammerStageTimer;
    private HammerStage hammerStage;

    public WeaponDefinition Definition => definition;
    public bool ChargeOnHold => definition != null && definition.kind == WeaponKind.Acid;

    public void Initialize(WeaponDefinition def, PlayerCombat combatOwner, CharacterBody characterBody,
        Camera cam, PlayerAnimator animator)
    {
        definition = def;
        owner = combatOwner;
        body = characterBody;
        viewCamera = cam;
        playerAnimator = animator;
        OnUnequip();
    }

    /// <summary>Called by PlayerCombat because the hidden model host has no Update.</summary>
    public void Tick(float deltaTime)
    {
        if (cooldownLeft > 0f) cooldownLeft -= deltaTime;

        if (pendingThrow)
        {
            pendingThrowTimer -= deltaTime;
            if (HeldModelReleased() || pendingThrowTimer <= 0f)
            {
                pendingThrow = false;
                pendingHeldModel = null;
                ThrowProjectile(pendingThrowDirection);
            }
        }

        if (knifeDashActive) TickKnifeDash(deltaTime);
        if (hammerSlamActive) TickHammerSlam(deltaTime);
    }

    public void SetAim(Vector3 aim, Vector3 cameraFwd)
    {
        aimDirection = aim.sqrMagnitude > 0.0001f ? aim.normalized : FacingVector;
        cameraForward = cameraFwd;
    }

    public void OnEquip()
    {
        // No visual work here. AnimationClips show and place the mounted model.
    }

    public void OnUnequip()
    {
        charging = false;
        holdTime = 0f;
        cooldownLeft = 0f;
        pendingThrow = false;
        pendingThrowTimer = 0f;
        pendingHeldModel = null;
        pendingHeldSeen = false;
        knifeDashActive = false;
        knifeDashAge = 0f;
        knifeTargets.Clear();
        swordTargets.Clear();
        hammerTargets.Clear();
        StopKnifeTrail();
        hammerSlamActive = false;
        hammerCharge = 0f;
        hammerStage = HammerStage.None;
        hammerStageTimer = 0f;
        bossParriedThisSwing = false;
        if (playerAnimator != null) playerAnimator.CancelHammerFall();
    }

    /// <summary>Drops an unfinished charge when dialogue or the inventory takes input.</summary>
    public void CancelCharge()
    {
        charging = false;
        holdTime = 0f;
        if (definition != null && definition.kind == WeaponKind.Hammer)
            CancelHammerSlam();
    }

    private void OnEnable()
    {
        ResetTransientActions(false);
    }

    private void OnDisable()
    {
        // Hiding the merged body (split/death) or disabling the controller must
        // not keep a hammer chain or thrown-weapon timer alive to resume later.
        ResetTransientActions(true);
    }

    private void ResetTransientActions(bool endHammerPose)
    {
        charging = false;
        holdTime = 0f;
        pendingThrow = false;
        pendingThrowTimer = 0f;
        pendingHeldModel = null;
        pendingHeldSeen = false;
        knifeDashActive = false;
        knifeDashAge = 0f;
        knifeTargets.Clear();
        swordTargets.Clear();
        hammerTargets.Clear();
        if (endHammerPose) StopKnifeTrail();

        bool hadHammer = hammerSlamActive || hammerStage != HammerStage.None ||
                         hammerStageTimer > 0f;
        hammerSlamActive = false;
        hammerCharge = 0f;
        hammerStage = HammerStage.None;
        hammerStageTimer = 0f;
        bossParriedThisSwing = false;
        if (hadHammer && endHammerPose && playerAnimator != null)
            playerAnimator.EndHammerPose();
    }

    private void CancelHammerSlam()
    {
        if (!hammerSlamActive && hammerStage == HammerStage.None &&
            hammerStageTimer <= 0f)
            return;
        hammerSlamActive = false;
        hammerCharge = 0f;
        hammerStage = HammerStage.None;
        hammerStageTimer = 0f;
        if (playerAnimator != null) playerAnimator.CancelHammerFall();
    }

    /// <summary>
    /// Raising the shield interrupts every weapon action. Cooldown is kept so
    /// lowering the shield does not instantly refund an attack that was used.
    /// </summary>
    public void CancelForShield()
    {
        CancelCharge();
        pendingThrow = false;
        pendingThrowTimer = 0f;
        pendingThrowDirection = Vector3.zero;
        pendingHeldModel = null;
        pendingHeldSeen = false;
        knifeDashActive = false;
        knifeDashAge = 0f;
        knifeTargets.Clear();
        swordTargets.Clear();
        hammerTargets.Clear();
        StopKnifeTrail();
        hammerSlamActive = false;
        hammerCharge = 0f;
        hammerStage = HammerStage.None;
        hammerStageTimer = 0f;
        if (playerAnimator != null) playerAnimator.CancelHammerFall();
    }

    /// <summary>Returns true when an attack actually started.</summary>
    public bool OnPress()
    {
        if (definition == null || cooldownLeft > 0f) return false;

        if (definition.kind == WeaponKind.Acid)
        {
            charging = true;
            holdTime = 0f;
            return false;
        }

        if (IsBusy()) return false;

        PerformAttack();
        cooldownLeft = AttackCooldown();
        holdTime = 0f;
        return true;
    }

    /// <summary>Hold repeats melee/thrown attacks; acid only accumulates charge.</summary>
    public void OnHold(float deltaTime)
    {
        if (definition == null) return;
        holdTime += deltaTime;

        if (definition.kind == WeaponKind.Acid)
        {
            if (charging && definition.maxHoldTime > 0f)
                holdTime = Mathf.Min(holdTime, definition.maxHoldTime);
            return;
        }

        // A sword swing is always a deliberate fresh press. Even if the weapon
        // table changes, holding LMB must never turn it into an attack loop.
        if (definition.kind == WeaponKind.Sword) return;

        if (AutoRepeatOnHold(definition.kind) && cooldownLeft <= 0f && !IsBusy())
        {
            PerformAttack();
            cooldownLeft = AttackCooldown();
        }
    }

    /// <summary>Returns true when the held acid bottle was thrown.</summary>
    public bool OnRelease()
    {
        if (definition == null || !charging) return false;
        charging = false;
        GameplayFx.Play("AcidThrow", 0.6f);
        ThrowProjectile();
        if (playerAnimator != null) playerAnimator.PlayAttack(definition.animatorTrigger);
        holdTime = 0f;
        cooldownLeft = definition.cooldown;
        return true;
    }

    private bool IsBusy()
    {
        if (definition == null) return false;
        // The authored sword clip is longer than the weapon cooldown. Without
        // this gate a player could keep damaging enemies while the same swing is
        // still on screen, which read as sword spam.
        if (definition.kind == WeaponKind.Sword && playerAnimator != null && playerAnimator.IsAttackLocked)
            return true;
        if (definition.kind == WeaponKind.Knife && knifeDashActive) return true;
        if (definition.kind == WeaponKind.Hammer && hammerSlamActive) return true;
        if (pendingThrow) return true;
        if (definition.kind == WeaponKind.Scythe && WeaponProjectile.HasActiveScythe) return true;
        return false;
    }

    private static bool AutoRepeatOnHold(WeaponKind kind)
    {
        // The sword needs a deliberate press per swing; holding LMB must not
        // turn it into an automatic attack loop.
        return kind == WeaponKind.Knife ||
               kind == WeaponKind.Frisbee || kind == WeaponKind.Scythe;
    }

    private Vector3 FacingVector => body != null ? body.FacingVector : Vector3.right;

    private void PerformAttack()
    {
        bossParriedThisSwing = false;
        Vector3 swordDirection = Vector3.zero;

        switch (definition.kind)
        {
            case WeaponKind.Sword:
                GameplayFx.Play("SwordSwing", 0.55f);
                swordDirection = PerformSwordAttack();
                break;
            case WeaponKind.Knife:
                GameplayFx.Play("KnifeSwing", 0.55f);
                GameplayFx.SpawnSpark((body != null ? body.Position : transform.position) +
                    FacingVector * 0.8f + Vector3.up * 0.9f,
                    new Color(0.75f, 0.95f, 1f, 1f), 0.55f);
                BeginKnifeDash();
                break;
            case WeaponKind.Hammer:
                GameplayFx.Play("HammerSwing", 0.6f);
                GameplayFx.SpawnSpark(body != null ? body.Position + Vector3.up * 0.2f : transform.position,
                    new Color(1f, 0.82f, 0.45f, 0.7f), 0.55f);
                BeginHammerSlam();
                break;
            case WeaponKind.Frisbee:
            case WeaponKind.Scythe:
                QueueThrow(PlanarAim());
                break;
            case WeaponKind.Acid:
                // Acid is thrown on release so hold time controls distance.
                return;
        }

        // Hammer drives its own three-stage animation chain; a generic trigger here
        // would restart HammerStart and break Start -> Falling -> Attack ordering.
        if (playerAnimator != null && definition.kind != WeaponKind.Hammer)
        {
            if (definition.kind == WeaponKind.Sword)
                playerAnimator.PlaySwordAttack(swordDirection, SwordClipLength(swordDirection));
            else
                playerAnimator.PlayAttack(definition.animatorTrigger);
        }
    }

    /// <summary>PlayerCombat snaps cursor aim to a cardinal side; enforce it here too.</summary>
    private Vector3 SwordDirection()
    {
        Vector3 dir = aimDirection;
        dir.z = 0f;
        if (Mathf.Abs(dir.y) > Mathf.Abs(dir.x) && Mathf.Abs(dir.y) > 0.001f)
            return new Vector3(0f, dir.y > 0f ? 1f : -1f, 0f);
        if (Mathf.Abs(dir.x) > 0.001f)
            return new Vector3(dir.x > 0f ? 1f : -1f, 0f, 0f);
        return FacingVector;
    }

    private float SwordClipLength(Vector3 direction)
    {
        float length = definition == null ? 0f : definition.attackAnimationDuration;
        if (Mathf.Abs(direction.y) > 0.5f && definition != null)
        {
            float verticalLength = direction.y > 0f
                ? definition.swordUpAnimationDuration
                : definition.swordDownAnimationDuration;
            if (verticalLength > 0f) length = verticalLength;
        }
        return Mathf.Max(0.05f, length);
    }

    private float AttackCooldown()
    {
        if (definition == null) return 0f;
        if (definition.kind != WeaponKind.Sword)
        {
            // The next throw may not start before the pending flight model is released.
            return Mathf.Max(definition.cooldown, definition.projectileReleaseDelay + 0.05f);
        }
        // A slower up/down clip must not be cut off by the next press. Use the
        // real Animator clip length, not only the short damage-window duration;
        // otherwise a fast click can start a second hit before the swing ends.
        Vector3 dir = SwordDirection();
        float clipLength = playerAnimator != null ? playerAnimator.SwordClipLength(dir) : 0f;
        float authoredLength = SwordClipLength(dir);
        return Mathf.Max(definition.cooldown,
            Mathf.Max(clipLength, authoredLength) + 0.06f);
    }

    private void QueueThrow(Vector3 direction)
    {
        if (definition == null || definition.projectilePrefab == null)
        {
            ThrowProjectile(direction);
            return;
        }

        float delay = Mathf.Max(0f, definition.projectileReleaseDelay);
        if (delay <= 0f)
        {
            ThrowProjectile(direction);
            return;
        }

        pendingThrow = true;
        pendingThrowTimer = delay;
        pendingThrowDirection = direction;
        pendingThrowDirection.z = 0f;
        if (pendingThrowDirection.sqrMagnitude < 0.0001f) pendingThrowDirection = FacingVector;
        pendingThrowDirection.Normalize();

        pendingHeldModel = FindHeldModel();
        pendingHeldSeen = pendingHeldModel != null && pendingHeldModel.gameObject.activeSelf;
    }

    /// <summary>
    /// AnimationClips own the held weapon. We only observe when the current clip
    /// switches that object off; the configured delay is a safe fallback.
    /// </summary>
    private bool HeldModelReleased()
    {
        if (pendingHeldModel == null) return false;
        if (pendingHeldModel.gameObject.activeSelf)
        {
            pendingHeldSeen = true;
            return false;
        }
        return pendingHeldSeen;
    }

    private Transform FindHeldModel()
    {
        if (body == null || definition == null) return null;
        string path = "Model/AttackPivot/WeaponMount/" + definition.weaponName;
        return body.transform.Find(path);
    }

    private Vector3 PlanarAim()
    {
        Vector3 dir = aimDirection;
        dir.z = 0f;
        if (dir.sqrMagnitude < 0.001f) return FacingVector;
        return dir.normalized;
    }

    private Vector3 KnifeDirection()
    {
        Vector3 dir = PlanarAim();
        if (Mathf.Abs(dir.x) < 0.01f) return FacingVector;
        return new Vector3(Mathf.Sign(dir.x), 0f, 0f);
    }

    private Vector3 PerformSwordAttack()
    {
        // Exactly one of right / left / up / down; the cursor is already snapped.
        Vector3 dir = SwordDirection();
        if (Mathf.Abs(dir.y) < 0.5f && body != null && definition.faceMovementDirection)
        {
            body.FaceTowards(dir);
            body.LockFacingFor(SwordClipLength(dir) + 0.05f);
        }

        Vector3 origin = body != null ? body.Position : transform.position;

        Vector3 center = origin + dir * (0.45f + definition.swingReach);
        // body.Position sits near the head of this tall character, so a small
        // sphere around it floats above low enemies such as crystal rollers.
        // Use a tall side-view box instead: full-body vertical coverage with a
        // reasonable horizontal reach, biased up/down for vertical swings.
        center.y -= 1.2f;
        center.y += dir.y * 0.8f;
        // Keep the attack in the character's current depth (building or outside).
        center.z = origin.z;

        float halfReach = Mathf.Max(0.75f, 0.6f + definition.swingReach * 0.6f);
        Vector3 halfExtents = new Vector3(halfReach, 2.2f, 3f);
        int hitCount = DamageQueryFilter.OverlapSideView(center, halfExtents, ref swordOverlapBuffer);
        swordTargets.Clear();
        bool landed = false;

        for (int i = 0; i < hitCount; i++)
        {
            Collider hit = swordOverlapBuffer[i];
            if (DamageQueryFilter.IsIgnored(hit) || IsOwnerOrPlayer(hit) || !swordTargets.Add(hit.gameObject)) continue;
            if (TryHit(hit, definition.damage, dir)) landed = true;
        }

        if (landed && body != null) body.StopForAttack(0.18f);

        // The wave exists from the first frame of the swing. It stays still and
        // harmless until the configured delay after this attack has passed.
        // If Mecha Love parried the melee blow, do not release a second
        // damaging sword wave into him as a follow-up.
        if (!bossParriedThisSwing) SpawnShockwave(center, dir);
        return dir;
    }

    private void SpawnShockwave(Vector3 point, Vector3 direction)
    {
        if (definition.shockwavePrefab == null)
        {
            Debug.LogWarning("[WeaponBehaviour] Sword has no shockwave prefab assigned.", this);
            return;
        }

        GameObject wave = Instantiate(definition.shockwavePrefab, point, Quaternion.identity);
        Shockwave shockwave = wave.GetComponent<Shockwave>();
        if (shockwave == null) shockwave = wave.AddComponent<Shockwave>();
        // Delay is measured from the attack itself: the wave waits in place for
        // 1.5 s before it starts moving or dealing damage.
        shockwave.Initialize(owner != null ? owner.gameObject : gameObject, direction, 1,
            definition.shockwaveDelayAfterAnimation);
    }

    private void BeginKnifeDash()
    {
        Vector3 dir = KnifeDirection();
        if (body == null) return;
        if (definition.faceMovementDirection) body.FaceTowards(dir);

        body.dashing = true;
        body.dashTimer = Mathf.Clamp(definition.swingDuration, 0.12f, 0.25f);
        body.dashCooldownTimer = Mathf.Max(body.dashCooldownTimer, definition.cooldown);
        knifeDashActive = true;
        knifeDashAge = 0f;
        knifeTargets.Clear();
        StartKnifeTrail();
    }

    private void TickKnifeDash(float deltaTime)
    {
        if (body == null) return;
        knifeDashAge += deltaTime;
        Vector3 attackDirection = body.FacingVector;
        Collider source = body.ActiveCollider != null ? body.ActiveCollider : body.GetComponent<Collider>();

        if (!body.dashing || knifeDashAge > 0.35f || source == null)
        {
            knifeDashActive = false;
            StopKnifeTrail();
            return;
        }

        Bounds bounds = source.bounds;
        Vector3 half = bounds.extents + Vector3.one * 0.12f;
        int hitCount = DamageQueryFilter.OverlapBoxNonAlloc(bounds.center, half,
            Quaternion.identity, ~0, QueryTriggerInteraction.Collide, ref knifeOverlapBuffer);
        for (int i = 0; i < hitCount; i++)
        {
            Collider hit = knifeOverlapBuffer[i];
            if (DamageQueryFilter.IsIgnored(hit) || IsOwnerOrPlayer(hit) || !knifeTargets.Add(hit.gameObject)) continue;

            if (TryHit(hit, 2, attackDirection))
            {
                // Landing the knife hit stops both the dash and horizontal movement.
                body.dashing = false;
                body.dashTimer = 0f;
                body.StopForAttack(0.25f);
                knifeDashActive = false;
                StopKnifeTrail();
                return;
            }
        }
    }

    /// <summary>Follow-only dash trail. It never touches the held weapon or its clip.</summary>
    private void StartKnifeTrail()
    {
        if (body == null) return;
        StopKnifeTrail();
        knifeTrail = body.gameObject.GetComponent<TrailEmitter>();
        if (knifeTrail == null) knifeTrail = body.gameObject.AddComponent<TrailEmitter>();
        knifeTrail.Initialize(new Color(0.8f, 0.95f, 1f, 0.85f), 0.02f, 0.28f, 0.3f,
            Vector3.up * 0.9f, 0.4f, "Debris");
    }

    private void StopKnifeTrail()
    {
        if (knifeTrail == null) return;
        knifeTrail.enabled = false;
        knifeTrail = null;
    }

    private void BeginHammerSlam()
    {
        if (body == null)
        {
            hammerSlamActive = false;
            hammerCharge = 0f;
            hammerStage = HammerStage.None;
            hammerStageTimer = 0f;
            return;
        }

        hammerSlamActive = true;
        hammerCharge = Mathf.Max(1f, definition.damage);
        hammerStage = HammerStage.Start;
        hammerStageTimer = 0f;

        if (playerAnimator != null)
        {
            playerAnimator.LockAnimationFor(HammerAnimationLength());
            playerAnimator.PlayHammerStart();
        }
        if (definition.hammerJump)
            body.Jump(Mathf.Max(0f, definition.hammerJumpVelocity));
    }

    private void TickHammerSlam(float deltaTime)
    {
        if (body == null)
        {
            hammerSlamActive = false;
            hammerCharge = 0f;
            hammerStage = HammerStage.None;
            hammerStageTimer = 0f;
            if (playerAnimator != null) playerAnimator.EndHammerPose();
            return;
        }
        hammerStageTimer += deltaTime;

        switch (hammerStage)
        {
            case HammerStage.Start:
                if (hammerStageTimer >= definition.hammerStartDuration)
                {
                    hammerStage = HammerStage.Falling;
                    hammerStageTimer = 0f;
                    if (playerAnimator != null) playerAnimator.PlayHammerFalling();
                }
                break;

            case HammerStage.Falling:
                // Charge grows for the whole descent. Hammer damage has no upper cap.
                if (body.Velocity.y < 0f)
                    hammerCharge += definition.slamDamagePerSecond * deltaTime;

                // HammerFalling stays locked until Love has actually stopped falling.
                // A solid surface or a damageable trigger is still required; no timer
                // may replace the falling animation with HammerAttack.
                if (HammerFallStopped() && TryHammerImpact(out Vector3 impactDirection, out Collider contact))
                {
                    if (playerAnimator != null) playerAnimator.ReleaseHammerFall();
                    FinishHammerAttack(impactDirection, contact);
                }
                break;

            case HammerStage.Attack:
                if (hammerStageTimer >= definition.hammerAttackDuration)
                {
                    hammerSlamActive = false;
                    hammerStage = HammerStage.None;
                    hammerStageTimer = 0f;
                    if (playerAnimator != null) playerAnimator.EndHammerPose();
                }
                break;
        }
    }

    /// <summary>True only when the downward motion has ended, so the fall clip may finish.</summary>
    private bool HammerFallStopped()
    {
        if (body == null) return false;
        return Mathf.Abs(body.Velocity.y) <= 0.1f;
    }

    private bool TryHammerImpact(out Vector3 direction, out Collider contact)
    {
        direction = Vector3.down;
        contact = null;
        Collider source = body.ActiveCollider != null ? body.ActiveCollider : body.GetComponent<Collider>();
        if (source == null) return false;

        Bounds bounds = source.bounds;
        Vector3 half = bounds.extents + Vector3.one * 0.02f;
        int hitCount = DamageQueryFilter.OverlapBoxNonAlloc(bounds.center, half,
            Quaternion.identity, ~0, QueryTriggerInteraction.Collide, ref hammerOverlapBuffer);
        for (int i = 0; i < hitCount; i++)
        {
            Collider hit = hammerOverlapBuffer[i];
            if (DamageQueryFilter.IsIgnored(hit) || IsOwnerOrPlayer(hit) || !IsHammerContact(hit)) continue;
            direction = (hit.bounds.center - bounds.center).normalized;
            if (direction.sqrMagnitude < 0.001f) direction = Vector3.down;
            contact = hit;
            return true;
        }
        return false;
    }

    private void FinishHammerAttack(Vector3 direction, Collider contact)
    {
        hammerStage = HammerStage.Attack;
        hammerStageTimer = 0f;

        if (playerAnimator != null)
        {
            playerAnimator.LockAnimationFor(definition.hammerAttackDuration + 0.1f);
            playerAnimator.PlayHammerAttack();
        }

        // One impact, all overlapping victims. No clamp on the accumulated damage.
        int damage = Mathf.Max(1, Mathf.RoundToInt(hammerCharge));
        Collider source = body.ActiveCollider != null ? body.ActiveCollider : body.GetComponent<Collider>();
        if (source != null)
        {
            Bounds bounds = source.bounds;
            Vector3 half = bounds.extents + Vector3.one * 0.02f;
            int hitCount = DamageQueryFilter.OverlapBoxNonAlloc(bounds.center, half,
                Quaternion.identity, ~0, QueryTriggerInteraction.Collide, ref hammerOverlapBuffer);
            hammerTargets.Clear();
            for (int i = 0; i < hitCount; i++)
            {
                Collider hit = hammerOverlapBuffer[i];
                if (hit == null || IsOwnerOrPlayer(hit) || !IsHammerContact(hit) || !hammerTargets.Add(hit.gameObject)) continue;
                TryHit(hit, damage, direction);
            }
        }

        // The authored HammerImpact clip is the same slow swelling rumble as the
        // sword shockwave, so it read as movement instead of a blow. Layer a hard
        // heavy thud with a short metal ring: a real hammer strike.
        GameplayFx.Play("HardLand", 0.8f);
        GameplayFx.Play("ProjectileMetalImpact", 0.45f);
        Vector3 impactPoint = body.Position + Vector3.up * 0.4f;
        GameplayFx.SpawnDebris(impactPoint, SurfaceColor(contact), 12, 4.6f, 0.34f);
        GameplayFx.SpawnSpark(impactPoint, new Color(1f, 0.92f, 0.55f, 1f), 1.1f);

        body.StopForAttack(0.12f);
    }

    /// <summary>Read-only material lookup for the surface the hammer actually hit.</summary>
    private Color SurfaceColor(Collider contact)
    {
        if (contact == null) return new Color(0.8f, 0.78f, 0.72f, 1f);

        hammerRenderers.Clear();
        contact.GetComponentsInParent(true, hammerRenderers);
        if (hammerRenderers.Count == 0)
            contact.GetComponentsInChildren(true, hammerRenderers);

        if (hammerRenderers.Count > 0)
        {
            for (int i = 0; i < hammerRenderers.Count; i++)
            {
                Material material = hammerRenderers[i].sharedMaterial;
                if (material == null) continue;

                Color color = material.HasProperty("_BaseColor")
                    ? material.GetColor("_BaseColor")
                    : (material.HasProperty("_Color") ? material.GetColor("_Color") : material.color);
                if (color.a > 0.01f) return new Color(color.r, color.g, color.b, 1f);
            }
        }

        return new Color(0.8f, 0.78f, 0.72f, 1f);
    }

    private float HammerAnimationLength()
    {
        if (definition == null) return 0f;
        return definition.hammerStartDuration + definition.hammerFallingDuration + definition.hammerAttackDuration;
    }

    private void ThrowProjectile()
    {
        ThrowProjectile(PlanarAim());
    }

    private void ThrowProjectile(Vector3 launchDirection)
    {
        if (definition.projectilePrefab == null)
        {
            Debug.LogWarning("[WeaponBehaviour] No flight model prefab assigned for " + definition.weaponName + ".");
            return;
        }

        if (definition.kind == WeaponKind.Scythe && !WeaponProjectile.TryRegisterScythe())
            return;

        Transform muzzle = ResolveMuzzle();
        Vector3 dir = launchDirection;
        dir.z = 0f;
        if (dir.sqrMagnitude < 0.0001f) dir = FacingVector;
        dir.Normalize();

        GameObject go = Instantiate(definition.projectilePrefab, muzzle.position,
            Quaternion.LookRotation(dir, Vector3.up));
        // The muzzle already sits at the character's current depth. Do not snap
        // the projectile back to the global z=0 plane when attacking inside a building.
        // The prefab asset is never resized. This runtime scale is the configured visual
        // size of the spawned projectile and must be applied on every throw.
        go.transform.localScale = Vector3.one * definition.projectileScale;

        Collider projectileCollider = go.GetComponent<Collider>();
        if (projectileCollider == null)
        {
            SphereCollider hitVolume = go.AddComponent<SphereCollider>();
            hitVolume.isTrigger = false;
            hitVolume.radius = 0.35f;
        }
        else
        {
            projectileCollider.isTrigger = false;
        }

        Rigidbody projectileBody = go.GetComponent<Rigidbody>();
        if (projectileBody == null)
        {
            projectileBody = go.AddComponent<Rigidbody>();
            projectileBody.useGravity = false;
            projectileBody.isKinematic = true;
        }
        else
        {
            projectileBody.useGravity = false;
            projectileBody.isKinematic = true;
        }

        WeaponProjectile proj = go.GetComponent<WeaponProjectile>();
        if (proj == null) proj = go.AddComponent<WeaponProjectile>();

        float speed = definition.projectileSpeed;
        if (definition.kind == WeaponKind.Acid)
        {
            float charge = definition.maxHoldTime > 0f ? Mathf.Clamp01(holdTime / definition.maxHoldTime) : 1f;
            float maxSpeed = definition.maxThrowSpeed > 0f ? definition.maxThrowSpeed : definition.projectileSpeed;
            speed = Mathf.Lerp(definition.minThrowSpeed, maxSpeed, charge);
        }

        // The scythe must come back to Love (the character that threw it), not the Player root.
        GameObject thrower = body != null ? body.gameObject : (owner != null ? owner.gameObject : gameObject);
        proj.Initialize(dir * speed, thrower, definition);

        Vector3 launchPoint = go.transform.position;
        if (definition.kind == WeaponKind.Acid)
        {
            GameplayFx.SpawnSpark(launchPoint, new Color(0.55f, 1f, 0.35f, 1f), 0.7f);
        }
        else
        {
            GameplayFx.Play("ThrowWhoosh", 0.55f);
            GameplayFx.SpawnSpark(launchPoint, new Color(0.8f, 0.9f, 1f, 1f), 0.6f);
        }
    }

    private Transform ResolveMuzzle()
    {
        // The logic host is deliberately not the held model. Resolve the muzzle
        // from the live character instead, so thrown weapons still leave the hand.
        if (body != null && !string.IsNullOrEmpty(definition.mountPoint))
        {
            Transform mount = body.transform.Find("Model/AttackPivot/" + definition.mountPoint);
            if (mount == null)
            {
                mountSearch.Clear();
                body.GetComponentsInChildren(true, mountSearch);
                for (int i = 0; i < mountSearch.Count; i++)
                {
                    if (mountSearch[i].name == definition.mountPoint)
                    {
                        mount = mountSearch[i];
                        break;
                    }
                }
            }

            if (mount != null)
            {
                Transform heldModel = mount.Find(definition.weaponName);
                return heldModel != null ? heldModel : mount;
            }
        }
        return body != null ? body.transform : transform;
    }

    private bool IsOwnerOrPlayer(Collider hit)
    {
        if (hit == null) return true;
        if (owner != null && (hit.gameObject == owner.gameObject || hit.transform.IsChildOf(owner.transform))) return true;
        DamageQueryFilter.GetBehaviours(hit, behaviours);

        // A boss is a character body too, but it is a valid target: its own
        // BossHealth parries the blow instead of the weapon ignoring it.
        for (int i = 0; i < behaviours.Count; i++)
            if (behaviours[i] is BossHealth) return false;

        for (int i = 0; i < behaviours.Count; i++)
            if (behaviours[i] is PlayerHealth || behaviours[i] is CharacterBody) return true;
        return false;
    }

    /// <summary>
    /// Solid colliders always count. Trigger colliders only count when they belong to
    /// a damageable target, so dialogue/vision zones cannot fire HammerAttack early.
    /// </summary>
    private bool IsHammerContact(Collider hit)
    {
        if (hit == null) return false;
        if (!hit.isTrigger) return true;
        DamageQueryFilter.GetBehaviours(hit, behaviours);
        for (int i = 0; i < behaviours.Count; i++)
            if (behaviours[i] is MobHealth || behaviours[i] is IDamageable) return true;
        return false;
    }

    private string MobHitSound()
    {
        if (definition == null) return "MobHit";
        switch (definition.kind)
        {
            case WeaponKind.Sword: return "SwordHit";
            case WeaponKind.Knife: return "KnifeHit";
            case WeaponKind.Frisbee:
            case WeaponKind.Scythe: return "ThrowHit";
            case WeaponKind.Hammer:
                // The heavy hammer blow is played once by FinishHammerAttack.
                return null;
            default: return "MobHit";
        }
    }

    private bool TryHit(Collider hit, int amount, Vector3 direction)
    {
        DamageQueryFilter.GetBehaviours(hit, behaviours);

        // Boss melee parry happens before IDamageable.TakeDamage. In particular,
        // a charged hammer can never multiply Mecha Love's one-HP counter.
        for (int i = 0; i < behaviours.Count; i++)
        {
            if (behaviours[i] is BossHealth bossHealth)
            {
                // One swing has one boss counter, even if the boss has several
                // colliders or later overlap frames during a knife/hammer hit.
                if (bossParriedThisSwing) return true;
                BossController boss = bossHealth.GetComponentInParent<BossController>();
                if (boss != null && boss.TryParryMelee())
                {
                    bossParriedThisSwing = true;
                    return true;
                }

                // BossHealth is not an ordinary damage target for weapons. If the
                // boss cannot parry this exact moment, still consume the contact
                // instead of bypassing the parry-only damage rule.
                return true;
            }
        }

        for (int i = 0; i < behaviours.Count; i++)
        {
            if (behaviours[i] is MobHealth mob)
            {
                // MobHealth owns the visual; the weapon chooses a distinct hit sound.
                mob.TakeDamage(amount, MobHitSound());
                return true;
            }
        }
        for (int i = 0; i < behaviours.Count; i++)
        {
            if (behaviours[i] is IDamageable damageable)
            {
                // Dummies own their visual feedback; ordinary dummies stay silent.
                damageable.TakeDamage(amount, direction);
                return true;
            }
        }
        return false;
    }
}

/// <summary>Fixed Z plane for all thrown weapons in this side-view game.</summary>
public static class PlayablePlane
{
    public static float Z = 0f;
}
