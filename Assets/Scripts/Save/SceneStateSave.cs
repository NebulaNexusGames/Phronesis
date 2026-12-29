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

/// <summary>
/// Persistent state of an authored bridge. The two bridge scripts use different
/// models, so both kinds are stored under the same save array.
/// </summary>
[Serializable]
public class BridgeState
{
    public string path;
    /// <summary>True once the first Mecha Love bridge cutscene has started.</summary>
    public bool cutscenePlayed;
    public bool broken;
    public bool repaired;
    /// <summary>State of the later CrystalBridge collapse.</summary>
    public bool collapsed;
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
    public bool spawned;
    public string saveId;
    public float scale = 0.8f;
}

/// <summary>
/// Snapshot of the gameplay scene that is not owned by the player: killed mobs,
/// collected pickups, thrown levers, moving platforms and bridge states. Objects
/// are identified by name-based hierarchy paths, with occurrence markers only
/// for duplicate names.
///
/// Only objects that are <em>deactivated</em> (mobs, pickups) or levers/platforms/
/// bridges are tracked. Destroyed pickups such as dropped shards are runtime loot
/// and intentionally keep their default behaviour.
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
            CrystalFrog frog = mob.GetComponent<CrystalFrog>();
            MobState state = new MobState
            {
                path = PathOf(mob.transform),
                active = mob.gameObject.activeSelf,
                hp = mob.Hp,
                position = mob.transform.position,
                rotation = mob.transform.rotation
            };
            if (frog != null && frog.IsSpawnedChild)
            {
                state.spawned = true;
                state.saveId = frog.EnsureSpawnedSaveId();
                state.scale = Mathf.Abs(mob.transform.localScale.x);
            }
            mobs.Add(state);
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

        List<BridgeState> bridges = new List<BridgeState>();
        foreach (BridgeCutscene cutscene in Find<BridgeCutscene>(scene))
        {
            if (cutscene == null) continue;
            bridges.Add(new BridgeState
            {
                path = PathOf(cutscene.transform),
                cutscenePlayed = cutscene.HasPlayed,
                broken = cutscene.BridgeBroken,
                repaired = cutscene.BridgeRepaired
            });
        }
        foreach (CrystalBridge bridge in Find<CrystalBridge>(scene))
        {
            if (bridge == null) continue;
            string path = PathOf(bridge.transform);
            BridgeState state = bridges.Find(item => item.path == path);
            if (state == null)
            {
                state = new BridgeState { path = path };
                bridges.Add(state);
            }
            state.collapsed = bridge.Collapsed;
        }
        bridges.Sort((a, b) => string.CompareOrdinal(a.path, b.path));
        data.bridges = bridges.ToArray();
    }

    public static void Apply(Scene scene, SaveData data)
    {
        if (data == null) return;

        // Bridges must be restored before the first gameplay Update. In
        // particular, a consumed cutscene must not get a second chance to start
        // while the party is being teleported back to its respawn point.
        if (data.bridges != null)
        {
            for (int i = 0; i < data.bridges.Length; i++)
            {
                BridgeState state = data.bridges[i];
                if (state == null || string.IsNullOrEmpty(state.path)) continue;
                GameObject target = Resolve(scene, state.path);
                if (target == null) continue;

                BridgeCutscene cutscene = target.GetComponent<BridgeCutscene>();
                if (cutscene != null)
                    cutscene.RestoreState(state.cutscenePlayed, state.broken, state.repaired);

                CrystalBridge bridge = target.GetComponent<CrystalBridge>();
                if (bridge != null) bridge.RestoreCollapsed(state.collapsed);
            }
        }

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

        HashSet<Transform> mobTransforms = new HashSet<Transform>();
        if (data.mobs != null)
        {
            CrystalFrog[] frogs = Find<CrystalFrog>(scene);
            Dictionary<string, CrystalFrog> spawnedChildren =
                new Dictionary<string, CrystalFrog>(StringComparer.Ordinal);
            for (int i = 0; i < frogs.Length; i++)
            {
                CrystalFrog frog = frogs[i];
                if (frog == null || !frog.IsSpawnedChild || string.IsNullOrEmpty(frog.SpawnedSaveId)) continue;
                if (!spawnedChildren.ContainsKey(frog.SpawnedSaveId))
                    spawnedChildren.Add(frog.SpawnedSaveId, frog);
            }

            CrystalFrog restoreFactory = null;
            bool searchedForFactory = false;
            for (int i = 0; i < data.mobs.Length; i++)
            {
                MobState state = data.mobs[i];
                if (state == null) continue;

                GameObject target = null;
                if (state.spawned && !string.IsNullOrEmpty(state.saveId))
                {
                    if (!spawnedChildren.TryGetValue(state.saveId, out CrystalFrog frog) || frog == null)
                    {
                        if (!searchedForFactory)
                        {
                            searchedForFactory = true;
                            for (int j = 0; j < frogs.Length; j++)
                            {
                                if (frogs[j] == null || !frogs[j].IsMother) continue;
                                restoreFactory = frogs[j];
                                break;
                            }
                        }

                        if (restoreFactory != null)
                        {
                            float scale = state.scale > 0.001f ? state.scale : 0.8f;
                            frog = restoreFactory.CreateRestoredChild(
                                state.position, state.rotation, scale, state.saveId);
                            if (frog != null) spawnedChildren[state.saveId] = frog;
                        }
                    }
                    if (frog != null) target = frog.gameObject;
                }
                else
                {
                    target = Resolve(scene, state.path);
                }

                if (target == null) continue;
                MobHealth mob = target.GetComponent<MobHealth>();
                if (mob == null) continue;

                mobTransforms.Add(target.transform);
                target.transform.SetPositionAndRotation(state.position, state.rotation);
                if (state.spawned)
                {
                    float scale = state.scale > 0.001f ? state.scale : 0.8f;
                    target.transform.localScale = Vector3.one * scale;
                }
                mob.RestoreHp(state.hp);
                target.SetActive(state.active);
            }
        }

        if (data.sceneObjects != null)
        {
            for (int i = 0; i < data.sceneObjects.Length; i++)
            {
                SceneObjectState state = data.sceneObjects[i];
                if (state == null || string.IsNullOrEmpty(state.path)) continue;

                GameObject target = Resolve(scene, state.path);
                if (target == null) continue;
                if (mobTransforms.Contains(target.transform) || target.GetComponent<MobHealth>() != null) continue;
                target.SetActive(state.active);
            }
        }
    }

    private static T[] Find<T>(Scene scene) where T : Component
    {
        T[] all = UnityEngine.Object.FindObjectsByType<T>(
            FindObjectsInactive.Include);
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

    /// <summary>Builds a stable name path, adding an occurrence only for duplicate names.</summary>
    public static string PathOf(Transform transform)
    {
        if (transform == null) return string.Empty;

        List<string> parts = new List<string>(8);
        Transform current = transform;
        while (current != null)
        {
            parts.Add(PathSegment(current));
            current = current.parent;
        }
        parts.Reverse();
        return string.Join("/", parts);
    }

    private static string PathSegment(Transform transform)
    {
        string name = transform.name;
        int occurrence = 0;
        int matches = 0;

        if (transform.parent != null)
        {
            Transform parent = transform.parent;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform sibling = parent.GetChild(i);
                if (sibling.name != name) continue;
                if (sibling == transform) occurrence = matches;
                matches++;
            }
        }
        else
        {
            Scene ownerScene = transform.gameObject.scene;
            if (ownerScene.IsValid() && ownerScene.isLoaded)
            {
                GameObject[] roots = ownerScene.GetRootGameObjects();
                for (int i = 0; i < roots.Length; i++)
                {
                    if (roots[i].name != name) continue;
                    if (roots[i].transform == transform) occurrence = matches;
                    matches++;
                }
            }
        }

        return matches > 1 ? name + "@" + occurrence : name;
    }

    private static GameObject Resolve(Scene scene, string path)
    {
        if (!scene.IsValid() || !scene.isLoaded || string.IsNullOrEmpty(path)) return null;

        string[] parts = path.Split('/');
        if (parts.Length == 0) return null;

        GameObject[] roots = scene.GetRootGameObjects();
        Transform current = ResolveRoot(roots, parts[0]);
        if (current == null) return null;

        for (int i = 1; i < parts.Length; i++)
        {
            current = ResolveChild(current, parts[i]);
            if (current == null) return null;
        }
        return current.gameObject;
    }

    private static Transform ResolveRoot(GameObject[] roots, string segment)
    {
        if (TryParseSuffix(segment, '@', out string name, out int occurrence))
        {
            Transform root = FindRoot(roots, name, occurrence);
            if (root != null) return root;
        }

        // Older saves stored the absolute root sibling index after '#'. Prefer a
        // matching name now, but retain the old index as a last-resort fallback.
        if (TryParseSuffix(segment, '#', out name, out int oldIndex))
        {
            int matches = CountRoots(roots, name);
            if (matches == 1) return FindRoot(roots, name, 0);
            if (matches > 1)
            {
                if (oldIndex >= 0 && oldIndex < roots.Length && roots[oldIndex].name == name)
                    return roots[oldIndex].transform;
                return FindRoot(roots, name, 0);
            }
            return oldIndex >= 0 && oldIndex < roots.Length ? roots[oldIndex].transform : null;
        }

        return FindRoot(roots, segment, 0);
    }

    private static Transform ResolveChild(Transform parent, string segment)
    {
        if (TryParseSuffix(segment, '@', out string name, out int occurrence))
        {
            Transform child = FindChild(parent, name, occurrence);
            if (child != null) return child;
        }

        // Legacy child suffixes were absolute sibling indices, not occurrences
        // among equal names. Resolve by name first so inserted siblings don't
        // redirect a save to an unrelated object.
        if (TryParseSuffix(segment, '#', out name, out int oldIndex))
        {
            int matches = CountChildren(parent, name);
            if (matches == 1) return FindChild(parent, name, 0);
            if (matches > 1)
            {
                if (oldIndex >= 0 && oldIndex < parent.childCount && parent.GetChild(oldIndex).name == name)
                    return parent.GetChild(oldIndex);
                return FindChild(parent, name, 0);
            }
            return oldIndex >= 0 && oldIndex < parent.childCount ? parent.GetChild(oldIndex) : null;
        }

        return FindChild(parent, segment, 0);
    }

    private static Transform FindRoot(GameObject[] roots, string name, int occurrence)
    {
        if (occurrence < 0) return null;
        int match = 0;
        for (int i = 0; i < roots.Length; i++)
        {
            if (roots[i].name != name) continue;
            if (match == occurrence) return roots[i].transform;
            match++;
        }
        return null;
    }

    private static int CountRoots(GameObject[] roots, string name)
    {
        int count = 0;
        for (int i = 0; i < roots.Length; i++)
            if (roots[i].name == name) count++;
        return count;
    }

    private static Transform FindChild(Transform parent, string name, int occurrence)
    {
        if (parent == null || occurrence < 0) return null;
        int match = 0;
        for (int i = 0; i < parent.childCount; i++)
        {
            Transform child = parent.GetChild(i);
            if (child.name != name) continue;
            if (match == occurrence) return child;
            match++;
        }
        return null;
    }

    private static int CountChildren(Transform parent, string name)
    {
        int count = 0;
        if (parent == null) return count;
        for (int i = 0; i < parent.childCount; i++)
            if (parent.GetChild(i).name == name) count++;
        return count;
    }

    private static bool TryParseSuffix(string segment, char marker, out string name, out int index)
    {
        name = segment;
        index = -1;
        if (string.IsNullOrEmpty(segment)) return false;

        int split = segment.LastIndexOf(marker);
        if (split <= 0 || split >= segment.Length - 1) return false;
        if (!int.TryParse(segment.Substring(split + 1), out index) || index < 0) return false;

        name = segment.Substring(0, split);
        return true;
    }

}
