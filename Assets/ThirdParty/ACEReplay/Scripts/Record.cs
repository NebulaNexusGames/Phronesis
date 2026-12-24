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
    private int cachedAnimatorLayerCount = -1;
    private int cachedAnimatorParameterCount = -1;
    private bool startedRecording = false;
    private int animFramesRecorded = 0;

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

        rigidBody = GetComponent<Rigidbody>();
        animator = GetComponent<Animator>();
        audioSource = GetComponent<AudioSource>();
        particle = GetComponent<ParticleSystem>();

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
        int limit = Mathf.Max(1, replay.GetMaxLength());
        Frame frame = AcquireFrame(limit);
        frame.Reset(transform.position, transform.rotation, transform.localScale,
            gameObject.activeSelf);

        // Store portable Animator state alongside the transform sample. Unlike
        // Unity's native recorder this survives scene changes and can be played
        // at a different frame rate without drifting.
        AnimatorLayout layout = ResolveAnimatorLayout(out int layerCount);
        if (layout != null)
            frame.CaptureAnimator(animator, layout, layerCount);

        //record rigidBody velocities
        RecordRigidBody(frame);

        //record audio data
        RecordAudio(frame);

        //record particle data
        RecordParticle(frame);
    }

    private AnimatorLayout ResolveAnimatorLayout(out int layerCount)
    {
        layerCount = 0;
        if (animator == null || !animator.isActiveAndEnabled || !animator.isInitialized)
            return null;

        try
        {
            int layers = animator.layerCount;
            int rawParameterCount = animator.parameterCount;
            if (animatorLayoutCache == null ||
                layers != cachedAnimatorLayerCount ||
                rawParameterCount != cachedAnimatorParameterCount)
            {
                animatorLayoutCache = AnimatorLayout.Build(animator, out layers);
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
        if (animator == null) return;
        Frame frame = GetFrameAtIndex(index);
        if (frame != null) frame.ApplyAnimator(animator, GetFrameAtIndex(index + 1), alpha);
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
