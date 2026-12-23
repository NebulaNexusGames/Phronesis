using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ACEReplay
{

public class ReplayManager : MonoBehaviour
{    
    public enum ReplayState { PAUSE, PLAYING, TRAVEL_BACK}
    //States
    ReplayState state = ReplayState.PAUSE;

    //Main system variables
    [HideInInspector]
    public List<Record> records = new List<Record>();
    private bool isReplayMode = false;
    private float recordingFrameRate = 60f;

    /// <summary>Raised after the replay viewer is closed, including via its Exit button.</summary>
    public event System.Action ReplayFinished;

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
    //array of active cameras in the scene
    private Camera[] cameras;
    private int cameraIndex = 0;

    //Deleted gameobjects pool
    private List<GameObject> DeletedPool = new List<GameObject>();

    private void Awake()
    {
        // Keep the replay buffer aligned with the configured game/display rate,
        // without overwriting the player's FPS or VSync settings.
        float displayRate = (float)Screen.currentResolution.refreshRateRatio.value;
        float configuredRate = Application.targetFrameRate > 0
            ? Application.targetFrameRate
            : displayRate;
        recordingFrameRate = configuredRate > 1f ? configuredRate : 60f;

        if (interpolation)
        {
            float animatorFrameLimit = 10000f / Mathf.Max(1f, recordingFrameRate * recordInterval);
            recordMaxLength = Mathf.Min(recordMaxLength, Mathf.Max(1, Mathf.FloorToInt(animatorFrameLimit)));
        }
        else
        {
            // The serialized default is 3600 frames (one minute at 60 FPS).
            // Scale the capacity for other configured rates, respecting Unity's
            // 10,000-frame Animator recorder limit.
            float secondsAtSixtyFps = Mathf.Max(1, recordMaxLength) / 60f;
            recordMaxLength = Mathf.Clamp(
                Mathf.RoundToInt(secondsAtSixtyFps * recordingFrameRate), 1, 10000);
        }
    }

    private void Start()
    {
        recordTimer = recordingFrameRate * recordInterval;
    }

    // Update is called once per frame.
    void Update()
    {
        RemoveDestroyedRecords();
        if (isReplayMode)
        {
            // Replay playing 
            if (state == ReplayState.PLAYING && usingSlider == false)
            {
                //update slider value
                timeLine.value = frameIndex;

                if (frameIndex < recordMaxLength - 1 && frameIndex < timeLine.maxValue - 1)
                {
                    for (int i = 0; i < records.Count; i++)
                    {
                        //Check for instantiated and deleted GOs
                        int auxIndex = frameIndex - records[i].GetFirstFrameIndex();
                        HandleDeletedObjects(records[i], frameIndex);
                        HandleInstantiatedObjects(records[i], auxIndex);                        

                        //if record exists at frameIndex moment
                        if (IsRecordActiveInReplay(records[i], frameIndex))
                        {
                            //transforms
                            if(interpolation)
                            {
                                float max = recordingFrameRate * recordInterval;
                                float value = replayTimer / max;
                                InterpolateTransforms(records[i], auxIndex, value);
                            }
                            else
                            {
                                //not slowmotion
                                if(speeds[speedIndex] >= 1)
                                    SetTransforms(records[i], auxIndex);
                                else
                                {
                                    if(slowMotionTimer == 0)
                                        SetTransforms(records[i], auxIndex);
                                    else //interpolate slow motion frames
                                        InterpolateTransforms(records[i], auxIndex, slowMotionTimer);
                                }
                            }
                                

                            //animations 
                            Animator animator = records[i].GetAnimator();
                            if (animator != null)
                            {
                                float time = (animator.recorderStopTime - animator.recorderStartTime) / records[i].GetLength();

                                if (interpolation)
                                    time = (animator.recorderStopTime - animator.recorderStartTime) / records[i].GetAnimFramesRecorded();

                                //Speed of replay
                                time *= speeds[speedIndex];

                                if (animator.playbackTime + time <= animator.recorderStopTime)
                                    animator.playbackTime += time;
                            }

                            //audios
                            AudioSource source = records[i].GetAudioSource();
                            if (source != null)
                            {
                                if(records[i].GetFrameAtIndex(auxIndex) != null)
                                {
                                    if (records[i].GetFrameAtIndex(auxIndex).GetAudioData().Playing() && source.isPlaying == false)
                                        source.Play();

                                    if (source.isPlaying)
                                        SetAudioProperties(source, records[i].GetFrameAtIndex(auxIndex).GetAudioData());
                                }
                            }

                            //particles
                            ParticleSystem particle = records[i].GetParticle();
                            if (particle != null)
                            {
                                if (records[i].GetFrameAtIndex(auxIndex).ParticleTime() != 0f && particle.isPlaying == false)
                                    particle.Play();

                                if (records[i].GetFrameAtIndex(auxIndex).ParticleTime() == 0 && particle.isPlaying)
                                    particle.Stop();
                            }
                        }
                    }

                    if(interpolation)
                    { 
                        replayTimer += speeds[speedIndex];
                        float frames = recordingFrameRate * recordInterval;
                        if (replayTimer >= frames)
                        {
                            replayTimer = 0;
                            frameIndex++;
                        }
                    }
                    else
                    {
                        if(speeds[speedIndex] >= 1)
                            frameIndex+= (int)speeds[speedIndex];
                        else
                        {
                            slowMotionTimer += speeds[speedIndex];

                            if (slowMotionTimer >= 1f)
                            {
                                frameIndex++;
                                slowMotionTimer = 0;
                            }
                        }
                    }    
                }
                else
                    PauseResume();

                //Reposition ReplayCamera if the gameplay camera 
                if(Camera.main == current)
                {
                    replayCam.transform.position = current.transform.position;
                    replayCam.transform.rotation = current.transform.rotation;
                }
            }
            //TRAVEL BACK IN TIME FUNCTIONALITY
            else if(state == ReplayState.TRAVEL_BACK)
            {
                TravelBack();
            }
        }
        else //game is recording
        {
            //Here you can put a condition to record whenever you want
            //Record records 
            if (interpolation)
            {
                recordTimer ++;

                for (int i = 0; i < records.Count; i++)
                {
                    //Check if the deletion of the record is already out of the replay
                    CheckDeletedObjects(records[i]);
                    //update instantiation and deletion frames
                    records[i].UpdateFramesNum();
                    //Update recorded frames of animators, to know how many animator frames were recorded
                    records[i].IncreaseRecordedAnimatorFrames();

                    if(recordTimer >= recordingFrameRate * recordInterval)
                        records[i].RecordFrame();
                }

                if (recordTimer >= recordingFrameRate * recordInterval)
                        recordTimer = 0;
            }
            else
            {
                for (int i = 0; i < records.Count; i++)
                {
                    records[i].RecordFrame();

                    //Check if the deletion of the record is already out of the replay
                    CheckDeletedObjects(records[i]);
                    //update instantiation and deletion frames
                    records[i].UpdateFramesNum();
                    //Update recorded frames of animators, to know how many animator frames were recorded
                    records[i].IncreaseRecordedAnimatorFrames();
                }
            }                
        }
    }

    private void RemoveDestroyedRecords()
    {
        for (int i = records.Count - 1; i >= 0; i--)
        {
            if (records[i] == null || records[i].GetGameObject() == null)
                records.RemoveAt(i);
        }
    }

    //-------------- FUNCTIONS TO ACTIVATE AND DEACTIVATE GAMEOBJECTS (FOR INSTANTIATION AND DELETION) ----------------//

    // This function activates/deactivates instantiated GameObjects for replay.
    void HandleInstantiatedObjects(Record rec, int index)
    {
        if (rec == null || rec.GetGameObject() == null) return;
        GameObject go = rec.GetGameObject().transform.root.gameObject;

        //it has not been instantiated yet
        if (index < 0)
        {
            if (go.activeInHierarchy == true)
                go.SetActive(false);
        }
        else
        {
            //instantiate 
            if (go.activeInHierarchy == false)
            {
                //if it hasn't been deleted during recording
                if(rec.GetRecordDeletedFrame() == -1)
                {
                    go.SetActive(true);

                    Animator animator = rec.GetAnimator();
                    if (animator != null)
                    {
                        //start animator replayMode
                        animator.StartPlayback();
                        animator.playbackTime = animator.recorderStartTime;
                    }
                }
                else
                {
                    //if it hasn't already been deleted, but it will
                    if(frameIndex < rec.GetRecordDeletedFrame())
                    {
                        go.SetActive(true);

                        Animator animator = rec.GetAnimator();
                        if (animator != null)
                        {
                            //start animator replayMode
                            animator.StartPlayback();
                            animator.playbackTime = animator.recorderStartTime;
                        }
                    }
                }
                
            }
        }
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
        if (r != null && !records.Contains(r))
            records.Add(r);
    }

    //Get max length of recordable frames.
    public int GetMaxLength()
    {
        return recordMaxLength;
    }

    public int GetAnimatorRecordLength()
    {
        int length = recordMaxLength;
        if (interpolation)
            length = Mathf.RoundToInt(recordMaxLength * recordingFrameRate * recordInterval);
        return Mathf.Clamp(length, 1, 10000);
    }

    //Actual replay length.
    public int GetReplayLength()
    {
        int value = 0;
        for (int i = 0; i < records.Count; i++)
        {
            if (records[i] != null && records[i].GetLength() > value)
                value = records[i].GetLength();
        }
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
    }

    void InterpolateTransforms(Record rec, int index, float value)
    {
        if (rec == null) return;
        GameObject go = rec.GetGameObject();
        Frame actual = rec.GetFrameAtIndex(index);
        Frame next = rec.GetFrameAtIndex(index + 1);
        if (go == null || actual == null || next == null) return;

        go.transform.position = Vector3.Lerp(actual.GetPosition(), next.GetPosition(), value);
        go.transform.rotation = Quaternion.Lerp(actual.GetRotation(), next.GetRotation(), value);
        go.transform.localScale = Vector3.Lerp(actual.GetScale(), next.GetScale(), value);
        bool active = value < 0.5f ? actual.IsActive() : next.IsActive();
        if (go.activeSelf != active)
            go.SetActive(active);
    }

    //set audio source parameters from audio data
    void SetAudioProperties(AudioSource source, AudioData data)
    {
        source.pitch = data.GetPitch();
        source.volume = data.GetVolume();
        source.panStereo = data.GetPanStereo();
        source.spatialBlend = data.GetSpatialBlend();
        source.reverbZoneMix = data.GetReverbZoneMix();
    }

    //Instantiate temporary camera for replay
    void InstantiateReplayCamera()
    {
        current = Camera.main;
        replayCam = new GameObject("ReplayCamera");
        replayCam.AddComponent<Camera>();
        replayCam.AddComponent<ReplayCamera>();

        cameras = Camera.allCameras;
    }

    //Delete instantiated replay camera
    void DeleteReplayCam()
    {
        if (replayCam != null)
        {
            Camera replayCamera = replayCam.GetComponent<Camera>();
            if (replayCamera != null)
                replayCamera.enabled = false;
            Destroy(replayCam);
        }
        replayCam = null;
    }

    //Slider event: has been clicked
    public void SliderClick()
    {
        usingSlider = true;
    }

    //Slider event: has been released
    public void SliderRelease()
    {
        //set frame to slider value
        frameIndex = (int)timeLine.value;
        replayTimer = 0;

        for (int i = 0; i < records.Count; i++)
        {
            //Check for instantiated and deleted GO
            int auxIndex = frameIndex - records[i].GetFirstFrameIndex();
            HandleDeletedObjects(records[i], frameIndex);
            HandleInstantiatedObjects(records[i], auxIndex);
            
            if (IsRecordActiveInReplay(records[i], frameIndex))
            {
                SetTransforms(records[i], auxIndex);

                Animator animator = records[i].GetAnimator();
                if (animator != null) 
                {
                    float time = animator.recorderStartTime + (animator.recorderStopTime - animator.recorderStartTime) / records[i].GetLength() * auxIndex;

                    if (time > animator.recorderStopTime)
                        time = animator.recorderStopTime;

                    animator.playbackTime = time;
                }
                    
                //Audios
                AudioSource source = records[i].GetAudioSource();
                if (source != null)
                {
                    if(records[i].GetFrameAtIndex(auxIndex) != null)
                    {
                        if (records[i].GetFrameAtIndex(auxIndex).GetAudioData().Playing())
                            source.Play();

                        if (source.isPlaying)
                            SetAudioProperties(source, records[i].GetFrameAtIndex(auxIndex).GetAudioData());
                    }
                    
                }

                //Particles
                ParticleSystem part = records[i].GetParticle();
                if (part != null)
                {
                    if (part.isPlaying)
                    {
                        part.Stop();
                        part.Clear();
                    }

                    if (records[i].GetFrameAtIndex(auxIndex) != null)
                    {
                        if (records[i].GetFrameAtIndex(auxIndex).ParticleTime() != 0f)
                        {
                            part.Simulate(records[i].GetFrameAtIndex(auxIndex).ParticleTime());
                            part.Play();
                        }
                    }
                    
                }
            }
        }

        usingSlider = false;
    }    

   

    //------------- REPLAY TOOLS -------------------//

    // Start replay mode.
    public void EnterReplayMode()
    {
        if (isReplayMode) return;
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
        frameIndex = 0;
        timeLine.maxValue = GetReplayLength();
        timeLine.value = frameIndex;
        UIvisibility(true);

        state = ReplayState.PAUSE;
        Time.timeScale = 0f;
        speedIndex = 2;

        for (int i = 0; i < records.Count; i++)
        {
            Record record = records[i];
            if (record == null) continue;

            record.SetKinematic(true);
            record.ManageScripts(false);
            int auxIndex = frameIndex - record.GetFirstFrameIndex();

            if (IsRecordActiveInReplay(record, frameIndex))
            {
                SetTransforms(record, auxIndex);

                Animator animator = record.GetAnimator();
                if (animator != null)
                {
                    animator.StopRecording();
                    animator.StartPlayback();
                    animator.playbackTime = animator.recorderStartTime;
                }

                ParticleSystem part = record.GetParticle();
                Frame frame = record.GetFrameAtIndex(auxIndex);
                if (part != null && frame != null)
                {
                    if (part.isPlaying)
                    {
                        part.Stop();
                        part.Clear();
                    }
                    if (frame.ParticleTime() != 0f)
                    {
                        part.Simulate(frame.ParticleTime());
                        part.Play();
                    }
                }
            }

            HandleInstantiatedObjects(record, auxIndex);
            HandleDeletedObjects(record, frameIndex);
        }
    }

    // Exit replay mode.
    public void QuitReplayMode()
    {
        if (!isReplayMode) return;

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
            record.SetKinematic(false);
            record.ManageScripts(true);

            if (lastIndex >= 0)
            {
                HandleInstantiatedObjects(record, lastIndex);
                SetTransforms(record, lastIndex);

                Frame lastFrame = record.GetFrameAtIndex(lastIndex);
                Rigidbody rb = record.GetRigidbody();
                if (rb != null && lastFrame != null)
                {
                    rb.velocity = lastFrame.GetRBVelocity();
                    rb.angularVelocity = lastFrame.GetRBAngularVelocity();
                }

                Animator animator = record.GetAnimator();
                if (animator != null)
                {
                    animator.playbackTime = animator.recorderStopTime;
                    animator.StopPlayback();
                    record.SetStartRecording(false);
                }

                ParticleSystem part = record.GetParticle();
                if (part != null)
                {
                    if (part.isPlaying)
                    {
                        part.Stop();
                        part.Clear();
                    }
                    if (lastFrame != null && lastFrame.ParticleTime() != 0f)
                    {
                        part.Simulate(lastFrame.ParticleTime());
                        part.Play();
                    }
                }
            }
            record.ClearFrameList();
        }

        Camera temporaryReplayCamera = replayCam != null ? replayCam.GetComponent<Camera>() : null;
        if (cameras != null)
        {
            // Camera.allCameras captured the enabled scene cameras when replay
            // began. Camera selection disables some of them, so restore their
            // original enabled state before leaving the viewer.
            for (int i = 0; i < cameras.Length; i++)
                if (cameras[i] != null && cameras[i] != temporaryReplayCamera)
                    cameras[i].enabled = true;
        }

        DeleteReplayCam();
        UIvisibility(false);
        if (current != null) current.enabled = true;
        cameras = null;
        current = null;
        cameraIndex = 0;

        isReplayMode = false;
        Time.timeScale = 1f;
        ReplayFinished?.Invoke();
    }

    //Start replay from begining
    public void RestartReplay()
    {
        frameIndex = 0;
        timeLine.value = frameIndex;

        for (int i = 0; i < records.Count; i++)
        {
            int auxIndex = frameIndex - records[i].GetFirstFrameIndex();

            //Check for instantiated and deleted GO
            HandleDeletedObjects(records[i], frameIndex);
            HandleInstantiatedObjects(records[i], auxIndex);

            if(IsRecordActiveInReplay(records[i], frameIndex))
            {
                SetTransforms(records[i], auxIndex);

                //animations
                Animator animator = records[i].GetAnimator();
                if (animator != null)
                {
                    animator.playbackTime = animator.recorderStartTime;
                }

                //particles
                ParticleSystem part = records[i].GetParticle();
                if (part != null)
                {
                    if (part.isPlaying)
                    {
                        part.Stop();
                        part.Clear();
                    }

                    if (records[i].GetFrameAtIndex(auxIndex).ParticleTime() != 0f)
                    {
                        part.Simulate(records[i].GetFrameAtIndex(auxIndex).ParticleTime());
                        part.Play();
                    }
                }
            }            
        }
    }

    //Pause / Resume function
    public void PauseResume()
    {
        if (state == ReplayState.PAUSE)
        {
            state = ReplayState.PLAYING;
            Time.timeScale = 1;
        }            
        else
        {
            state = ReplayState.PAUSE;
            Time.timeScale = 0;
        }
    }

    //Advances one frame 
    public void GoForward()
    {
        state = ReplayState.PAUSE;
        Time.timeScale = 0;
        
        if (frameIndex < recordMaxLength - 1) 
        {
            if (interpolation)
            {
                replayTimer++;

                if (replayTimer >= recordingFrameRate * recordInterval)
                {
                    replayTimer = 0;
                    frameIndex++;
                }
            }
            else
            {
                frameIndex++;
            }

            timeLine.value = frameIndex;

            for (int i = 0; i < records.Count; i++)
            {
                //Check for instantiated and deleted GO
                HandleDeletedObjects(records[i], frameIndex);
                HandleInstantiatedObjects(records[i], frameIndex - records[i].GetFirstFrameIndex());
                int auxIndex = frameIndex - records[i].GetFirstFrameIndex();

                if(IsRecordActiveInReplay(records[i], frameIndex))
                {
                    if(interpolation)
                    {
                        float max = recordingFrameRate * recordInterval;
                        float value = replayTimer / max;
                        InterpolateTransforms(records[i], auxIndex, value);
                    }
                    else
                        SetTransforms(records[i], auxIndex);

                    //animations
                    Animator animator = records[i].GetAnimator();
                    if (animator != null)
                    {
                        float time = (animator.recorderStopTime - animator.recorderStartTime) / records[i].GetLength();

                        if (interpolation)
                            time = (animator.recorderStopTime - animator.recorderStartTime) / records[i].GetAnimFramesRecorded();

                        animator.playbackTime += time;
                    }

                    //particles
                    ParticleSystem part = records[i].GetParticle();
                    if (part != null)
                    {
                        if (records[i].GetFrameAtIndex(auxIndex).ParticleTime() != 0f)
                        {
                            part.Simulate(records[i].GetFrameAtIndex(auxIndex).ParticleTime());
                            part.Play();
                        }

                    }
                }
            }
        }
    }

    //Back one frame
    public void GoBack()
    {
        state = ReplayState.PAUSE;
        Time.timeScale = 0;

        if (frameIndex > 0)
        {

            if (interpolation)
            {
                replayTimer--;

                if (replayTimer <= 0)
                {
                    replayTimer = recordingFrameRate * recordInterval;
                    frameIndex--;
                }
            }
            else
            {
                frameIndex--;
            }

            timeLine.value = frameIndex;

            for (int i = 0; i < records.Count; i++)
            {
                //Check for instantiated and deleted GO
                HandleDeletedObjects(records[i], frameIndex);
                HandleInstantiatedObjects(records[i], frameIndex - records[i].GetFirstFrameIndex());
                int auxIndex = frameIndex - records[i].GetFirstFrameIndex();

                if(IsRecordActiveInReplay(records[i], frameIndex))
                {
                    if (interpolation)
                    {
                        float max = recordingFrameRate * recordInterval;
                        float value = replayTimer / max;
                        InterpolateTransforms(records[i], auxIndex, value);
                    }
                    else
                        SetTransforms(records[i], auxIndex);

                    //animations
                    Animator animator = records[i].GetAnimator();
                    if (animator != null)
                    {
                        float time = (animator.recorderStopTime - animator.recorderStartTime) / records[i].GetLength();

                        if (interpolation)
                            time = (animator.recorderStopTime - animator.recorderStartTime) / records[i].GetAnimFramesRecorded();

                        animator.playbackTime -= time;
                    }
                       

                    //particles
                    ParticleSystem part = records[i].GetParticle();
                    if (part != null)
                    {

                        if (records[i].GetFrameAtIndex(auxIndex).ParticleTime() != 0f)
                        {
                            part.Simulate(records[i].GetFrameAtIndex(auxIndex).ParticleTime());
                            part.Play();
                        }
                    }
                }
            }
        }
    }

    //Increase replay speed
    public void SpeedUp()
    {
        if(speedIndex < speeds.Length - 1)
            speedIndex++;
        Time.timeScale = speeds[speedIndex];
    }

    //Decrease replay speed
    public void SpeedDown()
    {
        if (speedIndex > 0)
            speedIndex--;
        Time.timeScale = speeds[speedIndex];
    }

    //Change to next camera in scene
    public void NextCamera()
    {
        for (int i = 0; i < cameras.Length; i++)
        {
            if (cameras[i] == Camera.main)
                cameraIndex = i;
        }

        cameraIndex++;

        if(cameras.Length == cameraIndex)
        {
            cameraIndex = 0;
            cameras[cameras.Length - 1].enabled = false;
            cameras[cameraIndex].enabled = true;
        }
        else
        {
            cameras[cameraIndex - 1].enabled = false;
            cameras[cameraIndex].enabled = true;
        }
    }

    //Change to previous camera in scene
    public void PreviousCamera()
    {
        for (int i = 0; i < cameras.Length; i++)
        {
            if (cameras[i] == Camera.main)
                cameraIndex = i;
        }

        cameraIndex--;

        if (cameraIndex < 0)
        {
            cameraIndex = cameras.Length - 1;
            cameras[0].enabled = false;
            cameras[cameraIndex].enabled = true;
        }
        else
        {
            cameras[cameraIndex + 1].enabled = false;
            cameras[cameraIndex].enabled = true;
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

    float timerTravelBack = 0;
    bool travelBackTime = false;

    public void StartTravelBack(float time)
    {
        isReplayMode = true;
        timerTravelBack = time;
        travelBackTime = true;
        state = ReplayState.TRAVEL_BACK;
        speedIndex = 2;

        frameIndex = GetReplayLength();
        replayTimer = recordTimer;

        for (int i = 0; i < records.Count; i++)
        {
            //start playback animations
            Animator animator = records[i].GetAnimator();
            if (animator != null)
            {
                //stop recording animator
                animator.StopRecording();

                //start animator replayMode
                animator.StartPlayback();
                animator.playbackTime = animator.recorderStopTime;
            }

            records[i].SetKinematic(true);
            records[i].ManageScripts(false);
        }
    }

    public void StartTravelBack()
    {
        isReplayMode = true;
        timerTravelBack = 1f;
        state = ReplayState.TRAVEL_BACK;
        speedIndex = 2;

        frameIndex = GetReplayLength();
        replayTimer = recordTimer;

        for (int i = 0; i < records.Count; i++)
        {
            //start playback animations
            Animator animator = records[i].GetAnimator();
            if (animator != null)
            {
                //stop recording animator
                animator.StopRecording();

                //start animator replayMode
                animator.StartPlayback();
                animator.playbackTime = animator.recorderStopTime;
            }

            records[i].SetKinematic(true);
            records[i].ManageScripts(false);
        }
    }

    void TravelBack()
    {
        if (frameIndex > 0 && timerTravelBack > 0)
        {
            if (interpolation)
            {
                replayTimer--;

                if (replayTimer <= 0)
                {
                    replayTimer = recordingFrameRate * recordInterval;
                    frameIndex--;
                }
            }
            else
            {
                frameIndex--;
            }

            for (int i = 0; i < records.Count; i++)
            {
                //Check for instantiated and deleted GO
                HandleDeletedObjects(records[i], frameIndex);
                HandleInstantiatedObjects(records[i], frameIndex - records[i].GetFirstFrameIndex());
                int auxIndex = frameIndex - records[i].GetFirstFrameIndex();

                if (IsRecordActiveInReplay(records[i], frameIndex))
                {
                    if (interpolation)
                    {
                        float max = recordingFrameRate * recordInterval;
                        float value = replayTimer / max;
                        InterpolateTransforms(records[i], auxIndex, value);
                    }
                    else
                        SetTransforms(records[i], auxIndex);

                    //animations
                    Animator animator = records[i].GetAnimator();
                    if (animator != null)
                    {
                        float time = (animator.recorderStopTime - animator.recorderStartTime) / records[i].GetLength();

                        if (interpolation)
                            time = (animator.recorderStopTime - animator.recorderStartTime) / records[i].GetAnimFramesRecorded();

                        time *= speeds[speedIndex];

                        animator.playbackTime -= time;
                    }


                    //particles
                    ParticleSystem part = records[i].GetParticle();
                    if (part != null)
                    {
                        if (records[i].GetFrameAtIndex(auxIndex) != null)
                        {
                            if (records[i].GetFrameAtIndex(auxIndex).ParticleTime() != 0f && part.isPlaying == false)
                                part.Play();

                            if (records[i].GetFrameAtIndex(auxIndex).ParticleTime() == 0 && part.isPlaying)
                                part.Stop();
                        }
                    }
                }
            }

            if(travelBackTime)
                timerTravelBack -= Time.deltaTime;
        }
        else
        {
            ExitTravelBack();
        }
    }

    public void ExitTravelBack()
    {
        for (int i = 0; i < records.Count; i++)
        {
           //reset animations
            Animator animator = records[i].GetAnimator();
            if (animator != null)
            {
                animator.StopPlayback();
                records[i].SetStartRecording(false);
            }
            
            int auxIndex = frameIndex - records[i].GetFirstFrameIndex();
            
            records[i].SetKinematic(false);
            records[i].ManageScripts(true);

            //reset rigidBody velocities
            Rigidbody rb = records[i].GetRigidbody();
            if (rb != null && IsRecordActiveInReplay(records[i], frameIndex))
            {
                rb.velocity = records[i].GetFrameAtIndex(auxIndex).GetRBVelocity();
                rb.angularVelocity = records[i].GetFrameAtIndex(auxIndex).GetRBAngularVelocity();
            }

            //handle deleted records 
            if (records[i].GetRecordDeletedFrame() != -1 && frameIndex < records[i].GetRecordDeletedFrame())
            {
                DeletedPool.Remove(records[i].GetDeletedGO());
            }

            //handle instantiated records
            if (records[i].IsInstantiated() && frameIndex < records[i].GetFirstFrameIndex())
            {
                DestroyRecordedGO(records[i].GetGameObject());
            }

            records[i].ClearFrameList();
        }

        foreach (GameObject go in DeletedPool)
        {
            Record r = go.GetComponent<Record>();
            if (r != null)
                records.Remove(r);

            RemoveRecordsFromList(go);
            Destroy(go);
        }
        DeletedPool.Clear();

        state = ReplayState.PAUSE;
        travelBackTime = false;
        isReplayMode = false;
    }

}

} // namespace ACEReplay
