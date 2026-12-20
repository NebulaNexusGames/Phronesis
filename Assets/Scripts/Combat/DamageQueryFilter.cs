using UnityEngine;

/// <summary>
/// Shared filter for physics overlap queries used by weapons. Vision sensors are
/// real triggers, but they must never be treated as damageable hitboxes or as
/// surfaces that stop a projectile/shockwave.
/// </summary>
public static class DamageQueryFilter
{
    // Authored actors live near z = -2 while weapon effects are spawned on the
    // z = 0 gameplay plane. A sphere on one plane misses the other entirely; the
    // old huge vision trigger happened to bridge the gap and took the hits.
    private const float SideViewHalfDepth = 3f;

    public static bool IsIgnored(Collider hit)
    {
        if (hit == null) return true;
        return hit.GetComponent<CrystalRollerVisionTrigger>() != null ||
               hit.GetComponent<LoveShardPickup>() != null;
    }

    /// <summary>
    /// Damage query that stays tight in X/Y but spans both authored Z planes,
    /// so a real melee contact hits the roller instead of an old vision proxy.
    /// </summary>
    public static Collider[] OverlapSideView(Vector3 center, float radius)
    {
        return OverlapSideView(center, new Vector3(radius, radius, SideViewHalfDepth));
    }

    /// <summary>Non-uniform variant for tall melee arcs (wide horizontally, full body vertically).</summary>
    public static Collider[] OverlapSideView(Vector3 center, Vector3 halfExtents)
    {
        // Use the caller's Z plane, not the global gameplay plane: attacks made
        // inside a building must query that building's depth slice.
        halfExtents.z = SideViewHalfDepth;
        return Physics.OverlapBox(center, halfExtents, Quaternion.identity, ~0,
            QueryTriggerInteraction.Collide);
    }
}
