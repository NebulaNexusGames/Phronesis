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

    // List of recorded Frames.
    private readonly List<Frame> frames = new List<Frame>();
    private readonly Dictionary<MonoBehaviour, bool> previousScriptStates =
        new Dictionary<MonoBehaviour, bool>();

    private bool previousKinematicState;
    private bool hasPreviousKinematicState;

    //RB recording
    private Rigidbody rigidBody;

    //animator recording
    private Animator animator;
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
        // Record transforms and active state, including objects disabled during gameplay.
        Frame frame = new Frame(transform.position, transform.rotation, transform.localScale,
            gameObject.activeSelf);
        
        // Store portable Animator state alongside the transform sample. Unlike
        // Unity's native recorder this survives scene changes and can be played
        // at a different frame rate without drifting.
        frame.CaptureAnimator(animator);

        //record rigidBody velocities
        RecordRigidBody(frame);

        //record audio data
        RecordAudio(frame);

        //record particle data
        RecordParticle(frame);

        //Add new frame to the list
        AddFrame(frame);
    }

    //Add frame, if list has maxLength remove first element
    void AddFrame(Frame frame)
    {
        if(GetLength() >= replay.GetMaxLength())
        {
            frames.RemoveAt(0);
        }

        frames.Add(frame);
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
        frame.SetAudioData(new AudioData(audioSource.isPlaying, audioSource.pitch,
            audioSource.volume, audioSource.panStereo, audioSource.spatialBlend,
            audioSource.reverbZoneMix));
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
        frames.Clear();
        animFramesRecorded = 0;
        numberFirstFrame = 0;
        instantiated = false;
        deletedGO = null;
        recordDeletedFrame = -1;
        hasPreviousKinematicState = false;
        previousScriptStates.Clear();
        importedReplayTrack = false;
        startedRecording = false;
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
        FrameData[] result = new FrameData[frames.Count];
        for (int i = 0; i < frames.Count; i++)
            result[i] = frames[i] != null ? frames[i].Export() : null;
        return result;
    }

    /// <summary>Loads a saved ACE track into the scene actor matched by the archive.</summary>
    public void ImportFrameData(FrameData[] data, int firstFrame, bool wasInstantiated,
        int deletedFrame)
    {
        StopAnimatorRecorder();
        frames.Clear();
        if (data != null)
        {
            for (int i = 0; i < data.Length; i++)
            {
                Frame frame = Frame.Import(data[i]);
                if (frame != null) frames.Add(frame);
            }
        }

        animFramesRecorded = frames.Count;
        numberFirstFrame = Mathf.Max(0, firstFrame);
        instantiated = wasInstantiated;
        recordDeletedFrame = deletedFrame;
        deletedGO = gameObject;
        importedReplayTrack = true;
        hasPreviousKinematicState = false;
        previousScriptStates.Clear();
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
        if (replay.GetReplayLength() == replay.GetMaxLength())
        {
            //instantiated record
            if (numberFirstFrame > 0)
                numberFirstFrame--;
            
            //deleted record
            if (recordDeletedFrame != -1 && recordDeletedFrame > 0)
            {
                recordDeletedFrame--;

                //delete frames that are out of the replay
                if(instantiated == false || (instantiated == true && numberFirstFrame == 0))
                    if(frames.Count > 0)
                        frames.RemoveAt(0);
            }
        }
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

    //SETTERS
    public void SetDeletedGameObject(GameObject go) { deletedGO = go; }
    public void SetRecordDeletedFrame(int frame) { recordDeletedFrame = frame; }

    public void IncreaseRecordedAnimatorFrames() { animFramesRecorded++; }

    // GETTERS
    public int GetLength() { return frames.Count; }
    public Frame GetFrameAtIndex(int index) 
    {
        if (index < 0) return null;

        return index >= frames.Count ? null : frames[index]; 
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
