using System.Collections.Generic;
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

    /// <summary>
    /// Allocation-free variant of <see cref="OverlapSideView(Vector3,float)"/>.
    /// The buffer is owned by the caller so nested queries cannot overwrite it.
    /// Returns the number of valid entries written to <paramref name="buffer"/>.
    /// </summary>
    public static int OverlapSideView(Vector3 center, float radius, ref Collider[] buffer)
    {
        return OverlapSideView(center, new Vector3(radius, radius, SideViewHalfDepth), ref buffer);
    }

    /// <summary>Allocation-free variant of <see cref="OverlapSideView(Vector3,Vector3)"/>.</summary>
    public static int OverlapSideView(Vector3 center, Vector3 halfExtents, ref Collider[] buffer)
    {
        halfExtents.z = SideViewHalfDepth;
        return OverlapBoxNonAlloc(center, halfExtents, Quaternion.identity, ~0,
            QueryTriggerInteraction.Collide, ref buffer);
    }

    /// <summary>
    /// Reusable overlap query. Grows the caller-owned buffer when the scene has
    /// more colliders than the current capacity, so no hits are ever truncated.
    /// </summary>
    public static int OverlapBoxNonAlloc(Vector3 center, Vector3 halfExtents,
        Quaternion orientation, int layerMask, QueryTriggerInteraction query,
        ref Collider[] buffer)
    {
        if (buffer == null || buffer.Length == 0) buffer = new Collider[16];
        while (true)
        {
            int count = Physics.OverlapBoxNonAlloc(center, halfExtents, buffer,
                orientation, layerMask, query);
            if (count < buffer.Length) return count;
            buffer = new Collider[buffer.Length * 2];
        }
    }

    /// <summary>
    /// Matches Physics.OverlapSphere(position, radius) in Unity 6: all layers
    /// and the global trigger-query setting, without allocating a result array.
    /// </summary>
    public static int OverlapSphereNonAlloc(Vector3 position, float radius,
        ref Collider[] buffer)
    {
        return OverlapSphereNonAlloc(position, radius, Physics.AllLayers,
            QueryTriggerInteraction.UseGlobal, ref buffer);
    }

    /// <summary>Reusable sphere overlap query with buffer growth on overflow.</summary>
    public static int OverlapSphereNonAlloc(Vector3 position, float radius, int layerMask,
        QueryTriggerInteraction query, ref Collider[] buffer)
    {
        if (buffer == null || buffer.Length == 0) buffer = new Collider[16];
        while (true)
        {
            int count = Physics.OverlapSphereNonAlloc(position, radius, buffer,
                layerMask, query);
            if (count < buffer.Length) return count;
            buffer = new Collider[buffer.Length * 2];
        }
    }

    /// <summary>
    /// Fills <paramref name="results"/> with the behaviours on the collider and
    /// its parents. Avoids the per-call array allocation of GetComponentsInParent.
    /// </summary>
    public static void GetBehaviours(Collider collider, List<MonoBehaviour> results)
    {
        results.Clear();
        if (collider != null) collider.GetComponentsInParent(false, results);
    }
}
