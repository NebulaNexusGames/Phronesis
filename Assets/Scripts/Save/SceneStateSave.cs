using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>Active/inactive state of one authored gameplay object.</summary>
[Serializable]
public class SceneObjectState
{
    public string path;
    public bool active;
}

/// <summary>Thrown/restored state of one lever.</summary>
[Serializable]
public class LeverState
{
    public string path;
    public bool active;
}

/// <summary>Position of a moving platform, so a partially travelled route survives.</summary>
[Serializable]
public class PlatformState
{
    public string path;
    public Vector3 position;
}

/// <summary>Full snapshot of a mob: where it stood, whether it was active and its HP.</summary>
[Serializable]
public class MobState
{
    public string path;
    public bool active;
    public int hp;
    public Vector3 position;
    public Quaternion rotation;
}

/// <summary>
/// Snapshot of the gameplay scene that is not owned by the player: killed mobs,
/// collected pickups, thrown levers and moving platforms. Objects are identified
/// by their hierarchy path with sibling indices, which stays stable between
/// scene loads even when several siblings share a name.
///
/// Only objects that are <em>deactivated</em> (mobs, pickups) or levers/platforms
/// are tracked. Destroyed pickups such as dropped shards are runtime loot and
/// intentionally keep their default behaviour.
/// </summary>
public static class SceneStateSave
{
    public static void Capture(Scene scene, SaveData data)
    {
        if (data == null) return;

        List<SceneObjectState> objects = new List<SceneObjectState>();
        HashSet<string> objectPaths = new HashSet<string>();

        foreach (MobHealth mob in Find<MobHealth>(scene))
            AddObject(objects, objectPaths, mob != null ? mob.gameObject : null);

        foreach (WeaponPickup pickup in Find<WeaponPickup>(scene))
        {
            if (pickup == null) continue;
            AddObject(objects, objectPaths, pickup.gameObject);
            if (pickup.DisableTarget != null)
                AddObject(objects, objectPaths, pickup.DisableTarget);
        }

        foreach (LoveShardPickup shard in Find<LoveShardPickup>(scene))
        {
            if (shard == null || shard.IsDrop) continue;
            AddObject(objects, objectPaths, shard.gameObject);
        }

        objects.Sort((a, b) => string.CompareOrdinal(a.path, b.path));
        data.sceneObjects = objects.ToArray();

        // Mobs carry much more than an active flag: their exact place and their
        // remaining HP are part of the world the player expects to find again.
        List<MobState> mobs = new List<MobState>();
        foreach (MobHealth mob in Find<MobHealth>(scene))
        {
            if (mob == null) continue;
            mobs.Add(new MobState
            {
                path = PathOf(mob.transform),
                active = mob.gameObject.activeSelf,
                hp = mob.Hp,
                position = mob.transform.position,
                rotation = mob.transform.rotation
            });
        }
        mobs.Sort((a, b) => string.CompareOrdinal(a.path, b.path));
        data.mobs = mobs.ToArray();

        List<LeverState> levers = new List<LeverState>();
        foreach (LeverController lever in Find<LeverController>(scene))
        {
            if (lever == null) continue;
            levers.Add(new LeverState { path = PathOf(lever.transform), active = lever.IsActive });
        }
        levers.Sort((a, b) => string.CompareOrdinal(a.path, b.path));
        data.levers = levers.ToArray();

        List<PlatformState> platforms = new List<PlatformState>();
        foreach (MovingWaypointObject platform in Find<MovingWaypointObject>(scene))
        {
            if (platform == null) continue;
            platforms.Add(new PlatformState
            {
                path = PathOf(platform.transform),
                position = platform.transform.position
            });
        }
        platforms.Sort((a, b) => string.CompareOrdinal(a.path, b.path));
        data.platforms = platforms.ToArray();
    }

    public static void Apply(Scene scene, SaveData data)
    {
        if (data == null) return;

        // Platforms first: when a lever turns movement on, the platform must
        // already stand at the saved point so it resumes from the right waypoint.
        if (data.platforms != null)
        {
            for (int i = 0; i < data.platforms.Length; i++)
            {
                PlatformState state = data.platforms[i];
                if (state == null || string.IsNullOrEmpty(state.path)) continue;

                MovingWaypointObject platform = Resolve(scene, state.path)?.GetComponent<MovingWaypointObject>();
                if (platform != null) platform.RestorePosition(state.position);
            }
        }

        if (data.levers != null)
        {
            for (int i = 0; i < data.levers.Length; i++)
            {
                LeverState state = data.levers[i];
                if (state == null || string.IsNullOrEmpty(state.path)) continue;

                LeverController lever = Resolve(scene, state.path)?.GetComponent<LeverController>();
                if (lever != null) lever.SetActive(state.active, false);
            }
        }

        if (data.mobs != null)
        {
            for (int i = 0; i < data.mobs.Length; i++)
            {
                MobState state = data.mobs[i];
                if (state == null || string.IsNullOrEmpty(state.path)) continue;

                GameObject target = Resolve(scene, state.path);
                if (target == null) continue;

                target.transform.SetPositionAndRotation(state.position, state.rotation);
                MobHealth mob = target.GetComponent<MobHealth>();
                if (mob != null) mob.RestoreHp(state.hp);
            }
        }

        if (data.sceneObjects != null)
        {
            for (int i = 0; i < data.sceneObjects.Length; i++)
            {
                SceneObjectState state = data.sceneObjects[i];
                if (state == null || string.IsNullOrEmpty(state.path)) continue;

                GameObject target = Resolve(scene, state.path);
                if (target != null) target.SetActive(state.active);
            }
        }
    }

    private static T[] Find<T>(Scene scene) where T : Component
    {
        T[] all = UnityEngine.Object.FindObjectsByType<T>(
            FindObjectsInactive.Include, FindObjectsSortMode.None);
        List<T> result = new List<T>(all.Length);
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] != null && all[i].gameObject.scene == scene) result.Add(all[i]);
        }
        return result.ToArray();
    }

    private static void AddObject(List<SceneObjectState> list, HashSet<string> seen, GameObject go)
    {
        if (go == null) return;
        string path = PathOf(go.transform);
        if (!seen.Add(path)) return;
        list.Add(new SceneObjectState { path = path, active = go.activeSelf });
    }

    /// <summary>"Name#sibling/Child#index" path that survives duplicate names.</summary>
    public static string PathOf(Transform transform)
    {
        if (transform == null) return string.Empty;

        List<string> parts = new List<string>(8);
        Transform current = transform;
        while (current != null)
        {
            parts.Add(current.name + "#" + current.GetSiblingIndex());
            current = current.parent;
        }
        parts.Reverse();
        return string.Join("/", parts);
    }

    private static GameObject Resolve(Scene scene, string path)
    {
        if (!scene.IsValid() || !scene.isLoaded || string.IsNullOrEmpty(path)) return null;

        string[] parts = path.Split('/');
        if (parts.Length == 0) return null;

        GameObject[] roots = scene.GetRootGameObjects();
        if (!TryParse(parts[0], out string name, out int index)) return null;
        if (index < 0 || index >= roots.Length) return null;
        if (roots[index].name != name) return null;

        Transform current = roots[index].transform;
        for (int i = 1; i < parts.Length; i++)
        {
            if (!TryParse(parts[i], out name, out index)) return null;
            if (index < 0 || index >= current.childCount) return null;

            Transform child = current.GetChild(index);
            if (child.name != name) return null;
            current = child;
        }
        return current.gameObject;
    }

    private static bool TryParse(string segment, out string name, out int index)
    {
        name = segment;
        index = -1;

        int hash = segment.LastIndexOf('#');
        if (hash <= 0) return false;

        name = segment.Substring(0, hash);
        return int.TryParse(segment.Substring(hash + 1), out index);
    }
}
