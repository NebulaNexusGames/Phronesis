using System.Collections.Generic;
using UnityEngine;

public class FollowCamera : MonoBehaviour
{
    public enum BorderMode
    {
        MoveCamera,
        ClampInsideScreen
    }

    [Header("Камера и поведение у границ")]
    [SerializeField] private Camera targetCamera;
    [SerializeField] private BorderMode borderMode = BorderMode.MoveCamera;

    [Header("Точка объекта — центр слежения")]
    [SerializeField] private Transform followPoint;

    [SerializeField] private float followSmoothness = 8f;
    [SerializeField] private float screenPadding = 0.1f;

    [Header("Ощущение камеры (Hollow Knight)")]
    [Tooltip("Насколько камера смотрит вперёд по ходу движения.")]
    [SerializeField] private float lookAheadX = 2.4f;
    [Tooltip("Насколько камера смотрит вверх/вниз по вертикальной скорости.")]
    [SerializeField] private float lookAheadY = 1.2f;
    [Tooltip("Скорость, с которой камера догоняет упреждение.")]
    [SerializeField] private float lookAheadSmoothness = 3.5f;
    [SerializeField] private Vector2 lookAheadLimit = new Vector2(3.6f, 2.4f);
    [Tooltip("Небольшой подъём кадра над персонажем.")]
    [SerializeField] private float verticalOffset = 0.35f;

    [Header("Collision")]
    [Tooltip("Layers the camera must not pass through. Character and trigger colliders are ignored.")]
    [SerializeField] private LayerMask collisionMask = -1;
    [SerializeField, Min(0.05f)] private float collisionRadius = 0.16f;
    [SerializeField, Min(0.1f)] private float minimumDistance = 2.2f;
    [SerializeField, Min(0f)] private float collisionPadding = 0.15f;

    private Vector2 lookAhead;
    private float baseDepth;
    private float deathPullback;
    private float deathPullbackTarget;
    private static float shakeTime;
    private static float shakeDuration;
    private static float shakeStrength;

    [Header("Dialogue Focus")]
    [SerializeField] private float focusSmoothness = 5f;
    [Tooltip("Приближать камеру, пока активна точка фокуса диалога.")]
    [SerializeField] private bool zoomOnFocus = true;
    [Tooltip("Множитель FOV/orthographicSize при диалоге. Меньше 1 = ближе.")]
    [SerializeField, Range(0.3f, 1f)] private float focusZoom = 0.8f;
    [SerializeField, Min(0f)] private float focusZoomDuration = 0.35f;

    private Rigidbody body;
    private CharacterBody followedBody;
    private RaycastHit[] collisionHits = new RaycastHit[16];
    private readonly List<Collider> colliders = new List<Collider>();
    private Bounds combinedBounds;
    private bool boundsInitialized;
    private BorderMode originalMode;
    private static Transform sharedFocusTarget;

    // All player controllers in a scene share the same camera. Keep one baseline
    // for that camera so a collision-shortened position or photo-mode movement
    // can never become the new "fully zoomed out" depth when a controller wakes.
    private static Camera sharedDepthCamera;
    private static float sharedBaseDepth;
    private static bool hasSharedBaseDepth;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetDepthBaseline()
    {
        sharedDepthCamera = null;
        sharedBaseDepth = 0f;
        hasSharedBaseDepth = false;
    }

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        followedBody = GetComponent<CharacterBody>();
        originalMode = borderMode;
        EnsureDepthBaseline();
    }

    private void OnEnable()
    {
        // Reuse the original camera depth on handoff. Re-capturing here would
        // preserve a collision zoom or photo-mode close-up forever.
        EnsureDepthBaseline();
    }

    private void EnsureDepthBaseline()
    {
        if (targetCamera == null) return;

        if (!hasSharedBaseDepth || sharedDepthCamera != targetCamera)
        {
            sharedDepthCamera = targetCamera;
            sharedBaseDepth = targetCamera.transform.position.z;
            hasSharedBaseDepth = true;
        }

        baseDepth = sharedBaseDepth;
    }

    /// <summary>
    /// Moves the Death-scene camera away from Love while Shift is held. The
    /// offset is smoothed in unscaled time by LateUpdate.
    /// </summary>
    public void SetDeathPullback(bool active, float distance)
    {
        deathPullbackTarget = active ? Mathf.Max(0f, distance) : 0f;
    }

    public void SetTemporaryMode(BorderMode mode)
    {
        borderMode = mode;
    }

    public void RestoreMode()
    {
        borderMode = originalMode;
    }

    /// <summary>
    /// Camera offset relative to the followed character root that reproduces
    /// this follow camera's framing. The replay Player camera uses it so it
    /// centers on the recorded character immediately instead of inheriting a
    /// stale live-camera distance.
    /// </summary>
    public Vector3 GetReplayFramingOffset()
    {
        EnsureDepthBaseline();
        float anchorY = followPoint != null
            ? followPoint.position.y - transform.position.y : 0f;
        return new Vector3(0f, anchorY + verticalOffset, baseDepth - transform.position.z);
    }

    public static void SetSharedFocus(Transform target)
    {
        sharedFocusTarget = target;
    }

    public static void ClearSharedFocus(Transform target = null)
    {
        if (target == null || sharedFocusTarget == target)
            sharedFocusTarget = null;
    }

    /// <summary>Drops any focus left over from a previous scene.</summary>
    public static void ResetSharedFocus()
    {
        sharedFocusTarget = null;
    }

    public static bool HasSharedFocus => sharedFocusTarget != null;

    /// <summary>
    /// Focus is only ever started by <see cref="DialogueTrigger"/>. If neither the
    /// walk-to-point phase nor the dialogue itself is running, the target is stale
    /// (its owner was disabled mid-dialogue, a scene reloaded, and so on) and must
    /// not keep the camera zoomed in forever.
    /// </summary>
    private static void ClearStaleSharedFocus()
    {
        if (sharedFocusTarget == null) return;
        if (DialogueTrigger.IsAnyApproachActive) return;
        if (DialogueUI.Instance != null && DialogueUI.Instance.IsOpen) return;
        sharedFocusTarget = null;
    }

    public void SetFocus(Transform target)
    {
        SetSharedFocus(target);
    }

    public void ClearFocus()
    {
        ClearSharedFocus();
    }

    public bool HasFocus => sharedFocusTarget != null;

    private void LateUpdate()
    {
        // Photo/pause/replay own the camera while the common freeze is active.
        // In particular, unscaled shake must not move the frozen gameplay view.
        if (EntityAnimationGroup.IsFrozen || GameFlow.Paused || GameFlow.PhotoMode ||
            PlayerShield.IsParrying) return;
        if (targetCamera == null) return;

        if (!DeathRunMode.Active)
        {
            deathPullback = 0f;
            deathPullbackTarget = 0f;
        }
        else
        {
            float presentationDelta = Time.unscaledDeltaTime;
            deathPullback = Mathf.MoveTowards(deathPullback, deathPullbackTarget,
                presentationDelta * 16f);
        }

        ClearStaleSharedFocus();

        bool focused = sharedFocusTarget != null;
        BuildingCameraZoom.SetFocus(focused && zoomOnFocus, focusZoom, focusZoomDuration);

        // BuildingArea normally drives this shared zoom, but dialogue focus must
        // work even in scenes without an interior volume.
        BuildingCameraZoom.Step(Time.deltaTime);

        if (focused)
        {
            if (borderMode == BorderMode.MoveCamera)
                MoveToFocus();
            return;
        }

        if (borderMode == BorderMode.MoveCamera)
        {
            MoveCamera();
        }
    }

    private void FixedUpdate()
    {
        if (EntityAnimationGroup.IsFrozen || GameFlow.Paused || GameFlow.PhotoMode ||
            PlayerShield.IsParrying) return;
        if (targetCamera == null) return;

        if (borderMode == BorderMode.ClampInsideScreen)
        {
            ClampToScreen();
        }
    }

    private Vector3 Anchor
    {
        get { return followPoint != null ? followPoint.position : transform.position; }
    }

    /// <summary>Adds a short camera shake (hits, heavy landings, the boss).</summary>
    public static void Shake(float strength, float duration)
    {
        if (strength <= 0f || duration <= 0f) return;
        shakeStrength = Mathf.Max(shakeStrength, strength);
        shakeDuration = Mathf.Max(shakeDuration, duration);
        shakeTime = shakeDuration;
    }

    private void MoveCamera()
    {
        Vector3 anchor = Anchor;
        Vector3 velocity = body != null ? body.linearVelocity : Vector3.zero;

        // Hollow-Knight framing: the camera leads the movement a little and
        // rises/falls with vertical speed, so a jump reads before the body
        // reaches the middle of the screen. The lead is smoothed so a quick
        // tap does not snap the frame sideways.
        Vector2 target = new Vector2(
            Mathf.Clamp(velocity.x * 0.22f, -lookAheadLimit.x, lookAheadLimit.x),
            Mathf.Clamp(velocity.y * 0.12f, -lookAheadLimit.y, lookAheadLimit.y));
        float lead = lookAheadSmoothness <= 0f ? 1f : 1f - Mathf.Exp(-lookAheadSmoothness * Time.deltaTime);
        lookAhead = Vector2.Lerp(lookAhead, target, lead);

        float deathDepthOffset = DeathRunMode.Active ? deathPullback : 0f;
        Vector3 goal = new Vector3(
            anchor.x + lookAhead.x,
            anchor.y + lookAhead.y + verticalOffset,
            baseDepth - deathDepthOffset);
        // In crouch passages preserve the authored camera depth and lower the
        // framing toward the crouched body. Collision zoom here creates an
        // extreme close-up that hides the route the player needs to see.
        bool crouched = followedBody != null && followedBody.IsCrouched;
        if (crouched)
        {
            goal.z = baseDepth - deathDepthOffset;
            goal.y = anchor.y + verticalOffset - 0.2f;
        }
        float t = followSmoothness <= 0f ? 1f : 1f - Mathf.Exp(-followSmoothness * Time.deltaTime);
        Vector3 next = Vector3.Lerp(targetCamera.transform.position, goal, t);
        // During the Death boost, do not let a platform collision cancel the
        // requested pullback. Normal gameplay keeps the existing collision logic.
        Vector3 resolved = DeathRunMode.Active && deathPullback > 0.01f
            ? next
            : ResolveCollision(anchor, next);
        targetCamera.transform.position = crouched ? next : resolved;

        ApplyShake();
    }

    /// <summary>
    /// Keeps the camera out of level geometry by pulling it towards the player
    /// along the view ray. The camera never cuts through a wall or model; it
    /// simply moves closer, then returns to its authored depth when clear.
    /// </summary>
    private Vector3 ResolveCollision(Vector3 anchor, Vector3 desired)
    {
        Vector3 delta = desired - anchor;
        float distance = delta.magnitude;
        if (distance < 0.01f) return desired;

        Vector3 direction = delta / distance;
        // Start a little away from the anchor so the character model cannot
        // trigger the cast, while still allowing a very close zoom when a wall
        // is right behind the player.
        float startOffset = Mathf.Min(1.25f, distance * 0.22f);
        Vector3 origin = anchor + direction * startOffset;
        float castDistance = distance - startOffset;
        if (castDistance <= 0.01f) return desired;

        int hitCount;
        while (true)
        {
            hitCount = Physics.SphereCastNonAlloc(origin, collisionRadius, direction,
                collisionHits, castDistance, collisionMask, QueryTriggerInteraction.Ignore);
            if (hitCount < collisionHits.Length) break;
            collisionHits = new RaycastHit[collisionHits.Length * 2];
        }

        float nearest = float.MaxValue;
        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = collisionHits[i];
            Collider collider = hit.collider;
            if (collider == null || collider.isTrigger) continue;
            // Ignore the followed hierarchy itself even if a visual child has a
            // collider without CharacterBody/PlayerHealth on that child.
            if (IsFollowedCharacterCollider(collider)) continue;
            // Nearby actors must not force the camera into an extreme close-up.
            if (collider.GetComponentInParent<CharacterBody>() != null) continue;
            if (collider.GetComponentInParent<PlayerHealth>() != null) continue;
            if (collider.GetComponentInParent<MobHealth>() != null) continue;
            if (collider.GetComponentInParent<BossHealth>() != null) continue;
            if (hit.distance < nearest) nearest = hit.distance;
        }

        if (nearest == float.MaxValue) return desired;

        float allowed = Mathf.Clamp(startOffset + nearest - collisionPadding,
            Mathf.Min(minimumDistance, distance), distance);
        return anchor + direction * allowed;
    }

    private bool IsFollowedCharacterCollider(Collider collider)
    {
        Transform colliderTransform = collider.transform;
        if (colliderTransform == transform || colliderTransform.IsChildOf(transform)) return true;
        return body != null && collider.attachedRigidbody == body;
    }

    private void ApplyShake()
    {
        if (shakeTime <= 0f) return;

        shakeTime = Mathf.Max(0f, shakeTime - Time.unscaledDeltaTime);
        float falloff = shakeDuration > 0f ? shakeTime / shakeDuration : 0f;
        float amount = shakeStrength * falloff * falloff;
        if (amount <= 0f) return;

        Vector2 offset = Random.insideUnitCircle * amount;
        targetCamera.transform.position += new Vector3(offset.x, offset.y, 0f);
    }

    private void MoveToFocus()
    {
        Vector3 anchor = sharedFocusTarget.position;
        Vector3 goal = new Vector3(anchor.x, anchor.y, baseDepth);
        float t = focusSmoothness <= 0f ? 1f : 1f - Mathf.Exp(-focusSmoothness * Time.deltaTime);
        Vector3 next = Vector3.Lerp(targetCamera.transform.position, goal, t);
        targetCamera.transform.position = ResolveCollision(anchor, next);
    }

    private void ClampToScreen()
    {
        RefreshBounds();

        Vector3 anchor = Anchor;
        Transform camT = targetCamera.transform;
        Vector3 localAnchor = camT.InverseTransformPoint(anchor);
        float depth = Mathf.Max(Mathf.Abs(localAnchor.z), 0.01f);

        float halfHeight = targetCamera.orthographic
            ? targetCamera.orthographicSize
            : Mathf.Tan(targetCamera.fieldOfView * 0.5f * Mathf.Deg2Rad) * depth;
        float halfWidth = halfHeight * targetCamera.aspect;

        float marginX = boundsInitialized ? combinedBounds.extents.x : 0f;
        float marginY = boundsInitialized ? combinedBounds.extents.y : 0f;
        marginX += screenPadding;
        marginY += screenPadding;

        float minX = camT.position.x - halfWidth + marginX;
        float maxX = camT.position.x + halfWidth - marginX;
        float minY = camT.position.y - halfHeight + marginY;
        float maxY = camT.position.y + halfHeight - marginY;

        Vector3 pos = body != null ? body.position : anchor;
        Vector3 vel = body != null ? body.linearVelocity : Vector3.zero;

        if (pos.x < minX) { pos.x = minX; if (vel.x < 0f) vel.x = 0f; }
        else if (pos.x > maxX) { pos.x = maxX; if (vel.x > 0f) vel.x = 0f; }

        if (pos.y < minY) { pos.y = minY; if (vel.y < 0f) vel.y = 0f; }
        else if (pos.y > maxY) { pos.y = maxY; if (vel.y > 0f) vel.y = 0f; }

        if (body != null)
        {
            body.position = pos;
            // Cutscenes and photo mode may pin a character with a kinematic
            // Rigidbody. Position can still be clamped, but Unity ignores
            // velocity writes on that body and logs a warning.
            if (!body.isKinematic) body.linearVelocity = vel;
        }
        transform.position = new Vector3(pos.x, pos.y, anchor.z);
    }

    private void RefreshBounds()
    {
        GetComponentsInChildren(colliders);
        boundsInitialized = false;
        for (int i = 0; i < colliders.Count; i++)
        {
            Collider col = colliders[i];
            if (col == null || !col.enabled || !col.gameObject.activeInHierarchy) continue;
            if (!boundsInitialized)
            {
                combinedBounds = col.bounds;
                boundsInitialized = true;
            }
            else
            {
                combinedBounds.Encapsulate(col.bounds);
            }
        }
    }
}


