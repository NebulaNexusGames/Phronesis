using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;

[Serializable]
public sealed class ACEReplayClipData
{
    public int version = 2;
    public string title = "";
    public string createdUtc = "";
    public string sceneName = "";
    public float sampleInterval = 0.2f;
    public float duration;
    // Version 1 stored a single scene directly on this object. Keep these
    // fields so existing .ace archives remain readable.
    public ACEReplayActorTrack[] actors = Array.Empty<ACEReplayActorTrack>();
    public ACEReplayAudioEvent[] audioEvents = Array.Empty<ACEReplayAudioEvent>();
    public ACEReplaySceneSegmentData[] segments = Array.Empty<ACEReplaySceneSegmentData>();

    public int SegmentCount => segments != null && segments.Length > 0 ? segments.Length : 1;

    public ACEReplaySceneSegmentData GetSegment(int index)
    {
        if (segments != null && segments.Length > 0)
            return index >= 0 && index < segments.Length ? segments[index] : null;
        if (version == 1 && index == 0)
        {
            return new ACEReplaySceneSegmentData
            {
                sceneName = sceneName,
                sampleInterval = sampleInterval,
                duration = duration,
                actors = actors ?? Array.Empty<ACEReplayActorTrack>(),
                audioEvents = audioEvents ?? Array.Empty<ACEReplayAudioEvent>()
            };
        }
        return null;
    }

    public float GetSegmentStartTime(int index)
    {
        float start = 0f;
        for (int i = 0; i < index; i++)
        {
            ACEReplaySceneSegmentData segment = GetSegment(i);
            if (segment != null) start += Mathf.Max(0f, segment.duration);
        }
        return start;
    }

    /// <summary>Total playable clip duration across all scene segments.</summary>
    public float GetTotalDuration()
    {
        if (duration > 0f) return duration;
        float total = 0f;
        for (int i = 0; i < SegmentCount; i++)
        {
            ACEReplaySceneSegmentData segment = GetSegment(i);
            if (segment != null) total += Mathf.Max(0f, segment.duration);
        }
        return total;
    }

    public string GetRouteLabel()
    {
        List<string> route = new List<string>();
        for (int i = 0; i < SegmentCount; i++)
        {
            ACEReplaySceneSegmentData segment = GetSegment(i);
            if (segment != null && (route.Count == 0 || route[route.Count - 1] != segment.sceneName))
                route.Add(segment.sceneName);
        }
        return string.Join(" → ", route);
    }
}

[Serializable]
public sealed class ACEReplaySceneSegmentData
{
    public string sceneName = "";
    public float sampleInterval = 0.2f;
    public float duration;
    public ACEReplayActorTrack[] actors = Array.Empty<ACEReplayActorTrack>();
    public ACEReplayAudioEvent[] audioEvents = Array.Empty<ACEReplayAudioEvent>();
    public ACEReplayFxEvent[] fxEvents = Array.Empty<ACEReplayFxEvent>();
}

[Serializable]
public sealed class ACEReplayAudioEvent
{
    public int frameIndex;
    public string clipName = "";
    public Vector3 position;
    public float volume = 1f;
    public float pitch = 1f;
    public float spatialBlend;
    public float maxDistance = 32f;
}

[Serializable]
public sealed class ACEReplayFxEvent
{
    public int frameIndex;
    public string spriteName = "";
    public Vector3 position;
    public Color color = Color.white;
    public float startScale;
    public float endScale;
    public float duration;
    public float spin;
    public float angle;
    public int sortingOrder;
}

/// <summary>Transient visual FX spawn collected during the current capture.</summary>
public sealed class ACEReplayFxCapture
{
    public float elapsedTime;
    public string spriteName = "";
    public Vector3 position;
    public Color color = Color.white;
    public float startScale;
    public float endScale;
    public float duration;
    public float spin;
    public float angle;
    public int sortingOrder;
}

/// <summary>Transient sound event collected during the current capture.</summary>
public sealed class ACEReplayAudioCapture
{
    public float elapsedTime;
    public string clipName = "";
    public Vector3 position;
    public float volume = 1f;
    public float pitch = 1f;
    public float spatialBlend;
    public float maxDistance = 32f;
}

[Serializable]
public sealed class ACEReplayActorTrack
{
    public string actorId = "";
    public string actorName = "";
    // Controller identity exported alongside the track so playback can rebuild
    // a dynamically added/replaced Animator (corpse rigs) after a scene load.
    public string animatorControllerName = "";
    public int firstFrameIndex;
    public bool instantiated;
    public int deletedFrame = -1;
    public ACEReplay.FrameData[] frames = Array.Empty<ACEReplay.FrameData>();
}

[Serializable]
public sealed class ACEReplayClipSummary
{
    public string filePath = "";
    public string title = "";
    public string createdUtc = "";
    public string sceneName = "";
    public string route = "";
    public float duration;
    public long fileSize;
}

/// <summary>
/// Persistent archive for ACE's own sampled actor tracks. Playback is hydrated
/// back into ACE Replay.Record components and advanced by ACE ReplayManager.
/// </summary>
public static class ACEReplayArchive
{
    private const int CurrentVersion = 2;
    private const string ReplayDirectoryName = "ACEReplays";
    private const string ReplayExtension = ".ace";

    private static ACEReplayClipData pendingReplay;
    private static int pendingReplaySegmentIndex;

    public static string ReplayDirectory =>
        Path.Combine(Application.persistentDataPath, ReplayDirectoryName);

    public static bool HasPendingReplay => pendingReplay != null;

    public static bool IsSupportedScene(string sceneName)
    {
        return sceneName == "Prototype" ||
               sceneName == "Death" ||
               sceneName == "PrototypeTestLvl" ||
               sceneName == "GameTestScene";
    }

    public static bool Save(ACEReplay.ReplayManager manager, string sceneName,
        out ACEReplayClipSummary summary, out string error)
    {
        return Save(manager, sceneName, null, 0f, out summary, out error);
    }

    public static bool Save(ACEReplay.ReplayManager manager, string sceneName,
        IList<ACEReplayAudioCapture> audioCaptures, float captureElapsedTime,
        out ACEReplayClipSummary summary, out string error)
    {
        summary = null;
        if (!TryCreateSegment(manager, sceneName, audioCaptures, null, captureElapsedTime,
                out ACEReplaySceneSegmentData segment, out error))
            return false;
        return SaveSegments(new[] { segment }, out summary, out error);
    }

    /// <summary>Builds one immutable scene segment without writing it to disk.</summary>
    public static bool TryCreateSegment(ACEReplay.ReplayManager manager, string sceneName,
        IList<ACEReplayAudioCapture> audioCaptures, IList<ACEReplayFxCapture> fxCaptures,
        float captureElapsedTime,
        out ACEReplaySceneSegmentData segment, out string error)
    {
        segment = null;
        error = null;
        if (manager == null)
        {
            error = "ACE Replay is not available in this scene.";
            return false;
        }
        if (!IsSupportedScene(sceneName))
        {
            error = "This scene is not supported by the ACE replay recorder.";
            return false;
        }

        int frameCount = manager.GetReplayLength();
        if (frameCount < 2)
        {
            error = "Play for a moment before saving a replay.";
            return false;
        }

        List<ACEReplayActorTrack> tracks = new List<ACEReplayActorTrack>();
        HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < manager.records.Count; i++)
        {
          try
          {
            ACEReplay.Record record = manager.records[i];
            // Destroyed records still expose managed frames, but must never
            // have Unity properties (gameObject/transform) touched on them.
            if (ReferenceEquals(record, null) || record.GetLength() < 2)
                continue;

            bool alive = record != null;
            string actorId = !string.IsNullOrEmpty(record.cachedActorId)
                ? record.cachedActorId
                : alive ? StableActorId(record.transform) : string.Empty;
            if (string.IsNullOrEmpty(actorId) || !ids.Add(actorId)) continue;

            ACEReplay.FrameData[] frames = record.ExportFrameData();
            if (frames == null || frames.Length < 2) continue;

            string actorName = !string.IsNullOrEmpty(record.cachedActorName)
                ? record.cachedActorName
                : alive ? record.gameObject.name : string.Empty;

            tracks.Add(new ACEReplayActorTrack
            {
                actorId = actorId,
                actorName = actorName,
                animatorControllerName = record.GetAnimatorControllerName(),
                firstFrameIndex = record.GetFirstFrameIndex(),
                instantiated = record.IsInstantiated(),
                deletedFrame = record.GetRecordDeletedFrame(),
                frames = frames
            });
          }
          catch (Exception exception)
          {
              // One broken/destroyed record must not wedge the whole save.
              Debug.LogWarning("[ACE Replay] Skipping record during export: " +
                               exception.Message);
          }
        }

        if (tracks.Count == 0)
        {
            error = "No ACE actor tracks were captured.";
            return false;
        }

        float sampleInterval = Mathf.Max(0.01f, manager.RecordInterval);
        float duration = Mathf.Max(0, frameCount - 1) * sampleInterval;
        segment = new ACEReplaySceneSegmentData
        {
            sceneName = sceneName,
            sampleInterval = sampleInterval,
            duration = duration,
            actors = tracks.ToArray(),
            audioEvents = BuildAudioEvents(audioCaptures, captureElapsedTime,
                duration, sampleInterval, frameCount),
            fxEvents = BuildFxEvents(fxCaptures, captureElapsedTime,
                duration, sampleInterval, frameCount)
        };
        return true;
    }

    /// <summary>Saves a complete replay session made of one or more scene segments.</summary>
    public static bool SaveSegments(IList<ACEReplaySceneSegmentData> segments,
        out ACEReplayClipSummary summary, out string error)
    {
        summary = null;
        error = null;
        if (segments == null || segments.Count == 0)
        {
            error = "No replay scene segments were captured.";
            return false;
        }

        List<ACEReplaySceneSegmentData> validSegments =
            new List<ACEReplaySceneSegmentData>(segments.Count);
        float totalDuration = 0f;
        for (int i = 0; i < segments.Count; i++)
        {
            ACEReplaySceneSegmentData segment = segments[i];
            if (segment == null || !IsSupportedScene(segment.sceneName) ||
                segment.sampleInterval <= 0f || segment.actors == null || segment.actors.Length == 0)
                continue;
            validSegments.Add(segment);
            totalDuration += Mathf.Max(0f, segment.duration);
        }

        if (validSegments.Count == 0)
        {
            error = "No usable ACE actor tracks were captured.";
            return false;
        }

        DateTime created = DateTime.UtcNow;
        ACEReplaySceneSegmentData firstSegment = validSegments[0];
        ACEReplayClipData clip = new ACEReplayClipData
        {
            version = CurrentVersion,
            title = "ACE Replay " + created.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff"),
            createdUtc = created.ToString("o"),
            sceneName = firstSegment.sceneName,
            sampleInterval = firstSegment.sampleInterval,
            duration = totalDuration,
            segments = validSegments.ToArray()
        };

        try
        {
            Directory.CreateDirectory(ReplayDirectory);
            string fileName = "ace_" + created.ToString("yyyyMMdd_HHmmss_fff") + "_" +
                              Guid.NewGuid().ToString("N") + ReplayExtension;
            string path = Path.Combine(ReplayDirectory, fileName);
            byte[] json = Encoding.UTF8.GetBytes(JsonUtility.ToJson(clip, false));
            byte[] compressed = Compress(json);
            File.WriteAllBytes(path, compressed);

            ACEReplayClipSummary info = new ACEReplayClipSummary
            {
                filePath = path,
                title = clip.title,
                createdUtc = clip.createdUtc,
                sceneName = clip.sceneName,
                route = clip.GetRouteLabel(),
                duration = clip.duration,
                fileSize = compressed.Length
            };
            File.WriteAllText(path + ".meta", JsonUtility.ToJson(info, false), Encoding.UTF8);
            summary = info;
            return true;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            Debug.LogError("[ACE Replay] Failed to save replay: " + exception.Message);
            return false;
        }
    }

    private static ACEReplayAudioEvent[] BuildAudioEvents(
        IList<ACEReplayAudioCapture> captures, float captureElapsedTime,
        float duration, float sampleInterval, int frameCount)
    {
        if (captures == null || captures.Count == 0 || frameCount < 1)
            return Array.Empty<ACEReplayAudioEvent>();

        // Before the ring buffer fills, frame zero is the user's start press.
        // Once full, the saved window instead begins at captureElapsed-duration.
        float clipStart = captureElapsedTime > duration + sampleInterval
            ? captureElapsedTime - duration : 0f;
        List<ACEReplayAudioEvent> events = new List<ACEReplayAudioEvent>(captures.Count);
        for (int i = 0; i < captures.Count; i++)
        {
            ACEReplayAudioCapture capture = captures[i];
            if (capture == null || string.IsNullOrEmpty(capture.clipName) ||
                capture.elapsedTime < clipStart || capture.elapsedTime > captureElapsedTime + sampleInterval)
                continue;

            events.Add(new ACEReplayAudioEvent
            {
                frameIndex = Mathf.Clamp(
                    Mathf.RoundToInt((capture.elapsedTime - clipStart) / sampleInterval),
                    0, frameCount - 1),
                clipName = capture.clipName,
                position = capture.position,
                volume = capture.volume,
                pitch = capture.pitch,
                spatialBlend = capture.spatialBlend,
                maxDistance = capture.maxDistance
            });
        }

        events.Sort((a, b) => a.frameIndex.CompareTo(b.frameIndex));
        return events.ToArray();
    }

    private static ACEReplayFxEvent[] BuildFxEvents(
        IList<ACEReplayFxCapture> captures, float captureElapsedTime,
        float duration, float sampleInterval, int frameCount)
    {
        if (captures == null || captures.Count == 0 || frameCount < 1)
            return Array.Empty<ACEReplayFxEvent>();

        float clipStart = captureElapsedTime > duration + sampleInterval
            ? captureElapsedTime - duration : 0f;
        List<ACEReplayFxEvent> events = new List<ACEReplayFxEvent>(captures.Count);
        for (int i = 0; i < captures.Count; i++)
        {
            ACEReplayFxCapture capture = captures[i];
            if (capture == null || string.IsNullOrEmpty(capture.spriteName) ||
                capture.elapsedTime < clipStart || capture.elapsedTime > captureElapsedTime + sampleInterval)
                continue;

            events.Add(new ACEReplayFxEvent
            {
                frameIndex = Mathf.Clamp(
                    Mathf.RoundToInt((capture.elapsedTime - clipStart) / sampleInterval),
                    0, frameCount - 1),
                spriteName = capture.spriteName,
                position = capture.position,
                color = capture.color,
                startScale = capture.startScale,
                endScale = capture.endScale,
                duration = capture.duration,
                spin = capture.spin,
                angle = capture.angle,
                sortingOrder = capture.sortingOrder
            });
        }

        events.Sort((a, b) => a.frameIndex.CompareTo(b.frameIndex));
        return events.ToArray();
    }

    public static List<ACEReplayClipSummary> ListClips()
    {
        List<ACEReplayClipSummary> result = new List<ACEReplayClipSummary>();
        try
        {
            Directory.CreateDirectory(ReplayDirectory);
            string[] paths = Directory.GetFiles(ReplayDirectory, "*" + ReplayExtension,
                SearchOption.TopDirectoryOnly);
            for (int i = 0; i < paths.Length; i++)
            {
                string path = paths[i];
                try
                {
                    FileInfo file = new FileInfo(path);
                    ACEReplayClipSummary summary = null;
                    string metaPath = path + ".meta";
                    if (File.Exists(metaPath))
                        summary = JsonUtility.FromJson<ACEReplayClipSummary>(File.ReadAllText(metaPath));

                    if (summary == null || string.IsNullOrEmpty(summary.title))
                    {
                        if (TryLoad(path, out ACEReplayClipData clip, out _))
                            summary = SummaryFromClip(path, file.Length, clip);
                    }
                    if (summary == null) continue;

                    summary.filePath = path;
                    summary.fileSize = file.Length;
                    if (string.IsNullOrEmpty(summary.sceneName)) summary.sceneName = "Unknown";
                    result.Add(summary);
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("[ACE Replay] Skipping unreadable archive entry: " + exception.Message);
                }
            }
        }
        catch (Exception exception)
        {
            Debug.LogWarning("[ACE Replay] Could not list saved clips: " + exception.Message);
        }

        result.Sort((a, b) => string.Compare(b.createdUtc, a.createdUtc,
            StringComparison.Ordinal));
        return result;
    }

    public static bool TryLoad(string path, out ACEReplayClipData clip, out string error)
    {
        clip = null;
        error = null;
        if (!IsArchivePath(path))
        {
            error = "Invalid replay path.";
            return false;
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            string json = Encoding.UTF8.GetString(Decompress(bytes));
            clip = JsonUtility.FromJson<ACEReplayClipData>(json);
            if (!IsValidClip(clip, out error))
            {
                clip = null;
                return false;
            }
            return true;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            clip = null;
            return false;
        }
    }

    public static bool Delete(string path)
    {
        if (!IsArchivePath(path) || !File.Exists(path)) return false;
        try
        {
            File.Delete(path);
            string meta = path + ".meta";
            if (File.Exists(meta)) File.Delete(meta);
            return true;
        }
        catch (Exception exception)
        {
            Debug.LogWarning("[ACE Replay] Failed to delete replay: " + exception.Message);
            return false;
        }
    }

    public static void SetPendingReplay(ACEReplayClipData clip)
    {
        SetPendingReplay(clip, 0);
    }

    public static void SetPendingReplay(ACEReplayClipData clip, int segmentIndex)
    {
        pendingReplay = clip;
        pendingReplaySegmentIndex = clip != null
            ? Mathf.Clamp(segmentIndex, 0, Mathf.Max(0, clip.SegmentCount - 1)) : 0;
    }

    public static bool HasPendingReplayFor(string sceneName)
    {
        ACEReplaySceneSegmentData segment = pendingReplay != null
            ? pendingReplay.GetSegment(pendingReplaySegmentIndex) : null;
        return segment != null && segment.sceneName == sceneName;
    }

    public static ACEReplayClipData ConsumePendingReplay(string sceneName)
    {
        return ConsumePendingReplay(sceneName, out _);
    }

    public static ACEReplayClipData ConsumePendingReplay(string sceneName, out int segmentIndex)
    {
        segmentIndex = 0;
        ACEReplaySceneSegmentData segment = pendingReplay != null
            ? pendingReplay.GetSegment(pendingReplaySegmentIndex) : null;
        if (segment == null || segment.sceneName != sceneName) return null;

        ACEReplayClipData result = pendingReplay;
        segmentIndex = pendingReplaySegmentIndex;
        pendingReplay = null;
        pendingReplaySegmentIndex = 0;
        return result;
    }

    public static void ClearPendingReplay()
    {
        pendingReplay = null;
        pendingReplaySegmentIndex = 0;
    }

    /// <summary>
    /// Rebinds archive tracks to ACE Record components in the loaded scene. The
    /// ACE ReplayManager remains responsible for applying every frame.
    /// </summary>
    public static int ImportIntoScene(ACEReplayClipData clip, ACEReplay.ReplayManager manager,
        Scene scene)
    {
        return ImportIntoScene(clip, manager, scene, 0);
    }

    public static int ImportIntoScene(ACEReplayClipData clip, ACEReplay.ReplayManager manager,
        Scene scene, int segmentIndex)
    {
        ACEReplaySceneSegmentData segment = clip != null ? clip.GetSegment(segmentIndex) : null;
        if (segment == null || manager == null || !scene.IsValid() ||
            !IsSupportedScene(scene.name) || segment.sceneName != scene.name)
            return 0;

        Dictionary<string, ACEReplay.Record> recordsById =
            new Dictionary<string, ACEReplay.Record>(StringComparer.Ordinal);
        ACEReplay.Record[] sceneRecords = UnityEngine.Object.FindObjectsByType<ACEReplay.Record>(
            FindObjectsInactive.Include);
        for (int i = 0; i < sceneRecords.Length; i++)
        {
            ACEReplay.Record record = sceneRecords[i];
            if (record == null || record.gameObject.scene != scene) continue;
            string actorId = StableActorId(record.transform);
            if (!string.IsNullOrEmpty(actorId) && !recordsById.ContainsKey(actorId))
                recordsById.Add(actorId, record);

            // Older archives used raw sibling indices (or the root's index in
            // the scene); keep both as aliases so existing .ace files load.
            string previousActorId = PreviousStableActorId(record.transform);
            if (!string.IsNullOrEmpty(previousActorId) && !recordsById.ContainsKey(previousActorId))
                recordsById.Add(previousActorId, record);

            string legacyActorId = LegacyStableActorId(record.transform);
            if (!string.IsNullOrEmpty(legacyActorId) && !recordsById.ContainsKey(legacyActorId))
                recordsById.Add(legacyActorId, record);
        }

        manager.EndCapture();
        manager.records.Clear();
        manager.InvalidateReplayLength();
        int imported = 0;
        HashSet<ACEReplay.Record> importedRecords =
            new HashSet<ACEReplay.Record>();
        List<ACEReplayActorTrack> unmatchedTracks = new List<ACEReplayActorTrack>();
        PlaybackAnimatorPool animatorPool = new PlaybackAnimatorPool(scene);
        try
        {
        ACEReplayActorTrack[] tracks = segment.actors ?? Array.Empty<ACEReplayActorTrack>();
        for (int i = 0; i < tracks.Length; i++)
        {
            ACEReplayActorTrack track = tracks[i];
            if (!IsUsableTrack(track)) continue;

            if (TryFindSceneRecord(track.actorId, recordsById, out ACEReplay.Record record))
            {
                if (!importedRecords.Add(record)) continue;
                if (ImportTrack(record, track, manager, animatorPool)) imported++;
                continue;
            }

            unmatchedTracks.Add(track);
        }

        if (unmatchedTracks.Count == 0)
            return PruneEmptyRecords(manager, imported);

        // Runtime-spawned actors that do not exist in a fresh scene arrive as
        // a root track plus child tracks (for example CrystalFrog roots and
        // their Model/Animator children). Group them by their root hierarchy
        // id, recreate the root prefab once, then bind every child track by
        // its relative hierarchy path. Previously child tracks were treated as
        // independent actors, failed the Resources lookup and vanished.
        Dictionary<string, List<ACEReplayActorTrack>> groups =
            new Dictionary<string, List<ACEReplayActorTrack>>(StringComparer.Ordinal);
        List<string> groupOrder = new List<string>();
        for (int i = 0; i < unmatchedTracks.Count; i++)
        {
            ACEReplayActorTrack track = unmatchedTracks[i];
            SplitActorHierarchyId(track.actorId, out string rootId, out _);
            if (string.IsNullOrEmpty(rootId)) rootId = track.actorId;
            if (!groups.TryGetValue(rootId, out List<ACEReplayActorTrack> group))
            {
                group = new List<ACEReplayActorTrack>();
                groups.Add(rootId, group);
                groupOrder.Add(rootId);
            }
            group.Add(track);
        }

        for (int i = 0; i < groupOrder.Count; i++)
        {
            string rootId = groupOrder[i];
            List<ACEReplayActorTrack> group = groups[rootId];
            Transform rootTransform = null;
            if (TryFindSceneRecord(rootId, recordsById, out ACEReplay.Record rootRecord) &&
                rootRecord != null)
                rootTransform = rootRecord.transform;

            if (rootTransform == null)
            {
                ACEReplayActorTrack rootTrack = FindRootTrack(group);
                GameObject actor = InstantiateRuntimeActor(rootTrack, rootId, manager);
                if (actor == null) continue;
                rootTransform = actor.transform;
            }

            Dictionary<string, Transform> paths =
                CollectHierarchyRelativePaths(rootTransform);
            for (int j = 0; j < group.Count; j++)
            {
                ACEReplayActorTrack track = group[j];
                SplitActorHierarchyId(track.actorId, out _, out string relativePath);
                Transform target = null;
                if (string.IsNullOrEmpty(relativePath))
                {
                    target = rootTransform;
                }
                else if (!paths.TryGetValue(relativePath, out target) || target == null)
                {
                    target = FindByLegacyRelativePath(rootTransform, relativePath);
                }
                if (target == null) continue;

                ACEReplay.Record record = EnsurePlaybackRecord(target, manager);
                if (record == null || !importedRecords.Add(record)) continue;
                if (ImportTrack(record, track, manager, animatorPool)) imported++;
            }
        }
        return PruneEmptyRecords(manager, imported);
        }
        finally
        {
            animatorPool.Dispose();
        }
    }

    /// <summary>
    /// Drops records that were auto-created while instantiating playback actors
    /// but have no archived frames. They must never linger in manager.records
    /// or act as phantom spawn hierarchies during replay.
    /// </summary>
    private static int PruneEmptyRecords(ACEReplay.ReplayManager manager, int imported)
    {
        if (manager == null) return imported;
        bool removed = false;
        for (int i = manager.records.Count - 1; i >= 0; i--)
        {
            ACEReplay.Record record = manager.records[i];
            if (ReferenceEquals(record, null) || record == null ||
                record.GetLength() < 2)
            {
                manager.records.RemoveAt(i);
                removed = true;
            }
        }
        if (removed) manager.InvalidateReplayLength();
        return imported;
    }

    private static bool IsUsableTrack(ACEReplayActorTrack track)
    {
        return track != null && !string.IsNullOrEmpty(track.actorId) &&
               track.frames != null && track.frames.Length >= 2;
    }

    private static bool TryFindSceneRecord(string actorId,
        Dictionary<string, ACEReplay.Record> recordsById,
        out ACEReplay.Record record)
    {
        record = null;
        if (string.IsNullOrEmpty(actorId)) return false;
        if (recordsById.TryGetValue(actorId, out record) && record != null) return true;
        string stableLegacyId = RemoveLegacyRootIndex(actorId);
        if (!string.Equals(stableLegacyId, actorId, StringComparison.Ordinal) &&
            recordsById.TryGetValue(stableLegacyId, out record) && record != null)
            return true;
        record = null;
        return false;
    }

    private static ACEReplay.Record EnsurePlaybackRecord(Transform target,
        ACEReplay.ReplayManager manager)
    {
        if (target == null) return null;
        ACEReplay.Record record = target.GetComponent<ACEReplay.Record>();
        if (record == null) record = target.gameObject.AddComponent<ACEReplay.Record>();
        record.replay = manager;
        return record;
    }

    private static bool ImportTrack(ACEReplay.Record record, ACEReplayActorTrack track,
        ACEReplay.ReplayManager manager, PlaybackAnimatorPool animatorPool)
    {
        if (record == null || !IsUsableTrack(track)) return false;
        record.replay = manager;
        record.Initialize();
        record.ImportFrameData(track.frames, track.firstFrameIndex,
            track.instantiated, track.deletedFrame);
        // Rebuild missing Animators (especially archived corpse rigs) after the
        // frames are in place so playback knows the recorded controller identity.
        EnsureTrackAnimator(record, track, animatorPool);
        record.RefreshComponents();
        manager.AddRecord(record);
        return true;
    }

    private static void EnsureTrackAnimator(ACEReplay.Record record,
        ACEReplayActorTrack track, PlaybackAnimatorPool pool)
    {
        if (record == null || track == null || pool == null) return;
        if (!TrackHasAnimatorData(track.frames)) return;

        Animator existing = record.GetComponent<Animator>();
        RuntimeAnimatorController existingController = null;
        if (existing != null)
        {
            try { existingController = existing.runtimeAnimatorController; }
            catch (UnityException) { existingController = null; }
        }

        // Keep an already wired rig when it matches the archived controller name.
        string controllerName = track.animatorControllerName ?? string.Empty;
        if (existingController != null && !string.IsNullOrEmpty(controllerName) &&
            string.Equals(existingController.name, controllerName,
                StringComparison.OrdinalIgnoreCase))
            return;

        RuntimeAnimatorController resolved = pool.Resolve(track);
        if (resolved == null) return;
        if (existingController != null && ReferenceEquals(existingController, resolved))
            return;

        // Add a missing Animator or replace a placeholder/wrong controller.
        record.EnsurePlaybackAnimator(resolved, existing != null);
    }

    private static bool TrackHasAnimatorData(ACEReplay.FrameData[] frames)
    {
        if (frames == null) return false;
        for (int i = 0; i < frames.Length; i++)
        {
            ACEReplay.FrameData frame = frames[i];
            if (frame == null) continue;
            int[] hashes = frame.animatorStateHashes;
            if (hashes != null)
            {
                for (int layer = 0; layer < hashes.Length; layer++)
                    if (hashes[layer] != 0) return true;
            }
            ACEReplay.AnimatorParameterData[] parameters = frame.animatorParameters;
            if (parameters != null && parameters.Length > 0) return true;
        }
        return false;
    }

    private static bool TryBuildStateRequirements(ACEReplayActorTrack track,
        out List<KeyValuePair<long, int>> requirements, out string cacheKey)
    {
        requirements = new List<KeyValuePair<long, int>>();
        cacheKey = string.Empty;
        if (track == null || track.frames == null) return false;

        Dictionary<long, int> counts = new Dictionary<long, int>();
        for (int i = 0; i < track.frames.Length; i++)
        {
            ACEReplay.FrameData frame = track.frames[i];
            if (frame == null || frame.animatorStateHashes == null) continue;
            int[] hashes = frame.animatorStateHashes;
            for (int layer = 0; layer < hashes.Length; layer++)
            {
                int hash = hashes[layer];
                if (hash == 0) continue;
                long key = ((long)layer << 32) | (uint)hash;
                counts.TryGetValue(key, out int count);
                counts[key] = count + 1;
            }
        }
        if (counts.Count == 0) return false;

        List<long> keys = new List<long>(counts.Keys);
        keys.Sort();
        StringBuilder builder = new StringBuilder(keys.Count * 16);
        for (int i = 0; i < keys.Count; i++)
        {
            long key = keys[i];
            int count = counts[key];
            requirements.Add(new KeyValuePair<long, int>(key, count));
            builder.Append(key).Append(':').Append(count).Append(';');
        }
        cacheKey = builder.ToString();
        return true;
    }

    /// <summary>
    /// Import-time resolver for controllers whose Animator was not serialized
    /// on a scene actor (for example a corpse rig built at runtime during the
    /// recorded session). First matches the exported controller name, then
    /// falls back to matching archived state hashes against scene/loaded
    /// controllers, preferring the shared Love controller on ties.
    /// </summary>
    private sealed class PlaybackAnimatorPool : IDisposable
    {
        private readonly Scene scene;
        private readonly List<RuntimeAnimatorController> controllers =
            new List<RuntimeAnimatorController>();
        private readonly Dictionary<string, RuntimeAnimatorController> byName =
            new Dictionary<string, RuntimeAnimatorController>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RuntimeAnimatorController> byStateKey =
            new Dictionary<string, RuntimeAnimatorController>(StringComparer.Ordinal);
        private bool collected;
        private GameObject probeObject;
        private Animator probe;
        private bool probeUnavailable;

        public PlaybackAnimatorPool(Scene scene)
        {
            this.scene = scene;
        }

        private void EnsureControllers()
        {
            if (collected) return;
            collected = true;

            Animator[] animators = UnityEngine.Object.FindObjectsByType<Animator>(
                FindObjectsInactive.Include);
            for (int i = 0; i < animators.Length; i++)
            {
                Animator animator = animators[i];
                if (animator == null || animator.gameObject.scene != scene) continue;
                RuntimeAnimatorController controller = null;
                try { controller = animator.runtimeAnimatorController; }
                catch (UnityException) { controller = null; }
                AddController(controller);
            }

            // Controllers referenced by loaded prefabs/assets may not be mounted
            // on any scene Animator (for example a runtime-only corpse rig).
            RuntimeAnimatorController[] loaded =
                Resources.FindObjectsOfTypeAll<RuntimeAnimatorController>();
            for (int i = 0; i < loaded.Length; i++)
                AddController(loaded[i]);
        }

        private void AddController(RuntimeAnimatorController controller)
        {
            if (controller == null) return;
            for (int i = 0; i < controllers.Count; i++)
                if (ReferenceEquals(controllers[i], controller)) return;
            controllers.Add(controller);
        }

        private RuntimeAnimatorController FindByName(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            for (int i = 0; i < controllers.Count; i++)
            {
                RuntimeAnimatorController controller = controllers[i];
                if (controller != null &&
                    string.Equals(controller.name, name, StringComparison.OrdinalIgnoreCase))
                    return controller;
            }
            RuntimeAnimatorController loaded =
                Resources.Load<RuntimeAnimatorController>(name);
            if (loaded != null)
            {
                AddController(loaded);
                return loaded;
            }
            return null;
        }

        public RuntimeAnimatorController Resolve(ACEReplayActorTrack track)
        {
            if (track == null) return null;
            EnsureControllers();

            string name = track.animatorControllerName ?? string.Empty;
            if (!string.IsNullOrEmpty(name))
            {
                if (!byName.TryGetValue(name, out RuntimeAnimatorController named))
                {
                    named = FindByName(name);
                    byName[name] = named;
                }
                if (named != null) return named;
            }

            if (!TryBuildStateRequirements(track,
                    out List<KeyValuePair<long, int>> requirements, out string stateKey))
                return null;
            if (byStateKey.TryGetValue(stateKey, out RuntimeAnimatorController cached))
                return cached;

            RuntimeAnimatorController best = null;
            int bestScore = 0;
            for (int i = 0; i < controllers.Count; i++)
            {
                RuntimeAnimatorController candidate = controllers[i];
                int score = ScoreController(candidate, requirements);
                if (score <= 0) continue;
                if (score > bestScore ||
                    (score == bestScore && PreferController(candidate, best)))
                {
                    best = candidate;
                    bestScore = score;
                }
            }
            byStateKey[stateKey] = best;
            return best;
        }

        private static bool PreferController(RuntimeAnimatorController candidate,
            RuntimeAnimatorController current)
        {
            if (candidate == null) return false;
            if (current == null) return true;
            bool candidateLove = IsLoveController(candidate);
            bool currentLove = IsLoveController(current);
            if (candidateLove != currentLove) return candidateLove;
            return string.CompareOrdinal(candidate.name, current.name) < 0;
        }

        private static bool IsLoveController(RuntimeAnimatorController controller)
        {
            if (controller == null) return false;
            string name = controller.name;
            return !string.IsNullOrEmpty(name) &&
                   name.IndexOf("Love", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private int ScoreController(RuntimeAnimatorController controller,
            List<KeyValuePair<long, int>> requirements)
        {
            if (controller == null || requirements == null || requirements.Count == 0)
                return 0;
            if (!PrepareProbe(controller)) return 0;

            int layerCount = 0;
            try { layerCount = probe.layerCount; }
            catch (UnityException) { return 0; }

            int score = 0;
            for (int i = 0; i < requirements.Count; i++)
            {
                long key = requirements[i].Key;
                int layer = (int)(key >> 32);
                int hash = unchecked((int)(key & 0xFFFFFFFFL));
                if (layer < 0 || layer >= layerCount) continue;
                try
                {
                    if (probe.HasState(layer, hash))
                        score += requirements[i].Value;
                }
                catch (UnityException)
                {
                }
            }
            return score;
        }

        private bool PrepareProbe(RuntimeAnimatorController controller)
        {
            if (probeUnavailable) return false;
            if (probe == null)
            {
                try
                {
                    probeObject = new GameObject("ACE Replay Animator Probe");
                    probeObject.hideFlags = HideFlags.HideAndDontSave;
                    probe = probeObject.AddComponent<Animator>();
                    probe.enabled = true;
                    probe.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    probe.applyRootMotion = false;
                }
                catch (UnityException)
                {
                    probeUnavailable = true;
                    return false;
                }
                if (probe == null)
                {
                    probeUnavailable = true;
                    return false;
                }
            }

            try
            {
                if (!ReferenceEquals(probe.runtimeAnimatorController, controller))
                    probe.runtimeAnimatorController = controller;
                probe.Rebind();
                if (!probe.isInitialized) probe.Update(0f);
                return probe.isInitialized;
            }
            catch (UnityException)
            {
                return false;
            }
        }

        public void Dispose()
        {
            if (probeObject == null) return;
            if (Application.isPlaying)
                UnityEngine.Object.Destroy(probeObject);
            else
                UnityEngine.Object.DestroyImmediate(probeObject);
            probeObject = null;
            probe = null;
        }
    }

    private static ACEReplayActorTrack FindRootTrack(List<ACEReplayActorTrack> group)
    {
        if (group == null) return null;
        for (int i = 0; i < group.Count; i++)
        {
            SplitActorHierarchyId(group[i].actorId, out _, out string relativePath);
            if (string.IsNullOrEmpty(relativePath)) return group[i];
        }
        return null;
    }

    private static void SplitActorHierarchyId(string actorId, out string rootId,
        out string relativePath)
    {
        rootId = actorId ?? string.Empty;
        relativePath = string.Empty;
        if (string.IsNullOrEmpty(actorId)) return;

        int sceneSeparator = actorId.IndexOf("::", StringComparison.Ordinal);
        int searchStart = sceneSeparator >= 0 ? sceneSeparator + 2 : 0;
        int slash = actorId.IndexOf('/', searchStart);
        if (slash < 0) return;
        rootId = actorId.Substring(0, slash);
        relativePath = actorId.Substring(slash);
    }

    private static Dictionary<string, Transform> CollectHierarchyRelativePaths(
        Transform root)
    {
        Dictionary<string, Transform> result =
            new Dictionary<string, Transform>(StringComparer.Ordinal);
        if (root == null) return result;
        result[""] = root;
        Transform[] children = root.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < children.Length; i++)
        {
            Transform child = children[i];
            if (child == null || child == root) continue;
            string path = RelativePathFromRoot(child, root);
            if (!string.IsNullOrEmpty(path) && !result.ContainsKey(path))
                result.Add(path, child);
        }
        return result;
    }

    private static string RelativePathFromRoot(Transform target, Transform root)
    {
        if (target == null || root == null || target == root) return string.Empty;
        List<Transform> chain = new List<Transform>();
        Transform cursor = target;
        while (cursor != null && cursor != root)
        {
            chain.Add(cursor);
            cursor = cursor.parent;
        }
        if (cursor != root) return string.Empty;

        StringBuilder builder = new StringBuilder(96);
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            Transform part = chain[i];
            builder.Append('/').Append(Sanitize(part.name)).Append('#')
                .Append(SameNameOrdinal(part));
        }
        return builder.ToString();
    }

    private static Transform FindByLegacyRelativePath(Transform root, string relativePath)
    {
        if (root == null || string.IsNullOrEmpty(relativePath)) return null;
        string[] parts = relativePath.Split(new[] { '/' },
            StringSplitOptions.RemoveEmptyEntries);
        Transform cursor = root;
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            int colon = part.IndexOf(':');
            if (colon <= 0) return null;
            if (!int.TryParse(part.Substring(0, colon), out int childIndex)) return null;
            if (childIndex < 0 || childIndex >= cursor.childCount) return null;
            Transform child = cursor.GetChild(childIndex);
            string expectedName = part.Substring(colon + 1);
            if (Sanitize(child.name) != expectedName)
            {
                Transform named = null;
                for (int c = 0; c < cursor.childCount; c++)
                {
                    Transform candidate = cursor.GetChild(c);
                    if (Sanitize(candidate.name) == expectedName)
                    {
                        named = candidate;
                        break;
                    }
                }
                if (named == null) return null;
                child = named;
            }
            cursor = child;
        }
        return cursor;
    }

    private static GameObject InstantiateRuntimeActor(ACEReplayActorTrack rootTrack,
        string rootId, ACEReplay.ReplayManager manager)
    {
        string cleanName = rootTrack != null ? CleanActorName(rootTrack.actorName) : string.Empty;
        if (string.IsNullOrEmpty(cleanName))
            cleanName = CleanActorName(RootActorNameFromId(rootId));
        if (string.IsNullOrEmpty(cleanName)) return null;

        GameObject actor = null;
        if (cleanName == "LoveShardDrop")
        {
            GameObject template = LoveShardPickup.Template;
            if (template == null) return null;
            actor = UnityEngine.Object.Instantiate(template);
            actor.name = cleanName;
            if (template.transform.parent != null)
                actor.transform.SetParent(template.transform.parent, false);
            actor.SetActive(true);
        }
        else
        {
            GameObject prefab = Resources.Load<GameObject>("ReplayActors/" + cleanName);
            if (prefab == null) return null;
            actor = UnityEngine.Object.Instantiate(prefab);
            actor.name = cleanName;
            if (cleanName == "Shockwave" && rootTrack != null)
                SetupPlaybackShockwaveVisual(actor, rootTrack);
        }

        EnsurePlaybackActorVisibility(actor, cleanName);
        EnsurePlaybackRecord(actor.transform, manager);
        return actor;
    }

    private static readonly HashSet<string> PlaybackProjectileNames =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "AcidProjectile",
            "FrisbeeProjectile",
            "HammerProjectile",
            "KnifeProjectile",
            "ScytheProjectile",
            "SwordProjectile"
        };

    /// <summary>
    /// Runtime-spawned thrown weapons are recreated from Resources/ReplayActors
    /// prefabs and only driven by transform frames. Make sure their authored
    /// meshes really render on the replay camera (renderers enabled, no stale
    /// culling flag, supported material) and add a small visible fallback if a
    /// prefab has no usable renderer at all, so a flying bottle/knife can never
    /// be invisible while its FX/cloud still appear.
    /// </summary>
    private static void EnsurePlaybackActorVisibility(GameObject actor, string cleanName)
    {
        if (actor == null || string.IsNullOrEmpty(cleanName)) return;
        if (!PlaybackProjectileNames.Contains(cleanName) &&
            !cleanName.EndsWith("Projectile", StringComparison.Ordinal))
            return;

        if (!actor.activeSelf) actor.SetActive(true);

        Renderer[] renderers = actor.GetComponentsInChildren<Renderer>(true);
        bool hasRenderable = false;
        Bounds combined = new Bounds(actor.transform.position, Vector3.zero);
        Material fallbackMaterial = null;
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null) continue;
            if (renderer is ParticleSystemRenderer || renderer is TrailRenderer ||
                renderer is LineRenderer)
                continue;

            renderer.forceRenderingOff = false;
            renderer.enabled = true;

            MeshRenderer meshRenderer = renderer as MeshRenderer;
            if (meshRenderer != null)
            {
                Material[] materials = meshRenderer.sharedMaterials;
                bool needsMaterial = materials == null || materials.Length == 0;
                if (!needsMaterial)
                {
                    for (int m = 0; m < materials.Length; m++)
                    {
                        Material material = materials[m];
                        if (material == null || material.shader == null ||
                            !material.shader.isSupported)
                        {
                            needsMaterial = true;
                            break;
                        }
                    }
                }
                if (needsMaterial)
                {
                    if (fallbackMaterial == null)
                        fallbackMaterial = CreatePlaybackFallbackMaterial(cleanName);
                    meshRenderer.sharedMaterial = fallbackMaterial;
                }
            }

            Bounds bounds = renderer.bounds;
            if (!hasRenderable)
            {
                combined = bounds;
                hasRenderable = true;
            }
            else
            {
                combined.Encapsulate(bounds);
            }
        }

        Vector3 size = combined.size;
        float maxDimension = Mathf.Max(Mathf.Abs(size.x),
            Mathf.Max(Mathf.Abs(size.y), Mathf.Abs(size.z)));
        if (hasRenderable && maxDimension >= 0.05f) return;

        // Last-resort visible marker so the projectile trajectory still reads
        // even if a model prefab is missing/broken on this machine.
        GameObject fallback = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        fallback.name = "PlaybackFallbackVisual";
        Collider fallbackCollider = fallback.GetComponent<Collider>();
        if (fallbackCollider != null)
            UnityEngine.Object.Destroy(fallbackCollider);
        fallback.transform.SetParent(actor.transform, false);
        fallback.transform.localPosition = new Vector3(0f, 0.65f, 0f);
        fallback.transform.localScale = new Vector3(0.45f, 0.6f, 0.45f);
        MeshRenderer fallbackRenderer = fallback.GetComponent<MeshRenderer>();
        if (fallbackRenderer != null)
        {
            if (fallbackMaterial == null)
                fallbackMaterial = CreatePlaybackFallbackMaterial(cleanName);
            fallbackRenderer.sharedMaterial = fallbackMaterial;
            fallbackRenderer.forceRenderingOff = false;
            fallbackRenderer.enabled = true;
        }
    }

    private static Material CreatePlaybackFallbackMaterial(string actorName)
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null) shader = Shader.Find("Sprites/Default");
        if (shader == null) shader = Shader.Find("Standard");
        if (shader == null) return null;
        Material material = new Material(shader);
        material.name = "ReplayFallback_" + actorName;
        Color tint = string.Equals(actorName, "AcidProjectile", StringComparison.Ordinal)
            ? new Color(0.55f, 1f, 0.35f, 1f)
            : new Color(0.9f, 0.92f, 1f, 1f);
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", tint);
        if (material.HasProperty("_Color")) material.SetColor("_Color", tint);
        material.color = tint;
        return material;
    }

    private static string RootActorNameFromId(string rootId)
    {
        if (string.IsNullOrEmpty(rootId)) return string.Empty;
        int sceneSeparator = rootId.IndexOf("::", StringComparison.Ordinal);
        string segment = sceneSeparator >= 0
            ? rootId.Substring(sceneSeparator + 2) : rootId;
        int slash = segment.IndexOf('/');
        if (slash >= 0) segment = segment.Substring(0, slash);
        int suffix = segment.IndexOf('|');
        if (suffix >= 0) segment = segment.Substring(0, suffix);
        int hash = segment.LastIndexOf('#');
        if (hash > 0) segment = segment.Substring(0, hash);
        int colon = segment.IndexOf(':');
        if (colon > 0)
        {
            bool onlyDigits = true;
            for (int i = 0; i < colon; i++)
                if (!char.IsDigit(segment[i])) { onlyDigits = false; break; }
            if (onlyDigits) segment = segment.Substring(colon + 1);
        }
        return CleanActorName(segment);
    }

    private static string CleanActorName(string actorName)
    {
        if (string.IsNullOrEmpty(actorName)) return string.Empty;
        string cleaned = actorName.Trim();
        const string cloneSuffix = "(Clone)";
        while (cleaned.EndsWith(cloneSuffix, StringComparison.Ordinal))
            cleaned = cleaned.Substring(0, cleaned.Length - cloneSuffix.Length).Trim();
        return cleaned;
    }

    /// <summary>Mirrors Shockwave.Initialize's visual swap for playback: hide
    /// the authored quad and attach the slash sprite that grows/fades with
    /// unscaled replay time.</summary>
    private static void SetupPlaybackShockwaveVisual(GameObject root, ACEReplayActorTrack track)
    {
        MeshFilter[] filters = root.GetComponentsInChildren<MeshFilter>(true);
        for (int i = 0; i < filters.Length; i++) filters[i].sharedMesh = null;
        MeshRenderer[] meshes = root.GetComponentsInChildren<MeshRenderer>(true);
        for (int i = 0; i < meshes.Length; i++) meshes[i].enabled = false;

        ShockwaveVisual visual = root.GetComponentInChildren<ShockwaveVisual>(true);
        if (visual == null)
        {
            GameObject visualObject = new GameObject("SlashVisual");
            visualObject.transform.SetParent(root.transform, false);
            visualObject.AddComponent<SpriteRenderer>();
            visual = visualObject.AddComponent<ShockwaveVisual>();
        }

        Vector3 direction = Vector3.right;
        if (track.frames != null && track.frames.Length > 1)
        {
            Vector3 delta = track.frames[1].position - track.frames[0].position;
            delta.z = 0f;
            if (delta.sqrMagnitude > 0.0001f) direction = delta.normalized;
        }
        visual.Initialize(direction, Color.white, 0f);
    }

    public static string StableActorId(Transform target)
    {
        if (target == null) return string.Empty;
        Scene scene = target.gameObject.scene;
        if (!scene.IsValid()) return string.Empty;

        List<Transform> chain = new List<Transform>();
        Transform cursor = target;
        while (cursor != null)
        {
            chain.Add(cursor);
            cursor = cursor.parent;
        }

        // Index each node by its position among same-named siblings instead of
        // the raw sibling index. Runtime weapons, effects and corpses added
        // under a player/mob must not shift the identity of existing records;
        // same-named siblings (shards, duplicate mobs) still stay distinct.
        StringBuilder builder = new StringBuilder(128);
        builder.Append(scene.name).Append("::");
        Transform root = chain[chain.Count - 1];
        builder.Append(Sanitize(root.name)).Append('#').Append(SameNameOrdinal(root));
        for (int i = chain.Count - 2; i >= 0; i--)
        {
            Transform part = chain[i];
            builder.Append('/').Append(Sanitize(part.name)).Append('#')
                .Append(SameNameOrdinal(part));
        }
        return builder.ToString();
    }

    private static int SameNameOrdinal(Transform part)
    {
        if (part == null) return 0;
        Transform parent = part.parent;
        if (parent != null)
        {
            int index = part.GetSiblingIndex();
            int ordinal = 0;
            for (int i = 0; i < index; i++)
            {
                if (parent.GetChild(i).name == part.name) ordinal++;
            }
            return ordinal;
        }

        // Scene roots have no parent; count same-named roots in scene order so
        // two root objects with the same name (for example both MechaLove
        // instances) still get distinct, sibling-order-independent ids.
        Scene scene = part.gameObject.scene;
        if (!scene.IsValid()) return part.GetSiblingIndex();
        GameObject[] roots = scene.GetRootGameObjects();
        int rootOrdinal = 0;
        for (int i = 0; i < roots.Length; i++)
        {
            if (roots[i] == part.gameObject) break;
            if (roots[i].name == part.name) rootOrdinal++;
        }
        return rootOrdinal;
    }

    /// <summary>Previous ID format (root name, raw sibling indices below it).</summary>
    private static string PreviousStableActorId(Transform target)
    {
        if (target == null) return string.Empty;
        Scene scene = target.gameObject.scene;
        if (!scene.IsValid()) return string.Empty;

        List<Transform> chain = new List<Transform>();
        Transform cursor = target;
        while (cursor != null)
        {
            chain.Add(cursor);
            cursor = cursor.parent;
        }

        Transform root = chain[chain.Count - 1];
        StringBuilder builder = new StringBuilder(128);
        builder.Append(scene.name).Append("::").Append(Sanitize(root.name));
        for (int i = chain.Count - 2; i >= 0; i--)
        {
            Transform part = chain[i];
            builder.Append('/').Append(part.GetSiblingIndex()).Append(':')
                .Append(Sanitize(part.name));
        }
        return builder.ToString();
    }

    private static string LegacyStableActorId(Transform target)
    {
        if (target == null) return string.Empty;
        Scene scene = target.gameObject.scene;
        if (!scene.IsValid()) return string.Empty;

        List<Transform> chain = new List<Transform>();
        Transform cursor = target;
        while (cursor != null)
        {
            chain.Add(cursor);
            cursor = cursor.parent;
        }

        GameObject[] roots = scene.GetRootGameObjects();
        Transform root = chain[chain.Count - 1];
        int rootIndex = Array.IndexOf(roots, root.gameObject);
        StringBuilder builder = new StringBuilder(128);
        builder.Append(scene.name).Append("::").Append(rootIndex).Append(':')
            .Append(Sanitize(root.name));
        for (int i = chain.Count - 2; i >= 0; i--)
        {
            Transform part = chain[i];
            builder.Append('/').Append(part.GetSiblingIndex()).Append(':')
                .Append(Sanitize(part.name));
        }
        return builder.ToString();
    }

    private static string RemoveLegacyRootIndex(string actorId)
    {
        if (string.IsNullOrEmpty(actorId)) return string.Empty;
        int sceneSeparator = actorId.IndexOf("::", StringComparison.Ordinal);
        if (sceneSeparator < 0) return actorId;

        int rootIndexStart = sceneSeparator + 2;
        int rootNameSeparator = actorId.IndexOf(':', rootIndexStart);
        if (rootNameSeparator < 0 || rootNameSeparator == rootIndexStart) return actorId;
        for (int i = rootIndexStart; i < rootNameSeparator; i++)
            if (!char.IsDigit(actorId[i])) return actorId;

        return actorId.Substring(0, rootIndexStart) + actorId.Substring(rootNameSeparator + 1);
    }

    private static bool IsValidClip(ACEReplayClipData clip, out string error)
    {
        error = null;
        if (clip == null || (clip.version != 1 && clip.version != CurrentVersion))
        {
            error = "Unsupported or empty ACE replay file.";
            return false;
        }

        if (clip.version == 1)
        {
            if (!IsSupportedScene(clip.sceneName))
            {
                error = "The replay refers to an unsupported scene.";
                return false;
            }
            if (clip.actors == null || clip.actors.Length == 0 || clip.sampleInterval <= 0f)
            {
                error = "The replay file contains no usable ACE tracks.";
                return false;
            }
            return true;
        }

        if (clip.segments == null || clip.segments.Length == 0)
        {
            error = "The replay file contains no scene segments.";
            return false;
        }
        for (int i = 0; i < clip.segments.Length; i++)
        {
            ACEReplaySceneSegmentData segment = clip.segments[i];
            if (segment == null || !IsSupportedScene(segment.sceneName) ||
                segment.sampleInterval <= 0f || segment.actors == null || segment.actors.Length == 0)
            {
                error = "The replay file contains an invalid scene segment.";
                return false;
            }
        }
        if (clip.sceneName != clip.segments[0].sceneName)
        {
            error = "The replay's starting scene does not match its first segment.";
            return false;
        }
        return true;
    }

    private static bool IsArchivePath(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        try
        {
            string fullPath = Path.GetFullPath(path);
            string root = Path.GetFullPath(ReplayDirectory) + Path.DirectorySeparatorChar;
            return fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(Path.GetExtension(fullPath), ReplayExtension,
                       StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static byte[] Compress(byte[] input)
    {
        using (MemoryStream output = new MemoryStream())
        {
            using (GZipStream gzip = new GZipStream(output, CompressionMode.Compress, true))
                gzip.Write(input, 0, input.Length);
            return output.ToArray();
        }
    }

    private static byte[] Decompress(byte[] input)
    {
        using (MemoryStream source = new MemoryStream(input))
        using (GZipStream gzip = new GZipStream(source, CompressionMode.Decompress))
        using (MemoryStream output = new MemoryStream())
        {
            gzip.CopyTo(output);
            return output.ToArray();
        }
    }

    private static ACEReplayClipSummary SummaryFromClip(string path, long size,
        ACEReplayClipData clip)
    {
        return new ACEReplayClipSummary
        {
            filePath = path,
            title = clip.title,
            createdUtc = clip.createdUtc,
            sceneName = clip.sceneName,
            route = clip.GetRouteLabel(),
            duration = clip.duration,
            fileSize = size
        };
    }

    private static string Sanitize(string value)
    {
        return string.IsNullOrEmpty(value)
            ? "_"
            : value.Replace("/", "_").Replace("\\", "_").Replace("|", "_");
    }
}
