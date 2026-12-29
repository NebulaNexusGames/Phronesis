using UnityEngine;

[DisallowMultipleComponent]
public class CharacterBody : MonoBehaviour
{
    private static PhysicsMaterial noStickMaterial;
    private RaycastHit[] raycastHits;
    private Collider[] overlapColliders;
    [Header("Модель")]
    [SerializeField] private Transform model;
    [SerializeField] private bool flipModelByFacing = true;

    [Header("Коллайдеры")]
    [SerializeField] private Collider normalCollider;
    [SerializeField] private Collider crouchCollider;

    [Header("Точки проверки")]
    [SerializeField] private Transform groundCheck;
    [SerializeField] private Transform roofCheck;

    private Rigidbody body;
    private Quaternion baseRootRotation = Quaternion.identity;
    private Vector3 baseModelPosition = Vector3.zero;
    private Vector3 baseModelScale = Vector3.one;
    private Quaternion baseModelRotation = Quaternion.identity;
    private float modelYawOffset;

    // Mirroring state. The Animator owns Model.localPosition/localRotation and
    // writes them before LateUpdate, so the mirrored pose is rebuilt from the
    // last authored values instead of re-flipping whatever is already flipped.
    private Vector3 authoredModelPosition;
    private Quaternion authoredModelRotation = Quaternion.identity;
    private float authoredModelScaleX = 1f;
    private Vector3 lastWrittenModelPosition;
    private Quaternion lastWrittenModelRotation = Quaternion.identity;
    private float lastWrittenModelScaleX = 1f;

    private void Awake()
    {
        if (body == null) body = GetComponent<Rigidbody>();
        ApplyNoStickMaterial();

        // The model swap can clear a serialized collider link (Rose's NormalCollider
        // was lost). Without it both colliders start disabled, so a character that
        // is activated later by a split simply falls through the floor forever.
        if (normalCollider == null) normalCollider = FindChildCollider("NormalCollider");
        if (crouchCollider == null) crouchCollider = FindChildCollider("CrouchCollider");

        // Boss clones (MechaLove) are duplicated from the player model and may
        // not have the serialized editor links. Resolve the authored children by
        // name so a runtime-added CharacterBody behaves exactly like Love's.
        if (model == null) model = transform.Find("Model");
        if (groundCheck == null) groundCheck = transform.Find("GroundCheck");
        if (roofCheck == null) roofCheck = transform.Find("RoofCheck");

        body.useGravity = false;
        // Fast elevators, dash movement and thin platform surfaces can tunnel with
        // discrete detection. Speculative CCD is cheap for a kinematic-style
        // character driven by velocity and prevents falling through lift tops.
        if (body.collisionDetectionMode == CollisionDetectionMode.Discrete)
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
        baseRootRotation = transform.localRotation;
        if (model != null)
        {
            baseModelPosition = model.localPosition;
            baseModelRotation = model.localRotation;
        }
        CacheBaseModelScale();
        RemoveLegacyScaleFlip();
        InitializeModelMirror();
        ApplyFacing();
        ApplyColliderState(IsCrouched);
    }

    private Collider FindChildCollider(string childName)
    {
        Transform child = transform.Find(childName);
        if (child != null)
        {
            Collider direct = child.GetComponent<Collider>();
            if (direct != null) return direct;
        }

        Collider[] colliders = GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
            if (colliders[i] != null && colliders[i].gameObject.name == childName)
                return colliders[i];
        return null;
    }

    [HideInInspector] public float axisInput;
    [HideInInspector] public bool jumpHeld;
    [HideInInspector] public bool crouchHeld;
    /// <summary>
    /// Set when a scripted sequence ends with the crouch key still held (the
    /// stasis crystal is mashed with the crouch key). Crouch is ignored until
    /// the key is released, so the party cannot wake up short, slow and unable
    /// to jump out of the spawn pool.
    /// </summary>
    [HideInInspector] public bool crouchNeedsRelease;
    [HideInInspector] public bool runHeld;
    [HideInInspector] public bool jumpQueued;
    [HideInInspector] public float jumpBufferTimer;
    [HideInInspector] public bool dashQueued;
    [HideInInspector] public bool interactHeld;
    [HideInInspector] public bool interactPressed;
    [HideInInspector] public bool tongueFrozen;
    [HideInInspector] public bool groundedNow;
    [HideInInspector] public bool dialogueControl;
    [HideInInspector] public float dialogueAxis;

    /// <summary>
    /// Set by scripted sequences that must hold the body completely still (the
    /// spawn stasis crystal). The controller skips gravity, input and velocity
    /// while it is set.
    /// </summary>
    [HideInInspector] public bool frozen;

    /// <summary>
    /// Cutscene-only vertical fall mode. Unlike <see cref="frozen"/>, gravity
    /// and vertical physics remain active while player input and horizontal
    /// movement are suppressed. BridgeCutscene owns the state transition.
    /// </summary>
    [HideInInspector] public bool cutsceneFall;

    /// <summary>
    /// Set by a <see cref="WaterVolume"/> while this body overlaps it. The
    /// animator plays the wet footstep instead of the dry one, and the splash
    /// sound is owned by the volume.
    /// </summary>
    [HideInInspector] public int waterContacts;

    /// <summary>True while any water volume overlaps this body.</summary>
    public bool inWater => waterContacts > 0;

    /// <summary>
    /// Set by scripted sequences (building entrance, cutscenes). While true the
    /// normal controller ignores player input and drives this body from the
    /// scripted direction instead, using the same physical movement as a
    /// player-controlled character.
    /// </summary>
    [HideInInspector] public bool scriptedMove;

    /// <summary>World-space XZ direction requested by the active scripted route.</summary>
    [HideInInspector] public Vector3 scriptedMoveDirection;

    /// <summary>Speed for the scripted route. Negative means use the normal walk/run speed.</summary>
    [HideInInspector] public float scriptedMoveSpeed = -1f;


    [HideInInspector] public float coyoteCounter;
    [HideInInspector] public float jumpHoldTimer;
    [HideInInspector] public float dashTimer;
    [HideInInspector] public float dashCooldownTimer;
    [HideInInspector] public bool dashing;
    [HideInInspector] public float attackMoveLock;
    [HideInInspector] public float attackFacingLock;
    [HideInInspector] public float baseGravityScale;
    [HideInInspector] public bool gravityCached;

    // Moving-platform support: when the character stands on a moving object,
    // we carry it by the ground's world-space delta so it does not slide off.
    private Transform groundSupport;
    private Vector3 groundSupportLastPos;
    private bool groundSupportHasLastPos;

    // Crush detection: death only when the body is squeezed between a surface
    // above and support below, or between a moving object and an opposing wall.
    private int crushAboveContacts;
    private int crushBelowContacts;
    private bool crushMovingLeft;
    private bool crushMovingRight;
    private bool crushAnyLeft;
    private bool crushAnyRight;

    public float FacingDirection { get; set; } = 1f;
    public bool IsCrouched { get; private set; }

    public Rigidbody Body
    {
        get
        {
            if (body == null) body = GetComponent<Rigidbody>();
            return body;
        }
    }

    /// <summary>The visual root whose local pose also contains the facing mirror.</summary>
    public Transform ReplayModel
    {
        get
        {
            if (model == null) model = transform.Find("Model");
            return model;
        }
    }

    public Vector3 Position => Body.position;
    public Vector3 Velocity => Body.linearVelocity;

    /// <summary>Horizontal facing as a world-space vector (side-view only).</summary>
    public Vector3 FacingVector => new Vector3(FacingDirection >= 0f ? 1f : -1f, 0f, 0f);

    /// <summary>Used by weapon attacks (hammer) for a short, walk-safe hop.</summary>
    public void Jump(float velocityY)
    {
        Rigidbody rb = Body;
        if (rb == null) return;
        if (!rb.isKinematic)
            rb.linearVelocity = new Vector3(rb.linearVelocity.x, Mathf.Max(0f, velocityY), rb.linearVelocity.z);
        groundedNow = false;
        coyoteCounter = 0f;
        jumpHoldTimer = 0f;
    }

    /// <summary>Brakes horizontal movement after an attack connects. The controller decrements this timer.</summary>
    public void StopForAttack(float duration)
    {
        attackMoveLock = Mathf.Max(attackMoveLock, duration);
        Rigidbody rb = Body;
        if (rb != null)
        {
            Vector3 v = rb.linearVelocity;
            if (!rb.isKinematic) rb.linearVelocity = new Vector3(0f, v.y, v.z);
        }
    }

    /// <summary>Face the side-view direction of an attack without touching dialogue facing.</summary>
    public void FaceTowards(Vector3 direction)
    {
        float x = direction.x;
        if (Mathf.Abs(x) < 0.01f) return;
        FacingDirection = x >= 0f ? 1f : -1f;
        ApplyFacing();
    }

    /// <summary>Keeps movement input from flipping an attack-facing turn back.</summary>
    public void LockFacingFor(float duration)
    {
        attackFacingLock = Mathf.Max(attackFacingLock, duration);
    }

    public Collider ActiveCollider => IsCrouched && crouchCollider != null ? crouchCollider : normalCollider;

    public void SetActiveState(bool active)
    {
        bool wasActive = gameObject.activeSelf;
        if (wasActive == active) return;

        PlayerAnimator animator = GetComponent<PlayerAnimator>();

        // A body can be hidden in the middle of an attack (split/death) and
        // re-enabled later. Clear the attack pose on the way out as well as on
        // the way back in, so a held weapon cannot stay enabled while hidden or
        // return as a leftover sword/swing after a merge/revive.
        if (!active && animator != null) animator.ResetForRespawn();

        gameObject.SetActive(active);

        if (animator != null)
        {
            if (active) animator.ResetForRespawn();
            else animator.HideWeaponVisuals();
        }
    }

    public void Teleport(Vector3 position)
    {
        // Keep the full 3D position, including Z. Building interiors use depth,
        // and split/spawn logic must not snap characters back to the old Z.
        Body.position = position;
        transform.position = position;
        // Teleport is also used after a cutscene has made the body kinematic.
        // Kinematic bodies are moved by position and must not receive velocity.
        if (!Body.isKinematic) Body.linearVelocity = Vector3.zero;
        ResetGroundSupport();
    }

    public void SetCrouched(bool crouched, bool keepVerticalVelocity = false)
    {
        IsCrouched = crouched;
        ApplyColliderState(crouched);
        Rigidbody rb = Body;
        rb.position = rb.position + Vector3.up * 0.001f;
        Vector3 velocity = rb.linearVelocity;
        if (!rb.isKinematic)
            rb.linearVelocity = new Vector3(velocity.x, keepVerticalVelocity ? velocity.y : 0f, velocity.z);
    }

    private void ApplyColliderState(bool crouched)
    {
        if (crouchCollider != null)
            crouchCollider.enabled = crouched;
        if (normalCollider != null)
            normalCollider.enabled = !crouched;
    }

    public bool IsGrounded(float checkDistance, LayerMask groundMask)
    {
        Vector3 origin = groundCheck != null ? groundCheck.position : transform.position;
        float dist = checkDistance;

        Collider col = ActiveCollider;
        if (col != null)
        {
            Bounds b = col.bounds;
            origin = new Vector3(b.center.x, b.min.y + 0.02f, b.center.z);
            dist = Mathf.Max(checkDistance, 0.08f);
        }

        Transform support = null;
        float bestDistance = float.MaxValue;

        int hitCount = CastAll(origin, Vector3.down, dist, groundMask);
        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = raycastHits[i];
            Collider c = hit.collider;
            if (c == null) continue;
            if (c.transform.IsChildOf(transform)) continue;
            if (c.GetComponentInParent<CharacterBody>() != null) continue;

            if (hit.distance < bestDistance)
            {
                bestDistance = hit.distance;
                support = ResolveGroundSupport(c);
            }
        }

        // Fallback: small overlap just below collider to handle resting contacts.
        if (support == null && col != null)
        {
            Bounds b = col.bounds;
            Vector3 center = new Vector3(b.center.x, b.min.y - 0.03f, b.center.z);
            Vector3 half = new Vector3(b.extents.x * 0.95f, 0.03f, b.extents.z * 0.95f);
            int overlapCount = OverlapBox(center, half, Quaternion.identity, groundMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < overlapCount; i++)
            {
                Collider c = overlapColliders[i];
                if (c == null) continue;
                if (c.transform.IsChildOf(transform)) continue;
                if (c.GetComponentInParent<CharacterBody>() != null) continue;
                // Only a surface whose top is at (or below) the feet supports the
                // body. A floating object the body overlaps at feet height touches
                // the probe from the side; treating it as ground let the party walk
                // on thin air next to it.
                if (c.bounds.max.y > b.min.y + 0.12f) continue;
                support = ResolveGroundSupport(c);
                break;
            }
        }

        SetGroundSupport(support);
        return support != null;
    }

    private static Transform ResolveGroundSupport(Collider collider)
    {
        if (collider == null) return null;

        // Puzzle platforms move by transform, so use the mover root instead of
        // whichever child box happened to be under the feet this frame.
        MovingWaypointObject mover = collider.GetComponentInParent<MovingWaypointObject>();
        if (mover != null) return mover.transform;

        Rigidbody rb = collider.attachedRigidbody;
        if (rb != null) return rb.transform;
        return collider.transform;
    }

    private void FixedUpdate()
    {
        bool squeezedVertically = crushAboveContacts > 0 && crushBelowContacts > 0;
        bool squeezedHorizontally = (crushMovingLeft && crushAnyRight) ||
                                    (crushMovingRight && crushAnyLeft);

        if (squeezedVertically || squeezedHorizontally)
        {
            PlayerHealth health = PlayerHealth.Instance;
            if (health != null)
                health.CrushCharacter(this);
        }

        crushAboveContacts = 0;
        crushBelowContacts = 0;
        crushMovingLeft = false;
        crushMovingRight = false;
        crushAnyLeft = false;
        crushAnyRight = false;
    }

    private void OnCollisionStay(Collision collision)
    {
        if (collision.collider == null) return;
        if (collision.collider.transform.IsChildOf(transform)) return;
        if (collision.collider.GetComponentInParent<CharacterBody>() != null) return;

        bool movingSurface = IsMovingSurface(collision.collider);

        // A character holding movement against a wall used to stay suspended
        // because horizontal input kept pushing into the contact manifold.
        // Remove only velocity into vertical surfaces; gravity and jump motion
        // remain untouched so wall contact cannot support the character.
        Vector3 velocity = Body.linearVelocity;
        for (int i = 0; i < collision.contactCount; i++)
        {
            Vector3 normal = collision.GetContact(i).normal;
            if (Mathf.Abs(normal.y) > 0.35f) continue;
            Vector3 horizontalNormal = new Vector3(normal.x, 0f, normal.z).normalized;
            float intoWall = Vector3.Dot(new Vector3(velocity.x, 0f, velocity.z), horizontalNormal);
            if (intoWall < 0f)
            {
                Vector3 corrected = new Vector3(velocity.x, 0f, velocity.z) - horizontalNormal * intoWall;
                velocity.x = corrected.x;
                velocity.z = corrected.z;
            }
        }
        if (!Body.isKinematic) Body.linearVelocity = velocity;

        bool above = false;
        bool below = false;

        int count = collision.contactCount;
        for (int i = 0; i < count; i++)
        {
            ContactPoint contact = collision.GetContact(i);
            Vector3 normal = contact.normal;

            // Positive Y means the surface is below the body, negative Y means it
            // is above. A ceiling only counts as crushing when it actually
            // penetrates; merely touching a low ceiling must stay safe.
            if (normal.y > 0.5f) below = true;
            else if (normal.y < -0.5f && contact.separation < -0.001f) above = true;

            // Horizontal squeeze: a moving object pushing the body against an
            // opposite wall. The static wall itself never kills on its own.
            if (normal.x > 0.5f)
            {
                crushAnyLeft = true;
                if (movingSurface && contact.separation < -0.001f) crushMovingLeft = true;
            }
            else if (normal.x < -0.5f)
            {
                crushAnyRight = true;
                if (movingSurface && contact.separation < -0.001f) crushMovingRight = true;
            }
        }

        if (above) crushAboveContacts++;
        if (below) crushBelowContacts++;
    }

    private void ApplyNoStickMaterial()
    {
        if (noStickMaterial == null)
        {
            noStickMaterial = new PhysicsMaterial("CharacterNoStick")
            {
                dynamicFriction = 0f,
                staticFriction = 0f,
                bounciness = 0f,
                frictionCombine = PhysicsMaterialCombine.Minimum,
                bounceCombine = PhysicsMaterialCombine.Minimum
            };
        }
        Collider[] colliders = GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
            if (colliders[i] != null && !colliders[i].isTrigger)
                colliders[i].material = noStickMaterial;
    }

    private static bool IsMovingSurface(Collider collider)
    {
        if (collider == null) return false;
        if (collider.GetComponentInParent<MovingWaypointObject>() != null) return true;

        Rigidbody rb = collider.attachedRigidbody;
        return rb != null && !rb.isKinematic && rb.linearVelocity.sqrMagnitude > 0.01f;
    }

    private void SetGroundSupport(Transform support)
    {
        if (support != groundSupport)
        {
            groundSupport = support;
            groundSupportHasLastPos = false;
        }

        if (groundSupport == null) groundSupportHasLastPos = false;
    }

    /// <summary>
    /// Moves the character by the same world delta as the object it stands on.
    /// Call after grounding is known and before applying the next velocity step.
    /// </summary>
    public void ApplyGroundMotion()
    {
        if (!groundedNow || groundSupport == null)
        {
            groundSupportHasLastPos = false;
            return;
        }

        Vector3 supportPos = groundSupport.position;
        if (groundSupportHasLastPos)
        {
            Vector3 delta = supportPos - groundSupportLastPos;

            // Rising platforms used to be handled by contact only. A fast lift
            // moves further per physics step than the contact tolerance, so the
            // body lost the surface and fell through. Carry the upward delta
            // explicitly; downward motion is left to gravity/contact so standing
            // on a descending platform does not double-apply the fall.
            if (delta.y <= 0f)
            {
                // Descending (or level) ground keeps using gravity/contact.
                delta.y = 0f;
            }
            else if (Body.linearVelocity.y > 0.5f)
            {
                // The body has just jumped (or is still rising): do not drag it
                // up with the platform it is leaving.
                delta.y = 0f;
            }

            if (delta.sqrMagnitude > 0.0000001f)
                Body.position += delta;
        }

        groundSupportLastPos = supportPos;
        groundSupportHasLastPos = true;
    }

    /// <summary>Clears moving-ground memory (teleport, respawn, split/merge).</summary>
    public void ResetGroundSupport()
    {
        groundSupport = null;
        groundSupportHasLastPos = false;
    }

    public bool HasCeilingAbove(float checkDistance, LayerMask ceilingMask)
    {
        if (roofCheck == null) return false;
        int hitCount = CastAll(roofCheck.position, Vector3.up, checkDistance, ceilingMask);
        for (int i = 0; i < hitCount; i++)
        {
            Collider c = raycastHits[i].collider;
            if (c == null) continue;
            if (c.transform.IsChildOf(transform)) continue;
            if (c.GetComponentInParent<CharacterBody>() != null) continue;
            return true;
        }
        return false;
    }

    /// <summary>
    /// True when the standing collider fits where the body currently crouches.
    ///
    /// A single ray upward only covers a point of the tall model, so a crouched
    /// character could stand up through a ceiling that sat beside the ray. A
    /// solid volume check fixed that but also reported walls *beside* the body
    /// as a ceiling, which could lock the character in a crouch forever (the
    /// spawn pool is narrow enough to overlap such a box). A small grid of
    /// upward rays covers the whole standing footprint while a wall next to the
    /// character can never be hit.
    /// </summary>
    public bool CanStandUp(LayerMask ceilingMask)
    {
        if (!IsCrouched || normalCollider == null) return true;

        Collider low = crouchCollider != null ? crouchCollider : normalCollider;
        if (low == null || !low.enabled) return true;

        Vector3 lowSize = WorldBoxSize(low);
        Vector3 standSize = WorldBoxSize(normalCollider);
        float extra = standSize.y - lowSize.y;
        if (extra <= 0.02f) return true;

        Bounds lowBounds = low.bounds;
        if (lowBounds.size.y < 0.01f) return true;

        // Sample the standing footprint. Rays start just above the crouched head
        // and must reach the height the standing collider would occupy.
        float width = Mathf.Abs(standSize.x) * 0.35f;
        float depth = Mathf.Abs(standSize.z) * 0.35f;
        float distance = extra + 0.02f;
        Vector3 origin = new Vector3(lowBounds.center.x, lowBounds.max.y + 0.015f, lowBounds.center.z);

        for (int ix = -1; ix <= 1; ix++)
        {
            for (int iz = -1; iz <= 1; iz++)
            {
                Vector3 point = origin + new Vector3(width * ix, 0f, depth * iz);
                if (CeilingAt(point, distance, ceilingMask)) return false;
            }
        }

        return true;
    }

    /// <summary>One upward probe; ignores the body itself and other actors.</summary>
    private bool CeilingAt(Vector3 origin, float distance, LayerMask ceilingMask)
    {
        int hitCount = CastAll(origin, Vector3.up, distance, ceilingMask);
        for (int i = 0; i < hitCount; i++)
        {
            Collider c = raycastHits[i].collider;
            if (c == null) continue;
            if (c.transform.IsChildOf(transform)) continue;
            if (c.GetComponentInParent<CharacterBody>() != null) continue;
            // A mob standing on the character's head must not lock the crouch.
            if (c.GetComponentInParent<MobHealth>() != null) continue;
            return true;
        }
        return false;
    }

    private static Vector3 WorldBoxSize(Collider collider)
    {
        if (collider is BoxCollider box)
        {
            Vector3 scale = box.transform.lossyScale;
            return new Vector3(Mathf.Abs(box.size.x * scale.x),
                Mathf.Abs(box.size.y * scale.y),
                Mathf.Abs(box.size.z * scale.z));
        }
        return collider.bounds.size;
    }

    public bool Touches(CharacterBody other, float tolerance)
    {
        Collider mine = ActiveCollider;
        Collider theirs = other == null ? null : other.ActiveCollider;
        if (mine == null || theirs == null) return false;
        if (!mine.enabled || !theirs.enabled) return false;

        Vector3 center = mine.bounds.center;
        Vector3 halfExtents = mine.bounds.extents + Vector3.one * Mathf.Max(0f, tolerance);
        int count = OverlapBox(center, halfExtents, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            if (overlapColliders[i] == theirs) return true;
        }
        return false;
    }

    private int CastAll(Vector3 origin, Vector3 direction, float distance, LayerMask mask)
    {
        if (raycastHits == null || raycastHits.Length == 0)
            raycastHits = new RaycastHit[16];
        while (true)
        {
            int count = Physics.RaycastNonAlloc(origin, direction, raycastHits, distance,
                mask.value, QueryTriggerInteraction.Ignore);
            if (count < raycastHits.Length) return count;
            raycastHits = new RaycastHit[raycastHits.Length * 2];
        }
    }

    private int OverlapBox(Vector3 center, Vector3 halfExtents, Quaternion orientation,
        LayerMask mask, QueryTriggerInteraction query)
    {
        if (overlapColliders == null || overlapColliders.Length == 0)
            overlapColliders = new Collider[16];
        while (true)
        {
            int count = Physics.OverlapBoxNonAlloc(center, halfExtents, overlapColliders,
                orientation, mask.value, query);
            if (count < overlapColliders.Length) return count;
            overlapColliders = new Collider[overlapColliders.Length * 2];
        }
    }

    private void CacheBaseModelScale()
    {
        if (model == null) return;
        baseModelScale = model.localScale;
        baseModelScale.x = Mathf.Abs(baseModelScale.x);
        baseModelScale.y = Mathf.Abs(baseModelScale.y);
        baseModelScale.z = Mathf.Abs(baseModelScale.z);
        model.localScale = baseModelScale;
    }

    /// <summary>
    /// Old scenes used a negative X scale on the model to flip the character. That
    /// mirrors every animated child transform and visibly distorts attack clips, so
    /// any legacy flip is removed once at startup.
    /// </summary>
    private void RemoveLegacyScaleFlip()
    {
        if (model == null) return;
        Vector3 scale = model.localScale;
        if (scale.x >= 0f && scale.z >= 0f) return;
        scale.x = Mathf.Abs(scale.x);
        scale.z = Mathf.Abs(scale.z);
        model.localScale = scale;
    }

    /// <summary>Captures the authored (animator/scene) pose the mirror is built from.</summary>
    private void InitializeModelMirror()
    {
        if (model == null) return;

        authoredModelPosition = model.localPosition;
        authoredModelRotation = model.localRotation;
        authoredModelScaleX = model.localScale.x;
        lastWrittenModelPosition = authoredModelPosition;
        lastWrittenModelRotation = authoredModelRotation;
        lastWrittenModelScaleX = authoredModelScaleX;
    }

    /// <summary>
    /// Turns the character with a sprite-style mirror on the model's X axis.
    /// The characters are authored side-on, so flipping the model keeps the same
    /// side towards the camera and the animation poses read the same in both
    /// directions. The root is never rotated here: scripted building walks own
    /// the root yaw (they turn the character away from the camera) and every
    /// movement direction, including scripted routes, still updates the mirror.
    /// </summary>
    public void ApplyFacing()
    {
        if (!flipModelByFacing || model == null) return;

        // Clips without a rotation curve must not keep the pose of the previous
        // clip; the authored scene rotation is the neutral one.
        if (!scriptedMove)
            model.localRotation = baseModelRotation * Quaternion.Euler(0f, modelYawOffset, 0f);

        ApplyModelMirror();
    }

    /// <summary>
    /// The Animator writes the authored pose of <c>Model</c> (root motion baked
    /// into the clips: local position, lean and whole-body spins) before
    /// LateUpdate. A bare negative X scale only mirrors the children, not the
    /// root's own translation and rotation, so attack clips (hammer spin, sword
    /// lunge, heal roll) swung on the wrong side when the character faced left.
    /// Rebuild the mirrored pose as M · T · R · S: negate the authored X
    /// position, mirror the authored rotation (q.x, -q.y, -q.z, q.w) and flip
    /// the scale. Animator output is recognised by comparing against the values
    /// written last frame, so clips without a curve keep the last authored pose
    /// instead of being flipped twice.
    /// </summary>
    private void LateUpdate()
    {
        // Animator output and its mirror transform are frozen together. During
        // replay ACE owns the archived model transform instead of this live pass.
        if (EntityAnimationGroup.IsFrozen || !flipModelByFacing || model == null) return;

        Vector3 position = model.localPosition;
        Quaternion rotation = model.localRotation;
        Vector3 scale = model.localScale;

        if (!SamePosition(position, lastWrittenModelPosition))
            authoredModelPosition = position;
        if (!SameRotation(rotation, lastWrittenModelRotation))
            authoredModelRotation = rotation;
        if (!Mathf.Approximately(scale.x, lastWrittenModelScaleX))
            authoredModelScaleX = scale.x;

        ApplyModelMirror();
    }

    private void ApplyModelMirror()
    {
        if (model == null) return;

        bool left = FacingDirection < 0f;

        Vector3 targetPosition = left
            ? new Vector3(-authoredModelPosition.x, authoredModelPosition.y, authoredModelPosition.z)
            : authoredModelPosition;

        Quaternion targetRotation = left
            ? new Quaternion(authoredModelRotation.x, -authoredModelRotation.y,
                             -authoredModelRotation.z, authoredModelRotation.w)
            : authoredModelRotation;

        float targetScaleX = Mathf.Abs(authoredModelScaleX) * (left ? -1f : 1f);

        if (!SamePosition(model.localPosition, targetPosition))
            model.localPosition = targetPosition;
        if (!SameRotation(model.localRotation, targetRotation))
            model.localRotation = targetRotation;

        Vector3 scale = model.localScale;
        if (!Mathf.Approximately(scale.x, targetScaleX))
        {
            scale.x = targetScaleX;
            model.localScale = scale;
        }

        lastWrittenModelPosition = targetPosition;
        lastWrittenModelRotation = targetRotation;
        lastWrittenModelScaleX = targetScaleX;
    }

    private static bool SamePosition(Vector3 a, Vector3 b)
    {
        return (a - b).sqrMagnitude <= 1e-10f;
    }

    private static bool SameRotation(Quaternion a, Quaternion b)
    {
        return Mathf.Abs(Quaternion.Dot(a, b)) >= 0.9999995f;
    }

    /// <summary>
    /// Extra local Y rotation for the animated model. Used by scripted moves to
    /// face the character into/out of a building without changing gameplay facing.
    /// </summary>
    public void SetModelYawOffset(float yawDegrees)
    {
        modelYawOffset = yawDegrees;
        ApplyFacing();
    }

    /// <summary>
    /// Restores the authored root/model rotation after a scripted transition.
    /// Unlike ApplyFacing this also works when flipModelByFacing is disabled.
    /// </summary>
    public void RestoreAuthoredFacing()
    {
        modelYawOffset = 0f;
        FacingDirection = 1f;
        transform.localRotation = baseRootRotation;

        if (model != null)
        {
            model.localPosition = baseModelPosition;
            model.localRotation = baseModelRotation;
            model.localScale = baseModelScale;

            authoredModelPosition = baseModelPosition;
            authoredModelRotation = baseModelRotation;
            authoredModelScaleX = baseModelScale.x;
            lastWrittenModelPosition = baseModelPosition;
            lastWrittenModelRotation = baseModelRotation;
            lastWrittenModelScaleX = baseModelScale.x;
        }
    }

    public void SetModelVisible(bool visible)
    {
        if (model != null) model.gameObject.SetActive(visible);
    }
}


