using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace ACEReplay
{

public class Record : MonoBehaviour
{
    [Header("ReplayManager")]
    [Tooltip("Drag and drop the Replay Manager of the scene here, not necessary if you put below the ReplayManager name.")]
    public ReplayManager replay;

    [Header("Replay Manager name in the scene")]
    [Tooltip("Insted of drag and dropping you can place the name of the ReplayManager here.")]
    //Replaymanager name in Scene
    [SerializeField]string replayManagerName = "ReplayManager";

    //Scripts of the GO that dont have to be disabled during replay
    [Header("Scripts to NOT disable")]
    [Tooltip("Drag and drop the scripts that dont have to be disabled during replay.")]
    [SerializeField] MonoBehaviour[] scripts = System.Array.Empty<MonoBehaviour>();

    /// <summary>Stable archive identity cached while the GameObject is alive,
    /// so tracks of objects destroyed during capture (projectiles, dropped
    /// pickups) can still be exported after the GameObject is gone.</summary>
    public string cachedActorId = "";
    public string cachedActorName = "";
    public string cachedAnimatorControllerName = "";

    // Ring buffer of reusable recorded Frames. Slots are allocated lazily and
    // overwritten in place once the clip reaches its maximum length, so a
    // 20 Hz capture produces no per-sample Frame/AudioData/Animator garbage.
    private Frame[] frameRing = System.Array.Empty<Frame>();
    private int ringStart;
    private int frameCount;

    private readonly Dictionary<MonoBehaviour, bool> previousScriptStates =
        new Dictionary<MonoBehaviour, bool>();

    private bool previousKinematicState;
    private bool hasPreviousKinematicState;

    // Cached Unity objects avoid repeated gameObject/transform property lookups
    // in the capture hot path. They are refreshed only when an actor is
    // registered, never from a worker thread.
    private GameObject cachedGameObject;
    private Transform cachedTransform;
    private bool componentsCached;

    //RB recording
    private Rigidbody rigidBody;

    //animator recording
    private Animator animator;
    private AnimatorLayout animatorLayoutCache;
    private AnimatorLayout playbackLiveLayout;
    private Animator playbackLayoutAnimator;
    private int playbackAnimatorFrame = -1;
    private RuntimeAnimatorController cachedAnimatorController;
    private int cachedAnimatorLayerCount = -1;
    private int cachedAnimatorParameterCount = -1;
    private bool startedRecording = false;
    private int animFramesRecorded = 0;

    // Runtime Animator settings owned by replay apply; restored when the
    // replay ends so playback never leaves a rig disabled/speed-zeroed.
    private bool hasSavedReplayAnimatorState;
    private Animator savedReplayAnimator;
    private bool savedReplayAnimatorEnabled;
    private float savedReplayAnimatorSpeed = 1f;
    private AnimatorUpdateMode savedReplayAnimatorUpdateMode;
    private AnimatorCullingMode savedReplayAnimatorCullingMode;
    private bool savedReplayAnimatorApplyRootMotion;

    //AudioSource recording
    private AudioSource audioSource;

    //Particle system recording
    private ParticleSystem particle;

    // Used only when one Unity frame contains several due capture ticks. The
    // expensive Unity reads happen once; the reusable managed snapshot is then
    // copied into the ring slots without touching Animator/AudioSource APIs.
    private Frame captureScratch;

    //Imported archive tracks use the serializable ACE samples instead of
    //Unity's non-persistent Animator recorder buffer.
    private bool importedReplayTrack;
    private bool hasAnimatorSamples;
    private bool initialized;

    //Useful to know if it was instantiated during the recording
    private int numberFirstFrame;
    private bool instantiated = false;

    //Record Deleted while recording
    // if not deleted it will remain -1, if deleted it will take the frame where it was deleted
    private int recordDeletedFrame = -1;
    //deleted go 
    private GameObject deletedGO;
    
    void Start()
    {
        Initialize();
    }

    /// <summary>
    /// Resolves this ACE track before import as well as from Start, so disabled
    /// scene actors have their components cached before replay begins.
    /// </summary>
    public void Initialize()
    {
        if (initialized)
        {
            // During an active capture a late runtime component must be picked
            // up. Scene setup and playback import do not need this extra work.
            if (replay != null && replay.IsCaptureEnabled) RefreshComponents();
            return;
        }
        initialized = true;

        if (replay == null)
        {
            GameObject managerObject = GameObject.Find(replayManagerName);
            if (managerObject != null)
                replay = managerObject.GetComponent<ReplayManager>();
        }

        RefreshComponents();

        if (replay != null)
        {
            // Playback tracks are imported explicitly. A late Start on a clone
            // spawned during replay must not create an empty phantom track.
            if (replay.ReplayMode()) return;
            replay.AddRecord(this);
            numberFirstFrame = replay.GetReplayLength();
            instantiated = numberFirstFrame != 0;
        }
        else
        {
            Debug.LogWarning("ReplayManager not found, make sure there is a replayManger in the scene. Make sure to assign it by drag and drop or by puting the correct replayManagerName");
        }
    }

    private void InvalidatePlaybackAnimatorCache()
    {
        playbackLiveLayout = null;
        playbackLayoutAnimator = null;
        playbackAnimatorFrame = -1;
    }

    /// <summary>Refreshes cached components after a runtime hierarchy change.</summary>
    public void RefreshComponents()
    {
        InvalidatePlaybackAnimatorCache();
        if (this == null)
        {
            componentsCached = true;
            cachedGameObject = null;
            cachedTransform = null;
            rigidBody = null;
            animator = null;
            audioSource = null;
            particle = null;
            animatorLayoutCache = null;
            cachedAnimatorController = null;
            return;
        }

        if (!componentsCached)
        {
            cachedGameObject = gameObject;
            cachedTransform = cachedGameObject != null ? cachedGameObject.transform : null;
            componentsCached = true;
        }

        if (cachedGameObject == null)
        {
            cachedTransform = null;
            rigidBody = null;
            animator = null;
            audioSource = null;
            particle = null;
            animatorLayoutCache = null;
            cachedAnimatorController = null;
            return;
        }

        Animator previousAnimator = animator;
        rigidBody = cachedGameObject.GetComponent<Rigidbody>();
        animator = cachedGameObject.GetComponent<Animator>();
        audioSource = cachedGameObject.GetComponent<AudioSource>();
        particle = cachedGameObject.GetComponent<ParticleSystem>();
        if (!object.ReferenceEquals(previousAnimator, animator))
        {
            animatorLayoutCache = null;
            cachedAnimatorController = null;
            cachedAnimatorLayerCount = -1;
            cachedAnimatorParameterCount = -1;
        }
        UpdateCachedAnimatorControllerName();
    }

    public void RecordFrame()
    {
        if (this == null || replay == null) return;
        RefreshCaptureComponents();
        int limit = Mathf.Max(1, replay.GetMaxLength());
        Frame frame = AcquireFrame(limit);
        Frame previous = frameCount >= 2 ? GetFrameAtIndex(frameCount - 2) : null;
        CaptureFrame(frame, previous);
    }

    /// <summary>
    /// Captures one shared Unity snapshot and represents all due ACE samples.
    /// Reading Animator parameters repeatedly for the same rendered state costs
    /// FPS; a run-length ring slot preserves the fixed timeline with one read.
    /// The archive still receives one FrameData entry per logical sample.
    /// </summary>
    internal void RecordFrame(int samples, int captureLength, int maxLength)
    {
        if (this == null || replay == null || samples <= 0) return;
        RefreshCaptureComponents();
        maxLength = Mathf.Max(1, maxLength);
        int limit = maxLength;

        // Number of old logical samples which fall outside the new rolling
        // window. This form also remains correct if the capacity was changed
        // while a capture was already in progress.
        int rollingSamples = Mathf.Max(0, captureLength + samples - maxLength);
        if (rollingSamples > 0) UpdateFramesNum(true, rollingSamples);

        if (samples == 1)
        {
            Frame frame = AcquireFrame(limit);
            Frame previous = frameCount >= 2 ? GetFrameAtIndex(frameCount - 2) : null;
            CaptureFrame(frame, previous);
            return;
        }

        if (captureScratch == null) captureScratch = new Frame();
        Frame previousSnapshot = frameCount > 0 ? GetFrameAtIndex(frameCount - 1) : null;
        CaptureFrame(captureScratch, previousSnapshot);
        AppendFrame(captureScratch, samples, limit);
    }

    private void CaptureFrame(Frame frame, Frame previousAnimatorFrame)
    {
        if (this == null)
        {
            frame.Reset(Vector3.zero, Quaternion.identity, Vector3.one, false);
            return;
        }

        Transform target = cachedTransform;
        GameObject owner = cachedGameObject;
        if (target == null || owner == null)
        {
            frame.Reset(Vector3.zero, Quaternion.identity, Vector3.one, false);
            return;
        }

        frame.Reset(target.position, target.rotation, target.localScale, owner.activeSelf);

        // Store portable Animator state alongside the transform sample. Unlike
        // Unity's native recorder this survives scene changes and can be played
        // at a different frame rate without drifting. If the Animator is
        // briefly disabled/uninitialized, carry the last valid pose forward
        // instead of storing an empty sample that would freeze playback.
        // RefreshCaptureComponents has already probed for a missing Animator.
        // Do not repeat GetComponent<Animator>() for transform-only tracks on
        // every capture sample; ResolveAnimatorLayout still handles disabled
        // or uninitialized Animators when one is present.
        AnimatorLayout layout = null;
        int layerCount = 0;
        if (animator != null)
            layout = ResolveAnimatorLayout(out layerCount);
        if (layout != null)
            frame.CaptureAnimator(animator, layout, layerCount);
        if (!frame.HasAnimatorData && previousAnimatorFrame != null &&
            previousAnimatorFrame.HasAnimatorData)
        {
            frame.CopyAnimatorFrom(previousAnimatorFrame);
        }
        if (frame.HasAnimatorData) hasAnimatorSamples = true;

        RecordRigidBody(frame);
        RecordAudio(frame);
        RecordParticle(frame);
    }

    private void EnsureComponents()
    {
        if (rigidBody == null) rigidBody = GetComponent<Rigidbody>();
        if (animator == null) animator = GetComponent<Animator>();
        if (audioSource == null) audioSource = GetComponent<AudioSource>();
        if (particle == null) particle = GetComponent<ParticleSystem>();
    }

    private void EnsureAnimator()
    {
        if (animator == null) animator = GetComponent<Animator>();
    }

    private void EnsureRigidbody()
    {
        if (rigidBody == null) rigidBody = GetComponent<Rigidbody>();
    }

    private void RefreshCaptureComponents()
    {
        if (!componentsCached || cachedGameObject == null)
        {
            RefreshComponents();
            return;
        }

        // Components can be added after Initialize (runtime corpse Animator,
        // late AudioSource/ParticleSystem); keep the cache fresh without
        // allocating on the capture path.
        EnsureComponents();
    }

    private void UpdateCachedAnimatorControllerName()
    {
        try
        {
            if (animator != null && animator.runtimeAnimatorController != null)
                cachedAnimatorControllerName = animator.runtimeAnimatorController.name;
        }
        catch (UnityException)
        {
            // A destroyed rig keeps its last known controller identity.
        }
    }

    /// <summary>Controller identity cached for archive export, safe after destroy.</summary>
    public string GetAnimatorControllerName()
    {
        UpdateCachedAnimatorControllerName();
        return cachedAnimatorControllerName ?? string.Empty;
    }

    /// <summary>
    /// Adds or assigns the controller on an actor that had no Animator during
    /// recording (for example a runtime-created death corpse). Pass
    /// <paramref name="replaceExisting"/> when a placeholder controller needs
    /// to be swapped for the archived one during import.
    /// </summary>
    public Animator EnsurePlaybackAnimator(RuntimeAnimatorController controller,
        bool replaceExisting = false)
    {
        EnsureAnimator();
        InvalidatePlaybackAnimatorCache();
        bool created = false;
        bool assigned = false;
        if (animator == null)
        {
            if (controller == null) return null;
            animator = gameObject.AddComponent<Animator>();
            created = true;
        }
        if (controller != null &&
            (animator.runtimeAnimatorController == null ||
             (replaceExisting &&
              !ReferenceEquals(animator.runtimeAnimatorController, controller))))
        {
            animator.runtimeAnimatorController = controller;
            assigned = true;
        }
        if (created || assigned)
        {
            animator.enabled = true;
            animator.speed = 1f;
            animator.updateMode = AnimatorUpdateMode.Normal;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.applyRootMotion = false;
            try
            {
                animator.Rebind();
            }
            catch (UnityException)
            {
                // Initialization retries on the first playback apply.
            }
        }
        UpdateCachedAnimatorControllerName();
        return animator;
    }

    private AnimatorLayout ResolveAnimatorLayout(out int layerCount)
    {
        layerCount = 0;
        EnsureAnimator();
        if (animator == null || !animator.isActiveAndEnabled || !animator.isInitialized)
            return null;

        try
        {
            RuntimeAnimatorController controller = animator.runtimeAnimatorController;
            if (controller == null) return null;
            int layers = animator.layerCount;
            int rawParameterCount = animator.parameterCount;
            if (animatorLayoutCache == null ||
                !ReferenceEquals(controller, cachedAnimatorController) ||
                layers != cachedAnimatorLayerCount ||
                rawParameterCount != cachedAnimatorParameterCount)
            {
                animatorLayoutCache = AnimatorLayout.Build(animator, out layers);
                cachedAnimatorController = controller;
                cachedAnimatorLayerCount = layers;
                cachedAnimatorParameterCount = rawParameterCount;
                UpdateCachedAnimatorControllerName();
            }
            layerCount = layers;
            return animatorLayoutCache;
        }
        catch (UnityException)
        {
            return null;
        }
    }

    // frameCount is the logical ACE timeline length. frameSlots is the number
    // of physical Frame objects; a run can represent several identical logical
    // samples after a long Unity frame. This keeps catch-up cheap without
    // changing the fixed-interval archive representation.
    private int[] frameRepeats = System.Array.Empty<int>();
    private int frameSlots;
    private int repeatedSlots;
    private int[] runEndIndices = System.Array.Empty<int>();
    private bool runIndexDirty = true;

    private void EnsureRingCapacity()
    {
        if (frameRing.Length != 0) return;
        frameRing = new Frame[4];
        frameRepeats = new int[4];
    }

    // Returns the ring slot for one ordinary sample, reusing its Frame object.
    private Frame AcquireFrame(int limit)
    {
        EnsureRingCapacity();
        if (frameCount >= limit) DropOldest(frameCount - limit + 1);
        if (frameSlots >= frameRing.Length) GrowRing();

        int slot = (ringStart + frameSlots) & (frameRing.Length - 1);
        Frame frame = frameRing[slot];
        if (frame == null)
        {
            frame = new Frame();
            frameRing[slot] = frame;
        }
        frameRepeats[slot] = 1;
        frameSlots++;
        frameCount++;
        runIndexDirty = true;
        return frame;
    }

    /// <summary>Appends one physical snapshot representing repeat logical samples.</summary>
    private void AppendFrame(Frame snapshot, int repeat, int limit)
    {
        if (snapshot == null || repeat <= 0) return;
        EnsureRingCapacity();
        repeat = Mathf.Min(repeat, limit);

        // Keep only the newest `limit` logical samples. Usually repeat is one
        // or two; the run representation makes a large catch-up inexpensive.
        int allowedOld = Mathf.Max(0, limit - repeat);
        if (frameCount > allowedOld) DropOldest(frameCount - allowedOld);
        if (frameSlots >= frameRing.Length) GrowRing();

        int slot = (ringStart + frameSlots) & (frameRing.Length - 1);
        Frame frame = frameRing[slot];
        if (frame == null)
        {
            frame = new Frame();
            frameRing[slot] = frame;
        }
        frame.CopyFrom(snapshot);
        frameRepeats[slot] = repeat;
        if (repeat > 1) repeatedSlots++;
        frameSlots++;
        frameCount += repeat;
        runIndexDirty = true;
    }

    /// <summary>Drops logical samples from the oldest end, splitting runs if needed.</summary>
    private void DropOldest(int count)
    {
        if (count > 0 && frameSlots > 0) runIndexDirty = true;
        int mask = frameRing.Length - 1;
        while (count > 0 && frameSlots > 0)
        {
            int slot = ringStart & mask;
            int repeat = frameRepeats[slot];
            if (repeat > count)
            {
                int remaining = repeat - count;
                if (repeat > 1 && remaining == 1) repeatedSlots--;
                frameRepeats[slot] = remaining;
                frameCount -= count;
                count = 0;
                continue;
            }

            count -= repeat;
            frameCount -= repeat;
            if (repeat > 1) repeatedSlots--;
            // Keep the Frame object in the unused slot. The next append reuses
            // it, avoiding a new managed allocation on every ring wrap.
            frameRepeats[slot] = 0;
            frameSlots--;
            ringStart = (ringStart + 1) & mask;
        }
        if (frameSlots == 0) ringStart = 0;
        if (frameCount < 0) frameCount = 0;
    }

    private void GrowRing()
    {
        int oldCapacity = frameRing.Length;
        Frame[] grown = new Frame[oldCapacity * 2];
        int[] grownRepeats = new int[oldCapacity * 2];
        int mask = oldCapacity - 1;
        for (int i = 0; i < frameSlots; i++)
        {
            int oldSlot = (ringStart + i) & mask;
            grown[i] = frameRing[oldSlot];
            grownRepeats[i] = frameRepeats[oldSlot];
        }
        frameRing = grown;
        frameRepeats = grownRepeats;
        ringStart = 0;
        runIndexDirty = true;
    }

    private void ReleaseFrames()
    {
        if (frameRing.Length > 0)
            System.Array.Clear(frameRing, 0, frameRing.Length);
        if (frameRepeats.Length > 0)
            System.Array.Clear(frameRepeats, 0, frameRepeats.Length);
        frameRing = System.Array.Empty<Frame>();
        frameRepeats = System.Array.Empty<int>();
        runEndIndices = System.Array.Empty<int>();
        runIndexDirty = true;
        captureScratch = null;
        ringStart = 0;
        frameCount = 0;
        frameSlots = 0;
        repeatedSlots = 0;
        hasAnimatorSamples = false;
        InvalidatePlaybackAnimatorCache();
    }

    //Record RB velocities
    void RecordRigidBody(Frame frame)
    {
        if (rigidBody != null)
            frame.SetRBVelocities(rigidBody.linearVelocity, rigidBody.angularVelocity);
    }

    //Record Animation
    void RecordAnimation()
    {
        if (animator == null || startedRecording || !animator.isActiveAndEnabled ||
            !animator.isInitialized || replay == null)
            return;

        try
        {
            animator.StartRecording(replay.GetAnimatorRecordLength());
            startedRecording = true;
        }
        catch (UnityException)
        {
            // Disabled or uninitialized animators still keep their transform
            // track; Animator snapshots start once the controller is ready.
        }
    }

    //Record Audio
    void RecordAudio(Frame frame)
    {
        if (audioSource == null) return;

        // This is state, not a one-frame "start" event. Playback needs the
        // false transition too so looping sources can stop at the right sample.
        frame.SetInlineAudio(audioSource.isPlaying, audioSource.pitch,
            audioSource.volume, audioSource.panStereo, audioSource.spatialBlend,
            audioSource.reverbZoneMix);
    }

    //Record Particle
    void RecordParticle(Frame frame)
    {
        if (particle != null)
        {
            if(particle.isEmitting)
                frame.SetParticleData(particle.time);
            else
                frame.SetParticleData(0f);
        }
    }

    //Prepare to record again
    public void ClearFrameList()
    {
        // Stop native recording before restoring state temporarily changed by
        // an interrupted replay. RestoreRuntimeState also handles scripts,
        // kinematic state and forced Animator settings.
        StopAnimatorRecorder();
        RestoreRuntimeState();
        ReleaseFrames();
        animFramesRecorded = 0;
        numberFirstFrame = 0;
        instantiated = false;
        deletedGO = null;
        recordDeletedFrame = -1;
        hasPreviousKinematicState = false;
        previousScriptStates.Clear();
        importedReplayTrack = false;
        startedRecording = false;
        if (replay != null) replay.InvalidateReplayLength();
    }

    /// <summary>
    /// Releases any runtime state owned by replay (disabled scripts, kinematic
    /// override and forced Animator settings). Safe to call repeatedly.
    /// </summary>
    public void RestoreRuntimeState()
    {
        if (previousScriptStates.Count > 0) ManageScripts(true);
        if (hasPreviousKinematicState)
        {
            if (rigidBody != null)
            {
                try { rigidBody.isKinematic = previousKinematicState; }
                catch (UnityException) { }
            }
            hasPreviousKinematicState = false;
        }
        EndReplayAnimator();
    }

    /// <summary>Stops any old Animator recorder and clears this actor for a new clip.</summary>
    public void PrepareForCapture()
    {
        // Restore state owned by the old rig before replacing its component
        // references, then refresh the cache for the new capture.
        StopAnimatorRecorder();
        ClearFrameList();
        RefreshComponents();
    }

    public void StopAnimatorRecorder()
    {
        if (!startedRecording) return;
        try
        {
            // The component may already have been destroyed with its actor.
            // Still clear the managed flag so a replacement Animator cannot
            // inherit a stale native-recording state.
            if (animator != null && animator.isInitialized)
            {
                animator.StopPlayback();
                animator.StopRecording();
            }
        }
        catch (UnityException)
        {
            // The recorder may have stopped when its scene actor was disabled.
        }
        startedRecording = false;
    }

    public FrameData[] ExportFrameData()
    {
        FrameData[] result = new FrameData[frameCount];
        if (frameRing.Length == 0 || frameCount == 0) return result;
        int mask = frameRing.Length - 1;
        int output = 0;
        for (int i = 0; i < frameSlots; i++)
        {
            int slot = (ringStart + i) & mask;
            Frame frame = frameRing[slot];
            int repeat = frameRepeats[slot];
            // Keep the existing export contract: every logical FrameData and
            // its arrays are independent, even when recording stored a run as
            // one physical snapshot.
            for (int j = 0; j < repeat && output < result.Length; j++)
                result[output++] = frame != null ? frame.Export() : null;
        }
        return result;
    }

    /// <summary>Loads a saved ACE track into the scene actor matched by the archive.</summary>
    public void ImportFrameData(FrameData[] data, int firstFrame, bool wasInstantiated,
        int deletedFrame)
    {
        StopAnimatorRecorder();
        // Import can reuse a Record whose hierarchy gained an Animator or an
        // audio/particle component since its first scene registration.
        RefreshComponents();
        ReleaseFrames();

        int usable = 0;
        if (data != null)
            for (int i = 0; i < data.Length; i++)
                if (data[i] != null) usable++;

        if (usable > 0)
        {
            int capacity = 4;
            while (capacity < usable) capacity <<= 1;
            frameRing = new Frame[capacity];
            frameRepeats = new int[capacity];
            ringStart = 0;
            frameCount = 0;
            frameSlots = 0;
            repeatedSlots = 0;
            AnimatorLayout sharedLayout = null;
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] == null) continue;
                Frame frame = Frame.Import(data[i], ref sharedLayout);
                if (frame == null) continue;
                if (frame.HasAnimatorData) hasAnimatorSamples = true;
                frameRing[frameSlots] = frame;
                frameRepeats[frameSlots] = 1;
                frameSlots++;
                frameCount++;
            }

            // Sparse/older archives can omit Animator samples on some frames.
            // Carry the last valid pose forward and backfill leading empty
            // frames from the first valid sample so playback never leaves an
            // actor frozen in a bind pose or a stale state.
            int firstValidIndex = -1;
            Frame firstValid = null;
            Frame lastValid = null;
            for (int i = 0; i < frameCount; i++)
            {
                Frame frame = frameRing[i];
                if (frame == null) continue;
                if (frame.HasAnimatorData)
                {
                    if (firstValidIndex < 0)
                    {
                        firstValidIndex = i;
                        firstValid = frame;
                    }
                    else if (lastValid != null)
                    {
                        frame.MergeMissingAnimatorFrom(lastValid);
                    }
                    lastValid = frame;
                }
                else if (lastValid != null)
                {
                    frame.CopyAnimatorFrom(lastValid);
                }
            }
            if (firstValid != null && firstValidIndex > 0)
            {
                for (int i = 0; i < firstValidIndex; i++)
                {
                    Frame frame = frameRing[i];
                    if (frame != null && !frame.HasAnimatorData)
                        frame.CopyAnimatorFrom(firstValid);
                }
            }
        }

        animFramesRecorded = frameCount;
        numberFirstFrame = Mathf.Max(0, firstFrame);
        instantiated = wasInstantiated;
        recordDeletedFrame = deletedFrame;
        deletedGO = gameObject;
        importedReplayTrack = true;
        hasPreviousKinematicState = false;
        previousScriptStates.Clear();
        if (replay != null) replay.InvalidateReplayLength();
    }

    public bool UsesImportedReplayTrack => importedReplayTrack;

    public void ApplyAnimatorFrame(int index, float alpha = 0f)
    {
        // Most ACE tracks are transform/audio/particle-only. Avoid both the
        // ring lookup and a Unity GetComponent<Animator>() for those tracks on
        // every rendered replay frame.
        if (!hasAnimatorSamples) return;
        Frame frame = GetFrameAtIndex(index);
        if (frame == null) return;
        EnsureAnimator();
        if (animator == null) return;

        int effectiveIndex = index;
        Frame effective = frame;
        if (!effective.HasAnimatorData)
        {
            effective = FindNearestAnimatorFrame(index, out effectiveIndex);
            if (effective == null) return;
            alpha = 0f;
        }

        BeginReplayAnimator();

        Frame next = null;
        if (alpha > 0f && effectiveIndex == index)
        {
            Frame candidate = GetFrameAtIndex(index + 1);
            if (candidate != null && candidate.HasAnimatorData)
                next = candidate;
        }
        bool newAnimatorSample = playbackAnimatorFrame != effectiveIndex;
        if (playbackLiveLayout == null || newAnimatorSample ||
            !ReferenceEquals(playbackLayoutAnimator, animator))
        {
            playbackLiveLayout = ResolveAnimatorLayout(out _);
            playbackLayoutAnimator = animator;
        }

        effective.ApplyAnimator(animator, next, alpha, playbackLiveLayout);
        playbackAnimatorFrame = effectiveIndex;
    }

    private Frame FindNearestAnimatorFrame(int index, out int foundIndex)
    {
        foundIndex = -1;
        if (frameCount <= 0 || frameRing.Length == 0) return null;
        int start = Mathf.Clamp(index, 0, frameCount - 1);
        for (int i = start - 1; i >= 0; i--)
        {
            Frame candidate = GetFrameAtIndex(i);
            if (candidate != null && candidate.HasAnimatorData)
            {
                foundIndex = i;
                return candidate;
            }
        }
        for (int i = start + 1; i < frameCount; i++)
        {
            Frame candidate = GetFrameAtIndex(i);
            if (candidate != null && candidate.HasAnimatorData)
            {
                foundIndex = i;
                return candidate;
            }
        }
        Frame self = GetFrameAtIndex(start);
        if (self != null && self.HasAnimatorData)
        {
            foundIndex = start;
            return self;
        }
        return null;
    }

    /// <summary>
    /// Saves the actor's Animator runtime settings before replay apply forces
    /// them to an always-evaluating, enabled rig. Restored by EndReplayAnimator.
    /// </summary>
    public void BeginReplayAnimator()
    {
        if (!hasAnimatorSamples) return;
        EnsureAnimator();
        if (animator == null) return;
        if (!hasSavedReplayAnimatorState || savedReplayAnimator != animator)
        {
            savedReplayAnimator = animator;
            savedReplayAnimatorEnabled = animator.enabled;
            savedReplayAnimatorSpeed = animator.speed;
            savedReplayAnimatorUpdateMode = animator.updateMode;
            savedReplayAnimatorCullingMode = animator.cullingMode;
            savedReplayAnimatorApplyRootMotion = animator.applyRootMotion;
            hasSavedReplayAnimatorState = true;
        }
        ForceReplayAnimator();
    }

    private void ForceReplayAnimator()
    {
        if (animator == null) return;
        if (!animator.enabled) animator.enabled = true;
        if (!Mathf.Approximately(animator.speed, 1f)) animator.speed = 1f;
        if (animator.updateMode != AnimatorUpdateMode.Normal)
            animator.updateMode = AnimatorUpdateMode.Normal;
        if (animator.cullingMode != AnimatorCullingMode.AlwaysAnimate)
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        if (animator.applyRootMotion) animator.applyRootMotion = false;
    }

    public void EndReplayAnimator()
    {
        if (!hasSavedReplayAnimatorState) return;
        hasSavedReplayAnimatorState = false;
        Animator target = savedReplayAnimator;
        savedReplayAnimator = null;
        if (target == null) return;
        try
        {
            target.enabled = savedReplayAnimatorEnabled;
            target.speed = savedReplayAnimatorSpeed;
            target.updateMode = savedReplayAnimatorUpdateMode;
            target.cullingMode = savedReplayAnimatorCullingMode;
            target.applyRootMotion = savedReplayAnimatorApplyRootMotion;
        }
        catch (UnityException)
        {
            // The animator may already be destroyed with its scene.
        }
    }

    // Kept for compatibility with callers from earlier ACE Replay revisions.
    public void ApplyImportedAnimatorFrame(int index, float alpha = 0f)
    {
        ApplyAnimatorFrame(index, alpha);
    }

    //used for the animator recording
    public void SetStartRecording(bool b)
    {
        startedRecording = b;
    }

    //when enter replay mode set to TRUE and when exit set to FALSE
    public void SetKinematic(bool b)
    {
        if (rigidBody == null) return;

        if (b)
        {
            if (!hasPreviousKinematicState)
            {
                previousKinematicState = rigidBody.isKinematic;
                hasPreviousKinematicState = true;
            }
            rigidBody.isKinematic = true;
        }
        else if (hasPreviousKinematicState)
        {
            rigidBody.isKinematic = previousKinematicState;
            hasPreviousKinematicState = false;
        }
    }

    //rearrange instantiation and deletion frames
    public void UpdateFramesNum()
    {
        if (replay == null) return;
        UpdateFramesNum(replay.GetReplayLength() >= replay.GetMaxLength());
    }

    /// <summary>
    /// Slides the logical spawn/deletion frames when the capture ring is full.
    /// The manager passes the already-known clip state so this stays O(1).
    /// Dropping the oldest logical samples happens in the ring append/drop helpers.
    /// </summary>
    public void UpdateFramesNum(bool clipFull)
    {
        UpdateFramesNum(clipFull, 1);
    }

    /// <summary>Slides offsets by a whole catch-up batch in O(1).</summary>
    public void UpdateFramesNum(bool clipFull, int samples)
    {
        if (!clipFull || samples <= 0) return;

        // instantiated record
        numberFirstFrame = Mathf.Max(0, numberFirstFrame - samples);

        // deleted record; -1 means that no deletion was captured
        if (recordDeletedFrame > 0)
            recordDeletedFrame = Mathf.Max(0, recordDeletedFrame - samples);
    }

    public void ManageScripts(bool enable)
    {
        if (!enable)
        {
            MonoBehaviour[] allScripts = gameObject.GetComponents<MonoBehaviour>();
            foreach (MonoBehaviour script in allScripts)
            {
                if (script == null || script == this || CheckScriptsList(script)) continue;
                // EnterReplayMode and travel-back can both request this pass.
                // Preserve the original enabled state instead of overwriting
                // it with false on the second request.
                if (!previousScriptStates.ContainsKey(script))
                    previousScriptStates[script] = script.enabled;
                script.enabled = false;
            }
            return;
        }

        foreach (KeyValuePair<MonoBehaviour, bool> state in previousScriptStates)
        {
            if (state.Key != null)
                state.Key.enabled = state.Value;
        }
        previousScriptStates.Clear();
    }

    private bool CheckScriptsList(MonoBehaviour candidate)
    {
        if (scripts == null) return false;
        for (int i = 0; i < scripts.Length; i++)
        {
            if (scripts[i] == candidate) return true;
        }
        return false;
    }

    /// <summary>
    /// Slides a destroyed track's logical window when the capture ring wraps:
    /// its first frame moves left until it reaches sample zero, then each wrap
    /// drops one oldest frame and decrements its logical deletion frame.
    /// Only managed fields are touched, never Unity properties.
    /// </summary>
    public void SlideDestroyedFrame()
    {
        SlideDestroyedFrame(1);
    }

    /// <summary>Slides a destroyed track by a whole catch-up batch in O(1).</summary>
    public void SlideDestroyedFrame(int samples)
    {
        if (samples <= 0) return;
        if (frameCount > 0 && frameRing.Length > 0)
        {
            int firstSamples = Mathf.Min(samples, numberFirstFrame);
            numberFirstFrame -= firstSamples;
            int dropSamples = samples - firstSamples;
            if (dropSamples > 0) DropOldest(dropSamples);
        }
        if (recordDeletedFrame > 0)
            recordDeletedFrame = Mathf.Max(0, recordDeletedFrame - samples);
    }

    /// <summary>
    /// Marks a captured track as deleted when its GameObject/component is
    /// destroyed during capture, so the manager can keep its managed frames
    /// for export without scanning every record on every tick.
    /// </summary>
    private void OnDestroy()
    {
        if (replay == null) return;
        if (replay.IsCaptureEnabled && recordDeletedFrame == -1 && frameCount > 0)
            recordDeletedFrame = numberFirstFrame + frameCount;
        replay.OnRecordDestroyed(this);
    }

    //SETTERS
    public void SetDeletedGameObject(GameObject go) { deletedGO = go; }
    public void SetRecordDeletedFrame(int frame) { recordDeletedFrame = frame; }

    public void IncreaseRecordedAnimatorFrames() { animFramesRecorded++; }

    // GETTERS
    public int GetLength() { return frameCount; }
    private void RebuildRunIndex()
    {
        if (runEndIndices.Length < frameSlots)
            runEndIndices = new int[frameSlots];
        int total = 0;
        for (int i = 0; i < frameSlots; i++)
        {
            int slot = (ringStart + i) & (frameRing.Length - 1);
            total += frameRepeats[slot];
            runEndIndices[i] = total;
        }
        runIndexDirty = false;
    }

    public Frame GetFrameAtIndex(int index) 
    {
        if (index < 0 || index >= frameCount || frameRing.Length == 0) return null;

        int mask = frameRing.Length - 1;
        if (repeatedSlots == 0)
            return frameRing[(ringStart + index) & mask];

        // Playback can seek arbitrarily. Build the prefix once after a run
        // changes, then use binary search instead of scanning every slot.
        if (runIndexDirty) RebuildRunIndex();
        int low = 0;
        int high = frameSlots - 1;
        while (low <= high)
        {
            int middle = low + ((high - low) >> 1);
            if (index < runEndIndices[middle]) high = middle - 1;
            else low = middle + 1;
        }
        return low < frameSlots ? frameRing[(ringStart + low) & mask] : null;
    }

    //instantiation and deletion
    public int GetFirstFrameIndex() { return numberFirstFrame; }
    public bool IsInstantiated() { return instantiated; }
    public int GetRecordDeletedFrame() { return recordDeletedFrame; }

    //records Go and deleted GO
    public GameObject GetGameObject()
    {
        // Do not access gameObject on a destroyed component: archive export
        // still reads the managed frame ring after the actor has been removed.
        // A destroyed component must not expose its former GameObject as a
        // live playback target. Check Unity's fake-null before any property
        // access; managed frame data remains available through the other
        // getters for archive export.
        if (this == null) return null;
        if (componentsCached) return cachedGameObject;
        return gameObject;
    }
    public GameObject GetDeletedGO() { return deletedGO; }

    // other recorded components
    public Rigidbody GetRigidbody() { return rigidBody; }
    public Animator GetAnimator() { return animator; }
    public int GetAnimFramesRecorded() { return animFramesRecorded; }
    public AudioSource GetAudioSource() { return audioSource; }
    public ParticleSystem GetParticle() { return particle; }
}

} // namespace ACEReplay
