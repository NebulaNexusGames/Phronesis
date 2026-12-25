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

    //RB recording
    private Rigidbody rigidBody;

    //animator recording
    private Animator animator;
    private AnimatorLayout animatorLayoutCache;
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

    //Imported archive tracks use the serializable ACE samples instead of
    //Unity's non-persistent Animator recorder buffer.
    private bool importedReplayTrack;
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
        if (initialized) return;
        initialized = true;

        if (replay == null)
        {
            GameObject managerObject = GameObject.Find(replayManagerName);
            if (managerObject != null)
                replay = managerObject.GetComponent<ReplayManager>();
        }

        EnsureComponents();
        UpdateCachedAnimatorControllerName();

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

    public void RecordFrame()
    {
        if (replay == null) return;
        // Components can be added after Initialize (runtime corpse Animator,
        // late AudioSource/ParticleSystem); keep the cache fresh without
        // allocating on the capture path.
        EnsureComponents();
        UpdateCachedAnimatorControllerName();
        int limit = Mathf.Max(1, replay.GetMaxLength());
        Frame frame = AcquireFrame(limit);
        frame.Reset(transform.position, transform.rotation, transform.localScale,
            gameObject.activeSelf);

        // Store portable Animator state alongside the transform sample. Unlike
        // Unity's native recorder this survives scene changes and can be played
        // at a different frame rate without drifting. If the Animator is
        // briefly disabled/uninitialized, carry the last valid pose forward
        // instead of storing an empty sample that would freeze playback.
        AnimatorLayout layout = ResolveAnimatorLayout(out int layerCount);
        if (layout != null)
            frame.CaptureAnimator(animator, layout, layerCount);
        if (!frame.HasAnimatorData && frameCount >= 2)
        {
            Frame previous = GetFrameAtIndex(frameCount - 2);
            if (previous != null && previous.HasAnimatorData)
                frame.CopyAnimatorFrom(previous);
        }

        //record rigidBody velocities
        RecordRigidBody(frame);

        //record audio data
        RecordAudio(frame);

        //record particle data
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

    /// <summary>Refreshes lazily resolved components after import/setup.</summary>
    public void RefreshComponents()
    {
        EnsureComponents();
        UpdateCachedAnimatorControllerName();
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
            }
            layerCount = layers;
            return animatorLayoutCache;
        }
        catch (UnityException)
        {
            return null;
        }
    }

    // Returns the ring slot for the newest sample, reusing its Frame object.
    private Frame AcquireFrame(int limit)
    {
        if (frameRing.Length == 0)
            frameRing = new Frame[4];

        if (frameCount >= limit)
        {
            // Drop the oldest logical sample. Its Frame object stays in the
            // ring and is reused when the head wraps back around to that slot.
            ringStart = (ringStart + 1) & (frameRing.Length - 1);
            frameCount--;
        }
        if (frameCount >= frameRing.Length)
            GrowRing();

        int slot = (ringStart + frameCount) & (frameRing.Length - 1);
        Frame frame = frameRing[slot];
        if (frame == null)
        {
            frame = new Frame();
            frameRing[slot] = frame;
        }
        frameCount++;
        return frame;
    }

    private void GrowRing()
    {
        int oldCapacity = frameRing.Length;
        Frame[] grown = new Frame[oldCapacity * 2];
        int mask = oldCapacity - 1;
        for (int i = 0; i < frameCount; i++)
            grown[i] = frameRing[(ringStart + i) & mask];
        frameRing = grown;
        ringStart = 0;
    }

    private void ReleaseFrames()
    {
        if (frameRing.Length > 0)
            System.Array.Clear(frameRing, 0, frameRing.Length);
        frameRing = System.Array.Empty<Frame>();
        ringStart = 0;
        frameCount = 0;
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
        StopAnimatorRecorder();
        ClearFrameList();
    }

    public void StopAnimatorRecorder()
    {
        if (animator == null || !startedRecording) return;
        try
        {
            if (animator.isInitialized)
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
        for (int i = 0; i < frameCount; i++)
        {
            Frame frame = frameRing[(ringStart + i) & mask];
            result[i] = frame != null ? frame.Export() : null;
        }
        return result;
    }

    /// <summary>Loads a saved ACE track into the scene actor matched by the archive.</summary>
    public void ImportFrameData(FrameData[] data, int firstFrame, bool wasInstantiated,
        int deletedFrame)
    {
        StopAnimatorRecorder();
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
            ringStart = 0;
            frameCount = 0;
            AnimatorLayout sharedLayout = null;
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] == null) continue;
                Frame frame = Frame.Import(data[i], ref sharedLayout);
                if (frame == null) continue;
                frameRing[frameCount++] = frame;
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
        EnsureAnimator();
        if (animator == null) return;
        Frame frame = GetFrameAtIndex(index);
        if (frame == null) return;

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
        AnimatorLayout liveLayout = ResolveAnimatorLayout(out _);
        effective.ApplyAnimator(animator, next, alpha, liveLayout);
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
    /// Dropping the oldest sample itself happens in <see cref="AcquireFrame"/>.
    /// </summary>
    public void UpdateFramesNum(bool clipFull)
    {
        if (!clipFull) return;

        //instantiated record
        if (numberFirstFrame > 0)
            numberFirstFrame--;

        //deleted record
        if (recordDeletedFrame > 0)
            recordDeletedFrame--;
    }

    public void ManageScripts(bool enable)
    {
        if (!enable)
        {
            previousScriptStates.Clear();
            MonoBehaviour[] allScripts = gameObject.GetComponents<MonoBehaviour>();
            foreach (MonoBehaviour script in allScripts)
            {
                if (script == null || script == this || CheckScriptsList(script)) continue;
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
        if (frameCount > 0 && frameRing.Length > 0)
        {
            if (numberFirstFrame > 0)
            {
                numberFirstFrame--;
            }
            else
            {
                ringStart = (ringStart + 1) & (frameRing.Length - 1);
                frameCount--;
            }
        }
        if (recordDeletedFrame > 0) recordDeletedFrame--;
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
    public Frame GetFrameAtIndex(int index) 
    {
        if (index < 0 || index >= frameCount || frameRing.Length == 0) return null;

        return frameRing[(ringStart + index) & (frameRing.Length - 1)];
    }

    //instantiation and deletion
    public int GetFirstFrameIndex() { return numberFirstFrame; }
    public bool IsInstantiated() { return instantiated; }
    public int GetRecordDeletedFrame() { return recordDeletedFrame; }

    //records Go and deleted GO
    public GameObject GetGameObject() { return gameObject; }
    public GameObject GetDeletedGO() { return deletedGO; }

    // other recorded components
    public Rigidbody GetRigidbody() { return rigidBody; }
    public Animator GetAnimator() { return animator; }
    public int GetAnimFramesRecorded() { return animFramesRecorded; }
    public AudioSource GetAudioSource() { return audioSource; }
    public ParticleSystem GetParticle() { return particle; }
}

} // namespace ACEReplay
