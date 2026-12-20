using UnityEngine;

/// <summary>
/// Visual corpse drop. The authored corpse carries a dynamic Rigidbody with a
/// trigger collider, which would let gravity pull it through every floor; the
/// body is switched to kinematic here and the drop is driven by this component.
/// The corpse falls to the nearest floor, refuses to pass through geometry, and
/// rides a moving platform it landed on. Once it lands it holds its idle pose;
/// the death, idle and revive clips are driven directly from here with
/// <see cref="Animator.Play(string, int, float)"/> because the corpse states in
/// the animator controller have no transitions.
/// </summary>
[DisallowMultipleComponent]
public class Corpse : MonoBehaviour
{
    [Header("Падение")]
    [SerializeField] private float fallGravity = 18f;
    [SerializeField] private float maxFallSpeed = 11f;
    [SerializeField] private float groundProbeDistance = 40f;
    [SerializeField] private LayerMask groundMask = ~0;
    [SerializeField] private float floorSnapDistance = 0.02f;

    [Header("Анимация трупа")]
    [Tooltip("Animator задаётся при появлении трупа из аниматора погибшего персонажа.")]
    [SerializeField] private Animator animator;
    [SerializeField] private string deathState = "DeathCorpse";
    [SerializeField] private string idleState = "CorpseIdle";
    [SerializeField] private string reviveState = "CorpseRevive";
    [Tooltip("Страховка, если клип не найден в контроллере.")]
    [SerializeField] private float deathFallbackDuration = 0.6f;
    [SerializeField] private float reviveFallbackDuration = 0.6f;

    private bool falling;
    private bool hasFloor;
    private float fallSpeed;
    private float bottomOffset;
    private float bodyHeight;
    private float floorY;
    private Vector3 mobBounceVelocity;
    private float mobBounceTimer;
    private float mobBounceCooldown;
    // Simple frog-spit arc: parabola driven here instead of mob bounce timers.
    private Vector3 spitVelocity;
    private float spitTimer;
    private bool noMobBounce;

    // Collider the body landed on and the corpse position in that collider's
    // local space. Re-applying the local point every frame makes the corpse
    // ride a moving platform instead of staying in world space.
    private Collider floorCollider;
    private Transform support;
    private Vector3 supportLocalPoint;

    private float deathRemaining;
    private bool corpseIdle;
    private bool revivePlaying;
    // The animator can evaluate the idle pose one frame after ShowIdle snapped
    // the body, leaving a small hover. A short delayed re-snap fixes it.
    private float resnapTimer;
    // Offset from the corpse root to the marker. Stored locally so the marker
    // follows the body when a moving platform carries it.
    private Vector3 promptAnchorOffset;

    /// <summary>True while the revive animation owns the corpse.</summary>
    public bool IsReviving => revivePlaying;

    /// <summary>
    /// World point the interaction marker hovers above: just over the visible
    /// lying body, not over the corpse root (the root sits well above the body
    /// because the clips animate the Model down and to the side).
    /// </summary>
    public Vector3 PromptAnchor => promptAnchorOffset == Vector3.zero
        ? transform.position + Vector3.up * 1.1f
        : transform.position + promptAnchorOffset;

    /// <summary>Restarts the drop. Called after PlayerHealth has placed the corpse.</summary>
    public void BeginFall()
    {
        EnsurePhysics();

        falling = true;
        fallSpeed = 0f;
        support = null;
        enabled = true;
        spitTimer = 0f;
        spitVelocity = Vector3.zero;

        if (!TryMeasureBottom(out bottomOffset) || !TryFindFloor(out floorY))
        {
            hasFloor = false;
            return;
        }

        hasFloor = true;
        float currentFloor = transform.position.y + bottomOffset;
        if (currentFloor <= floorY + floorSnapDistance)
            Land();
    }

    /// <summary>Throws an already spawned corpse away from a mouth or impact.</summary>
    public void Eject(Vector3 velocity)
    {
        EnsurePhysics();
        enabled = true;
        falling = false;
        hasFloor = false;
        fallSpeed = 0f;
        support = null;
        floorCollider = null;
        mobBounceVelocity = velocity;
        // Keep the spit local if the frog is near a ledge. The floor probe lands
        // the body early when possible; this timeout caps any unsupported travel.
        mobBounceTimer = 0.75f;
        mobBounceCooldown = 0f;
        spitTimer = 0f;
        spitVelocity = Vector3.zero;
        noMobBounce = false;
    }

    /// <summary>
    /// Simple short spit used by the ordinary frog: one smooth parabola that
    /// lands on the first floor touched while descending, with no bouncing off
    /// nearby mobs and no mid-air snap when the death clip switches to idle.
    /// </summary>
    public void EjectSimple(Vector3 velocity, float maxFlightTime = 1.3f)
    {
        EnsurePhysics();
        enabled = true;
        falling = false;
        hasFloor = false;
        fallSpeed = 0f;
        support = null;
        floorCollider = null;
        mobBounceVelocity = Vector3.zero;
        mobBounceTimer = 0f;
        mobBounceCooldown = Mathf.Max(1f, maxFlightTime) + 1f;
        resnapTimer = 0f;
        noMobBounce = true;
        spitVelocity = new Vector3(velocity.x, velocity.y, 0f);
        spitTimer = Mathf.Max(0.05f, maxFlightTime);
        TryMeasureBottom(out bottomOffset);
    }

    /// <summary>
    /// The authored corpse carries a dynamic Rigidbody while its collider is a
    /// trigger. Left dynamic, gravity pulls the body through every floor and it
    /// disappears into the void: the drop is driven here instead, so the body
    /// must be kinematic and gravity-free.
    /// </summary>
    private void EnsurePhysics()
    {
        Rigidbody body = GetComponent<Rigidbody>();
        if (body == null) return;

        body.isKinematic = true;
        body.useGravity = false;
        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;
    }

    /// <summary>
    /// Starts the corpse's life: the death clip plays once, then the idle pose
    /// holds until the player revives it. The controller is taken from the
    /// character that died, so the corpse uses the exact same rig and clips.
    /// When the scene has no authored corpse model (RoseCorpse in some scenes),
    /// the dead character's own Model is copied so the animation is visible.
    /// </summary>
    public void BeginDeath(RuntimeAnimatorController controller, Transform sourceModel = null,
        bool replaceExistingModel = false)
    {
        EnsurePhysics();
        EnsureModel(sourceModel, replaceExistingModel);
        EnsureAnimator(controller);

        revivePlaying = false;
        corpseIdle = false;
        spitTimer = 0f;
        spitVelocity = Vector3.zero;
        noMobBounce = false;
        deathRemaining = ClipLength(deathState, deathFallbackDuration);

        PlayState(deathState);

        // A zero-length death clip has nothing to wait for; go straight to idle.
        if (deathRemaining <= 0f) ShowIdle();
    }

    private void EnsureModel(Transform sourceModel, bool replaceExistingModel)
    {
        if (sourceModel == null) return;
        Transform existingModel = transform.Find("Model");
        if (existingModel != null && !replaceExistingModel) return;

        // The corpse clips animate the Model root itself (local position,
        // rotation and scale), so the corpse must use the same rig the clips
        // were authored on. An authored static corpse mesh would neither
        // animate nor survive the animation's local-position track; keep it
        // hidden and put the fallen character's own Model in its place.
        if (existingModel != null)
        {
            existingModel.name = "Model (authored)";
            existingModel.gameObject.SetActive(false);
        }

        Transform copy = Instantiate(sourceModel, transform, false);
        copy.name = "Model";
        copy.localPosition = sourceModel.localPosition;
        copy.localRotation = sourceModel.localRotation;
        copy.localScale = sourceModel.localScale;
        // The frog hides the captured character's Model while it is in the mouth.
        // A character that dies in there would otherwise spawn an inactive copy
        // and the thrown corpse would be invisible.
        copy.gameObject.SetActive(true);
    }

    /// <summary>
    /// Plays the revive clip and returns its length in seconds. The character
    /// must only respawn after this has elapsed (see PlayerHealth).
    /// </summary>
    public float PlayRevive()
    {
        revivePlaying = true;
        corpseIdle = false;
        deathRemaining = 0f;
        PlayState(reviveState);
        return ClipLength(reviveState, reviveFallbackDuration);
    }

    private void EnsureAnimator(RuntimeAnimatorController controller)
    {
        if (animator == null) animator = GetComponent<Animator>();
        if (animator == null) animator = GetComponentInChildren<Animator>(true);
        if (animator == null) animator = gameObject.AddComponent<Animator>();

        if (controller != null && animator.runtimeAnimatorController != controller)
            animator.runtimeAnimatorController = controller;

        // The corpse can lie outside the camera while the timer still has to run.
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        animator.applyRootMotion = false;
    }

    private void PlayState(string stateName)
    {
        if (animator == null || string.IsNullOrEmpty(stateName)) return;
        if (animator.runtimeAnimatorController == null) return;

        animator.Play(stateName, 0, 0f);
        animator.Update(0f);
    }

    private void ShowIdle()
    {
        corpseIdle = true;
        PlayState(idleState);

        // The drop is measured against the visible pose, and the upright death
        // pose has a different footprint than the lying idle pose. Re-snap once
        // the corpse is actually lying down so it rests on the floor instead of
        // sinking into it (or hovering above it).
        TryMeasureBottom(out _);
        if (!falling && spitTimer <= 0f) SnapToFloor();
        resnapTimer = 0.15f;
    }

    /// <summary>Places the current visible pose exactly on the nearest floor.</summary>
    private void SnapToFloor()
    {
        if (!TryFindFloor(out float y)) return;
        if (!TryMeasureBottom(out float currentBottom)) return;

        float delta = y - (transform.position.y + currentBottom);
        if (Mathf.Abs(delta) > 0.0001f)
            transform.position += Vector3.up * delta;

        // The floor under the body may be a different surface than the one it
        // last rode (a platform slid away while it lay there), so re-bind.
        BindSupport();
    }

    private float ClipLength(string stateName, float fallback)
    {
        if (animator != null && animator.runtimeAnimatorController != null &&
            !string.IsNullOrEmpty(stateName))
        {
            AnimationClip[] clips = animator.runtimeAnimatorController.animationClips;
            for (int i = 0; i < clips.Length; i++)
            {
                if (clips[i] != null && clips[i].name == stateName)
                    return clips[i].length;
            }
        }

        return Mathf.Max(0f, fallback);
    }

    private void OnEnable()
    {
        // A scene-authored corpse can be enabled directly; a runtime-added one
        // gets this after AddComponent. BeginFall is safe to call twice.
        if (!falling) BeginFall();
    }

    private void Update()
    {
        TickAnimation();

        if (spitTimer > 0f)
        {
            TickSpitArc();
            return;
        }

        if (mobBounceCooldown > 0f) mobBounceCooldown -= Time.deltaTime;
        if (mobBounceTimer > 0f)
        {
            TickMobBounce();
            return;
        }

        TryBounceFromMob();
        if (mobBounceTimer > 0f)
        {
            TickMobBounce();
            return;
        }

        if (falling)
        {
            TickFall();
            return;
        }

        if (resnapTimer > 0f)
        {
            resnapTimer -= Time.deltaTime;
            if (resnapTimer <= 0f)
                SnapToFloor();
        }

        FollowSupport();
    }

    private void TryBounceFromMob()
    {
        if (noMobBounce || mobBounceCooldown > 0f) return;
        Collider bodyCollider = GetComponent<Collider>();
        if (bodyCollider == null) return;
        Bounds bounds = bodyCollider.bounds;
        Collider[] overlaps = Physics.OverlapBox(bounds.center, bounds.extents * 0.9f,
            transform.rotation, ~0, QueryTriggerInteraction.Ignore);
        MobHealth hitMob = null;
        float nearest = float.PositiveInfinity;
        for (int i = 0; i < overlaps.Length; i++)
        {
            Collider other = overlaps[i];
            if (other == null || other.transform == transform || other.transform.IsChildOf(transform)) continue;
            MobHealth mob = other.GetComponentInParent<MobHealth>();
            if (mob == null || mob.IsDead || !mob.gameObject.activeInHierarchy) continue;
            float distance = (mob.transform.position - transform.position).sqrMagnitude;
            if (distance < nearest) { nearest = distance; hitMob = mob; }
        }
        if (hitMob == null) return;

        float away = Mathf.Sign(transform.position.x - hitMob.transform.position.x);
        if (Mathf.Abs(away) < 0.01f) away = transform.position.x >= hitMob.transform.position.x ? 1f : -1f;
        mobBounceVelocity = new Vector3(away * 5.5f, 4f, 0f);
        mobBounceTimer = 0.5f;
        mobBounceCooldown = 0.75f;
        falling = false;
        hasFloor = false;
        support = null;
        floorCollider = null;
    }

    private void TickMobBounce()
    {
        float dt = Time.deltaTime;
        mobBounceVelocity.y -= fallGravity * dt;
        transform.position += mobBounceVelocity * dt;
        mobBounceTimer -= dt;

        if (TryFindFloor(out float y))
        {
            float bottom = transform.position.y + bottomOffset;
            if (bottom <= y + floorSnapDistance && mobBounceVelocity.y <= 0f)
            {
                transform.position += Vector3.up * (y - bottom);
                mobBounceTimer = 0f;
                mobBounceVelocity = Vector3.zero;
                BindSupport();
                return;
            }
        }

        if (mobBounceTimer <= 0f)
        {
            mobBounceVelocity = Vector3.zero;
            BeginFall();
        }
    }

    private void TickSpitArc()
    {
        float dt = Time.deltaTime;
        spitTimer -= dt;

        spitVelocity.y -= fallGravity * dt;
        Vector3 next = transform.position + spitVelocity * dt;
        // Stay on the gameplay depth the arc started on.
        next.z = transform.position.z;
        transform.position = next;
        TryMeasureBottom(out bottomOffset);

        // Land only while descending, on real level floor. TryFindFloor skips
        // mobs, characters and triggers, so the frog itself is never a floor.
        if (spitVelocity.y <= 0f && TryFindFloor(out float y))
        {
            float bottom = transform.position.y + bottomOffset;
            if (bottom <= y + floorSnapDistance)
            {
                spitTimer = 0f;
                spitVelocity = Vector3.zero;
                Land();
                return;
            }
        }

        // Safety cap (e.g. spat over a pit): plain vertical drop to the floor.
        if (spitTimer <= 0f)
        {
            spitTimer = 0f;
            spitVelocity = Vector3.zero;
            BeginFall();
        }
    }

    private void TickFall()
    {
        fallSpeed = Mathf.Min(maxFallSpeed, fallSpeed + fallGravity * Time.deltaTime);

        // Re-probe while falling instead of trusting a single sample taken when
        // the body appeared: the floor may be a platform that is moving, or the
        // corpse may start embedded in geometry that the first probe missed.
        if (TryFindFloor(out float y))
        {
            floorY = y;
            hasFloor = true;
        }

        if (!hasFloor)
        {
            // No floor was found under the spawn point. Keep the drop finite so
            // a missing ground collider cannot make the corpse vanish forever.
            transform.position += Vector3.down * (fallSpeed * Time.deltaTime);
            if (fallSpeed >= maxFallSpeed)
                Land();
            return;
        }

        // A very long frame (editor hitch, paused tab) must not teleport the
        // body through a floor: clamp the step to the distance to the surface.
        float bottomNow = transform.position.y + bottomOffset;
        float maxStep = Mathf.Max(0f, bottomNow - (floorY + floorSnapDistance));
        float step = Mathf.Min(fallSpeed * Time.deltaTime, maxStep);
        transform.position += Vector3.down * step;

        if (bottomNow - step <= floorY + floorSnapDistance)
            Land();
    }

    private void Land()
    {
        SnapToFloor();
        BindSupport();

        fallSpeed = 0f;
        falling = false;
        // Keep the component enabled after landing. It does no work while
        // "falling" is false, and leaving it on avoids the corpse appearing as
        // a GameObject with a disabled script in the Inspector.
    }

    /// <summary>Remembers the surface under the body so it can ride it.</summary>
    private void BindSupport()
    {
        support = null;
        if (floorCollider == null) return;

        Transform candidate = floorCollider.attachedRigidbody != null
            ? floorCollider.attachedRigidbody.transform
            : floorCollider.transform;
        if (candidate == null || candidate == transform || candidate.IsChildOf(transform)) return;

        support = candidate;
        supportLocalPoint = support.InverseTransformPoint(transform.position);
    }

    /// <summary>
    /// Keeps a landed corpse glued to the surface it lies on. Moving platforms
    /// carry the body; a platform that disappears drops the body to the floor
    /// underneath instead of leaving it floating.
    /// </summary>
    private void FollowSupport()
    {
        if (support == null) return;

        if (!support.gameObject.activeInHierarchy)
        {
            support = null;
            falling = true;
            hasFloor = false;
            fallSpeed = 0f;
            return;
        }

        transform.position = support.TransformPoint(supportLocalPoint);
    }

    /// <summary>Death clip -> idle pose. The revive clip is not interrupted.</summary>
    private void TickAnimation()
    {
        if (revivePlaying || corpseIdle || deathRemaining <= 0f) return;

        deathRemaining -= Time.deltaTime;
        if (deathRemaining > 0f) return;

        deathRemaining = 0f;
        ShowIdle();
    }

    private bool TryMeasureBottom(out float offset)
    {
        offset = 0f;
        Renderer[] renderers = GetComponentsInChildren<Renderer>(true);
        bool found = false;
        Bounds bounds = default;

        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null) continue;
            // Inactive weapon mounts keep their authored world bounds far away
            // from the corpse; including them would measure and probe the wrong
            // spot. Only the visible body defines the ground contact.
            if (!renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
            if (!found)
            {
                bounds = renderer.bounds;
                found = true;
            }
            else
            {
                bounds.Encapsulate(renderer.bounds);
            }
        }

        if (!found) return false;
        offset = bounds.min.y - transform.position.y;
        bodyHeight = bounds.size.y;
        promptAnchorOffset = new Vector3(bounds.center.x, bounds.max.y + 0.45f, bounds.center.z) - transform.position;
        return true;
    }

    private bool TryFindFloor(out float y)
    {
        y = 0f;
        floorCollider = null;

        // Probe from well above the corpse. A downward ray that starts inside a
        // collider never reports that collider (there is no backface hit), so
        // the old pivot-height origin made a body already touching the floor
        // miss it and drop straight through. Starting high also keeps working
        // while the corpse is still sinking into geometry.
        float top = transform.position.y + 4f;
        Vector3 origin = new Vector3(transform.position.x, top, transform.position.z);

        RaycastHit[] hits = Physics.RaycastAll(
            origin,
            Vector3.down,
            Mathf.Max(0.1f, groundProbeDistance) + 4f,
            groundMask,
            QueryTriggerInteraction.Ignore);

        // Candidate floors are judged against the visible body: any surface
        // between the soles and the top of the body is a landing (even when the
        // corpse has sunk into it), while something above the body is a
        // ceiling or a prop, not support.
        float bodyBottom = transform.position.y + bottomOffset;
        float maxSurfaceY = bodyBottom + Mathf.Max(0.2f, bodyHeight) + 0.05f;
        float bestY = float.NegativeInfinity;

        for (int i = 0; i < hits.Length; i++)
        {
            Collider collider = hits[i].collider;
            if (collider == null) continue;
            // Skip the corpse's own body (the root collider is not a child of
            // itself, so IsChildOf alone would leave it in).
            if (collider.transform == transform) continue;
            if (collider.transform.IsChildOf(transform)) continue;
            if (collider.GetComponentInParent<CharacterBody>() != null) continue;
            if (collider.GetComponentInParent<Corpse>() != null) continue;
            if (collider.GetComponentInParent<MobHealth>() != null) continue;
            if (hits[i].point.y > maxSurfaceY) continue;

            // Highest valid surface: the nearest floor the body can rest on.
            if (hits[i].point.y > bestY)
            {
                bestY = hits[i].point.y;
                floorCollider = collider;
            }
        }

        if (floorCollider == null) return false;
        y = bestY;
        return true;
    }
}
