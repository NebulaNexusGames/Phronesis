using UnityEngine;
using UnityEngine.EventSystems;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>Project-owned free camera used by the ACE replay viewer.</summary>
[DisallowMultipleComponent]
public sealed class ACEReplayFreeCamera : MonoBehaviour
{
    [SerializeField, Min(0.1f)] private float moveSpeed = 9f;
    [SerializeField, Min(0.1f)] private float fastMoveSpeed = 28f;
    [SerializeField, Min(0.01f)] private float mouseSensitivity = 0.12f;
    [SerializeField, Min(0.1f)] private float scrollSensitivity = 2.5f;

    private Camera replayCamera;
    private float yaw;
    private float pitch;

    private void OnEnable()
    {
        replayCamera = GetComponent<Camera>();
        Vector3 angles = transform.eulerAngles;
        yaw = angles.y;
        pitch = NormalizeAngle(angles.x);
    }

    private void Update()
    {
        if (replayCamera == null) replayCamera = GetComponent<Camera>();
        if (replayCamera == null || !replayCamera.enabled) return;

        float deltaTime = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
        if (MouseHeld(1) && !PointerOverUi())
        {
            Vector2 delta = MouseDelta();
            yaw += delta.x * mouseSensitivity;
            pitch = Mathf.Clamp(pitch - delta.y * mouseSensitivity, -88f, 88f);
            transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
        }

        Vector3 movement = Vector3.zero;
        if (KeyHeld(KeyCode.W) || KeyHeld(KeyCode.UpArrow)) movement += transform.forward;
        if (KeyHeld(KeyCode.S) || KeyHeld(KeyCode.DownArrow)) movement -= transform.forward;
        if (KeyHeld(KeyCode.D) || KeyHeld(KeyCode.RightArrow)) movement += transform.right;
        if (KeyHeld(KeyCode.A) || KeyHeld(KeyCode.LeftArrow)) movement -= transform.right;
        if (KeyHeld(KeyCode.E)) movement += Vector3.up;
        if (KeyHeld(KeyCode.Q)) movement -= Vector3.up;

        if (movement.sqrMagnitude > 0.0001f)
        {
            float speed = KeyHeld(KeyCode.LeftShift) || KeyHeld(KeyCode.RightShift)
                ? fastMoveSpeed : moveSpeed;
            transform.position += movement.normalized * speed * deltaTime;
        }

        float scroll = MouseScroll();
        if (Mathf.Abs(scroll) > 0.001f)
        {
            if (replayCamera.orthographic)
            {
                replayCamera.orthographicSize = Mathf.Clamp(
                    replayCamera.orthographicSize - scroll * scrollSensitivity * 0.2f,
                    0.25f, 80f);
            }
            else
            {
                replayCamera.fieldOfView = Mathf.Clamp(
                    replayCamera.fieldOfView - scroll * scrollSensitivity,
                    10f, 100f);
            }
        }
    }

    private static bool KeyHeld(KeyCode key)
    {
#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
        {
            switch (key)
            {
                case KeyCode.W: if (keyboard.wKey.isPressed) return true; break;
                case KeyCode.A: if (keyboard.aKey.isPressed) return true; break;
                case KeyCode.S: if (keyboard.sKey.isPressed) return true; break;
                case KeyCode.D: if (keyboard.dKey.isPressed) return true; break;
                case KeyCode.Q: if (keyboard.qKey.isPressed) return true; break;
                case KeyCode.E: if (keyboard.eKey.isPressed) return true; break;
                case KeyCode.UpArrow: if (keyboard.upArrowKey.isPressed) return true; break;
                case KeyCode.DownArrow: if (keyboard.downArrowKey.isPressed) return true; break;
                case KeyCode.LeftArrow: if (keyboard.leftArrowKey.isPressed) return true; break;
                case KeyCode.RightArrow: if (keyboard.rightArrowKey.isPressed) return true; break;
                case KeyCode.LeftShift: if (keyboard.leftShiftKey.isPressed) return true; break;
                case KeyCode.RightShift: if (keyboard.rightShiftKey.isPressed) return true; break;
            }
        }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        try { return Input.GetKey(key); }
        catch (System.InvalidOperationException) { }
#endif
        return false;
    }

    private static bool MouseHeld(int button)
    {
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse != null && button == 1 && mouse.rightButton.isPressed) return true;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        try { return Input.GetMouseButton(button); }
        catch (System.InvalidOperationException) { }
#endif
        return false;
    }

    private static Vector2 MouseDelta()
    {
#if ENABLE_INPUT_SYSTEM
        if (Mouse.current != null) return Mouse.current.delta.ReadValue();
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        try { return new Vector2(Input.GetAxisRaw("Mouse X"), Input.GetAxisRaw("Mouse Y")) * 12f; }
        catch (System.InvalidOperationException) { }
#endif
        return Vector2.zero;
    }

    private static float MouseScroll()
    {
#if ENABLE_INPUT_SYSTEM
        if (Mouse.current != null) return Mouse.current.scroll.ReadValue().y * 0.01f;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        try { return Input.mouseScrollDelta.y; }
        catch (System.InvalidOperationException) { }
#endif
        return 0f;
    }

    private static bool PointerOverUi()
    {
        EventSystem events = EventSystem.current;
        return events != null && events.IsPointerOverGameObject();
    }

    private static float NormalizeAngle(float angle)
    {
        angle %= 360f;
        if (angle > 180f) angle -= 360f;
        return angle;
    }
}
