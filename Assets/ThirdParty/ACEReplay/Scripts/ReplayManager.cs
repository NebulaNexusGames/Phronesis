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
    // Registration can visit the same hierarchy many times. Keep membership
    // O(1) instead of scanning the growing records list for every child track.
    private readonly HashSet<Record> recordLookup =
        new HashSet<Record>(RecordReferenceComparer.Instance);
    private bool recordLookupDirty = true;
    private bool isReplayMode = false;
    private float replaySampleInterval = 0.2f;
    private float previousTimeScale = 1f;
    private bool replayOwnsTimeScale;
    private bool previousAudioListenerPause;
    private bool replayOwnsAudioPause;

    /// <summary>Raised after the replay viewer is closed, including via its Exit button.</summary>
    public event System.Action ReplayFinished;

    private bool captureEnabled;
    private ACEReplayCaptureDriver captureDriver;
    private readonly List<Record> captureRecords = new List<Record>();
    // Destroyed actors keep their managed frames alive for export, but their
    // timeline offsets still slide when the capture ring wraps around.
    private readonly List<Record> destroyedCaptureRecords = new List<Record>();
    private int captureLength;
    private bool captureFrameZeroPending;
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
    private int lastSampleAppliedFrame = -1;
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
        EnsureCaptureDriver();
    }

    private void EnsureCaptureDriver()
    {
        captureDriver = GetComponent<ACEReplayCaptureDriver>();
        if (captureDriver == null)
            captureDriver = gameObject.AddComponent<ACEReplayCaptureDriver>();
        captureDriver.Initialize(this);
    }

    private void Start()
    {
        recordTimer = 0f;
    }

    /// <summary>Begins a user-requested ACE capture, clearing any previous buffer.</summary>
    public bool BeginCapture()
    {
        if (isReplayMode) return false;
        EnsureCaptureDriver();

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
                RemoveRecordAt(i);
                continue;
            }
            record.PrepareForCapture();
            captureRecords.Add(record);
        }

        replayTimer = 0f;
        recordTimer = 0f;
        captureEnabled = true;
        captureFrameZeroPending = true;
        replayLengthDirty = true;

        // Frame zero is captured by the driver in LateUpdate, after gameplay
        // and CharacterBody.LateUpdate. BeginCapture may be called from Update,
        // so reading Unity state here would record the previous mirrored pose.
        return true;
    }

    /// <summary>Stops capture but keeps its ACE frame lists available for export.</summary>
    public void EndCapture()
    {
        bool wasCapturing = captureEnabled;
        captureEnabled = false;
        captureFrameZeroPending = false;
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
        if (enabled && !isReplayMode)
        {
            // Enabling through the compatibility flag starts a clean capture,
            // just like BeginCapture; it must not resume with an empty capture
            // record list and a stale timer left by an earlier interruption.
            if (!captureEnabled) BeginCapture();
            return;
        }

        if (captureEnabled)
        {
            // Use the same shutdown path as EndCapture so a caller cannot
            // strand the driver, native Animator recorder, or pending frame-zero
            // state by toggling the public flag directly.
            EndCapture();
            return;
        }

        captureEnabled = false;
        captureFrameZeroPending = false;
        captureRecords.Clear();
        destroyedCaptureRecords.Clear();
    }

    /// <summary>Marks the cached replay timeline length as stale.</summary>
    public void InvalidateReplayLength()
    {
        replayLengthDirty = true;
    }

    /// <summary>
    /// Notification from <see cref="Record.OnDestroy"/>: destroyed actors with
    /// captured frames stay in <see cref="records"/> for export, while empty
    /// records and records destroyed during replay are dropped immediately.
    /// </summary>
    public void OnRecordDestroyed(Record record)
    {
        if (ReferenceEquals(record, null)) return;

        if (captureRecords.Count > 0)
        {
            for (int i = captureRecords.Count - 1; i >= 0; i--)
                if (ReferenceEquals(captureRecords[i], record)) captureRecords.RemoveAt(i);
        }

        bool hasFrames = record.GetLength() > 0;
        if (!hasFrames || (isReplayMode && !captureEnabled))
        {
            for (int i = destroyedCaptureRecords.Count - 1; i >= 0; i--)
                if (ReferenceEquals(destroyedCaptureRecords[i], record))
                    destroyedCaptureRecords.RemoveAt(i);
            for (int i = records.Count - 1; i >= 0; i--)
                if (ReferenceEquals(records[i], record)) RemoveRecordAt(i);
            replayLengthDirty = true;
            return;
        }

        // Keep managed frames for archive export, including when destruction
        // happens after EndCapture but before the asynchronous save routine
        // exports the segment. Only a live capture slides destroyed offsets;
        // a post-capture destruction did not occur inside the recorded clip.
        if (captureEnabled)
        {
            if (record.GetRecordDeletedFrame() == -1)
                record.SetRecordDeletedFrame(
                    record.GetFirstFrameIndex() + record.GetLength());
            bool alreadyDestroyed = false;
            for (int i = 0; i < destroyedCaptureRecords.Count; i++)
            {
                if (ReferenceEquals(destroyedCaptureRecords[i], record))
                {
                    alreadyDestroyed = true;
                    break;
                }
            }
            if (!alreadyDestroyed) destroyedCaptureRecords.Add(record);
        }
        replayLengthDirty = true;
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
        if (captureEnabled) EndCapture();
        if (captureDriver != null) Destroy(captureDriver);
        captureDriver = null;

        // Restore per-actor state even when the manager itself is unloaded.
        // QuitReplayMode cannot be relied on during scene teardown because the
        // integration may already have released its manager reference. Use the
        // Record-level restoration for live and deleted tracks alike so saved
        // kinematic, script and Animator states are not cleared prematurely.
        RestoreManagedRuntimeStateOnDestroy();

        // A scene can unload the manager before the integration's sceneLoaded
        // callback. Never let an interrupted replay leave the entire game frozen.
        if (!isReplayMode) return;
        isReplayMode = false;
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
        lastSampleAppliedFrame = -1;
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
    }

    internal void TickCapture()
    {
        if (!captureEnabled) return;

        bool frameZeroPending = captureFrameZeroPending;
        captureFrameZeroPending = false;

        // Keep capture time in real seconds so Death-scene fast-forward and
        // monitor refresh rate cannot change the clip's sampling cadence.
        // A paused game should not accumulate duplicate stationary samples.
        if (Time.timeScale > 0.0001f)
            recordTimer += Time.unscaledDeltaTime;

        float interval = Mathf.Max(0.01f, recordInterval);
        int dueSamples = recordTimer >= interval
            ? Mathf.Max(1, Mathf.FloorToInt(recordTimer / interval))
            : 0;
        if (!frameZeroPending && dueSamples == 0) return;

        // Include frame zero in the same run-length snapshot as any due ticks.
        // This avoids a second set of Animator/Audio/Particle reads on a long
        // first frame while still capturing after CharacterBody.LateUpdate.
        int captureSamples = dueSamples + (frameZeroPending ? 1 : 0);
        if (dueSamples > 0)
        {
            // Consume only the due intervals, not the additional frame-zero
            // sample. Retaining the remainder prevents a negative timer stall.
            recordTimer = Mathf.Max(0f, recordTimer - dueSamples * interval);
        }

        int maxLength = Mathf.Max(2, recordMaxLength);
        int sampleLength = frameZeroPending ? 0 : captureLength;

        // Every live track receives the same number of samples in this pass.
        // RecordFrame reads Unity objects once and stores a run for the due
        // samples instead of repeating expensive Animator/AudioSource reads.
        for (int i = captureRecords.Count - 1; i >= 0; i--)
        {
            Record record = captureRecords[i];
            if (ReferenceEquals(record, null) || record == null) continue;
            record.RecordFrame(captureSamples, sampleLength, maxLength);
        }

        // Destroyed tracks keep their frames for export. Once the ring wraps,
        // slide them like live tracks (without touching Unity properties on the
        // destroyed component) and drop expired ones. A batch has the same final
        // state as sliding each logical sample in sequence.
        int rollingSamples = Mathf.Max(0, sampleLength + captureSamples - maxLength);
        if (rollingSamples > 0)
        {
            for (int i = destroyedCaptureRecords.Count - 1; i >= 0; i--)
            {
                Record record = destroyedCaptureRecords[i];
                if (ReferenceEquals(record, null))
                {
                    destroyedCaptureRecords.RemoveAt(i);
                    continue;
                }
                record.SlideDestroyedFrame(rollingSamples);
                if (record.GetLength() > 0 && record.GetRecordDeletedFrame() > 0)
                    continue;
                destroyedCaptureRecords.RemoveAt(i);
                for (int r = records.Count - 1; r >= 0; r--)
                    if (ReferenceEquals(records[r], record)) RemoveRecordAt(r);
            }
        }

        // Capture duration follows the real sampling clock even while no actors
        // are alive, so later spawns stay aligned on the timeline. The cap is
        // the existing ring capacity, not a change to the archive time base.
        captureLength = Mathf.Min(maxLength, sampleLength + captureSamples);
        if (frameZeroPending) replayLengthDirty = true;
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
        bool sampleChanged = frameIndex != lastSampleAppliedFrame;
        // Without interpolation there is no new visual state between logical
        // samples. Avoid walking every track on render frames where nothing
        // changed; seeks and record changes invalidate the cached frame below.
        if (!sampleChanged && !interpolation) return;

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
            if (sampleChanged)
            {
                HandleDeletedObjects(record, frameIndex);
                HandleInstantiatedObjects(record, localIndex);
            }
            if (!IsRecordActiveInReplay(record, frameIndex)) continue;

            Frame frame = record.GetFrameAtIndex(localIndex);
            if (frame == null) continue;

            if (interpolation)
                InterpolateTransforms(record, localIndex, alpha);
            else
                SetTransforms(record, localIndex);

            // Audio and particle state belongs to the logical ACE sample.
            // Reapplying it on every render frame is especially expensive for
            // ParticleSystem.Simulate/Play and is unnecessary between samples.
            if (!sampleChanged) continue;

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
        lastSampleAppliedFrame = frameIndex;
    }

    /// <summary>
    /// Re-applies recorded transforms after Unity's Animator update phase.
    /// Animator evaluation runs after Update every frame (even at timeScale 0);
    /// with Write Defaults it resets Model.localScale to +1 and restores the
    /// unmirrored clip pose on Model, which made recorded characters face the
    /// wrong way during playback. LateUpdate restores the captured pose before
    /// rendering and before the replay follow camera reads the player.
    /// Unity evaluates the internal Animator update before all LateUpdate
    /// callbacks. Gameplay controllers are disabled on replay entry; live
    /// capture instead uses ACEReplayCaptureDriver's later execution order so
    /// CharacterBody.LateUpdate has already written the mirrored pose.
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
                ApplyTransform(target,
                    Vector3.Lerp(actual.GetPosition(), next.GetPosition(), blend),
                    Quaternion.Lerp(actual.GetRotation(), next.GetRotation(), blend),
                    LerpScale(actual.GetScale(), next.GetScale(), blend));
            }
            else
            {
                ApplyTransform(target, actual.GetPosition(), actual.GetRotation(), actual.GetScale());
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
            RemoveRecord(rec);
            return;
        }

        Record deletedRecord = deletedObject.GetComponent<Record>();
        if (deletedRecord != null)
            RemoveRecord(deletedRecord);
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
                RemoveRecord(r);

            RemoveRecordsFromList(child);
        }
    }

    //------------------------------------ END OF INSTANTIATION AND DELETION METHODS -------------------------------------//

    // Unity's overloaded == treats a destroyed component as null. Reference
    // identity keeps the lookup valid while destroyed tracks are retained for
    // archive export, and RuntimeHelpers hashes remain stable after destruction.
    private sealed class RecordReferenceComparer : IEqualityComparer<Record>
    {
        public static readonly RecordReferenceComparer Instance = new RecordReferenceComparer();

        public bool Equals(Record x, Record y) { return object.ReferenceEquals(x, y); }

        public int GetHashCode(Record record)
        {
            return object.ReferenceEquals(record, null)
                ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(record);
        }
    }

    private void RebuildRecordLookup()
    {
        recordLookup.Clear();
        for (int i = 0; i < records.Count; i++)
        {
            Record record = records[i];
            // Keep destroyed wrappers too: Unity's == reports them as null,
            // while archive export still needs their managed frame rings.
            if (!ReferenceEquals(record, null)) recordLookup.Add(record);
        }
        recordLookupDirty = false;
    }

    /// <summary>Removes a record while keeping the membership cache coherent.</summary>
    public void RemoveRecordAt(int index)
    {
        Record record = records[index];
        records.RemoveAt(index);
        if (!recordLookupDirty) recordLookup.Remove(record);
        for (int i = captureRecords.Count - 1; i >= 0; i--)
            if (ReferenceEquals(captureRecords[i], record)) captureRecords.RemoveAt(i);
        for (int i = destroyedCaptureRecords.Count - 1; i >= 0; i--)
            if (ReferenceEquals(destroyedCaptureRecords[i], record)) destroyedCaptureRecords.RemoveAt(i);
        lateTransformRecords.Clear();
        replayLengthDirty = true;
        playbackOrderDirty = true;
    }

    /// <summary>Removes a record while keeping the membership cache coherent.</summary>
    public void RemoveRecord(Record record)
    {
        if (ReferenceEquals(record, null)) return;
        for (int i = records.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(records[i], record))
            {
                RemoveRecordAt(i);
                return;
            }
        }
    }

    /// <summary>Clears playback/import records without changing the archive format.</summary>
    public void ClearRecords()
    {
        // Discarding the record set is also an interrupted-playback/capture
        // boundary. Exit through the normal cleanup path first so world time,
        // cameras, kinematic bodies and scripts are restored before the records
        // are released.
        if (isReplayMode) QuitReplayMode();
        else if (captureEnabled) EndCapture();

        // ClearFrameList releases the managed rings and restores any state that
        // a previous replay temporarily changed. Destroyed wrappers need no
        // Unity property access and are released with the list itself.
        for (int i = 0; i < records.Count; i++)
        {
            Record record = records[i];
            if (record != null) record.ClearFrameList();
        }

        records.Clear();
        recordLookup.Clear();
        recordLookupDirty = false;
        captureLength = 0;
        cachedReplayLength = 0;
        recordTimer = 0f;
        replayTimer = 0f;
        frameIndex = 0;
        lastSampleAppliedFrame = -1;
        captureFrameZeroPending = false;
        captureRecords.Clear();
        destroyedCaptureRecords.Clear();
        lateTransformRecords.Clear();
        replayAudioEvents = System.Array.Empty<ACEReplayAudioEvent>();
        nextReplayAudioEvent = 0;
        reachedReplayEnd = false;
        usingSlider = false;
        travelBackTime = false;
        state = ReplayState.PAUSE;
        replayLengthDirty = true;
        playbackOrderDirty = true;
    }

    //Add record to records list
    public void AddRecord(Record r)
    {
        if (ReferenceEquals(r, null) || r == null) return;
        if (recordLookupDirty) RebuildRecordLookup();
        if (recordLookup.Contains(r))
        {
            // Imported tracks populate their frames after Initialize; refresh
            // the cached timeline length when that happens. Registration can
            // also reveal a new Animator on an existing hierarchy.
            replayLengthDirty = true;
            playbackOrderDirty = true;
            return;
        }
        // Playback records are imported explicitly before replay starts. A late
        // Start/Initialize on a runtime-spawned clone must not add an empty
        // phantom track in the middle of a replay.
        if (isReplayMode) return;
        recordLookup.Add(r);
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
        lastSampleAppliedFrame = -1;

        // A one-track clip still needs the LateUpdate pass: Unity's Animator
        // evaluation can overwrite its mirrored Model after Update. Always
        // rebuild this list, including when the previous clip had more tracks.
        if (records.Count < 2)
        {
            RebuildLateTransformRecords();
            return;
        }

        Dictionary<Record, int> depths =
            new Dictionary<Record, int>(records.Count, RecordReferenceComparer.Instance);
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

        // Keep the late-transform pass in the same parent-first order as the
        // main playback pass, after Unity's Animator evaluation.
        RebuildLateTransformRecords();
    }

    private void RebuildLateTransformRecords()
    {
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
            // Destroyed wrappers still own managed timeline samples. Their
            // Unity object is gone, but their first/deleted offsets are still
            // required when an archive is finalized after capture.
            if (ReferenceEquals(record, null)) continue;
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

    private static void ApplyTransform(Transform target, Vector3 position,
        Quaternion rotation, Vector3 scale)
    {
        if (target.position != position || target.rotation != rotation)
            target.SetPositionAndRotation(position, rotation);
        if (target.localScale != scale) target.localScale = scale;
    }

    //set transforms from the frame at record[index]
    void SetTransforms(Record rec, int index)
    {
        if (rec == null) return;
        GameObject go = rec.GetGameObject();
        Frame frame = rec.GetFrameAtIndex(index);
        if (go == null || frame == null) return;

        ApplyTransform(go.transform, frame.GetPosition(), frame.GetRotation(), frame.GetScale());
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
            ApplyTransform(go.transform, actual.GetPosition(), actual.GetRotation(), actual.GetScale());
            if (go.activeSelf != actual.IsActive()) go.SetActive(actual.IsActive());
            rec.ApplyAnimatorFrame(index);
            return;
        }

        value = Mathf.Clamp01(value);
        ApplyTransform(go.transform,
            Vector3.Lerp(actual.GetPosition(), next.GetPosition(), value),
            Quaternion.Lerp(actual.GetRotation(), next.GetRotation(), value),
            LerpScale(actual.GetScale(), next.GetScale(), value));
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
        lastSampleAppliedFrame = -1;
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

        lastSampleAppliedFrame = -1;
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
            if (record != null) RemoveRecord(record);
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
                if (rb != null && !rb.isKinematic && lastFrame != null)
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
        captureFrameZeroPending = false;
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
        lastSampleAppliedFrame = -1;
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
            if (body != null && !body.isKinematic && frame != null && activeInReplay)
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
            if (record != null) RemoveRecord(record);
            RemoveRecordsFromList(go);
            Destroy(go);
        }
        DeletedPool.Clear();

        state = ReplayState.PAUSE;
        travelBackTime = false;
        isReplayMode = false;
        RestoreWorldTimeScale();
        // Travel-back is a replay exit just like QuitReplayMode. Without this
        // notification the integration can retain its saved flow/clock state
        // after actors, scripts and the world clock have already been restored.
        ReplayFinished?.Invoke();
    }

}

} // namespace ACEReplay
