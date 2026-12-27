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
/// The actual bake is asynchronous and must be run by Unity Editor; this file never
/// runs in a player build.
/// </summary>
internal static class StationaryLightBaking
{
    private const string SceneFolder = "Assets/Scenes";
    private const float BakeTimeoutSeconds = 1800f;

    private static BakeJob activeBake;
    private static readonly Queue<string> pendingScenes = new Queue<string>();
    private static string originalScenePath;
    private static bool bakeAllInProgress;
    private static bool queueAdvanceScheduled;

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

    private sealed class BakeJob
    {
        public Scene Scene;
        public PreparationResult Result;
        public bool Started;
        public bool Completed;
        public bool Cancelled;
        public bool CancelRequested;
        public float StartedAt;
        public float LastProgressUpdate;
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
        if (!CanStartBake()) return;
        Scene scene = EditorSceneManager.GetActiveScene();
        if (!RequireLoaded(scene)) return;
        if (!ConfirmSaveIfNeeded(scene)) return;
        if (!ConfirmProbeCoverage(scene)) return;

        bakeAllInProgress = false;
        pendingScenes.Clear();
        originalScenePath = null;
        BeginBake(scene);
    }

    [MenuItem("Phronesis/Lighting/Cancel Bake")]
    private static void CancelBake()
    {
        if (activeBake != null)
        {
            RequestCancellation(activeBake, "user cancel");
            return;
        }
        if (bakeAllInProgress || queueAdvanceScheduled)
        {
            bakeAllInProgress = false;
            pendingScenes.Clear();
            RestoreOriginalScene();
            Debug.LogWarning("[StationaryLightBaking] Bake all queue cancelled.");
            return;
        }
        Debug.LogWarning("[StationaryLightBaking] No Phronesis bake is active.");
    }

    [MenuItem("Phronesis/Lighting/Bake All Scenes")]
    private static void BakeAllScenes()
    {
        if (!CanStartBake()) return;
        if (!EnsureNoDirtyScenes()) return;
        if (!EditorUtility.DisplayDialog(
                "Bake stationary lighting",
                "This prepares stationary lights and static mesh receivers in every top-level scene under Assets/Scenes, then runs asynchronous Unity bakes one scene at a time. Lightmap assets will be generated and scenes saved. Save your work first. Cancelling stops the queue.",
                "Bake all scenes", "Cancel")) return;

        string[] paths = GetScenePaths();
        if (paths.Length == 0)
        {
            Debug.LogWarning("[StationaryLightBaking] No top-level scenes found in Assets/Scenes.");
            return;
        }

        originalScenePath = EditorSceneManager.GetActiveScene().path;
        pendingScenes.Clear();
        for (int i = 0; i < paths.Length; i++) pendingScenes.Enqueue(paths[i]);
        bakeAllInProgress = true;
        OpenNextQueuedScene();
    }

    private static bool CanStartBake()
    {
        if (activeBake == null && !Lightmapping.isRunning && !bakeAllInProgress && !queueAdvanceScheduled)
            return true;
        Debug.LogWarning("[StationaryLightBaking] A lighting bake or queue is already active. Use Cancel Bake to stop it.");
        return false;
    }

    private static void BeginBake(Scene scene)
    {
        PreparationResult result = PrepareScene(scene);
        if (result.Lights == 0 || result.Receivers == 0)
        {
            result.Restore();
            SaveScene(scene);
            Debug.LogWarning($"[StationaryLightBaking] {scene.name} skipped: no compatible stationary lights/receivers were prepared.");
            ContinueBakeQueue();
            return;
        }
        if (result.ProbeGroups == 0)
            Debug.LogWarning($"[StationaryLightBaking] {scene.name} has no LightProbeGroup. Players and mobs may lose direct baked lighting; add probes before Play.");

        BakeJob job = new BakeJob
        {
            Scene = scene,
            Result = result,
            StartedAt = Time.realtimeSinceStartup
        };
        activeBake = job;

        try
        {
            ConfigureLightingSettings(scene);
            Lightmapping.bakeStarted += OnBakeStarted;
            Lightmapping.bakeCompleted += OnBakeCompleted;
            Lightmapping.bakeCancelled += OnBakeCancelled;
            EditorApplication.update += OnEditorUpdate;
            if (!Lightmapping.BakeAsync())
                throw new InvalidOperationException("Unity could not start the asynchronous bake.");
        }
        catch (Exception exception)
        {
            // Never roll back scene flags while Unity still owns a running job.
            if (Lightmapping.isRunning)
            {
                RequestCancellation(job, "startup error: " + exception.Message);
                return;
            }

            CleanupBakeJob();
            activeBake = null;
            result.Restore();
            SaveScene(scene);
            Debug.LogError($"[StationaryLightBaking] Could not start {scene.name}: {exception.Message}");
            if (bakeAllInProgress)
            {
                bakeAllInProgress = false;
                pendingScenes.Clear();
                RestoreOriginalScene();
            }
            else ContinueBakeQueue();
            return;
        }

        if (activeBake == job)
            Debug.Log($"[StationaryLightBaking] Started asynchronous bake for {scene.name}. The Editor remains responsive; use Cancel Bake to stop it.");
    }

    private static void OnBakeStarted()
    {
        if (activeBake != null) activeBake.Started = true;
    }

    private static void OnBakeCompleted()
    {
        if (activeBake == null) return;
        activeBake.Started = true;
        activeBake.Completed = true;
    }

    private static void OnBakeCancelled()
    {
        if (activeBake != null) activeBake.Cancelled = true;
    }

    private static void OnEditorUpdate()
    {
        BakeJob job = activeBake;
        if (job == null) return;

        float now = Time.realtimeSinceStartup;
        if (!job.Started && Lightmapping.isRunning) job.Started = true;

        // Wait until Unity has completely stopped the job before saving or
        // rolling back. A missing completion event is treated as failure.
        if (!Lightmapping.isRunning &&
            (job.Completed || job.Cancelled || job.Started || now - job.StartedAt > 5f))
        {
            FinishBake(job);
            return;
        }

        if (now - job.StartedAt > BakeTimeoutSeconds)
            RequestCancellation(job, "30-minute timeout");

        if (now - job.LastProgressUpdate < 0.25f) return;
        job.LastProgressUpdate = now;
        bool cancel = EditorUtility.DisplayCancelableProgressBar(
            "Baking stationary lighting",
            job.Scene.name,
            Mathf.Clamp01(Lightmapping.buildProgress));
        if (cancel) RequestCancellation(job, "user cancel");
    }

    private static void RequestCancellation(BakeJob job, string reason)
    {
        if (job == null || job.CancelRequested) return;
        job.CancelRequested = true;
        Debug.LogWarning($"[StationaryLightBaking] Cancelling {job.Scene.name}: {reason}.");
        try
        {
            Lightmapping.Cancel();
        }
        catch (Exception exception)
        {
            Debug.LogError($"[StationaryLightBaking] Unity could not cancel the bake: {exception.Message}");
        }
    }

    private static void FinishBake(BakeJob job)
    {
        if (activeBake != job) return;
        bool completed = !Lightmapping.isRunning && job.Completed && !job.Cancelled && !job.CancelRequested;
        CleanupBakeJob();
        activeBake = null;

        if (completed)
        {
            SaveScene(job.Scene);
            Debug.Log($"[StationaryLightBaking] Unity completed the bake job for {job.Scene.name}. Inspect the Console and Game view before Play; this is not an FPS measurement.");
        }
        else
        {
            job.Result.Restore();
            SaveScene(job.Scene);
            if (job.Cancelled || job.CancelRequested)
                Debug.LogWarning($"[StationaryLightBaking] Bake for {job.Scene.name} was cancelled. Prepared changes were rolled back; partial lightmap assets, if any, were not deleted.");
            else
                Debug.LogError($"[StationaryLightBaking] Bake for {job.Scene.name} did not complete successfully. Prepared changes were rolled back; partial lightmap assets, if any, were not deleted.");

            if (bakeAllInProgress)
            {
                bakeAllInProgress = false;
                pendingScenes.Clear();
                RestoreOriginalScene();
            }
        }

        if (bakeAllInProgress) ContinueBakeQueue();
    }

    private static void CleanupBakeJob()
    {
        Lightmapping.bakeStarted -= OnBakeStarted;
        Lightmapping.bakeCompleted -= OnBakeCompleted;
        Lightmapping.bakeCancelled -= OnBakeCancelled;
        EditorApplication.update -= OnEditorUpdate;
        EditorUtility.ClearProgressBar();
    }

    private static void ContinueBakeQueue()
    {
        if (!bakeAllInProgress || queueAdvanceScheduled) return;
        queueAdvanceScheduled = true;
        EditorApplication.delayCall += OpenNextQueuedScene;
    }

    private static void OpenNextQueuedScene()
    {
        queueAdvanceScheduled = false;
        if (!bakeAllInProgress || activeBake != null || Lightmapping.isRunning) return;
        if (pendingScenes.Count == 0)
        {
            FinishBakeAll();
            return;
        }

        string path = pendingScenes.Dequeue();
        try
        {
            Scene scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            BeginBake(scene);
        }
        catch (Exception exception)
        {
            Debug.LogError($"[StationaryLightBaking] Could not open {path}: {exception.Message}");
            bakeAllInProgress = false;
            pendingScenes.Clear();
            RestoreOriginalScene();
        }
    }

    private static void FinishBakeAll()
    {
        bakeAllInProgress = false;
        pendingScenes.Clear();
        RestoreOriginalScene();
        Debug.Log("[StationaryLightBaking] Bake all queue finished. Inspect every scene before Play; generated lighting assets must be included in the build.");
    }

    private static void RestoreOriginalScene()
    {
        string path = originalScenePath;
        originalScenePath = null;
        if (!string.IsNullOrEmpty(path) && File.Exists(path) && EditorSceneManager.GetActiveScene().path != path)
            EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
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
