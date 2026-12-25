using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace ACEReplay
{

[DefaultExecutionOrder(-50)]
public class ReplayManager : MonoBehaviour
{    
    public enum ReplayState { PAUSE, PLAYING, TRAVEL_BACK}
    //States
    ReplayState state = ReplayState.PAUSE;

    //Main system variables
    [HideInInspector]
    public List<Record> records = new List<Record>();
    private bool isReplayMode = false;
    private float replaySampleInterval = 0.2f;
    private float previousTimeScale = 1f;
    private bool replayOwnsTimeScale;
    private bool previousAudioListenerPause;
    private bool replayOwnsAudioPause;

    /// <summary>Raised after the replay viewer is closed, including via its Exit button.</summary>
    public event System.Action ReplayFinished;

    private bool captureEnabled;
    private readonly List<Record> captureRecords = new List<Record>();
    // Destroyed actors keep their managed frames alive for export, but their
    // timeline offsets still slide when the capture ring wraps around.
    private readonly List<Record> destroyedCaptureRecords = new List<Record>();
    private int captureLength;
    private int cachedReplayLength;
    private bool replayLengthDirty = true;
    private bool externalTimeline;
    private bool reachedReplayEnd;
    private Camera[] sceneCameras = System.Array.Empty<Camera>();
    private bool[] originalSceneCameraStates = System.Array.Empty<bool>();
    private Camera replayCameraComponent;
    private int selectedSceneCamera = -1;
    private ACEReplayAudioEvent[] replayAudioEvents = System.Array.Empty<ACEReplayAudioEvent>();
    private int nextReplayAudioEvent;

    public bool IsCaptureEnabled => captureEnabled;
    public bool IsPaused => state == ReplayState.PAUSE;
    public int CurrentFrameIndex => frameIndex;
    /// <summary>Continuous replay clock in seconds, including sub-frame interpolation.</summary>
    public float CurrentReplayTime
    {
        get
        {
            float interval = Mathf.Max(0.01f, replaySampleInterval);
            float subFrame = Mathf.Clamp01(replayTimer / interval);
            return (frameIndex + subFrame) * interval;
        }
    }
    public float CurrentSpeed => speeds[Mathf.Clamp(speedIndex, 0, speeds.Length - 1)];
    public float RecordInterval => recordInterval;
    public float ReplaySampleInterval => replaySampleInterval;
    public bool IsAtEnd => isReplayMode && state == ReplayState.PAUSE &&
        GetReplayLength() > 0 && frameIndex >= GetReplayLength() - 1;
    /// <summary>True once playback reached the last sample while playing.</summary>
    public bool ReachedReplayEnd => reachedReplayEnd;
    public int SpeedIndex => speedIndex;
    public bool ExternalTimeline => externalTimeline;
    public int RecordCapacity => recordMaxLength;
    public Camera ReplayCamera => replayCameraComponent;
    public int SceneCameraCount => sceneCameras != null ? sceneCameras.Length : 0;
    public int SelectedSceneCamera => selectedSceneCamera;

    [Header("Maximum frames recorded")]
    [SerializeField]private int recordMaxLength = 3600; // 60fps * 60seconds = 3600 frames 
    private int maximumLength = 0;

    [Header("Optimization frame interpolation")]
    [SerializeField] private bool interpolation = false;
    //timer to record with intervals
    private float recordTimer = 0;
    [Tooltip("Time between recorded frames")]
    [SerializeField] private float recordInterval = 0.2f;

    //replay current frame index
    private int frameIndex = 0;
    //replay timer used for interpolation
    private float replayTimer = 0;

    //replay speeds
    private float[] speeds = { 0.25f, 0.5f, 1.0f, 2.0f, 4.0f };
    private int speedIndex = 2;
    private float slowMotionTimer = 0;
    private bool playbackOrderDirty = true;
    private readonly List<Record> lateTransformRecords = new List<Record>();

    //UI elements
    private bool usingSlider = false;
    [Header("Replay System UI")]
    public Slider timeLine;
    public GameObject replayBoxUI;

    //--------Replay cameras----------------
    //gameplay camera recorded
    private Camera current;
    //created replay camera to move freely
    private GameObject replayCam;
    //Deleted gameobjects pool
    private List<GameObject> DeletedPool = new List<GameObject>();

    private void Awake()
    {
        // Frame samples are timed in seconds, not display frames. Keep the
        // serialized capacity stable across monitors and editor frame rates.
        recordMaxLength = Mathf.Clamp(recordMaxLength, 2, 10000);
        recordInterval = Mathf.Max(0.01f, recordInterval);
        replaySampleInterval = recordInterval;
    }

    private void Start()
    {
        recordTimer = 0f;
    }

    /// <summary>Begins a user-requested ACE capture, clearing any previous buffer.</summary>
    public bool BeginCapture()
    {
        if (isReplayMode) return false;

        captureLength = 0;
        captureRecords.Clear();
        destroyedCaptureRecords.Clear();
        for (int i = records.Count - 1; i >= 0; i--)
        {
            Record record = records[i];
            // Destroyed records kept for export must not leak into the next
            // capture; Unity's == reports a destroyed component as null.
            if (ReferenceEquals(record, null) || record == null)
            {
                records.RemoveAt(i);
                continue;
            }
            record.PrepareForCapture();
            captureRecords.Add(record);
        }

        replayTimer = 0f;
        recordTimer = 0f;
        captureEnabled = true;
        replayLengthDirty = true;

        // A clip starts at the user's F5 press, not one sample interval later.
        // This also gives newly-started sessions an exact, shared frame zero.
        for (int i = 0; i < captureRecords.Count; i++)
        {
            Record record = captureRecords[i];
            if (record != null) record.RecordFrame();
        }
        captureLength = 1;
        return true;
    }

    /// <summary>Stops capture but keeps its ACE frame lists available for export.</summary>
    public void EndCapture()
    {
        bool wasCapturing = captureEnabled;
        captureEnabled = false;
        captureRecords.Clear();
        destroyedCaptureRecords.Clear();
        for (int i = 0; i < records.Count; i++)
        {
            Record record = records[i];
            if (record != null) record.StopAnimatorRecorder();
        }
        if (wasCapturing)
        {
            cachedReplayLength = captureLength;
            replayLengthDirty = false;
        }
        else
        {
            replayLengthDirty = true;
        }
    }

    public void SetCaptureEnabled(bool enabled)
    {
        captureEnabled = enabled && !isReplayMode;
        if (!captureEnabled)
        {
            captureRecords.Clear();
            destroyedCaptureRecords.Clear();
        }
    }

    /// <summary>Marks the cached replay timeline length as stale.</summary>
    public void InvalidateReplayLength()
    {
        replayLengthDirty = true;
    }

    /// <summary>
    /// Notification from <see cref="Record.OnDestroy"/>: destroyed actors with
    /// captured frames stay in <see cref="records"/> for export, while empty or
    /// non-captured records are dropped immediately instead of being rescanned.
    /// </summary>
    public void OnRecordDestroyed(Record record)
    {
        if (ReferenceEquals(record, null)) return;

        if (captureRecords.Count > 0)
        {
            for (int i = captureRecords.Count - 1; i >= 0; i--)
                if (ReferenceEquals(captureRecords[i], record)) captureRecords.RemoveAt(i);
        }

        if (!captureEnabled || record.GetLength() <= 0)
        {
            for (int i = destroyedCaptureRecords.Count - 1; i >= 0; i--)
                if (ReferenceEquals(destroyedCaptureRecords[i], record))
                    destroyedCaptureRecords.RemoveAt(i);
            for (int i = records.Count - 1; i >= 0; i--)
                if (ReferenceEquals(records[i], record)) records.RemoveAt(i);
            if (!captureEnabled) replayLengthDirty = true;
        }
        else
        {
            // Keep the destroyed track's managed frames for archive export.
            // It no longer records new samples, but its offsets must slide
            // with the ring while this capture keeps rolling.
            if (record.GetRecordDeletedFrame() == -1)
                record.SetRecordDeletedFrame(
                    record.GetFirstFrameIndex() + record.GetLength());
            if (!destroyedCaptureRecords.Contains(record))
                destroyedCaptureRecords.Add(record);
            replayLengthDirty = true;
        }
    }

    private void FreezeWorldForReplay()
    {
        if (!replayOwnsTimeScale)
        {
            previousTimeScale = Time.timeScale;
            replayOwnsTimeScale = true;
            Time.timeScale = 0f;
        }

        if (!replayOwnsAudioPause)
        {
            previousAudioListenerPause = AudioListener.pause;
            replayOwnsAudioPause = true;
        }
        AudioListener.pause = true;
    }

    private void SetReplayAudioPaused(bool paused)
    {
        if (replayOwnsAudioPause)
            AudioListener.pause = paused || previousAudioListenerPause;
    }

    private void RestoreWorldTimeScale()
    {
        if (replayOwnsTimeScale)
        {
            Time.timeScale = previousTimeScale;
            replayOwnsTimeScale = false;
        }
        if (replayOwnsAudioPause)
        {
            AudioListener.pause = previousAudioListenerPause;
            replayOwnsAudioPause = false;
        }
    }

    private void OnDestroy()
    {
        // A scene can unload the manager before the integration's sceneLoaded
        // callback. Never let an interrupted replay leave the entire game frozen.
        if (!isReplayMode) return;
        isReplayMode = false;
        RestoreManagedRuntimeStateOnDestroy();
        RestoreWorldTimeScale();
        ReplayFinished?.Invoke();
    }

    private void RestoreManagedRuntimeStateOnDestroy()
    {
        for (int i = 0; i < records.Count; i++)
            RestoreRecordOnDestroy(records[i]);
        for (int i = 0; i < DeletedPool.Count; i++)
        {
            GameObject go = DeletedPool[i];
            if (go == null) continue;
            RestoreRecordOnDestroy(go.GetComponent<Record>());
        }
    }

    private static void RestoreRecordOnDestroy(Record record)
    {
        if (ReferenceEquals(record, null) || record == null) return;
        try
        {
            record.RestoreRuntimeState();
        }
        catch (System.Exception)
        {
            // Scene objects may already be torn down with the manager.
        }
    }

    /// <summary>Connects a project-owned timeline and panel to ACE playback.</summary>
    public void SetReplayUI(Slider slider, GameObject panel)
    {
        timeLine = slider;
        replayBoxUI = panel;
    }

    /// <summary>Loads portable one-shot SFX captured alongside the ACE frames.</summary>
    public void SetReplayAudioEvents(ACEReplayAudioEvent[] audioEvents)
    {
        if (audioEvents == null || audioEvents.Length == 0)
        {
            replayAudioEvents = System.Array.Empty<ACEReplayAudioEvent>();
            nextReplayAudioEvent = 0;
            return;
        }

        System.Collections.Generic.List<ACEReplayAudioEvent> valid =
            new System.Collections.Generic.List<ACEReplayAudioEvent>(audioEvents.Length);
        for (int i = 0; i < audioEvents.Length; i++)
            if (audioEvents[i] != null && !string.IsNullOrEmpty(audioEvents[i].clipName))
                valid.Add(audioEvents[i]);
        valid.Sort((a, b) => a.frameIndex.CompareTo(b.frameIndex));
        replayAudioEvents = valid.ToArray();
        nextReplayAudioEvent = 0;
    }

    /// <summary>Sets the sample duration for an imported clip segment.</summary>
    public void SetReplaySampleInterval(float interval)
    {
        replaySampleInterval = Mathf.Max(0.01f, interval);
    }

    /// <summary>Overrides capture cadence/capacity (Phronesis uses 20 Hz samples).</summary>
    public void SetRecordSettings(int maxLength, float interval)
    {
        recordMaxLength = Mathf.Clamp(maxLength, 2, 10000);
        recordInterval = Mathf.Max(0.01f, interval);
        replaySampleInterval = recordInterval;
    }

    /// <summary>Enables transform/Animator interpolation between samples.</summary>
    public void SetInterpolationEnabled(bool enabled)
    {
        interpolation = enabled;
    }

    // Update is called once per frame.
    private void Update()
    {
        if (isReplayMode)
        {
            if (state == ReplayState.PLAYING && !usingSlider)
                TickReplay();
            else if (state == ReplayState.TRAVEL_BACK)
                TravelBack();
        }
        else if (captureEnabled)
        {
            TickCapture();
        }
    }

    private void TickCapture()
    {
        // Keep capture time in real seconds so Death-scene fast-forward and
        // monitor refresh rate cannot change the clip's sampling cadence.
        // A paused game should not accumulate duplicate stationary samples.
        if (Time.timeScale > 0.0001f)
            recordTimer += Time.unscaledDeltaTime;

        float interval = Mathf.Max(0.01f, recordInterval);
        if (recordTimer < interval) return;

        int due = Mathf.Max(1, Mathf.FloorToInt(recordTimer / interval));
        int samples = Mathf.Min(due, 4);
        recordTimer -= due * interval;

        int maxLength = Mathf.Max(2, recordMaxLength);
        for (int sample = 0; sample < samples; sample++)
        {
            bool rolling = captureLength >= maxLength;
            for (int i = captureRecords.Count - 1; i >= 0; i--)
            {
                Record record = captureRecords[i];
                if (ReferenceEquals(record, null) || record == null) continue;
                record.UpdateFramesNum(rolling);
                record.RecordFrame();
            }

            // Destroyed tracks keep their frames for export. Once the ring
            // wraps, slide them like live tracks (without touching Unity
            // properties on the destroyed component) and drop expired ones.
            if (rolling)
            {
                for (int i = destroyedCaptureRecords.Count - 1; i >= 0; i--)
                {
                    Record record = destroyedCaptureRecords[i];
                    if (ReferenceEquals(record, null))
                    {
                        destroyedCaptureRecords.RemoveAt(i);
                        continue;
                    }
                    record.SlideDestroyedFrame();
                    if (record.GetLength() > 0 && record.GetRecordDeletedFrame() > 0)
                        continue;
                    destroyedCaptureRecords.RemoveAt(i);
                    for (int r = records.Count - 1; r >= 0; r--)
                        if (ReferenceEquals(records[r], record)) records.RemoveAt(r);
                }
            }

            // Capture duration follows the real sampling clock even while no
            // actors are alive, so later spawns stay aligned on the timeline.
            if (captureLength < maxLength) captureLength++;
        }
    }

    private void TickReplay()
    {
        int lastFrame = Mathf.Max(0, GetReplayLength() - 1);
        float interval = Mathf.Max(0.01f, replaySampleInterval);
        if (frameIndex < lastFrame)
        {
            replayTimer += Time.unscaledDeltaTime * CurrentSpeed;
            while (replayTimer >= interval && frameIndex < lastFrame)
            {
                replayTimer -= interval;
                frameIndex++;
            }

            if (frameIndex >= lastFrame)
            {
                frameIndex = lastFrame;
                replayTimer = 0f;
                state = ReplayState.PAUSE;
                reachedReplayEnd = true;
            }
        }
        else
        {
            replayTimer = 0f;
            state = ReplayState.PAUSE;
            reachedReplayEnd = true;
        }

        if (!externalTimeline && timeLine != null)
            timeLine.SetValueWithoutNotify(frameIndex);
        PlayReplayAudioEvents(frameIndex);
        ApplyReplayFrame();
        if (state == ReplayState.PAUSE)
            SetReplayAudioPaused(true);

        // Keep the detached replay camera aligned with the gameplay camera
        // until the user starts moving it freely. Never sync while the scene
        // camera is disabled (replay camera in use): a stale Camera.main
        // match would snap the viewer's camera back every frame and fight
        // the project-owned player-follow camera.
        if (current != null && replayCam != null && current.isActiveAndEnabled &&
            Camera.main == current)
            replayCam.transform.SetPositionAndRotation(current.transform.position,
                current.transform.rotation);
    }

    private void ApplyReplayFrame(bool reverse = false)
    {
        EnsurePlaybackOrder();
        float interval = Mathf.Max(0.01f, replaySampleInterval);
        float normalizedTime = replayTimer / interval;
        float alpha = interpolation
            ? Mathf.Clamp01(reverse ? 1f - normalizedTime : normalizedTime)
            : 0f;

        for (int i = 0; i < records.Count; i++)
        {
            Record record = records[i];
            if (record == null || record.GetGameObject() == null) continue;

            int localIndex = frameIndex - record.GetFirstFrameIndex();
            HandleDeletedObjects(record, frameIndex);
            HandleInstantiatedObjects(record, localIndex);
            if (!IsRecordActiveInReplay(record, frameIndex)) continue;

            Frame frame = record.GetFrameAtIndex(localIndex);
            if (frame == null) continue;

            if (interpolation)
                InterpolateTransforms(record, localIndex, alpha);
            else
                SetTransforms(record, localIndex);

            AudioSource source = record.GetAudioSource();
            if (source != null && frame.HasAudioData)
            {
                if (frame.AudioPlaying)
                {
                    if (!source.isPlaying) source.Play();
                    source.pitch = frame.AudioPitch;
                    source.volume = frame.AudioVolume;
                    source.panStereo = frame.AudioPanStereo;
                    source.spatialBlend = frame.AudioSpatialBlend;
                    source.reverbZoneMix = frame.AudioReverbZoneMix;
                }
                else if (source.isPlaying)
                {
                    source.Stop();
                }
            }

            ParticleSystem particle = record.GetParticle();
            if (particle != null)
            {
                float particleTime = frame.ParticleTime();
                Frame nextFrame = record.GetFrameAtIndex(localIndex + 1);
                if (interpolation && nextFrame != null)
                    particleTime = Mathf.Lerp(particleTime, nextFrame.ParticleTime(), alpha);

                if (particleTime > 0f)
                {
                    // Replay runs with the world clock frozen. Reconstruct the
                    // recorded particle age explicitly instead of letting the
                    // live simulation drift between frames.
                    particle.Simulate(particleTime, true, true, false);
                    particle.Play(true);
                }
                else if (particle.isPlaying)
                {
                    particle.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                }
            }
        }
    }

    /// <summary>
    /// Re-applies recorded transforms after Unity's Animator update phase.
    /// Animator evaluation runs after Update every frame (even at timeScale 0);
    /// with Write Defaults it resets Model.localScale to +1 and restores the
    /// unmirrored clip pose on Model, which made recorded characters face the
    /// wrong way during playback. LateUpdate restores the captured pose before
    /// rendering and before the replay follow camera reads the player.
    /// </summary>
    private void LateUpdate()
    {
        if (!isReplayMode || lateTransformRecords.Count == 0) return;

        float interval = Mathf.Max(0.01f, replaySampleInterval);
        float normalizedTime = replayTimer / interval;
        float alpha = interpolation
            ? Mathf.Clamp01(state == ReplayState.TRAVEL_BACK ? 1f - normalizedTime : normalizedTime)
            : 0f;

        for (int i = 0; i < lateTransformRecords.Count; i++)
        {
            Record record = lateTransformRecords[i];
            if (record == null) continue;
            GameObject go = record.GetGameObject();
            if (go == null) continue;
            if (!IsRecordActiveInReplay(record, frameIndex)) continue;

            int localIndex = frameIndex - record.GetFirstFrameIndex();
            Frame actual = record.GetFrameAtIndex(localIndex);
            if (actual == null) continue;

            Frame next = interpolation ? record.GetFrameAtIndex(localIndex + 1) : null;
            Transform target = go.transform;
            if (next != null)
            {
                float blend = Mathf.Clamp01(alpha);
                target.position = Vector3.Lerp(actual.GetPosition(), next.GetPosition(), blend);
                target.rotation = Quaternion.Lerp(actual.GetRotation(), next.GetRotation(), blend);
                target.localScale = LerpScale(actual.GetScale(), next.GetScale(), blend);
            }
            else
            {
                target.position = actual.GetPosition();
                target.rotation = actual.GetRotation();
                target.localScale = actual.GetScale();
            }
        }
    }

    //-------------- FUNCTIONS TO ACTIVATE AND DEACTIVATE GAMEOBJECTS (FOR INSTANTIATION AND DELETION) ----------------//

    /// <summary>
    /// Highest record of the same runtime-spawned hierarchy. A spawned prefab
    /// carries records on its root and on child meshes/animators; all of them
    /// share the frame index at which the instance appeared. Hiding the child
    /// itself before that frame left it permanently inactive after the root
    /// track reactivated the instance later.
    /// </summary>
    private Record FindSpawnRootRecord(Record rec)
    {
        if (rec == null || !rec.IsInstantiated()) return null;
        int firstFrame = rec.GetFirstFrameIndex();
        Record highestSameSpawn = rec;
        Transform cursor = rec.transform.parent;
        while (cursor != null)
        {
            Record ancestor = cursor.GetComponent<Record>();
            if (ancestor != null)
            {
                // A child record added to an existing actor hierarchy (for
                // example a late AudioSource/ParticleSystem on a scene mob) is
                // not a separate spawn: its ancestor controls existence. Only
                // a runtime-spawned hierarchy shares one first frame.
                if (!ancestor.IsInstantiated() ||
                    ancestor.GetFirstFrameIndex() != firstFrame)
                    return null;
                highestSameSpawn = ancestor;
            }
            cursor = cursor.parent;
        }
        return highestSameSpawn;
    }

    // This function activates/deactivates instantiated GameObjects for replay.
    void HandleInstantiatedObjects(Record rec, int index)
    {
        if (rec == null || rec.GetGameObject() == null) return;
        Record spawnRoot = FindSpawnRootRecord(rec);
        if (spawnRoot == null || spawnRoot.GetGameObject() == null) return;
        GameObject rootObject = spawnRoot.GetGameObject();

        if (frameIndex < spawnRoot.GetFirstFrameIndex())
        {
            // Before the spawn frame hide only the spawn root. Children keep
            // their recorded activeSelf state so they reappear with the root.
            if (rootObject.activeSelf) rootObject.SetActive(false);
            return;
        }

        int deletedFrame = spawnRoot.GetRecordDeletedFrame();
        if (deletedFrame != -1 && frameIndex >= deletedFrame) return;

        // The root track's recorded active flag drives SetActive every frame
        // (mob deaths, boss phases, etc.). Forcing the root active here used
        // to resurrect dead mobs every frame and toggle their OnEnable scripts.
        if (spawnRoot.GetLength() > 0) return;
        if (!rootObject.activeSelf) rootObject.SetActive(true);
    }

    //Function to activate and deactivate GameObjects that were deleted during the recording phase to simulate the deletion of them
    void HandleDeletedObjects(Record rec, int index)
    {
        if (rec == null || rec.GetRecordDeletedFrame() == -1) return;
        GameObject deletedObject = rec.GetDeletedGO();
        if (deletedObject == null) return;

        if (deletedObject.activeInHierarchy)
        {
            if (index >= rec.GetRecordDeletedFrame())
                deletedObject.SetActive(false);
        }
        else if (!rec.IsInstantiated() && index < rec.GetRecordDeletedFrame())
        {
            deletedObject.SetActive(true);
        }
    }

    void CheckDeletedObjects(Record rec)
    {
        if (rec == null || rec.GetRecordDeletedFrame() != 0) return;

        GameObject deletedObject = rec.GetDeletedGO();
        if (deletedObject == null)
        {
            records.Remove(rec);
            return;
        }

        Record deletedRecord = deletedObject.GetComponent<Record>();
        if (deletedRecord != null)
            records.Remove(deletedRecord);
        RemoveRecordsFromList(deletedObject);
        DeletedPool.Remove(deletedObject);
        Destroy(deletedObject);
    }

    //Function that checks in the given frame (index), if the record is active
    bool IsRecordActiveInReplay(Record rec, int index)
    {
        bool ret = false;

        int instantiatedFrame = rec.GetFirstFrameIndex();
        int deletedFrame = rec.GetRecordDeletedFrame();

        //it has not been instantiated neither deleted
        if(rec.IsInstantiated() == false && deletedFrame == -1)
        {
            ret = true;
        }
        //it has been instantiated and deleted
        else if(rec.IsInstantiated() && deletedFrame != -1)
        {
            if(index >= instantiatedFrame && index < deletedFrame)
                ret = true;
        }
        //it has been only instantiated
        else if(rec.IsInstantiated())
        {
            if (index >= instantiatedFrame)
                ret = true;
        }
        //it has been only deleted
        else if (deletedFrame != -1)
        {
            if (index < deletedFrame)
                ret = true;
        }

        return ret;
    }


    //Custom function to delete gameobjects that are recorded.
    //REALLY IMPORTANT to use this function if the deleted GO is using a record component
    public void DestroyRecordedGO(GameObject obj)
    {
        DeletedPool.Add(obj);
        obj.SetActive(false);

        Record r = obj.GetComponent<Record>();
        if (r != null)
        {
            r.SetRecordDeletedFrame(GetReplayLength() - 1);
            r.SetDeletedGameObject(obj);
        }

        SetDeleteChildrenRecords(obj, obj);         
    }

    //Set deleted frame and go deleted to childs with also records
    private void SetDeleteChildrenRecords(GameObject deletedGO, GameObject obj)
    {
        for (int i = 0; i < obj.transform.childCount; i++)
        {
            GameObject child = obj.transform.GetChild(i).gameObject;

            Record r = child.GetComponent<Record>();
            if(r != null)
            {
                r.SetRecordDeletedFrame(GetReplayLength() - 1);
                r.SetDeletedGameObject(deletedGO);
            }               

            SetDeleteChildrenRecords(deletedGO, child);
        }
    }

    //function to remove all the deleted records from the list of records
    private void RemoveRecordsFromList(GameObject obj)
    {
        for (int i = 0; i < obj.transform.childCount; i++)
        {
            GameObject child = obj.transform.GetChild(i).gameObject;
            Record r = child.GetComponent<Record>();
            if(r != null)
                records.Remove(r);

            RemoveRecordsFromList(child);
        }
    }

    //------------------------------------ END OF INSTANTIATION AND DELETION METHODS -------------------------------------//

    //Add record to records list
    public void AddRecord(Record r)
    {
        if (ReferenceEquals(r, null) || r == null) return;
        if (records.Contains(r))
        {
            // Imported tracks populate their frames after Initialize; refresh
            // the cached timeline length when that happens.
            replayLengthDirty = true;
            return;
        }
        // Playback records are imported explicitly before replay starts. A late
        // Start/Initialize on a runtime-spawned clone must not add an empty
        // phantom track in the middle of a replay.
        if (isReplayMode) return;
        records.Add(r);
        if (captureEnabled) captureRecords.Add(r);
        replayLengthDirty = true;
        playbackOrderDirty = true;
    }

    /// <summary>
    /// Applies transforms/Animator snapshots parent-first. ACE track order is
    /// arbitrary (child tracks can precede their parent); setting a child's
    /// world pose before its parent moves it a frame behind, and a parent's
    /// Animator update would overwrite the child's recorded mirrored pose
    /// (which made mirrored characters face the wrong way during playback).
    /// </summary>
    private void EnsurePlaybackOrder()
    {
        if (!playbackOrderDirty) return;
        playbackOrderDirty = false;
        if (records.Count < 2) return;

        Dictionary<Record, int> depths = new Dictionary<Record, int>(records.Count);
        for (int i = 0; i < records.Count; i++)
        {
            Record record = records[i];
            if (record == null) continue;
            int depth = 0;
            Transform cursor = record.transform.parent;
            while (cursor != null)
            {
                depth++;
                cursor = cursor.parent;
            }
            depths[record] = depth;
        }
        records.Sort((a, b) =>
        {
            int da = a != null && depths.TryGetValue(a, out int va) ? va : -1;
            int db = b != null && depths.TryGetValue(b, out int vb) ? vb : -1;
            return da.CompareTo(db);
        });

        // Tracks that live on or below an Animator (the character Model under
        // Love/Blu/Rose/MechaLove, etc.) are overwritten again by Unity's
        // automatic Animator evaluation after Update (Write Defaults resets
        // the mirrored Model scale and the clip restores authored root
        // motion). They must be re-applied in LateUpdate, after the Animator.
        lateTransformRecords.Clear();
        for (int i = 0; i < records.Count; i++)
        {
            Record record = records[i];
            if (record == null) continue;
            if (HasAnimatorInChain(record.transform))
                lateTransformRecords.Add(record);
        }
    }

    private static bool HasAnimatorInChain(Transform target)
    {
        Transform cursor = target;
        while (cursor != null)
        {
            if (cursor.GetComponent<Animator>() != null) return true;
            cursor = cursor.parent;
        }
        return false;
    }

    //Get max length of recordable frames.
    public int GetMaxLength()
    {
        return recordMaxLength;
    }

    public int GetAnimatorRecordLength()
    {
        // Kept as an ACE compatibility method; portable Animator snapshots do
        // not consume Unity's capped native recorder buffer.
        return Mathf.Clamp(recordMaxLength, 1, 10000);
    }

    //Actual replay length.
    public int GetReplayLength()
    {
        if (captureEnabled) return captureLength;
        if (!replayLengthDirty) return cachedReplayLength;

        int value = 0;
        for (int i = 0; i < records.Count; i++)
        {
            Record record = records[i];
            if (ReferenceEquals(record, null) || record == null) continue;
            int recordEnd = record.GetFirstFrameIndex() + record.GetLength();
            if (recordEnd > value) value = recordEnd;
        }
        cachedReplayLength = value;
        replayLengthDirty = false;
        return value;
    }

    //Return if in replayMode or not
    public bool ReplayMode()
    {
        return isReplayMode;
    }

    //set transforms from the frame at record[index]
    void SetTransforms(Record rec, int index)
    {
        if (rec == null) return;
        GameObject go = rec.GetGameObject();
        Frame frame = rec.GetFrameAtIndex(index);
        if (go == null || frame == null) return;

        go.transform.position = frame.GetPosition();
        go.transform.rotation = frame.GetRotation();
        go.transform.localScale = frame.GetScale();
        if (go.activeSelf != frame.IsActive())
            go.SetActive(frame.IsActive());
        rec.ApplyAnimatorFrame(index);
    }

    void InterpolateTransforms(Record rec, int index, float value)
    {
        if (rec == null) return;
        GameObject go = rec.GetGameObject();
        Frame actual = rec.GetFrameAtIndex(index);
        Frame next = rec.GetFrameAtIndex(index + 1);
        if (go == null || actual == null) return;

        if (next == null)
        {
            go.transform.position = actual.GetPosition();
            go.transform.rotation = actual.GetRotation();
            go.transform.localScale = actual.GetScale();
            if (go.activeSelf != actual.IsActive()) go.SetActive(actual.IsActive());
            rec.ApplyAnimatorFrame(index);
            return;
        }

        value = Mathf.Clamp01(value);
        go.transform.position = Vector3.Lerp(actual.GetPosition(), next.GetPosition(), value);
        go.transform.rotation = Quaternion.Lerp(actual.GetRotation(), next.GetRotation(), value);
        go.transform.localScale = LerpScale(actual.GetScale(), next.GetScale(), value);
        bool active = value < 0.5f ? actual.IsActive() : next.IsActive();
        if (go.activeSelf != active)
            go.SetActive(active);
        rec.ApplyAnimatorFrame(index, value);
    }

    /// <summary>
    /// Interpolates a scale without crossing zero. Mirrored characters flip
    /// localScale.x between +1 and -1 when they turn; plain Lerp passed through
    /// zero and visibly squashed the model on every turn in the replay.
    /// </summary>
    private static Vector3 LerpScale(Vector3 from, Vector3 to, float value)
    {
        return new Vector3(
            LerpSigned(from.x, to.x, value),
            LerpSigned(from.y, to.y, value),
            LerpSigned(from.z, to.z, value));
    }

    private static float LerpSigned(float from, float to, float value)
    {
        if ((from > 0f && to < 0f) || (from < 0f && to > 0f))
            return value < 0.5f ? from : to;
        return Mathf.Lerp(from, to, value);
    }

    private void PlayReplayAudioEvents(int currentFrame)
    {
        while (nextReplayAudioEvent < replayAudioEvents.Length)
        {
            ACEReplayAudioEvent audioEvent = replayAudioEvents[nextReplayAudioEvent];
            if (audioEvent == null)
            {
                nextReplayAudioEvent++;
                continue;
            }
            if (audioEvent.frameIndex > currentFrame) break;

            GameSfx.PlayReplayEvent(audioEvent.clipName, audioEvent.position,
                audioEvent.volume, audioEvent.pitch, audioEvent.spatialBlend,
                audioEvent.maxDistance);
            nextReplayAudioEvent++;
        }
    }

    private void ResetReplayAudioCursor(int frame)
    {
        nextReplayAudioEvent = 0;
        if (frame <= 0) return;

        while (nextReplayAudioEvent < replayAudioEvents.Length &&
               replayAudioEvents[nextReplayAudioEvent] != null &&
               replayAudioEvents[nextReplayAudioEvent].frameIndex <= frame)
            nextReplayAudioEvent++;
    }

    //Set audio source parameters from audio data
    void SetAudioProperties(AudioSource source, AudioData data)
    {
        source.pitch = data.GetPitch();
        source.volume = data.GetVolume();
        source.panStereo = data.GetPanStereo();
        source.spatialBlend = data.GetSpatialBlend();
        source.reverbZoneMix = data.GetReverbZoneMix();
    }

    //Create ACE's temporary playback camera. Phronesis supplies its own
    //controller and UI; the third-party free-fly component is not attached.
    void InstantiateReplayCamera()
    {
        current = Camera.main;
        sceneCameras = Camera.allCameras;
        originalSceneCameraStates = new bool[sceneCameras.Length];
        for (int i = 0; i < sceneCameras.Length; i++)
            originalSceneCameraStates[i] = sceneCameras[i] != null && sceneCameras[i].enabled;

        replayCam = new GameObject("ACE Replay Camera");
        replayCameraComponent = replayCam.AddComponent<Camera>();
        if (current != null)
        {
            replayCameraComponent.CopyFrom(current);
            CopyUniversalCameraData(current, replayCameraComponent);
            replayCam.transform.SetPositionAndRotation(current.transform.position,
                current.transform.rotation);
            replayCam.tag = "Untagged";
            replayCameraComponent.enabled = true;
        }
        selectedSceneCamera = -1;
    }

    private static void CopyUniversalCameraData(Camera source, Camera destination)
    {
        if (source == null || destination == null) return;

        UniversalAdditionalCameraData sourceData =
            source.GetComponent<UniversalAdditionalCameraData>();
        UniversalAdditionalCameraData destinationData =
            destination.GetComponent<UniversalAdditionalCameraData>();
        if (destinationData == null)
            destinationData = destination.gameObject.AddComponent<UniversalAdditionalCameraData>();
        if (sourceData == null) return;

        destinationData.renderShadows = sourceData.renderShadows;
        destinationData.renderPostProcessing = sourceData.renderPostProcessing;
        destinationData.antialiasing = sourceData.antialiasing;
        destinationData.antialiasingQuality = sourceData.antialiasingQuality;
        destinationData.stopNaN = sourceData.stopNaN;
        destinationData.dithering = sourceData.dithering;
        destinationData.requiresDepthTexture = sourceData.requiresDepthTexture;
        destinationData.requiresColorTexture = sourceData.requiresColorTexture;
        destinationData.volumeLayerMask = sourceData.volumeLayerMask;
        destinationData.volumeTrigger = sourceData.volumeTrigger;

        // URP 17.6 exposes rendererIndex only internally. Match the active
        // renderer against the public renderer list, then assign its index.
        UniversalRenderPipelineAsset pipelineAsset =
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        if (pipelineAsset == null) return;

        UnityEngine.Rendering.Universal.ScriptableRenderer sourceRenderer =
            sourceData.scriptableRenderer;
        if (sourceRenderer == null) return;

        for (int i = 0; i < pipelineAsset.rendererDataList.Length; i++)
        {
            if (pipelineAsset.GetRenderer(i) != sourceRenderer) continue;
            destinationData.SetRenderer(i);
            break;
        }
    }

    //Delete instantiated replay camera
    void DeleteReplayCam()
    {
        if (replayCam != null)
        {
            if (replayCameraComponent != null)
                replayCameraComponent.enabled = false;
            Destroy(replayCam);
        }
        replayCam = null;
        replayCameraComponent = null;
    }

    /// <summary>Use the ACE replay camera with the game's custom camera rig.</summary>
    public void UseReplayCamera()
    {
        if (!isReplayMode || replayCameraComponent == null) return;
        for (int i = 0; i < sceneCameras.Length; i++)
            if (sceneCameras[i] != null) sceneCameras[i].enabled = false;
        replayCameraComponent.enabled = true;
        selectedSceneCamera = -1;
    }

    /// <summary>Switches to one of the cameras that was enabled in the scene.</summary>
    public bool SelectSceneCamera(int index)
    {
        if (!isReplayMode || sceneCameras == null || index < 0 || index >= sceneCameras.Length ||
            sceneCameras[index] == null)
            return false;

        if (replayCameraComponent != null) replayCameraComponent.enabled = false;
        for (int i = 0; i < sceneCameras.Length; i++)
            if (sceneCameras[i] != null) sceneCameras[i].enabled = i == index;
        selectedSceneCamera = index;
        return true;
    }

    public bool SelectNextSceneCamera()
    {
        if (sceneCameras == null || sceneCameras.Length == 0) return false;
        int start = selectedSceneCamera < 0 ? -1 : selectedSceneCamera;
        for (int offset = 1; offset <= sceneCameras.Length; offset++)
        {
            int candidate = (start + offset + sceneCameras.Length) % sceneCameras.Length;
            if (sceneCameras[candidate] != null)
                return SelectSceneCamera(candidate);
        }
        return false;
    }

    public string GetSceneCameraName(int index)
    {
        return sceneCameras != null && index >= 0 && index < sceneCameras.Length &&
               sceneCameras[index] != null
            ? sceneCameras[index].name : string.Empty;
    }

    //Slider event: has been clicked
    public void SliderClick()
    {
        usingSlider = true;
    }

    //Slider event: has been released
    public void SliderRelease()
    {
        // Discard one-shots from the previous position before applying a seek.
        GameSfx.StopTransientAudioForReplay();
        if (!externalTimeline && timeLine != null)
            frameIndex = Mathf.Clamp(Mathf.RoundToInt(timeLine.value), 0,
                Mathf.Max(0, GetReplayLength() - 1));
        reachedReplayEnd = false;
        replayTimer = 0f;
        ResetReplayAudioCursor(frameIndex);
        ApplyReplayFrame();
        usingSlider = false;
    }

    /// <summary>
    /// Enables a project-owned timeline whose slider value is expressed in
    /// global clip seconds instead of frame indices. The manager then never
    /// reads or writes the slider itself; the UI maps requests to SeekToFrame.
    /// </summary>
    public void SetExternalTimeline(bool enabled)
    {
        externalTimeline = enabled;
    }

    /// <summary>Seek to an ACE frame using the project-owned timeline.</summary>
    public void SeekToFrame(int targetFrame)
    {
        if (!isReplayMode || GetReplayLength() < 1) return;

        state = ReplayState.PAUSE;
        reachedReplayEnd = false;
        SetReplayAudioPaused(true);
        frameIndex = Mathf.Clamp(targetFrame, 0, GetReplayLength() - 1);
        replayTimer = 0f;
        if (!externalTimeline && timeLine != null)
            timeLine.SetValueWithoutNotify(frameIndex);
        SliderClick();
        SliderRelease();
    }

    //------------- REPLAY TOOLS -------------------//

    // Start replay mode.
    public void EnterReplayMode()
    {
        if (isReplayMode) return;
        replayLengthDirty = true;
        if (timeLine == null || replayBoxUI == null || GetReplayLength() < 2)
        {
            Debug.LogWarning("ACE Replay needs a UI timeline and at least two recorded frames.");
            return;
        }

        current = Camera.main;
        if (current == null)
        {
            Debug.LogWarning("ACE Replay cannot start because the scene has no enabled MainCamera.");
            return;
        }

        InstantiateReplayCamera();
        isReplayMode = true;
        playbackOrderDirty = true;
        frameIndex = 0;
        replayTimer = 0f;
        reachedReplayEnd = false;
        ResetReplayAudioCursor(0);
        if (!externalTimeline)
        {
            timeLine.maxValue = Mathf.Max(0, GetReplayLength() - 1);
            timeLine.SetValueWithoutNotify(frameIndex);
        }
        UIvisibility(true);
        state = ReplayState.PAUSE;
        speedIndex = 2;
        FreezeWorldForReplay();

        for (int i = 0; i < records.Count; i++)
        {
            Record record = records[i];
            if (record == null) continue;

            record.SetKinematic(true);
            record.ManageScripts(false);
            record.BeginReplayAnimator();
            AudioSource recordedAudio = record.GetAudioSource();
            if (recordedAudio != null) recordedAudio.Stop();
            ParticleSystem particle = record.GetParticle();
            if (particle != null)
                particle.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        ApplyReplayFrame();
    }

    // Exit replay mode.
    public void QuitReplayMode()
    {
        if (!isReplayMode) return;

        EnsurePlaybackOrder();
        foreach (GameObject go in DeletedPool)
        {
            if (go == null) continue;
            Record record = go.GetComponent<Record>();
            if (record != null) records.Remove(record);
            RemoveRecordsFromList(go);
            Destroy(go);
        }
        DeletedPool.Clear();

        for (int i = 0; i < records.Count; i++)
        {
            Record record = records[i];
            if (record == null) continue;

            int lastIndex = record.GetLength() - 1;
            AudioSource replayAudio = record.GetAudioSource();
            if (replayAudio != null) replayAudio.Stop();

            // Apply the final archived pose while gameplay scripts are still
            // disabled and the body is kinematic; then release physics, restore
            // the scripts and hand the Animator back with its saved settings.
            Frame lastFrame = lastIndex >= 0 ? record.GetFrameAtIndex(lastIndex) : null;
            if (lastIndex >= 0)
            {
                SetTransforms(record, lastIndex);

                ParticleSystem particle = record.GetParticle();
                if (particle != null)
                {
                    particle.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                    if (lastFrame != null && lastFrame.ParticleTime() > 0f)
                    {
                        particle.Simulate(lastFrame.ParticleTime(), true, true, false);
                        particle.Play(true);
                    }
                }
            }

            record.SetKinematic(false);
            if (lastIndex >= 0)
            {
                Rigidbody rb = record.GetRigidbody();
                if (rb != null && lastFrame != null)
                {
                    rb.linearVelocity = lastFrame.GetRBVelocity();
                    rb.angularVelocity = lastFrame.GetRBAngularVelocity();
                }
            }

            record.ManageScripts(true);
            record.ClearFrameList();
        }

        for (int i = 0; i < sceneCameras.Length; i++)
            if (sceneCameras[i] != null && i < originalSceneCameraStates.Length)
                sceneCameras[i].enabled = originalSceneCameraStates[i];

        DeleteReplayCam();
        UIvisibility(false);
        sceneCameras = System.Array.Empty<Camera>();
        originalSceneCameraStates = System.Array.Empty<bool>();
        current = null;
        selectedSceneCamera = -1;
        usingSlider = false;
        externalTimeline = false;
        reachedReplayEnd = false;
        captureEnabled = false;
        captureRecords.Clear();
        destroyedCaptureRecords.Clear();
        captureLength = 0;
        replayLengthDirty = true;
        isReplayMode = false;
        RestoreWorldTimeScale();
        ReplayFinished?.Invoke();
    }

    //Start replay from beginning.
    public void RestartReplay()
    {
        GameSfx.StopTransientAudioForReplay();
        SeekToFrame(0);
    }

    //Pause and resume the replay clock. Gameplay time remains frozen either way.
    public void PauseResume()
    {
        if (!isReplayMode) return;
        if (state == ReplayState.PAUSE)
        {
            reachedReplayEnd = false;
            state = ReplayState.PLAYING;
            SetReplayAudioPaused(false);
        }
        else if (state == ReplayState.PLAYING)
        {
            reachedReplayEnd = false;
            state = ReplayState.PAUSE;
            SetReplayAudioPaused(true);
        }
    }

    //Advances or reverses by one recorded sample.
    public void GoForward()
    {
        if (isReplayMode) SeekToFrame(frameIndex + 1);
    }

    public void GoBack()
    {
        if (isReplayMode) SeekToFrame(frameIndex - 1);
    }

    //Speed controls affect only the deterministic replay clock.
    public void SpeedUp()
    {
        if (speedIndex < speeds.Length - 1) speedIndex++;
    }

    public void SpeedDown()
    {
        if (speedIndex > 0) speedIndex--;
    }

    /// <summary>Restores a preserved playback speed across scene segments.</summary>
    public void SetSpeedIndex(int index)
    {
        speedIndex = Mathf.Clamp(index, 0, speeds.Length - 1);
    }

    // Compatibility entry points for the upstream prefab buttons.
    public void NextCamera() { SelectNextSceneCamera(); }

    public void PreviousCamera()
    {
        if (!isReplayMode || sceneCameras == null || sceneCameras.Length == 0) return;
        int start = selectedSceneCamera < 0 ? 0 : selectedSceneCamera;
        for (int offset = 1; offset <= sceneCameras.Length; offset++)
        {
            int candidate = (start - offset + sceneCameras.Length * 2) % sceneCameras.Length;
            if (sceneCameras[candidate] != null)
            {
                SelectSceneCamera(candidate);
                return;
            }
        }
    }

    // visibility UI of replay
    public void UIvisibility(bool b)
    {
        if (replayBoxUI != null)
            replayBoxUI.SetActive(b);
    }



    //------------------------------------------------------------------------
    //------------------- TRAVEL BACK IN TIME FUNCTIONS ----------------------
    //------------------------------------------------------------------------

    private float timerTravelBack;
    private bool travelBackTime;

    public void StartTravelBack(float time)
    {
        StartTravelBackInternal(Mathf.Max(0f, time), true);
    }

    public void StartTravelBack()
    {
        StartTravelBackInternal(0f, false);
    }

    private void StartTravelBackInternal(float duration, bool useDuration)
    {
        if (isReplayMode || GetReplayLength() < 1) return;
        if (captureEnabled) EndCapture();

        isReplayMode = true;
        playbackOrderDirty = true;
        FreezeWorldForReplay();
        timerTravelBack = duration;
        travelBackTime = useDuration;
        state = ReplayState.TRAVEL_BACK;
        speedIndex = 2;
        frameIndex = GetReplayLength() - 1;
        replayTimer = 0f;

        for (int i = 0; i < records.Count; i++)
        {
            Record record = records[i];
            if (record == null) continue;
            record.SetKinematic(true);
            record.ManageScripts(false);
            record.BeginReplayAnimator();
            AudioSource source = record.GetAudioSource();
            if (source != null) source.Stop();
        }
        ApplyReplayFrame();
    }

    private void TravelBack()
    {
        float interval = Mathf.Max(0.01f, replaySampleInterval);
        if (travelBackTime)
        {
            timerTravelBack -= Time.unscaledDeltaTime;
            if (timerTravelBack <= 0f)
            {
                ExitTravelBack();
                return;
            }
        }

        replayTimer += Time.unscaledDeltaTime * CurrentSpeed;
        while (replayTimer >= interval && frameIndex > 0)
        {
            replayTimer -= interval;
            frameIndex--;
        }

        if (frameIndex == 0 && (!interpolation || replayTimer >= interval))
        {
            replayTimer = interval;
            ApplyReplayFrame(true);
            ExitTravelBack();
            return;
        }

        ApplyReplayFrame(true);
    }

    public void ExitTravelBack()
    {
        for (int i = 0; i < records.Count; i++)
        {
            Record record = records[i];
            if (record == null) continue;

            int localIndex = Mathf.Clamp(frameIndex - record.GetFirstFrameIndex(),
                0, Mathf.Max(0, record.GetLength() - 1));
            Frame frame = record.GetFrameAtIndex(localIndex);
            bool activeInReplay = IsRecordActiveInReplay(record, frameIndex);

            // Leave the rig on the exact timeline sample before gameplay resumes.
            if (activeInReplay && record.GetLength() > 0 && record.GetGameObject() != null)
                SetTransforms(record, localIndex);

            record.SetKinematic(false);

            Rigidbody body = record.GetRigidbody();
            if (body != null && frame != null && activeInReplay)
            {
                body.linearVelocity = frame.GetRBVelocity();
                body.angularVelocity = frame.GetRBAngularVelocity();
            }

            if (record.GetRecordDeletedFrame() != -1 &&
                frameIndex < record.GetRecordDeletedFrame())
                DeletedPool.Remove(record.GetDeletedGO());

            if (record.IsInstantiated() && frameIndex < record.GetFirstFrameIndex())
            {
                GameObject go = record.GetGameObject();
                if (go != null) DestroyRecordedGO(go);
            }

            record.ManageScripts(true);
            record.ClearFrameList();
        }

        foreach (GameObject go in DeletedPool)
        {
            if (go == null) continue;
            Record record = go.GetComponent<Record>();
            if (record != null) records.Remove(record);
            RemoveRecordsFromList(go);
            Destroy(go);
        }
        DeletedPool.Clear();

        state = ReplayState.PAUSE;
        travelBackTime = false;
        isReplayMode = false;
        RestoreWorldTimeScale();
    }

}

} // namespace ACEReplay
