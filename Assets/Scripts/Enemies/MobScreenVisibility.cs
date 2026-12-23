using UnityEngine;

/// <summary>
/// Keeps off-screen mob brawls non-lethal. Two mobs may still collide and push
/// each other anywhere, but damage between them only lands while both are in the
/// player's camera view. This stops the population from wiping itself out in
/// parts of the level the player has never seen.
/// </summary>
public static class MobScreenVisibility
{
    private static readonly Plane[] Planes = new Plane[6];
    private static readonly Vector3[] Corners = new Vector3[8];
    private const float Margin = 2.5f;

    public static bool CanDamageMob(Component attacker, Component victim)
    {
        // The replay camera is intentionally free to pan away from the fight;
        // it must not change whether two simulated mobs can hurt one another.
        if (ReplayManager.IsPlaying) return true;
        if (attacker == null || victim == null) return true;
        Camera camera = Camera.main;
        if (camera == null) return true;
        return IsVisible(camera, attacker) && IsVisible(camera, victim);
    }

    private static bool IsVisible(Camera camera, Component target)
    {
        Bounds bounds = new Bounds(target.transform.position, Vector3.one * 2f);
        Renderer renderer = target.GetComponentInChildren<Renderer>();
        if (renderer != null) bounds = renderer.bounds;
        Collider collider = target.GetComponentInChildren<Collider>();
        if (collider != null) bounds.Encapsulate(collider.bounds);

        bounds.Expand(Margin);

        GeometryUtility.CalculateFrustumPlanes(camera, Planes);

        Vector3 center = bounds.center;
        Vector3 extents = bounds.extents;
        int index = 0;
        for (int x = -1; x <= 1; x += 2)
        for (int y = -1; y <= 1; y += 2)
        for (int z = -1; z <= 1; z += 2)
        {
            Corners[index++] = center + new Vector3(extents.x * x, extents.y * y, extents.z * z);
        }

        for (int p = 0; p < Planes.Length; p++)
        {
            bool anyInside = false;
            for (int c = 0; c < Corners.Length; c++)
            {
                if (Planes[p].GetDistanceToPoint(Corners[c]) > 0f)
                {
                    anyInside = true;
                    break;
                }
            }
            if (!anyInside) return false;
        }

        return true;
    }
}
