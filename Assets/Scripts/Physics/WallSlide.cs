using UnityEngine;

/// <summary>
/// Physics helper that keeps characters out of level geometry.
///
/// The side-view characters are dynamic Rigidbodies driven by writing a velocity
/// every FixedUpdate, with Z movement frozen. When one is pushed into a wall
/// (a block rotated around Y, the seam between two cubes, or a dash straight
/// into a corner) the contact solver cannot always separate it: the body keeps
/// pushing on the next frame and ends up wedged. This helper probes just ahead
/// of the collider, pushes the body back out of any real side overlap and drops
/// the part of the velocity that points into the wall, so the character slides
/// along the surface instead of sticking.
///
/// Only genuine side contacts are resolved. Floors, ceilings and walkable
/// slopes are left alone: an upward depenetration used to lift the party onto
/// crates and ledges it merely bumped into, which read as walking in mid-air,
/// and a sloped pool side could wedge the body so it could not climb out.
/// </summary>
public static class WallSlide
{
    private const int OverlapBuffer = 16;
    private const float Skin = 0.04f;
    private const float MaxPush = 0.6f;

    // A contact only counts as a wall when its normal is mostly horizontal.
    // 0.45 is about 27 degrees away from straight up, so gentle ramps the
    // character can genuinely walk up are never turned into blocking walls.
    private const float MinWallNormal = 0.45f;
    private const float MinSideRatio = 0.5f;

    private static readonly Collider[] Overlaps = new Collider[OverlapBuffer];

    /// <summary>
    /// Resolves wall overlaps for one body. Call after writing the velocity for
    /// this physics step.
    /// </summary>
    /// <param name="body">The character's rigidbody.</param>
    /// <param name="collider">The active (standing or crouching) collider.</param>
    /// <param name="moveDirection">Horizontally desired direction, X only is used.</param>
    /// <param name="speed">Horizontal speed of this step (0 = only depenetrate).</param>
    /// <param name="dt">Physics step length.</param>
    /// <param name="stopIntoWall">
    /// True for characters that should stop dead against a wall (player, boss).
    /// False for rolling mobs, which keep their velocity and turn themselves.
    /// </param>
    public static bool Resolve(Rigidbody body, Collider collider, Vector3 moveDirection,
        float speed, float dt, bool stopIntoWall)
    {
        // This helper drives dynamic character bodies. Kinematic cutscene bodies
        // are moved by position and must not receive velocity writes here.
        if (body == null || body.isKinematic || collider == null || !collider.enabled) return false;

        Bounds bounds = collider.bounds;
        if (bounds.size.x < 0.001f || bounds.size.z < 0.001f) return false;

        Vector3 dir = new Vector3(moveDirection.x, 0f, 0f);
        if (dir.sqrMagnitude < 0.000001f && speed > 0.0001f)
            dir = new Vector3(body.linearVelocity.x, 0f, 0f);
        bool hasDir = dir.sqrMagnitude > 0.000001f;
        if (hasDir) dir.Normalize();

        // Probe a short distance beyond the collider in the travel direction.
        // The box is shortened vertically so a normal floor (or the platform the
        // body stands on) is never reported as a wall.
        float step = Mathf.Max(Skin, speed * Mathf.Max(0f, dt) + Skin);
        Vector3 center = bounds.center + (hasDir ? dir * (step * 0.5f) : Vector3.zero);
        Vector3 half = new Vector3(
            Mathf.Max(0.05f, bounds.extents.x * 0.8f),
            Mathf.Max(0.05f, bounds.extents.y - 0.25f),
            Mathf.Max(0.05f, bounds.extents.z * 0.8f));

        int count = Physics.OverlapBoxNonAlloc(center, half, Overlaps, Quaternion.identity,
            ~0, QueryTriggerInteraction.Ignore);

        bool resolved = false;
        for (int i = 0; i < count; i++)
        {
            Collider other = Overlaps[i];
            if (!IsWall(other, body, collider)) continue;

            if (!Physics.ComputePenetration(
                    collider, collider.transform.position, collider.transform.rotation,
                    other, other.transform.position, other.transform.rotation,
                    out Vector3 separation, out float distance))
                continue;

            // A wall's separation points sideways. A floor, a ceiling or a ramp
            // has a large vertical part and must never be answered with a
            // horizontal shove (or, worse, an upward one).
            if (Mathf.Abs(separation.x) < MinWallNormal) continue;
            if (Mathf.Abs(separation.x) < Mathf.Abs(separation.y) * MinSideRatio) continue;

            float pushAmount = Mathf.Min(distance, MaxPush);
            if (pushAmount <= 0.0001f) continue;

            // Strictly horizontal: vertical depenetration is what let the party
            // climb the side of a floating object and stand on it in mid-air.
            Vector3 push = new Vector3(Mathf.Sign(separation.x) * pushAmount, 0f, 0f);

            body.position += push;
            body.transform.position = body.position;

            if (stopIntoWall)
            {
                // Keep the tangential component (gravity, a step off the wall)
                // but never keep pressing into the surface.
                Vector3 velocity = body.linearVelocity;
                float into = velocity.x * Mathf.Sign(separation.x);
                if (into < 0f)
                {
                    velocity.x = 0f;
                    velocity.z = 0f;
                    body.linearVelocity = velocity;
                }
            }

            resolved = true;
        }

        return resolved;
    }

    private static bool IsWall(Collider other, Rigidbody body, Collider self)
    {
        if (other == null || other == self) return false;
        if (other.isTrigger) return false;
        if (other.attachedRigidbody == body) return false;
        if (other.transform.IsChildOf(self.transform)) return false;
        if (self.transform.IsChildOf(other.transform)) return false;

        // Other actors are never walls: they must be able to push past each other.
        if (other.GetComponentInParent<CharacterBody>() != null) return false;
        if (other.GetComponentInParent<MobHealth>() != null) return false;
        if (other.GetComponentInParent<PlayerHealth>() != null) return false;
        return true;
    }
}
