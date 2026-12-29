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
    // Simple frog-spit arc (ordinary frog only): one visible parabola from the
    // frog's mouth to a pre-checked floor point on her gameplay Z lane.
    private float spitStartCenterX;
    private float spitEndCenterX;
    private float spitStartCenterZ;
    private float spitStartBottomY;
    private float spitEndBottomY;
    private float spitViewZ;
    private float spitLandZ;
    private float spitArcHeight = 3.8f;
    private float spitDuration = 1.3f;
    private float spitTimer;
    private float spitElapsed;
    private bool noMobBounce;
    private Vector3 bodyCenterOffset;
    private Collider[] mobOverlapBuffer = new Collider[64];
    private readonly RaycastHit[] floorProbeHits = new RaycastHit[32];

    // Single animated rig copied from the fallen character; reused on later deaths
    // so corpse GameObjects never accumulate extra "Model" copies.
    private Transform runtimeModel;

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
        spitElapsed = 0f;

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
        spitElapsed = 0f;
        noMobBounce = false;
    }

    /// <summary>
    /// Ordinary frog spit only: one clear parabola out of the frog's open mouth,
    /// flying along the camera side of her silhouette so her opaque meshes never
    /// hide the body, then landing flush on the real floor on the frog's gameplay
    /// Z lane and holding CorpseIdle until revived. DeathCorpse plays from frame 0
    /// during the first ~0.58s (tumbling out of her mouth into CorpseIdle); never
    /// use CorpseIdle.length as a timer (that pose clip has zero stop time).
    /// startReference: x = start body-center world X at her mouth opening along
    /// spit direction, y = mouth world height, z = start body-center world Z.
    /// landingReference: x = desired landing body-center world X, z = gameplay
    /// lane Z on which to land. Call after BeginDeath so DeathCorpse is at t=0.
    /// </summary>
    public void EjectSimple(Vector3 startReference, Vector3 landingReference,
        float duration = 1.3f, float arcHeight = 3.8f)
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
        mobBounceCooldown = Mathf.Max(1f, duration) + 3f;
        resnapTimer = 0f;
        noMobBounce = true;

        spitStartCenterX = startReference.x;
        spitStartCenterZ = startReference.z;
        float landCenterX = landingReference.x;
        spitLandZ = landingReference.z;
        // Main Camera sits at Z = -15 looking along +Z: smaller Z is closer to the
        // camera than the frog's gameplay lane and her opaque body.
        spitViewZ = spitLandZ - 3.6f;

        float travelDir = landCenterX >= spitStartCenterX ? 1f : -1f;
        float probeOriginY = Mathf.Max(startReference.y, landingReference.y) + 4f;
        // Floor probes run on spitLandZ (the frog's lane), skip CrystalFrog and
        // bodies inside the helpers, and reject roofs high above mouth level.
        float maxFloorSurfaceY = startReference.y + 1.5f;

        bool foundStartFloor = TryFindSpitFloor(spitStartCenterX, spitLandZ, probeOriginY, maxFloorSurfaceY, out float startFloorY);
        bool foundLandFloor = TryFindSpitFloor(landCenterX, spitLandZ, probeOriginY, maxFloorSurfaceY, out float endFloorY);
        float resolvedEndCenterX = landCenterX;
        if (!foundLandFloor)
        {
            // Try slightly closer to the frog in case landX is past a ledge edge.
            float altX = spitStartCenterX + travelDir * Mathf.Min(4.5f, Mathf.Abs(landCenterX - spitStartCenterX));
            if (TryFindSpitFloor(altX, spitLandZ, probeOriginY, maxFloorSurfaceY, out float altFloorY))
            {
                resolvedEndCenterX = altX;
                endFloorY = altFloorY;
            }
            else if (foundStartFloor)
            {
                endFloorY = startFloorY;
            }
            else
            {
                endFloorY = startReference.y - 2f;
            }
        }

        spitEndCenterX = resolvedEndCenterX;
        if (!foundStartFloor)
            startFloorY = endFloorY;
        spitEndBottomY = endFloorY;

        spitDuration = Mathf.Max(0.35f, duration);
        spitArcHeight = Mathf.Max(0.5f, arcHeight);
        spitElapsed = 0f;
        spitTimer = spitDuration;

        // DeathCorpse frame 0 was already applied by BeginDeath. Start with the
        // soles on the real floor (never below it) and body center at mouth height,
        // so the body visibly bursts out of her mouth area on the first frame.
        bodyCenterOffset = Vector3.zero;
        if (!TryMeasureBottom(out bottomOffset)) bottomOffset = -2.5f;
        float halfHeight = Mathf.Max(0.5f, bodyHeight * 0.5f);
        spitStartBottomY = Mathf.Max(startFloorY, startReference.y - halfHeight);
        transform.position = new Vector3(
            spitStartCenterX - bodyCenterOffset.x,
            spitStartBottomY - bottomOffset,
            spitStartCenterZ - bodyCenterOffset.z);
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

        if (!body.isKinematic)
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }
        body.isKinematic = true;
        body.useGravity = false;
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
        falling = false;
        hasFloor = false;
        fallSpeed = 0f;
        support = null;
        floorCollider = null;
        mobBounceVelocity = Vector3.zero;
        mobBounceTimer = 0f;
        mobBounceCooldown = 0f;
        resnapTimer = 0f;
        spitTimer = 0f;
        spitElapsed = 0f;
        noMobBounce = false;
        deathRemaining = ClipLength(deathState, deathFallbackDuration);

        PlayState(deathState);
        TryMeasureBottom(out bottomOffset);

        // A zero-length death clip has nothing to wait for; go straight to idle.
        if (deathRemaining <= 0f) ShowIdle();
    }

    private void EnsureModel(Transform sourceModel, bool replaceExistingModel)
    {
        Transform existingModel = transform.Find("Model");

        if (sourceModel != null)
        {
            // Hide the scene-authored Model once and work on one clean copy of
            // the fallen character's real rig. Scene-authored corpse Models are
            // missing on Rose in some scenes, rig-less (only Circles) in others,
            // or have an old scale/pivot offset; they never play the corpse clips.
            if (existingModel != null && existingModel != runtimeModel)
            {
                existingModel.name = "Model (authored)";
                existingModel.gameObject.SetActive(false);
            }

            Transform authored = transform.Find("Model (authored)");
            if (authored != null && authored != runtimeModel)
                authored.gameObject.SetActive(false);

            if (runtimeModel == null)
            {
                Transform copy = Instantiate(sourceModel, transform, false);
                copy.name = "Model";
                runtimeModel = copy;
            }

            // Critical: MouthDamageTrigger and KillCharacter's "Catch" clip leave
            // Model with a 90-degree Y rotation (and sometimes mirrored X scale)
            // on the captured body, and none of DeathCorpse/CorpseIdle/CorpseRevive
            // animates the Model node itself — only Model/AttackPivot children.
            // Reset Model and AttackPivot to their neutral bind transform so the
            // corpse plays the authored lying/falling/revive poses cleanly.
            runtimeModel.localPosition = Vector3.zero;
            runtimeModel.localRotation = Quaternion.identity;

            float rootScaleY = Mathf.Abs(transform.lossyScale.y);
            float modelWorldScaleY = Mathf.Abs(sourceModel.lossyScale.y);
            float uniformScale = rootScaleY > 0.001f && modelWorldScaleY > 0.001f
                ? modelWorldScaleY / rootScaleY
                : Mathf.Abs(sourceModel.localScale.y);
            if (uniformScale < 0.01f) uniformScale = 1f;
            runtimeModel.localScale = new Vector3(uniformScale, uniformScale, uniformScale);

            // The frog hides the character's Model via SetActive(false), and
            // KillCharacter deactivates the body; the copy must be active.
            runtimeModel.gameObject.SetActive(true);

            Transform pivot = runtimeModel.Find("AttackPivot");
            if (pivot != null)
            {
                pivot.localPosition = Vector3.zero;
                pivot.localRotation = Quaternion.identity;
                pivot.localScale = Vector3.one;
                pivot.gameObject.SetActive(true);
                for (int i = 0; i < pivot.childCount; i++)
                    pivot.GetChild(i).gameObject.SetActive(true);
            }

            // Cloak pendulum physics would overwrite cloak cubes in LateUpdate
            // after the Animator and drag them around while the body lies still.
            CloakPhysics[] cloakPhysics = runtimeModel.GetComponentsInChildren<CloakPhysics>(true);
            for (int i = 0; i < cloakPhysics.Length; i++)
            {
                if (cloakPhysics[i] != null) cloakPhysics[i].enabled = false;
            }
        }
        else
        {
            if (runtimeModel != null)
            {
                runtimeModel.localPosition = Vector3.zero;
                runtimeModel.localRotation = Quaternion.identity;
                runtimeModel.gameObject.SetActive(true);
            }
            else if (existingModel != null)
            {
                existingModel.gameObject.SetActive(true);
            }
        }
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
        // The Animator must sit on the corpse root itself: clip paths are
        // "Model/AttackPivot/...". Putting it on a child Model would break paths.
        if (animator == null) animator = GetComponent<Animator>();
        if (animator == null) animator = gameObject.AddComponent<Animator>();

        if (controller != null && animator.runtimeAnimatorController != controller)
            animator.runtimeAnimatorController = controller;

        animator.enabled = true;
        animator.speed = 1f;
        animator.updateMode = AnimatorUpdateMode.Normal;
        // The corpse can lie outside the camera while the timer still has to run.
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        animator.applyRootMotion = false;
        AnimatorSafety.EnsureReady(animator);
        AnimatorSafety.ResetTriggers(animator);
    }

    private void PlayState(string stateName)
    {
        if (animator == null || string.IsNullOrEmpty(stateName)) return;
        if (animator.runtimeAnimatorController == null) return;

        // Direct corpse states have no transitions; reset stale one-shots so an
        // AnyState trigger cannot interrupt DeathCorpse/CorpseIdle/CorpseRevive.
        AnimatorSafety.Play(animator, stateName);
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
        ReplayManager.RegisterCommandReplayActor(transform);
        if (animator == null) animator = GetComponent<Animator>();
        if (animator != null)
        {
            AnimatorSafety.EnsureReady(animator);
            AnimatorSafety.ResetTriggers(animator);
        }

        // Re-apply the corpse's current visual state; a disabled rig must not
        // resume from a bind pose or a stale replay clip. A scene-authored
        // corpse enabled directly starts its drop as before.
        if (revivePlaying)
        {
            PlayState(reviveState);
            return;
        }
        if (corpseIdle)
        {
            PlayState(idleState);
            return;
        }
        if (spitTimer > 0f || falling)
        {
            if (animator != null) PlayState(deathState);
            return;
        }
        BeginFall();
    }

    private void OnDisable()
    {
        resnapTimer = 0f;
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
        int overlapCount = DamageQueryFilter.OverlapBoxNonAlloc(bounds.center, bounds.extents * 0.9f,
            transform.rotation, ~0, QueryTriggerInteraction.Ignore, ref mobOverlapBuffer);
        MobHealth hitMob = null;
        float nearest = float.PositiveInfinity;
        for (int i = 0; i < overlapCount; i++)
        {
            Collider other = mobOverlapBuffer[i];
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
        spitElapsed += dt;

        float u = Mathf.Clamp01(spitElapsed / Mathf.Max(0.05f, spitDuration));
        float nextCenterX = Mathf.Lerp(spitStartCenterX, spitEndCenterX, u);

        // Parabola of the visible bottom of the body: starts near her mouth height,
        // rises over her snout and lands flush on the real floor (at u=1 arcBottomY
        // == spitEndBottomY == landing floor). Measuring offsets every frame keeps
        // the transition DeathCorpse -> CorpseIdle smooth without a vertical pop.
        float arcBottomY = Mathf.Lerp(spitStartBottomY, spitEndBottomY, u) +
            spitArcHeight * 4f * u * (1f - u);

        // Hold the camera-side pass depth while crossing her silhouette and glide
        // back to her gameplay Z lane only once the body is past her snout, so it
        // lands and can be revived on the exact lane the characters walk on.
        const float outEnd = 0.1f;
        const float crossEnd = 0.58f;
        float currentCenterZ;
        if (u < outEnd)
        {
            currentCenterZ = Mathf.Lerp(spitStartCenterZ, spitViewZ,
                Mathf.SmoothStep(0f, 1f, u / outEnd));
        }
        else if (u <= crossEnd)
        {
            currentCenterZ = spitViewZ;
        }
        else
        {
            float laneBlend = Mathf.Clamp01((u - crossEnd) / (1f - crossEnd));
            currentCenterZ = Mathf.Lerp(spitViewZ, spitLandZ,
                Mathf.SmoothStep(0f, 1f, laneBlend));
        }

        if (!TryMeasureBottom(out bottomOffset)) bottomOffset = -2.5f;
        transform.position = new Vector3(
            nextCenterX - bodyCenterOffset.x,
            arcBottomY - bottomOffset,
            currentCenterZ - bodyCenterOffset.z);

        if (u >= 1f || (u > 0.5f && arcBottomY <= spitEndBottomY + floorSnapDistance))
        {
            spitTimer = 0f;
            resnapTimer = 0f;
            // Body bottom and center are already at (spitEndCenterX, spitEndBottomY,
            // spitLandZ); Land() runs SnapToFloor + BindSupport for a flush rest.
            transform.position = new Vector3(
                spitEndCenterX - bodyCenterOffset.x,
                spitEndBottomY - bottomOffset,
                spitLandZ - bodyCenterOffset.z);
            Land();
        }
    }

    private bool TryFindSpitFloor(float worldX, float worldZ, float probeOriginY, float maxSurfaceY, out float y)
    {
        y = 0f;
        float top = Mathf.Max(probeOriginY, maxSurfaceY + 0.5f);
        Vector3 origin = new Vector3(worldX, top, worldZ);
        float range = Mathf.Max(5f, groundProbeDistance) + Mathf.Max(0f, top - maxSurfaceY);

        RaycastHit[] hits = floorProbeHits;
        int count = Physics.RaycastNonAlloc(origin, Vector3.down, hits, range, groundMask,
            QueryTriggerInteraction.Ignore);
        if (count == hits.Length)
        {
            // Keep the original all-hits result if the reusable buffer is full.
            hits = Physics.RaycastAll(origin, Vector3.down, range, groundMask,
                QueryTriggerInteraction.Ignore);
            count = hits.Length;
        }
        float bestY = float.NegativeInfinity;
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            Collider collider = hits[i].collider;
            if (collider == null) continue;
            if (collider.transform == transform || collider.transform.IsChildOf(transform)) continue;
            if (collider.GetComponentInParent<CharacterBody>() != null) continue;
            if (collider.GetComponentInParent<Corpse>() != null) continue;
            if (collider.GetComponentInParent<MobHealth>() != null) continue;
            // The frog's own BoxCollider and mouth trigger boxes are not a floor.
            if (collider.GetComponentInParent<CrystalFrog>() != null) continue;
            if (hits[i].point.y > maxSurfaceY + 0.01f) continue;
            if (hits[i].point.y > bestY)
            {
                bestY = hits[i].point.y;
                found = true;
            }
        }

        if (found) y = bestY;
        return found;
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
        bodyCenterOffset = bounds.center - transform.position;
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

        float range = Mathf.Max(0.1f, groundProbeDistance) + 4f;
        RaycastHit[] hits = floorProbeHits;
        int count = Physics.RaycastNonAlloc(origin, Vector3.down, hits, range, groundMask,
            QueryTriggerInteraction.Ignore);
        if (count == hits.Length)
        {
            hits = Physics.RaycastAll(origin, Vector3.down, range, groundMask,
                QueryTriggerInteraction.Ignore);
            count = hits.Length;
        }

        // Candidate floors are judged against the visible body: any surface
        // between the soles and the top of the body is a landing (even when the
        // corpse has sunk into it), while something above the body is a
        // ceiling or a prop, not support.
        float bodyBottom = transform.position.y + bottomOffset;
        float maxSurfaceY = bodyBottom + Mathf.Max(0.2f, bodyHeight) + 0.05f;
        float bestY = float.NegativeInfinity;

        for (int i = 0; i < count; i++)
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
            // The frog herself is never the floor a corpse lies on.
            if (collider.GetComponentInParent<CrystalFrog>() != null) continue;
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
