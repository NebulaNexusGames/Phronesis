using UnityEngine;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Controller for the launch intro screen: a bilingual alpha-test disclaimer.
///
/// The scene is build index 0, so it is the first thing the game shows. After a
/// short delay (so a key held during launch cannot skip it) any key, click or
/// the Continue button fades into the main menu.
/// </summary>
[DisallowMultipleComponent]
public sealed class AlphaIntro : MonoBehaviour
{
    [Tooltip("Continue button at the bottom of the screen.")]
    [SerializeField] private Button continueButton;

    [Tooltip("Seconds the intro ignores input after it appears.")]
    [SerializeField] private float inputDelay = 0.9f;

    private float readyAt;
    private bool leaving;

    private void Awake()
    {
        readyAt = Time.unscaledTime + inputDelay;
        if (continueButton != null) continueButton.onClick.AddListener(Continue);

        // Keep the authored layout, but fill its black backdrop with the same
        // dark lava field every other menu/loading screen uses.
        GameObject canvas = GameObject.Find("Canvas");
        if (canvas != null)
        {
            Transform background = canvas.transform.Find("Background");
            Image image = background != null ? background.GetComponent<Image>() : null;
            if (image != null)
            {
                LavaLampMaterial.TryApplyBackground(image);
                image.color = Color.white;
            }
        }
    }

    private void OnDestroy()
    {
        if (continueButton != null) continueButton.onClick.RemoveListener(Continue);
    }

    private void Update()
    {
        if (leaving || Time.unscaledTime < readyAt) return;
        if (ContinueRequested()) Continue();
    }

    private void Continue()
    {
        if (leaving) return;
        leaving = true;
        SceneFade.LoadScene("Menu");
    }

    private static bool ContinueRequested()
    {
#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.anyKey.wasPressedThisFrame) return true;

        Mouse mouse = Mouse.current;
        if (mouse != null && (mouse.leftButton.wasPressedThisFrame
            || mouse.rightButton.wasPressedThisFrame
            || mouse.middleButton.wasPressedThisFrame)) return true;
#endif

        // Legacy backend fallback; throws when only the Input System is enabled.
        try
        {
            if (Input.anyKeyDown) return true;
        }
        catch (System.InvalidOperationException)
        {
        }
        return false;
    }
}
