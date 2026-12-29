using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A two-link cloth strip for Blu and Love, simulated as a real double
/// pendulum instead of a scripted speed-to-angle curve.
///
/// Each link has a mass and a length; gravity, the acceleration of the anchor
/// (running, stopping, jumping, landing) and the torsional stiffness between the
/// links move them. Angular damping and air drag bleed the energy off, so the
/// cloak settles naturally when the character stands still.
///
/// The simulation runs in the character's authored (unmirrored) frame: the
/// horizontal axis follows <see cref="CharacterBody.FacingDirection"/>, so the
/// cloth always treats "forward" the same way no matter which way the model is
/// mirrored. The fixed 1/240 s substeps keep fast motion stable. Rendering then
/// applies the resulting angles as local Z rotations; the model mirror does the
/// rest, so the strip trails behind the character in both directions.
///
/// The links are also kept out of the torso colliders the character carries, so
/// the cloth drapes around the body instead of swinging through it.
/// </summary>
[DisallowMultipleComponent]
public class CloakPhysics : MonoBehaviour
{
    [Header("Chain (assign in the Inspector)")]
    [SerializeField] private Transform baseTransform;   // immovable top cube
    [SerializeField] private Transform firstPart;       // swings from base
    [SerializeField] private Transform secondPart;      // swings from first

    [Header("Physics")]
    [SerializeField, Range(0f, 30f)] private float gravity = 9.81f;
    [Tooltip("How strongly the anchor's acceleration pushes the links. A cloth is light, so it lags behind the body.")]
    [SerializeField, Range(0f, 1f)] private float pivotAccelerationScale = 0.2f;
    [Tooltip("Upper bound for the anchor acceleration fed into the simulation (units/s²).")]
    [SerializeField, Range(1f, 60f)] private float maxPivotAcceleration = 14f;
    [Tooltip("Mass of the lower link relative to the upper one.")]
    [SerializeField, Range(0.1f, 2f)] private float lowerLinkMass = 0.9f;

    [Header("Stiffness and damping")]
    [Tooltip("Torsional spring at the attachment point, pulling the first link back to its rest angle.")]
    [SerializeField, Range(0f, 40f)] private float rootStiffness = 6f;
    [Tooltip("Torsional spring between the two links. Higher makes the strip act like one stiff plank.")]
    [SerializeField, Range(0f, 80f)] private float jointStiffness = 8f;
    [SerializeField, Range(0f, 20f)] private float jointDamping = 2f;
    [SerializeField, Range(0f, 20f)] private float angularDamping = 1.2f;
    [Tooltip("Linear air drag applied to both links.")]
    [SerializeField, Range(0f, 10f)] private float airDrag = 1f;
    [Tooltip("Aerodynamic drag from moving through still air. This is what makes the strip trail behind at a steady run, not only while accelerating.")]
    [SerializeField, Range(0f, 5f)] private float airVelocityDrag = 0.6f;

    [Header("Limits")]
    [SerializeField, Range(10f, 85f)] private float maxSwayAngle = 65f;
    [SerializeField, Range(0.5f, 30f)] private float maxAngularSpeed = 14f;

    [Header("Stability")]
    [Tooltip("Simulation frequency. Fixed substeps keep the pendulum stable on slow frames.")]
    [SerializeField, Range(60, 480)] private float substepRate = 240f;
    [Tooltip("A larger per-frame anchor movement is treated as a teleport, not as motion.")]
    [SerializeField, Range(0.5f, 20f)] private float teleportDistance = 2.5f;
    [Tooltip("Low-pass rate for the anchor acceleration. Removes animation noise without delaying real motion.")]
    [SerializeField, Range(1f, 40f)] private float accelerationSmoothing = 10f;

    [Header("Torso collision")]
    [Tooltip("Keep the links outside the non-trigger colliders found under the model's Torso transform.")]
    [SerializeField] private bool collideWithTorso = true;
    [Tooltip("Half-thickness of a link in world units.")]
    [SerializeField, Range(0.01f, 0.3f)] private float collisionRadius = 0.07f;
    [Tooltip("How many points are sampled along each link.")]
    [SerializeField, Range(2, 16)] private int collisionSamplesPerLink = 6;
    [Tooltip("How many relaxation passes run per frame.")]
    [SerializeField, Range(1, 8)] private int collisionIterations = 4;
    [Tooltip("Fraction of the required correction applied per pass. Lower is softer.")]
    [SerializeField, Range(0.05f, 1f)] private float collisionResponse = 0.55f;
    [Tooltip("Character whose facing frame the simulation follows. Found automatically.")]
    [SerializeField] private CharacterBody body;

    private Transform parent;

    private Vector3 topLocalFirst;
    private Vector3 topLocalSecond;
    private Quaternion restRotFirst;
    private Quaternion restRotSecond;
    private Vector3 anchorInBaseLocal;

    // Authored rest direction of each link, expressed in the character's
    // unmirrored frame. The simulation stays in that frame, so a model mirror
    // never changes what "forward" means to the cloth.
    private float restWorldAngleFirst;
    private float restWorldAngleSecond;

    private float lengthFirst;
    private float lengthSecond;

    // Absolute angles in the authored frame (atan2 convention, measured from
    // +X) and their angular speeds.
    private float angleFirst;
    private float angleSecond;
    private float angularFirst;
    private float angularSecond;

    private Vector3 prevAnchorWorld;
    private Vector2 prevAnchorVelocity;
    private Vector2 smoothAnchorAcceleration;
    private float previousMirror = 1f;
    private bool awaitingVelocityBaseline;

    private readonly List<TorsoBox> torsoBoxes = new List<TorsoBox>();
    private Collider[] torsoColliders = System.Array.Empty<Collider>();
    private Transform torso;

    private bool ready;

    private struct TorsoBox
    {
        public Vector2 center;
        public Vector2 half;
    }

    private void Awake() => EnsureInitialized();
    private void OnEnable() => EnsureInitialized();
    private void Start() => EnsureInitialized();

    /// <summary>
    /// Awake normally builds everything, but a component added to an already
    /// loaded scene can miss that callback. LateUpdate retries so the cloak can
    /// never remain uninitialised.
    /// </summary>
    private void EnsureInitialized()
    {
        if (ready) return;

        ResolveParts();
        if (baseTransform == null || firstPart == null || parent == null) return;

        CacheRestPose();
        ResolveTorsoColliders();
        ready = true;

        // Start exactly in the authored pose, already at rest.
        angleFirst = restWorldAngleFirst;
        angleSecond = restWorldAngleSecond;
        angularFirst = 0f;
        angularSecond = 0f;
        ApplyPose(angleFirst, angleSecond);

        prevAnchorWorld = GetAnchorWorld();
        prevAnchorVelocity = Vector2.zero;
        smoothAnchorAcceleration = Vector2.zero;
        previousMirror = Mirror;
        awaitingVelocityBaseline = true;
    }

    private void ResolveParts()
    {
        if (baseTransform == null)
            baseTransform = FindChildByName(transform, "Cube (1)");
        if (firstPart == null)
            firstPart = FindChildByName(transform, "Cube (2)");
        if (secondPart == null)
            secondPart = FindChildByName(transform, "Cube");

        if (firstPart == baseTransform) firstPart = null;
        if (secondPart == baseTransform || secondPart == firstPart) secondPart = null;
        if (firstPart != null) parent = firstPart.parent;

        if (body == null) body = GetComponentInParent<CharacterBody>(true);
    }

    private static Transform FindChildByName(Transform root, string name)
    {
        if (root == null) return null;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform child = root.GetChild(i);
            if (child.name == name) return child;
            Transform nested = FindChildByName(child, name);
            if (nested != null) return nested;
        }
        return null;
    }

    private void ResolveTorsoColliders()
    {
        torso = null;
        Transform t = parent;
        while (t != null && t.name != "Torso") t = t.parent;
        torso = t;

        if (torso == null)
        {
            torsoColliders = System.Array.Empty<Collider>();
            return;
        }

        Collider[] all = torso.GetComponentsInChildren<Collider>(true);
        List<Collider> filtered = new List<Collider>(all.Length);
        for (int i = 0; i < all.Length; i++)
        {
            Collider collider = all[i];
            if (collider == null || collider.isTrigger) continue;
            // Never collide with the cloak's own chain, even if a collider is
            // ever added to it.
            if (collider.transform.IsChildOf(transform)) continue;
            filtered.Add(collider);
        }
        torsoColliders = filtered.ToArray();
    }

    private void CacheRestPose()
    {
        restRotFirst = firstPart.localRotation;
        restRotSecond = secondPart != null ? secondPart.localRotation : Quaternion.identity;

        topLocalFirst = TopEdgeLocal(firstPart);
        topLocalSecond = secondPart != null ? TopEdgeLocal(secondPart) : Vector3.zero;

        // The first link's top edge stays pinned to this point on the base.
        anchorInBaseLocal = baseTransform.InverseTransformPoint(
            firstPart.TransformPoint(topLocalFirst));

        Vector3 anchorSim = ToLocalSim(GetAnchorWorld());
        Vector3 firstDirection = ToLocalSim(firstPart.position) - anchorSim;
        restWorldAngleFirst = Mathf.Atan2(firstDirection.y, firstDirection.x);
        lengthFirst = Mathf.Max(0.05f, firstDirection.magnitude);

        if (secondPart != null)
        {
            Vector3 jointWorld = firstPart.TransformPoint(-topLocalFirst);
            Vector3 secondDirection = ToLocalSim(secondPart.position) - ToLocalSim(jointWorld);
            restWorldAngleSecond = Mathf.Atan2(secondDirection.y, secondDirection.x);
            lengthSecond = Mathf.Max(0.05f, secondDirection.magnitude);
        }
        else
        {
            restWorldAngleSecond = restWorldAngleFirst;
            lengthSecond = lengthFirst;
        }
    }

    private void LateUpdate()
    {
        // The common freeze also owns procedural cloth motion. In particular,
        // do not let unscaled UI/pause clocks drive the pendulum underneath ACE.
        if (EntityAnimationGroup.IsFrozen) return;

        if (!ready)
        {
            EnsureInitialized();
            if (!ready || firstPart == null || parent == null) return;
        }

        float dt = Mathf.Min(Time.deltaTime, 0.1f);
        if (dt <= 0f) return;

        float mirror = Mirror;
        if (!Mathf.Approximately(mirror, previousMirror))
        {
            // The model mirrored, which moves the anchor to the other side of
            // the body. That is not real motion: keep the angles and restart
            // the motion history so the jump never kicks the cloth.
            previousMirror = mirror;
            prevAnchorWorld = GetAnchorWorld();
            prevAnchorVelocity = Vector2.zero;
            smoothAnchorAcceleration = Vector2.zero;
            awaitingVelocityBaseline = true;
            return;
        }

        Vector3 anchorWorld = GetAnchorWorld();
        Vector3 anchorDelta = anchorWorld - prevAnchorWorld;

        if (anchorDelta.sqrMagnitude > teleportDistance * teleportDistance)
        {
            // Respawn, scene warp or a large animation pop: never feed that into
            // the pendulum as an acceleration spike.
            prevAnchorWorld = anchorWorld;
            prevAnchorVelocity = Vector2.zero;
            smoothAnchorAcceleration = Vector2.zero;
            awaitingVelocityBaseline = true;
            angularFirst = 0f;
            angularSecond = 0f;
            ApplyPose(angleFirst, angleSecond);
            return;
        }

        // World motion, expressed in the authored frame. Running in the facing
        // direction is always +X for the cloth, whichever way the model faces.
        Vector3 right = body != null ? body.transform.right : Vector3.right;
        float flatVelocityX = mirror * Vector3.Dot(anchorDelta / dt, right);
        Vector2 anchorVelocity = Vector2.ClampMagnitude(
            new Vector2(flatVelocityX, anchorDelta.y / dt), 60f);

        // Differentiate the *facing-frame* velocity. A direction reversal also
        // flips the model, and the world-space acceleration during that frame
        // is not real cloth motion; the facing-frame velocity stays continuous.
        Vector2 rawAcceleration = Vector2.zero;
        if (!awaitingVelocityBaseline)
            rawAcceleration = (anchorVelocity - prevAnchorVelocity) / dt;
        awaitingVelocityBaseline = false;
        rawAcceleration = Vector2.ClampMagnitude(rawAcceleration, 500f);
        prevAnchorVelocity = anchorVelocity;

        smoothAnchorAcceleration = Vector2.Lerp(
            smoothAnchorAcceleration,
            rawAcceleration,
            1f - Mathf.Exp(-accelerationSmoothing * dt));

        Vector2 pivotAcceleration = smoothAnchorAcceleration * pivotAccelerationScale;
        pivotAcceleration = Vector2.ClampMagnitude(pivotAcceleration, maxPivotAcceleration);

        float fixedStep = 1f / Mathf.Max(30f, substepRate);
        int steps = Mathf.Clamp(Mathf.CeilToInt(dt / fixedStep), 1, 8);
        float step = dt / steps;
        for (int i = 0; i < steps; i++)
            IntegrateStep(step, pivotAcceleration, anchorVelocity);

        ResolveTorsoCollisions();
        ApplyPose(angleFirst, angleSecond);

        prevAnchorWorld = anchorWorld;
    }

    private void IntegrateStep(float dt, Vector2 pivotAcceleration, Vector2 anchorVelocity)
    {
        float m1 = 1f;
        float m2 = Mathf.Max(0.05f, lowerLinkMass);

        float delta = angleFirst - angleSecond;
        float sinDelta = Mathf.Sin(delta);
        float cosDelta = Mathf.Cos(delta);

        // Two-link pendulum equations, solved as a 2x2 system for the angular
        // accelerations. a is the anchor acceleration; gravity is world-down.
        float effectiveGravity = gravity + pivotAcceleration.y;
        float a11 = (m1 + m2) * lengthFirst;
        float a12 = m2 * lengthSecond * cosDelta;
        float a21 = lengthFirst * cosDelta;
        float a22 = lengthSecond;

        float b1 = (m1 + m2) *
                   (pivotAcceleration.x * Mathf.Sin(angleFirst) -
                    effectiveGravity * Mathf.Cos(angleFirst)) -
                   m2 * lengthSecond * sinDelta * angularSecond * angularSecond;

        float b2 = pivotAcceleration.x * Mathf.Sin(angleSecond) +
                   lengthFirst * sinDelta * angularFirst * angularFirst -
                   effectiveGravity * Mathf.Cos(angleSecond);

        float determinant = a11 * a22 - a12 * a21;
        if (Mathf.Abs(determinant) < 1e-6f) return;

        // Aerodynamic drag against still air: each mass feels a force opposite
        // to its own world velocity (anchor velocity plus rotation). At a steady
        // run this is what holds the strip out behind the character.
        if (airVelocityDrag > 0f)
        {
            float sinFirst = Mathf.Sin(angleFirst);
            float cosFirst = Mathf.Cos(angleFirst);
            float sinSecond = Mathf.Sin(angleSecond);
            float cosSecond = Mathf.Cos(angleSecond);

            float anchorAlongFirst = -anchorVelocity.x * sinFirst + anchorVelocity.y * cosFirst;
            float anchorAlongSecond = -anchorVelocity.x * sinSecond + anchorVelocity.y * cosSecond;

            float q1 = -airVelocityDrag *
                (2f * anchorAlongFirst + 2f * lengthFirst * angularFirst +
                 lengthSecond * angularSecond * cosDelta);
            float q2 = -airVelocityDrag *
                (anchorAlongSecond + lengthFirst * angularFirst * cosDelta +
                 lengthSecond * angularSecond);

            b1 += q1 / lengthFirst;
            b2 += q2 / (m2 * lengthSecond);
        }

        float accelFirst = (b1 * a22 - a12 * b2) / determinant;
        float accelSecond = (a11 * b2 - a21 * b1) / determinant;

        float inertiaFirst = (m1 + m2) * lengthFirst * lengthFirst +
                             m2 * lengthSecond * lengthSecond;
        float inertiaSecond = Mathf.Max(1e-4f, m2 * lengthSecond * lengthSecond);

        // Torsional spring and damper between the two links.
        float relative = WrapAngle(angleSecond - angleFirst);
        float relativeSpeed = angularSecond - angularFirst;
        float jointTorque = jointStiffness * relative + jointDamping * relativeSpeed;
        accelFirst += jointTorque / inertiaFirst;
        accelSecond -= jointTorque / inertiaSecond;

        // Small bending stiffness at the attachment keeps the strip close to
        // the authored rest direction instead of hanging like a loose chain.
        float restDeviation = WrapAngle(angleFirst - restWorldAngleFirst);
        accelFirst -= rootStiffness * restDeviation / inertiaFirst;

        // Air drag and angular damping.
        float dampFirst = angularDamping + airDrag;
        float dampSecond = angularDamping + airDrag;
        accelFirst -= dampFirst * angularFirst;
        accelSecond -= dampSecond * angularSecond;

        angularFirst += accelFirst * dt;
        angularSecond += accelSecond * dt;
        angularFirst = Mathf.Clamp(angularFirst, -maxAngularSpeed, maxAngularSpeed);
        angularSecond = Mathf.Clamp(angularSecond, -maxAngularSpeed, maxAngularSpeed);

        angleFirst += angularFirst * dt;
        angleSecond += angularSecond * dt;

        ClampSway(ref angleFirst, ref angularFirst, restWorldAngleFirst);
        ClampSway(ref angleSecond, ref angularSecond, restWorldAngleSecond);
    }

    private void ResolveTorsoCollisions()
    {
        if (!collideWithTorso || torsoColliders == null || torsoColliders.Length == 0) return;

        RefreshTorsoBoxes();
        if (torsoBoxes.Count == 0) return;

        Vector3 anchor = ToLocalSim(GetAnchorWorld());
        Vector2 pivotFirst = new Vector2(anchor.x, anchor.y);

        for (int iteration = 0; iteration < collisionIterations; iteration++)
        {
            bool movedFirst = ResolveLink(pivotFirst, lengthFirst * 2f,
                ref angleFirst, ref angularFirst);

            Vector2 firstDirection = new Vector2(Mathf.Cos(angleFirst), Mathf.Sin(angleFirst));
            Vector2 pivotSecond = pivotFirst + firstDirection * (lengthFirst * 2f);

            bool movedSecond = ResolveLink(pivotSecond, lengthSecond * 2f,
                ref angleSecond, ref angularSecond);

            if (!movedFirst && !movedSecond) break;
        }

        ClampSway(ref angleFirst, ref angularFirst, restWorldAngleFirst);
        ClampSway(ref angleSecond, ref angularSecond, restWorldAngleSecond);
    }

    private void RefreshTorsoBoxes()
    {
        torsoBoxes.Clear();

        Vector3 rootPosition = body != null ? body.transform.position : Vector3.zero;
        Vector3 right = body != null ? body.transform.right : Vector3.right;
        float mirror = Mirror;

        for (int i = 0; i < torsoColliders.Length; i++)
        {
            Collider collider = torsoColliders[i];
            if (collider == null || !collider.enabled || collider.isTrigger) continue;
            if (!collider.gameObject.activeInHierarchy) continue;

            Bounds bounds = collider.bounds;
            Vector3 flat = bounds.center - rootPosition;
            Vector3 center = new Vector3(mirror * Vector3.Dot(flat, right), flat.y, 0f);
            Vector3 extents = bounds.extents; // world AABB: the model only mirrors/yawns
            torsoBoxes.Add(new TorsoBox
            {
                center = new Vector2(center.x, center.y),
                half = new Vector2(Mathf.Abs(extents.x), Mathf.Abs(extents.y))
            });
        }
    }

    /// <summary>
    /// Rotates one link about its pivot so its centreline leaves every torso
    /// box. Returns true when a correction was applied.
    /// </summary>
    private bool ResolveLink(Vector2 pivot, float fullLength,
        ref float angle, ref float angularSpeed)
    {
        float bestPenetration = 0f;
        float bestDelta = 0f;

        for (int sample = 0; sample < collisionSamplesPerLink; sample++)
        {
            float t = (sample + 0.5f) / collisionSamplesPerLink;
            // Skip the very top: it is pinned under the chest.
            float distance = Mathf.Lerp(fullLength * 0.2f, fullLength, t);
            Vector2 direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            Vector2 point = pivot + direction * distance;

            for (int b = 0; b < torsoBoxes.Count; b++)
            {
                TorsoBox box = torsoBoxes[b];
                Vector2 offset = point - box.center;
                float overlapX = box.half.x + collisionRadius - Mathf.Abs(offset.x);
                float overlapY = box.half.y + collisionRadius - Mathf.Abs(offset.y);
                if (overlapX <= 0f || overlapY <= 0f) continue;

                Vector2 push;
                if (overlapX < overlapY)
                    push = new Vector2((offset.x >= 0f ? 1f : -1f) * overlapX, 0f);
                else
                    push = new Vector2(0f, (offset.y >= 0f ? 1f : -1f) * overlapY);

                float penetration = push.magnitude;
                if (penetration <= bestPenetration) continue;

                // Small-angle rotation that moves this point along the push.
                float perpendicular = -direction.y * push.x + direction.x * push.y;
                bestPenetration = penetration;
                bestDelta = perpendicular / Mathf.Max(0.05f, distance);
            }
        }

        if (bestPenetration <= 0f || Mathf.Abs(bestDelta) < 1e-5f) return false;

        float maxStep = 25f * Mathf.Deg2Rad;
        float correction = Mathf.Clamp(bestDelta, -maxStep, maxStep) * collisionResponse;
        angle += correction;
        // Bleed the energy the hit would have left in the link.
        angularSpeed *= 0.5f;
        return true;
    }

    private void ClampSway(ref float angle, ref float angularSpeed, float restAngle)
    {
        float limit = maxSwayAngle * Mathf.Deg2Rad;
        float deviation = WrapAngle(angle - restAngle);

        if (deviation > limit)
        {
            angle = restAngle + limit;
            if (angularSpeed > 0f) angularSpeed = 0f;
        }
        else if (deviation < -limit)
        {
            angle = restAngle - limit;
            if (angularSpeed < 0f) angularSpeed = 0f;
        }
    }

    private static float WrapAngle(float radians)
    {
        return Mathf.DeltaAngle(0f, radians * Mathf.Rad2Deg) * Mathf.Deg2Rad;
    }

    private float Mirror => parent != null && parent.lossyScale.x < 0f ? -1f : 1f;

    /// <summary>World point in the character's unmirrored, root-relative plane.</summary>
    private Vector3 ToLocalSim(Vector3 worldPoint)
    {
        Vector3 rootPosition = body != null ? body.transform.position : Vector3.zero;
        Vector3 right = body != null ? body.transform.right : Vector3.right;
        Vector3 flat = worldPoint - rootPosition;
        float mirror = Mirror;
        return new Vector3(mirror * Vector3.Dot(flat, right), flat.y, 0f);
    }

    private Vector3 GetAnchorWorld()
    {
        return baseTransform.TransformPoint(anchorInBaseLocal);
    }

    private void ApplyPose(float firstAngle, float secondAngle)
    {
        Vector3 pivotFirst = parent.InverseTransformPoint(GetAnchorWorld());
        ApplyLink(firstPart, pivotFirst, restRotFirst,
            WrapAngle(firstAngle - restWorldAngleFirst), topLocalFirst);

        if (secondPart == null) return;
        Vector3 pivotSecond = parent.InverseTransformPoint(
            firstPart.TransformPoint(-topLocalFirst));
        ApplyLink(secondPart, pivotSecond, restRotSecond,
            WrapAngle(secondAngle - restWorldAngleSecond), topLocalSecond);
    }

    private static void ApplyLink(
        Transform part,
        Vector3 pivotLocal,
        Quaternion restRotation,
        float angle,
        Vector3 topLocal)
    {
        Quaternion rotation = Quaternion.AngleAxis(angle * Mathf.Rad2Deg, Vector3.forward) * restRotation;
        Vector3 scaledTop = Vector3.Scale(topLocal, part.localScale);
        part.localRotation = rotation;
        part.localPosition = pivotLocal - rotation * scaledTop;
    }

    private static Vector3 MeshExtents(Transform t)
    {
        MeshFilter mf = t.GetComponent<MeshFilter>();
        return mf != null && mf.sharedMesh != null
            ? mf.sharedMesh.bounds.extents
            : Vector3.one * 0.5f;
    }

    private static Vector3 TopEdgeLocal(Transform t)
    {
        Vector3 ext = MeshExtents(t);
        float rotationZ = Mathf.Abs(t.localRotation.eulerAngles.z);
        bool longAxisIsX = ext.x >= ext.y || Mathf.Abs(rotationZ - 90f) < 2f;
        return longAxisIsX ? new Vector3(ext.x, 0f, 0f) : new Vector3(0f, ext.y, 0f);
    }
}
