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
        if (!TryCreateSegment(manager, sceneName, audioCaptures, captureElapsedTime,
                out ACEReplaySceneSegmentData segment, out error))
            return false;
        return SaveSegments(new[] { segment }, out summary, out error);
    }

    /// <summary>Builds one immutable scene segment without writing it to disk.</summary>
    public static bool TryCreateSegment(ACEReplay.ReplayManager manager, string sceneName,
        IList<ACEReplayAudioCapture> audioCaptures, float captureElapsedTime,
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
            ACEReplay.Record record = manager.records[i];
            if (record == null || record.GetGameObject() == null || record.GetLength() < 2)
                continue;

            string actorId = StableActorId(record.transform);
            if (string.IsNullOrEmpty(actorId) || !ids.Add(actorId)) continue;

            ACEReplay.FrameData[] frames = record.ExportFrameData();
            if (frames == null || frames.Length < 2) continue;

            tracks.Add(new ACEReplayActorTrack
            {
                actorId = actorId,
                actorName = record.gameObject.name,
                firstFrameIndex = record.GetFirstFrameIndex(),
                instantiated = record.IsInstantiated(),
                deletedFrame = record.GetRecordDeletedFrame(),
                frames = frames
            });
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
            title = "ACE Replay " + created.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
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
            FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < sceneRecords.Length; i++)
        {
            ACEReplay.Record record = sceneRecords[i];
            if (record == null || record.gameObject.scene != scene) continue;
            string actorId = StableActorId(record.transform);
            if (!string.IsNullOrEmpty(actorId) && !recordsById.ContainsKey(actorId))
                recordsById.Add(actorId, record);

            // Older archives included the root's runtime hierarchy index. Keep
            // that identity as an import alias so existing .ace files still load.
            string legacyActorId = LegacyStableActorId(record.transform);
            if (!string.IsNullOrEmpty(legacyActorId) && !recordsById.ContainsKey(legacyActorId))
                recordsById.Add(legacyActorId, record);
        }

        manager.EndCapture();
        manager.records.Clear();
        int imported = 0;
        ACEReplayActorTrack[] tracks = segment.actors ?? Array.Empty<ACEReplayActorTrack>();
        for (int i = 0; i < tracks.Length; i++)
        {
            ACEReplayActorTrack track = tracks[i];
            if (track == null || string.IsNullOrEmpty(track.actorId) ||
                track.frames == null || track.frames.Length < 2)
                continue;
            if (!recordsById.TryGetValue(track.actorId, out ACEReplay.Record record) || record == null)
            {
                string stableLegacyId = RemoveLegacyRootIndex(track.actorId);
                if (!recordsById.TryGetValue(stableLegacyId, out record) || record == null)
                    continue;
            }

            record.Initialize();
            record.ImportFrameData(track.frames, track.firstFrameIndex,
                track.instantiated, track.deletedFrame);
            manager.AddRecord(record);
            imported++;
        }
        return imported;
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
