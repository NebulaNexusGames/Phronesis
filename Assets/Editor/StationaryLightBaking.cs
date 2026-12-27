#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Prepares stationary authored lights for Unity's baked lighting pipeline.
/// Dynamic characters, moving platforms, UI and effects are deliberately excluded.
/// The actual bake is synchronous and must be run by Unity Editor; this file never
/// runs in a player build.
/// </summary>
internal static class StationaryLightBaking
{
    private const string SceneFolder = "Assets/Scenes";

    private static readonly HashSet<string> DynamicBehaviours = new HashSet<string>(StringComparer.Ordinal)
    {
        "MovingWaypointObject", "LeverController", "BuildingDoorTrigger",
        "ShopSellerAnimator", "TrainingDummy", "BossController", "BossArena",
        "PlayerAnimator", "CharacterBody", "CharacterGlow", "CloakPhysics",
        "Corpse", "CrystalBridge", "BridgeCutscene", "PaintingCover",
        "PressureButton", "WeaponBehaviour", "MapperBoneAnimator", "StasisSpawn",
        "DeathSceneController", "WaterVolume", "MusicNotesEffect", "LoveShardPickup",
        "WeaponPickup", "ShopEntranceController", "NPC", "CrystalFrog",
        "CrystalRoller", "PlayerHealth", "PlayerShield", "BossHealth",
        "WeaponProjectile"
    };

    private sealed class PreparationResult
    {
        public int Lights;
        public int Receivers;
        public int SkippedLights;
        public int SkippedReceivers;
        public int ProbeGroups;
        public readonly List<LightHistory> LightHistory = new List<LightHistory>();
        public readonly List<ReceiverHistory> ReceiverHistory = new List<ReceiverHistory>();

        public void Restore()
        {
            for (int i = 0; i < LightHistory.Count; i++)
            {
                LightHistory history = LightHistory[i];
                Light light = history.Light;
                if (light == null) continue;
                light.lightmapBakeType = history.BakeType;
                GameObjectUtility.SetStaticEditorFlags(light.gameObject, history.Flags);
                BakedLightMarker marker = light.GetComponent<BakedLightMarker>();
                if (!history.HadMarker && marker != null)
                    UnityEngine.Object.DestroyImmediate(marker);
                EditorUtility.SetDirty(light);
                EditorUtility.SetDirty(light.gameObject);
            }
            for (int i = 0; i < ReceiverHistory.Count; i++)
            {
                ReceiverHistory history = ReceiverHistory[i];
                if (history.GameObject == null) continue;
                GameObjectUtility.SetStaticEditorFlags(history.GameObject, history.Flags);
                EditorUtility.SetDirty(history.GameObject);
            }
        }
    }

    private sealed class LightHistory
    {
        public Light Light;
        public LightmapBakeType BakeType;
        public StaticEditorFlags Flags;
        public bool HadMarker;
    }

    private sealed class ReceiverHistory
    {
        public GameObject GameObject;
        public StaticEditorFlags Flags;
    }

    [MenuItem("Phronesis/Lighting/Audit Current Scene")]
    private static void AuditCurrentScene()
    {
        Scene scene = EditorSceneManager.GetActiveScene();
        if (!RequireLoaded(scene)) return;

        Light[] lights = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Include);
        int candidates = 0;
        int baked = 0;
        int skipped = 0;
        for (int i = 0; i < lights.Length; i++)
        {
            Light light = lights[i];
            if (light == null) continue;
            if (BakedLightMarker.IsBaked(light) || light.lightmapBakeType == LightmapBakeType.Baked)
                baked++;
            if (CanBakeLight(light)) candidates++;
            else skipped++;
        }

        Renderer[] renderers = UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include);
        int receivers = 0;
        for (int i = 0; i < renderers.Length; i++)
            if (IsCompatibleReceiver(renderers[i])) receivers++;

        int probeGroups = UnityEngine.Object.FindObjectsByType<LightProbeGroup>(FindObjectsInactive.Include).Length;
        Debug.Log($"[StationaryLightBaking] {scene.name}: lights={lights.Length}, bake candidates={candidates}, already baked={baked}, skipped={skipped}; compatible receivers={receivers}; light probe groups={probeGroups}.");
        if (probeGroups == 0)
            Debug.LogWarning("[StationaryLightBaking] No LightProbeGroup found. Add probes for players and mobs before baking; baked lights do not illuminate dynamic objects directly.");
    }

    [MenuItem("Phronesis/Lighting/Prepare Baked Lighting (Current Scene)")]
    private static void PrepareCurrentScene()
    {
        Scene scene = EditorSceneManager.GetActiveScene();
        if (!RequireLoaded(scene)) return;
        if (!ConfirmSaveIfNeeded(scene)) return;

        PreparationResult result = PrepareScene(scene);
        if (result.Lights == 0) result.Restore();
        SaveScene(scene);
        Debug.Log($"[StationaryLightBaking] Prepared {scene.name}: {result.Lights} lights, {result.Receivers} receivers, {result.SkippedLights} lights skipped, {result.SkippedReceivers} receivers skipped. Run Bake Baked Lighting before Play.");
        if (result.ProbeGroups == 0)
            Debug.LogWarning("[StationaryLightBaking] No LightProbeGroup found. Dynamic characters need baked probes to receive this lighting.");
    }

    [MenuItem("Phronesis/Lighting/Bake Baked Lighting (Current Scene)")]
    private static void BakeCurrentScene()
    {
        Scene scene = EditorSceneManager.GetActiveScene();
        if (!RequireLoaded(scene)) return;
        if (!ConfirmSaveIfNeeded(scene)) return;
        if (!ConfirmProbeCoverage(scene)) return;
        BakeScene(scene);
    }

    [MenuItem("Phronesis/Lighting/Bake All Scenes")]
    private static void BakeAllScenes()
    {
        if (Lightmapping.isRunning)
        {
            Debug.LogWarning("[StationaryLightBaking] A lighting bake is already running.");
            return;
        }
        if (!EnsureNoDirtyScenes()) return;
        if (!EditorUtility.DisplayDialog(
                "Bake stationary lighting",
                "This prepares stationary lights and static mesh receivers in every scene under Assets/Scenes, then runs a synchronous Unity bake. Lightmap assets will be generated and scenes saved. Save your work first.",
                "Bake all scenes", "Cancel")) return;

        string originalScene = EditorSceneManager.GetActiveScene().path;
        string[] paths = GetScenePaths();
        int failures = 0;
        try
        {
            for (int i = 0; i < paths.Length; i++)
            {
                Scene scene = EditorSceneManager.OpenScene(paths[i], OpenSceneMode.Single);
                if (!BakeScene(scene)) failures++;
            }
        }
        finally
        {
            if (!string.IsNullOrEmpty(originalScene) && File.Exists(originalScene))
                EditorSceneManager.OpenScene(originalScene, OpenSceneMode.Single);
        }

        Debug.Log($"[StationaryLightBaking] Bake all finished. Scenes without a successful bake: {failures}. Check the Console and inspect every scene before Play.");
    }

    private static bool BakeScene(Scene scene)
    {
        if (!RequireLoaded(scene)) return false;
        if (Lightmapping.isRunning) return false;

        PreparationResult result = PrepareScene(scene);
        if (result.Lights == 0 || result.Receivers == 0)
        {
            result.Restore();
            SaveScene(scene);
            Debug.LogWarning($"[StationaryLightBaking] {scene.name} skipped: no compatible stationary lights/receivers were prepared.");
            return false;
        }
        if (result.ProbeGroups == 0)
            Debug.LogWarning($"[StationaryLightBaking] {scene.name} has no LightProbeGroup. Players and mobs may lose direct baked lighting; add probes before Play.");

        bool success = false;
        try
        {
            ConfigureLightingSettings(scene);
            success = Lightmapping.Bake();
        }
        finally
        {
            // A failed bake must not leave the scene marked as baked without
            // valid lighting data. Successful bakes keep the prepared markers.
            if (!success) result.Restore();
        }
        SaveScene(scene);
        AssetDatabase.SaveAssets();
        if (!success)
        {
            Debug.LogError($"[StationaryLightBaking] Unity could not bake {scene.name}. Prepared changes were rolled back; no successful bake is claimed.");
            return false;
        }

        Debug.Log($"[StationaryLightBaking] Baked {scene.name}: {result.Lights} stationary lights and {result.Receivers} compatible receivers.");
        return true;
    }

    private static PreparationResult PrepareScene(Scene scene)
    {
        PreparationResult result = new PreparationResult
        {
            ProbeGroups = UnityEngine.Object.FindObjectsByType<LightProbeGroup>(FindObjectsInactive.Include).Length
        };

        Renderer[] renderers = UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include);
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (!IsCompatibleReceiver(renderer))
            {
                if (renderer is MeshRenderer) result.SkippedReceivers++;
                continue;
            }

            result.Receivers++;
            result.ReceiverHistory.Add(new ReceiverHistory
            {
                GameObject = renderer.gameObject,
                Flags = GameObjectUtility.GetStaticEditorFlags(renderer.gameObject)
            });
            SetContributeGI(renderer.gameObject);
        }

        // Do not mark lights as baked when there is no compatible receiver that
        // can actually receive their lightmap.
        if (result.Receivers == 0) return result;

        Light[] lights = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Include);
        for (int i = 0; i < lights.Length; i++)
        {
            Light light = lights[i];
            if (!CanBakeLight(light))
            {
                if (light != null) result.SkippedLights++;
                continue;
            }

            result.Lights++;
            result.LightHistory.Add(new LightHistory
            {
                Light = light,
                BakeType = light.lightmapBakeType,
                Flags = GameObjectUtility.GetStaticEditorFlags(light.gameObject),
                HadMarker = light.GetComponent<BakedLightMarker>() != null
            });
            light.lightmapBakeType = LightmapBakeType.Baked;
            SetContributeGI(light.gameObject);
            if (light.GetComponent<BakedLightMarker>() == null)
                light.gameObject.AddComponent<BakedLightMarker>();
            EditorUtility.SetDirty(light);
            EditorUtility.SetDirty(light.gameObject);
        }
        return result;
    }

    private static bool CanBakeLight(Light light)
    {
        if (light == null || !light.enabled || !light.gameObject.activeInHierarchy) return false;
        if (light.type != LightType.Point && light.type != LightType.Spot && light.type != LightType.Directional)
            return false;
        return !IsDynamic(light.transform);
    }

    private static bool IsCompatibleReceiver(Renderer renderer)
    {
        if (renderer == null || !(renderer is MeshRenderer)) return false;
        if (IsDynamic(renderer.transform) || renderer.GetComponentInParent<Canvas>(true) != null) return false;

        MeshFilter filter = renderer.GetComponent<MeshFilter>();
        Mesh mesh = filter != null ? filter.sharedMesh : null;
        if (mesh == null || mesh.uv2 == null || mesh.uv2.Length == 0) return false;

        Material[] materials = renderer.sharedMaterials;
        if (materials == null || materials.Length == 0) return false;
        for (int i = 0; i < materials.Length; i++)
            if (!SupportsLightmaps(materials[i])) return false;
        return true;
    }

    private static bool SupportsLightmaps(Material material)
    {
        if (material == null || material.shader == null) return false;
        string name = material.shader.name;
        return name == "Universal Render Pipeline/Lit" ||
               name == "Universal Render Pipeline/Simple Lit" ||
               name == "Standard" || name == "Phronesis/Crystal" ||
               name.StartsWith("Legacy Shaders/", StringComparison.Ordinal);
    }

    private static void SetContributeGI(GameObject gameObject)
    {
        StaticEditorFlags flags = GameObjectUtility.GetStaticEditorFlags(gameObject);
        if ((flags & StaticEditorFlags.ContributeGI) != 0) return;
        GameObjectUtility.SetStaticEditorFlags(gameObject, flags | StaticEditorFlags.ContributeGI);
        EditorUtility.SetDirty(gameObject);
    }

    private static bool IsDynamic(Transform transform)
    {
        for (Transform current = transform; current != null; current = current.parent)
        {
            GameObject gameObject = current.gameObject;
            if (gameObject.GetComponent<Rigidbody>() != null ||
                gameObject.GetComponent<Rigidbody2D>() != null ||
                gameObject.GetComponent<Animator>() != null ||
                gameObject.GetComponent<Animation>() != null ||
                gameObject.GetComponent<ParticleSystem>() != null ||
                IsDynamicRootName(gameObject.name)) return true;

            MonoBehaviour[] behaviours = gameObject.GetComponents<MonoBehaviour>();
            for (int i = 0; i < behaviours.Length; i++)
            {
                if (behaviours[i] != null && DynamicBehaviours.Contains(behaviours[i].GetType().Name))
                    return true;
            }
        }
        return false;
    }

    private static bool IsDynamicRootName(string name)
    {
        if (name == "Player" || name == "Boss" || name == "MechaLove" ||
            name == "BossArena" || name == "Crystals" || name == "CrystalsBridge" ||
            name == "MovingPlatforms" || name == "WeaponPreviewRig" || name == "Preview" ||
            name == "DeveloperMenu" || name == "NPC" || name == "HUD" || name == "Canvas" ||
            name == "EventSystem" || name == "Main Camera" || name == "Lightning" ||
            name == "LightShafts" || name == "[LightShafts]" || name == "ReflectionProbes" ||
            name == "[ReflectionProbes]" || name == "NormalDummy" || name == "RedDummy" ||
            name == "Corpse") return true;
        return name.StartsWith("PreviewCamera", StringComparison.Ordinal) ||
               name.StartsWith("WeaponPickup", StringComparison.Ordinal) ||
               name.StartsWith("Moving", StringComparison.Ordinal) ||
               name.StartsWith("Lever", StringComparison.Ordinal) ||
               name.StartsWith("Door", StringComparison.Ordinal) ||
               name.StartsWith("Bridge", StringComparison.Ordinal);
    }

    private static void ConfigureLightingSettings(Scene scene)
    {
        LightingSettings settings = Lightmapping.GetLightingSettingsForScene(scene);
        if (settings == null)
            settings = UnityEngine.Object.Instantiate(Lightmapping.lightingSettingsDefaults);
        settings.bakedGI = true;
#pragma warning disable 0618
        settings.autoGenerate = false;
        Lightmapping.giWorkflowMode = Lightmapping.GIWorkflowMode.OnDemand;
#pragma warning restore 0618
        Lightmapping.SetLightingSettingsForScene(scene, settings);
    }

    private static bool ConfirmProbeCoverage(Scene scene)
    {
        int groups = UnityEngine.Object.FindObjectsByType<LightProbeGroup>(FindObjectsInactive.Include).Length;
        if (groups > 0) return true;
        return EditorUtility.DisplayDialog(
            "No light probes in " + scene.name,
            "There is no LightProbeGroup. Baked lights do not illuminate dynamic players and mobs directly. Continue only if you will add and bake probes before playing.",
            "Continue without probes", "Cancel");
    }

    private static bool ConfirmSaveIfNeeded(Scene scene)
    {
        if (!scene.isDirty) return true;
        if (!EditorUtility.DisplayDialog(
                "Unsaved scene changes",
                scene.name + " has unsaved changes. Save them before preparing baked lighting?",
                "Save and continue", "Cancel")) return false;
        SaveScene(scene);
        return true;
    }

    private static bool EnsureNoDirtyScenes()
    {
        Scene[] scenes = EditorSceneManager.GetAllScenes();
        for (int i = 0; i < scenes.Length; i++)
        {
            if (!scenes[i].isDirty) continue;
            Debug.LogError("[StationaryLightBaking] Save or close unsaved scene changes before Bake All Scenes: " + scenes[i].name);
            return false;
        }
        return true;
    }

    private static bool RequireLoaded(Scene scene)
    {
        if (scene.IsValid() && scene.isLoaded) return true;
        Debug.LogError("[StationaryLightBaking] Open and load a scene first.");
        return false;
    }

    private static void SaveScene(Scene scene)
    {
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
    }

    private static string[] GetScenePaths()
    {
        List<string> paths = new List<string>(Directory.GetFiles(SceneFolder, "*.unity", SearchOption.TopDirectoryOnly));
        for (int i = 0; i < paths.Count; i++) paths[i] = paths[i].Replace('\\', '/');
        paths.Sort(StringComparer.Ordinal);
        return paths.ToArray();
    }
}
#endif
