using UnityEngine;

/// <summary>
/// Упрощённый навмеш-модуль (runtime, без бейка):
/// проверка пола и протяжённости площадки под мобами.
/// Используйте MobNav.HasFloor / FloorExtent перед прыжком.
/// </summary>
public static class MobNav
{
    private static readonly RaycastHit[] FloorHits = new RaycastHit[32];

    /// <summary>True если под точкой есть пол в пределах maxDepth.</summary>
    public static bool HasFloor(Vector3 point, float maxDepth, LayerMask mask)
    {
        if (mask == 0) mask = ~0;
        RaycastHit[] hits = FloorHits;
        int count = Physics.RaycastNonAlloc(point, Vector3.down, hits, maxDepth, mask);
        if (count == hits.Length)
        {
            // Preserve the old all-hits behavior if the reusable buffer is full.
            hits = Physics.RaycastAll(point, Vector3.down, maxDepth, mask);
            count = hits.Length;
        }
        for (int i = 0; i < count; i++)
        {
            RaycastHit h = hits[i];
            if (h.collider == null || h.collider.isTrigger) continue;
            if (h.distance > maxDepth) continue;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Возвращает как далеко вдоль dirX от crawlPoint (точка УРОВНЯ ПОЛА чуть выше поверхности)
    /// идёт непрерывный пол. Если void раньше maxDist, вернёт расстояние до последнего твёрдого образца.
    /// step — шаг сэмплирования (0.15–0.2 рекомендуется).
    /// </summary>
    public static float FloorExtent(Vector3 crawlPoint, float dirX, float maxDist,
                                    float maxDepth, LayerMask mask, float step = 0.15f)
    {
        if (mask == 0) mask = ~0;
        if (step <= 0.02f) step = 0.15f;

        float dir = Mathf.Sign(dirX);
        float lastSolid = 0f;

        for (float d = step; d <= maxDist + step; d += step)
        {
            Vector3 p = crawlPoint + new Vector3(dir * d, 0f, 0f);
            if (!HasFloor(p, maxDepth, mask))
                return lastSolid;
            lastSolid = d;
        }
        return maxDist;
    }
}
