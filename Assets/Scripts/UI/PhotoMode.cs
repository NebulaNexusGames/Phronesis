using System.Collections;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Free-camera photo mode. The player is detached from the world, the HUD is
/// hidden and the only visible UI is the photo-mode caption. P pauses or
/// resumes the scene, C hides the caption, Esc returns to the pause menu.
/// </summary>
public sealed class PhotoMode : MonoBehaviour
{
    private PauseMenu owner;
    private bool active;
    private bool created;

    private GameObject canvasRoot;
    private Canvas canvas;
    private GameObject overlayRoot;
    private TMP_Text titleLabel;
    private TMP_Text pauseLabel;
    private TMP_Text hideLabel;
    private TMP_Text shotLabel;
    private TMP_Text toastLabel;
    private GameObject toastRoot;
    private Coroutine toastRoutine;

    private Transform cameraTransform;
    private Camera cameraComponent;
    private Vector3 savedCameraPosition;
    private Quaternion savedCameraRotation;
    private float savedFieldOfView;
    private bool savedOrthographic;
    private float savedOrthographicSize;

    private readonly List<FollowCamera> followCameras = new List<FollowCamera>();
    private readonly List<bool> followCameraStates = new List<bool>();

    private readonly List<Rigidbody> frozenBodies = new List<Rigidbody>();
    private readonly List<bool> frozenKinematic = new List<bool>();

    private bool scenePaused = true;
    private bool uiVisible = true;
    // The pause menu's saved gameplay clock. Photo mode may unpause for camera
    // movement, but it must not replace a custom or deliberately zero scale.
    private float gameplayTimeScale = 1f;
    private float yaw;
    private float pitch;

    public bool Active => active;

    private static bool ReplayOwnsFlow =>
        ReplayManager.IsPlaying || ACEReplayIntegration.IsPlaying ||
        ACEReplayIntegration.BlocksPauseMenu;

    private void Awake()
    {
        enabled = false;
    }

    private void OnDestroy()
    {
        if (active) RestoreWorld();
    }

    public void Begin(PauseMenu menu, float savedGameplayTimeScale)
    {
        owner = menu;
        gameplayTimeScale = savedGameplayTimeScale;
        if (!created) BuildOverlay();
        created = true;

        active = true;
        enabled = true;
        scenePaused = true;
        uiVisible = true;

        if (canvasRoot != null) canvasRoot.SetActive(true);
        if (canvas != null) canvas.enabled = true;
        if (overlayRoot != null) overlayRoot.SetActive(true);

        titleLabel.text = Localization.T("Фото режим");
        pauseLabel.text = Localization.T("P-Пауза");
        hideLabel.text = Localization.T("C-Скрыть интерфейс фото режима");
        if (shotLabel != null) shotLabel.text = Localization.T("F12-Скриншот");
        ClearToast();

        GameFlow.PhotoMode = true;
        GameFlow.InputBlocked = true;
        GameFlow.Paused = false;
        Time.timeScale = 0f;

        ResolveCamera();
        FreezeWorld();
    }

    private void Update()
    {
        if (!active || ReplayOwnsFlow) return;

        HandleKeys();
        if (!active) return;

        HandleLook();
        HandleMovement(Time.unscaledDeltaTime);
        HandleZoom();
    }

    private void HandleKeys()
    {
        if (PressedKey(KeyCode.Escape))
        {
            Exit();
            return;
        }

        if (PressedKey(KeyCode.P))
        {
            scenePaused = !scenePaused;
            // A suspended parry still owns a zero time scale; do not let the
            // photo-mode toggle run the world behind its frozen animation.
            Time.timeScale = (scenePaused || PlayerShield.WorldFrozen) ? 0f : gameplayTimeScale;
        }

        bool toggleUi = PressedKey(KeyCode.C);
        bool takeShot = PressedKey(KeyCode.F12);
        if (toggleUi)
        {
            uiVisible = !uiVisible;
            if (overlayRoot != null) overlayRoot.SetActive(uiVisible);
        }

        if (takeShot)
        {
            StartCoroutine(CapturePhoto());
        }
    }

    private IEnumerator CapturePhoto()
    {
        bool overlayWasVisible = overlayRoot != null && overlayRoot.activeSelf;
        if (overlayRoot != null) overlayRoot.SetActive(false);

        yield return new WaitForEndOfFrame();

        string folder = Path.Combine(Application.persistentDataPath, "Photos");
        string file = null;
        string error = null;

        try
        {
            Directory.CreateDirectory(folder);
            file = Path.Combine(folder, "Phronesis_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png");
            ScreenCapture.CaptureScreenshot(file);
        }
        catch (System.Exception exception)
        {
            error = exception.Message;
        }

        // CaptureScreenshot writes at the end of the frame; give it two frames.
        yield return null;
        yield return null;

        if (overlayRoot != null) overlayRoot.SetActive(overlayWasVisible && uiVisible);
        ShowToast(error == null ? Localization.T("Скриншот сохранён") : Localization.T("Не удалось сохранить скриншот"));

        if (error != null) Debug.LogWarning("[PhotoMode] Screenshot failed: " + error);
        else Debug.Log("[PhotoMode] Screenshot saved: " + file);
    }

    private void ShowToast(string message)
    {
        if (toastLabel == null) return;

        toastLabel.text = message;
        if (toastRoot != null) toastRoot.SetActive(true);
        else toastLabel.gameObject.SetActive(true);

        if (toastRoutine != null) StopCoroutine(toastRoutine);
        toastRoutine = StartCoroutine(HideToastAfter(3f));
    }

    private void ClearToast()
    {
        if (toastRoutine != null)
        {
            StopCoroutine(toastRoutine);
            toastRoutine = null;
        }
        if (toastLabel != null)
        {
            toastLabel.text = string.Empty;
            if (toastRoot != null) toastRoot.SetActive(false);
            else toastLabel.gameObject.SetActive(false);
        }
    }

    private IEnumerator HideToastAfter(float seconds)
    {
        yield return new WaitForSecondsRealtime(seconds);
        if (toastLabel != null)
        {
            toastLabel.text = string.Empty;
            if (toastRoot != null) toastRoot.SetActive(false);
            else toastLabel.gameObject.SetActive(false);
        }
        toastRoutine = null;
    }

    private void ResolveCamera()
    {
        cameraComponent = Camera.main;
        if (cameraComponent == null)
        {
            Camera[] cameras = Object.FindObjectsByType<Camera>(FindObjectsInactive.Exclude);
            for (int i = 0; i < cameras.Length; i++)
            {
                if (cameras[i] == null || !cameras[i].enabled) continue;
                if (cameras[i].name.StartsWith("PreviewCamera")) continue;
                cameraComponent = cameras[i];
                break;
            }
        }

        if (cameraComponent == null) return;

        cameraTransform = cameraComponent.transform;
        savedCameraPosition = cameraTransform.position;
        savedCameraRotation = cameraTransform.rotation;
        savedFieldOfView = cameraComponent.fieldOfView;
        savedOrthographic = cameraComponent.orthographic;
        savedOrthographicSize = cameraComponent.orthographicSize;

        Vector3 euler = cameraTransform.eulerAngles;
        pitch = NormalizeAngle(euler.x);
        yaw = euler.y;
    }

    private static float NormalizeAngle(float angle)
    {
        angle %= 360f;
        if (angle > 180f) angle -= 360f;
        return angle;
    }

    private void FreezeWorld()
    {
        followCameras.Clear();
        followCameraStates.Clear();
        FollowCamera[] cameras = Object.FindObjectsByType<FollowCamera>(FindObjectsInactive.Include);
        for (int i = 0; i < cameras.Length; i++)
        {
            FollowCamera follow = cameras[i];
            if (follow == null) continue;
            followCameras.Add(follow);
            followCameraStates.Add(follow.enabled);
            follow.enabled = false;
        }

        frozenBodies.Clear();
        frozenKinematic.Clear();

        MergeController merge = MergeController.Instance;
        if (merge != null)
        {
            FreezeBody(merge.Love);
            FreezeBody(merge.Blu);
            FreezeBody(merge.Rose);
        }

        CharacterBody[] bodies = Object.FindObjectsByType<CharacterBody>(FindObjectsInactive.Include);
        for (int i = 0; i < bodies.Length; i++) FreezeBody(bodies[i]);
    }

    private void FreezeBody(CharacterBody body)
    {
        if (body == null) return;
        Rigidbody rigidbody = body.Body;
        if (rigidbody == null || frozenBodies.Contains(rigidbody)) return;

        frozenBodies.Add(rigidbody);
        frozenKinematic.Add(rigidbody.isKinematic);

        if (!rigidbody.isKinematic)
        {
            rigidbody.linearVelocity = Vector3.zero;
            rigidbody.angularVelocity = Vector3.zero;
        }
        rigidbody.isKinematic = true;
    }

    private void RestoreWorld()
    {
        // Put the camera back before re-enabling its follow controller. The
        // controller must resume from the gameplay pose, never a free-camera pose.
        if (cameraComponent != null && cameraTransform != null)
        {
            cameraTransform.SetPositionAndRotation(savedCameraPosition, savedCameraRotation);
            cameraComponent.fieldOfView = savedFieldOfView;
            cameraComponent.orthographic = savedOrthographic;
            cameraComponent.orthographicSize = savedOrthographicSize;
        }

        for (int i = 0; i < frozenBodies.Count; i++)
        {
            Rigidbody rigidbody = frozenBodies[i];
            if (rigidbody == null) continue;
            rigidbody.isKinematic = frozenKinematic[i];
        }
        frozenBodies.Clear();
        frozenKinematic.Clear();

        for (int i = 0; i < followCameras.Count; i++)
        {
            FollowCamera follow = followCameras[i];
            if (follow == null) continue;
            follow.enabled = followCameraStates[i];
        }
        followCameras.Clear();
        followCameraStates.Clear();
    }

    private void Exit()
    {
        // ACE may be loading or playing over a saved photo-mode state. Leave
        // that state intact until playback releases it; HudPresence hides the
        // photo UI for the duration of the replay.
        if (!active || ReplayOwnsFlow) return;
        active = false;
        enabled = false;

        ClearToast();
        RestoreWorld();

        if (overlayRoot != null) overlayRoot.SetActive(false);
        if (canvasRoot != null) canvasRoot.SetActive(false);

        Time.timeScale = 0f;
        GameFlow.PhotoMode = false;

        if (owner != null) owner.OnPhotoModeExited();
        else PlayerShield.RestoreDeferredGameplayTimeAfterFlow();
    }

    /// <summary>
    /// Drops photo mode without touching the old scene, which is being unloaded.
    /// Called by the pause menu when a scene load invalidates the saved camera
    /// and player references.
    /// </summary>
    internal void AbortFromSceneLoad()
    {
        active = false;
        enabled = false;
        ClearToast();

        frozenBodies.Clear();
        frozenKinematic.Clear();
        followCameras.Clear();
        followCameraStates.Clear();
        cameraComponent = null;
        cameraTransform = null;

        if (overlayRoot != null) overlayRoot.SetActive(false);
        if (canvasRoot != null) canvasRoot.SetActive(false);
    }

    private void HandleLook()
    {
        if (cameraTransform == null) return;

        Vector2 delta = Vector2.zero;
        bool hasInput = false;
        if (MouseHeld(1))
        {
            delta += MouseDelta();
            hasInput = true;
        }
        if (!hasInput) return;

        yaw += delta.x * 0.12f;
        pitch = Mathf.Clamp(pitch - delta.y * 0.12f, -89f, 89f);
        cameraTransform.rotation = Quaternion.Euler(pitch, yaw, 0f);
    }

    private void HandleMovement(float unscaledDelta)
    {
        if (cameraTransform == null) return;

        float dt = Mathf.Min(unscaledDelta, 0.1f);
        Vector3 direction = Vector3.zero;

        if (HeldKey(KeyCode.W) || HeldKey(KeyCode.UpArrow)) direction += cameraTransform.forward;
        if (HeldKey(KeyCode.S) || HeldKey(KeyCode.DownArrow)) direction -= cameraTransform.forward;
        if (HeldKey(KeyCode.D) || HeldKey(KeyCode.RightArrow)) direction += cameraTransform.right;
        if (HeldKey(KeyCode.A) || HeldKey(KeyCode.LeftArrow)) direction -= cameraTransform.right;
        if (HeldKey(KeyCode.E)) direction += Vector3.up;
        if (HeldKey(KeyCode.Q)) direction -= Vector3.up;

        if (direction.sqrMagnitude < 0.0001f) return;

        bool fast = HeldKey(KeyCode.LeftShift) || HeldKey(KeyCode.RightShift);
        float speed = fast ? 30f : 11f;
        cameraTransform.position += direction.normalized * (speed * dt);
    }

    private void HandleZoom()
    {
        if (cameraComponent == null) return;

        float scroll = ScrollDelta();
        if (Mathf.Abs(scroll) < 0.01f) return;

        if (cameraComponent.orthographic)
        {
            cameraComponent.orthographicSize = Mathf.Clamp(
                cameraComponent.orthographicSize - scroll * 0.6f, 0.5f, 60f);
        }
        else
        {
            cameraComponent.fieldOfView = Mathf.Clamp(
                cameraComponent.fieldOfView - scroll * 2.5f, 10f, 100f);
        }
    }

    private void BuildOverlay()
    {
        canvasRoot = RuntimeUI.CreateCanvas("[PhotoMode]", 950);
        Object.DontDestroyOnLoad(canvasRoot);
        canvas = canvasRoot.GetComponent<Canvas>();

        RectTransform rootRect = RuntimeUI.Rect(canvasRoot.transform, "Overlay");
        RuntimeUI.Stretch(rootRect);
        overlayRoot = rootRect.gameObject;

        RectTransform caption = RuntimeUI.Rect(rootRect, "Caption");
        RuntimeUI.Place(caption, new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 1f), new Vector2(30f, -26f), new Vector2(780f, 246f));
        // Rounded dark-lava window matching Saves/Settings; a touch of
        // transparency keeps the photograph readable behind the caption.
        RuntimeUI.AddLavaPanel(caption, new Color(0.05f, 0.06f, 0.11f, 0.94f), false);

        RectTransform titleRect = RuntimeUI.Rect(caption, "Title");
        RuntimeUI.Place(titleRect, new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 1f), new Vector2(26f, -14f), new Vector2(720f, 66f));
        titleLabel = RuntimeUI.AddText(titleRect, string.Empty, 58f, TextAlignmentOptions.Left,
            new Color(1f, 0f, 1f, 1f));

        RectTransform pauseRect = RuntimeUI.Rect(caption, "PauseHint");
        RuntimeUI.Place(pauseRect, new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 1f), new Vector2(26f, -88f), new Vector2(720f, 42f));
        pauseLabel = RuntimeUI.AddText(pauseRect, string.Empty, 32f, TextAlignmentOptions.Left,
            new Color(0.95f, 0.96f, 1f, 1f));

        RectTransform hideRect = RuntimeUI.Rect(caption, "HideHint");
        RuntimeUI.Place(hideRect, new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 1f), new Vector2(26f, -134f), new Vector2(730f, 40f));
        hideLabel = RuntimeUI.AddText(hideRect, string.Empty, 28f, TextAlignmentOptions.Left,
            new Color(0.84f, 0.86f, 0.9f, 1f));

        RectTransform shotRect = RuntimeUI.Rect(caption, "ShotHint");
        RuntimeUI.Place(shotRect, new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 1f), new Vector2(26f, -178f), new Vector2(730f, 40f));
        shotLabel = RuntimeUI.AddText(shotRect, string.Empty, 28f, TextAlignmentOptions.Left,
            new Color(0.84f, 0.86f, 0.9f, 1f));

        RectTransform toastRect = RuntimeUI.Rect(rootRect, "Toast");
        RuntimeUI.Place(toastRect, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, 52f), new Vector2(900f, 72f));
        RuntimeUI.AddLavaPanel(toastRect, new Color(0.05f, 0.06f, 0.11f, 0.86f), false);
        toastRoot = toastRect.gameObject;

        RectTransform toastTextRect = RuntimeUI.Rect(toastRect, "Label");
        RuntimeUI.Stretch(toastTextRect, 16f, 6f, 16f, 6f);
        toastLabel = RuntimeUI.AddText(toastTextRect, string.Empty, 32f, TextAlignmentOptions.Center,
            new Color(0.95f, 0.96f, 1f, 1f));
        toastRoot.SetActive(false);
    }

    // --------------------------------------------------------------- input ---

    private static bool HeldKey(KeyCode key)
    {
        if (key == KeyCode.None) return false;
        try { if (Input.GetKey(key)) return true; }
        catch (System.InvalidOperationException) { }

#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
        {
            Key systemKey = ToSystemKey(key);
            if (systemKey != Key.None)
            {
                var control = keyboard[systemKey];
                if (control != null && control.isPressed) return true;
            }
        }
#endif
        return false;
    }

    private static bool PressedKey(KeyCode key)
    {
        if (key == KeyCode.None) return false;
        try { if (Input.GetKeyDown(key)) return true; }
        catch (System.InvalidOperationException) { }

#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
        {
            Key systemKey = ToSystemKey(key);
            if (systemKey != Key.None)
            {
                var control = keyboard[systemKey];
                if (control != null && control.wasPressedThisFrame) return true;
            }
        }
#endif
        return false;
    }

    private static bool MouseHeld(int button)
    {
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse != null)
        {
            if (button == 0) return mouse.leftButton.isPressed;
            if (button == 1) return mouse.rightButton.isPressed;
            if (button == 2) return mouse.middleButton.isPressed;
        }
#endif
        try { return Input.GetMouseButton(button); }
        catch (System.InvalidOperationException) { return false; }
    }

    private static Vector2 MouseDelta()
    {
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse != null) return mouse.delta.ReadValue();
#endif
        try { return new Vector2(Input.GetAxisRaw("Mouse X"), Input.GetAxisRaw("Mouse Y")) * 12f; }
        catch (System.InvalidOperationException) { return Vector2.zero; }
    }

    private static float ScrollDelta()
    {
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse != null) return mouse.scroll.ReadValue().y / 120f;
#endif
        try { return Input.mouseScrollDelta.y; }
        catch (System.InvalidOperationException) { return 0f; }
    }

#if ENABLE_INPUT_SYSTEM
    private static Key ToSystemKey(KeyCode key)
    {
        switch (key)
        {
            case KeyCode.Return: return Key.Enter;
            case KeyCode.KeypadEnter: return Key.NumpadEnter;
            case KeyCode.LeftControl: return Key.LeftCtrl;
            case KeyCode.RightControl: return Key.RightCtrl;
            case KeyCode.LeftShift: return Key.LeftShift;
            case KeyCode.RightShift: return Key.RightShift;
            case KeyCode.LeftAlt: return Key.LeftAlt;
            case KeyCode.RightAlt: return Key.RightAlt;
        }

        if (System.Enum.TryParse(key.ToString(), out Key parsed)) return parsed;
        return Key.None;
    }
#endif
}
