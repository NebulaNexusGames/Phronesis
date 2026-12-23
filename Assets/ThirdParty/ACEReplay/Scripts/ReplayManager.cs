using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;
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

    private bool captureEnabled;
    private Camera[] sceneCameras = System.Array.Empty<Camera>();
    private bool[] originalSceneCameraStates = System.Array.Empty<bool>();
    private Camera replayCameraComponent;
    private int selectedSceneCamera = -1;
    private ACEReplayAudioEvent[] replayAudioEvents = System.Array.Empty<ACEReplayAudioEvent>();
    private int nextReplayAudioEvent;

    public bool IsCaptureEnabled => captureEnabled;
    public bool IsPaused => state == ReplayState.PAUSE;
    public int CurrentFrameIndex => frameIndex;
    public float CurrentSpeed => speeds[Mathf.Clamp(speedIndex, 0, speeds.Length - 1)];
    public float RecordInterval => recordInterval;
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
        recordTimer = 0f;
    }

    /// <summary>Begins a user-requested ACE capture, clearing any previous buffer.</summary>
    public bool BeginCapture()
    {
        if (isReplayMode) return false;

        for (int i = 0; i < records.Count; i++)
        {
            Record record = records[i];
            if (record != null) record.PrepareForCapture();
        }

        replayTimer = 0f;
        recordTimer = recordingFrameRate * recordInterval;
        captureEnabled = true;
        return true;
    }

    /// <summary>Stops capture but keeps its ACE frame lists available for export.</summary>
    public void EndCapture()
    {
        captureEnabled = false;
        for (int i = 0; i < records.Count; i++)
        {
            Record record = records[i];
            if (record != null) record.StopAnimatorRecorder();
        }
    }

    public void SetCaptureEnabled(bool enabled)
    {
        captureEnabled = enabled && !isReplayMode;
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
                timeLine.SetValueWithoutNotify(frameIndex);
                PlayReplayAudioEvents(frameIndex);

                if (frameIndex < timeLine.maxValue)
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
                            if (animator != null && !records[i].UsesImportedReplayTrack)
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

                    if (interpolation)
                    {
                        // Advance by real elapsed time so clip timing does not
                        // change with the monitor refresh rate or a frame-rate dip.
                        float framesPerSample = Mathf.Max(1f, recordingFrameRate * recordInterval);
                        replayTimer += Time.unscaledDeltaTime * recordingFrameRate * CurrentSpeed;
                        while (replayTimer >= framesPerSample && frameIndex < timeLine.maxValue)
                        {
                            replayTimer -= framesPerSample;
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
                    SeekToFrame(frameIndex);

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
        else if (captureEnabled) // the user has explicitly started recording
        {
            if (interpolation)
            {
                // Use scaled time so pausing gameplay does not create repeated
                // identical samples in the saved ACE clip.
                recordTimer += Time.deltaTime * recordingFrameRate;
                bool sampleDue = recordTimer >= recordingFrameRate * recordInterval;

                for (int i = records.Count - 1; i >= 0; i--)
                {
                    Record record = records[i];
                    if (record == null) continue;
                    CheckDeletedObjects(record);
                    if (record == null || !records.Contains(record)) continue;

                    if (sampleDue) record.UpdateFramesNum();
                    record.IncreaseRecordedAnimatorFrames();
                    if (sampleDue) record.RecordFrame();
                }

                if (sampleDue) recordTimer = 0f;
            }
            else
            {
                for (int i = records.Count - 1; i >= 0; i--)
                {
                    Record record = records[i];
                    if (record == null) continue;
                    CheckDeletedObjects(record);
                    if (record == null || !records.Contains(record)) continue;

                    record.RecordFrame();
                    record.UpdateFramesNum();
                    record.IncreaseRecordedAnimatorFrames();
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
                    if (animator != null && !rec.UsesImportedReplayTrack)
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
                        if (animator != null && !rec.UsesImportedReplayTrack)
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
            Record record = records[i];
            if (record == null) continue;
            int recordEnd = record.GetFirstFrameIndex() + record.GetLength();
            if (recordEnd > value) value = recordEnd;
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
        rec.ApplyImportedAnimatorFrame(index);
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
        rec.ApplyImportedAnimatorFrame(index, value);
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

    //set audio source parameters from audio data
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

        //set frame to slider value
        frameIndex = (int)timeLine.value;
        replayTimer = 0;
        ResetReplayAudioCursor(frameIndex);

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
                if (animator != null && !records[i].UsesImportedReplayTrack)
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
                    Frame audioFrame = records[i].GetFrameAtIndex(auxIndex);
                    AudioData audioData = audioFrame != null ? audioFrame.GetAudioData() : null;
                    if (audioData != null)
                    {
                        if (audioData.Playing() && !source.isPlaying) source.Play();
                        else if (!audioData.Playing() && source.isPlaying) source.Stop();
                        if (source.isPlaying) SetAudioProperties(source, audioData);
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

    /// <summary>Seek to an ACE frame using the project-owned timeline.</summary>
    public void SeekToFrame(int targetFrame)
    {
        if (!isReplayMode || timeLine == null || GetReplayLength() < 1) return;

        state = ReplayState.PAUSE;
        Time.timeScale = 0f;
        frameIndex = Mathf.Clamp(targetFrame, 0, GetReplayLength() - 1);
        replayTimer = 0f;
        timeLine.SetValueWithoutNotify(frameIndex);
        SliderClick();
        SliderRelease();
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
        replayTimer = 0f;
        slowMotionTimer = 0f;
        ResetReplayAudioCursor(0);
        timeLine.maxValue = Mathf.Max(0, GetReplayLength() - 1);
        timeLine.SetValueWithoutNotify(frameIndex);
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
            AudioSource recordedAudio = record.GetAudioSource();
            if (recordedAudio != null) recordedAudio.Stop();
            int auxIndex = frameIndex - record.GetFirstFrameIndex();

            if (IsRecordActiveInReplay(record, frameIndex))
            {
                SetTransforms(record, auxIndex);

                Animator animator = record.GetAnimator();
                if (animator != null && !record.UsesImportedReplayTrack)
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
                if (animator != null && !record.UsesImportedReplayTrack)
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

        for (int i = 0; i < sceneCameras.Length; i++)
            if (sceneCameras[i] != null && i < originalSceneCameraStates.Length)
                sceneCameras[i].enabled = originalSceneCameraStates[i];

        DeleteReplayCam();
        UIvisibility(false);
        sceneCameras = System.Array.Empty<Camera>();
        originalSceneCameraStates = System.Array.Empty<bool>();
        current = null;
        selectedSceneCamera = -1;

        isReplayMode = false;
        Time.timeScale = 1f;
        ReplayFinished?.Invoke();
    }

    //Start replay from begining
    public void RestartReplay()
    {
        GameSfx.StopTransientAudioForReplay();
        frameIndex = 0;
        ResetReplayAudioCursor(0);
        timeLine.SetValueWithoutNotify(frameIndex);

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
                if (animator != null && !records[i].UsesImportedReplayTrack)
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
            Time.timeScale = CurrentSpeed;
        }
        else
        {
            state = ReplayState.PAUSE;
            Time.timeScale = 0f;
        }
    }

    //Advances one frame 
    public void GoForward()
    {
        state = ReplayState.PAUSE;
        Time.timeScale = 0;
        
        if (frameIndex < GetReplayLength() - 1)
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

            timeLine.SetValueWithoutNotify(frameIndex);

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
                    if (animator != null && !records[i].UsesImportedReplayTrack)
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

            timeLine.SetValueWithoutNotify(frameIndex);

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
                    if (animator != null && !records[i].UsesImportedReplayTrack)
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
        if (speedIndex < speeds.Length - 1)
            speedIndex++;
        if (state == ReplayState.PLAYING)
            Time.timeScale = CurrentSpeed;
    }

    //Decrease replay speed
    public void SpeedDown()
    {
        if (speedIndex > 0)
            speedIndex--;
        if (state == ReplayState.PLAYING)
            Time.timeScale = CurrentSpeed;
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
            if (animator != null && !records[i].UsesImportedReplayTrack)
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
            if (animator != null && !records[i].UsesImportedReplayTrack)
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
                    if (animator != null && !records[i].UsesImportedReplayTrack)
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
            if (animator != null && !records[i].UsesImportedReplayTrack)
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
