using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

public enum ControlLayout
{
    None = -1,
    Player1Standard = 0,
    Player2Arrows = 1
}

/// <summary>
/// Keyboard and mouse input for both character slots.
///
/// Layout 0 is Player 1 (Blu/Love), layout 1 is Player 2 (Rose). Only the
/// keyboard and the mouse are read: the game is a keyboard/mouse experience, so
/// this class deliberately ignores every other device.
/// </summary>
public static class PlayerInput
{
    private static bool legacyInputBroken;

    // A character that is playing the long-idle sequence owns its layout until
    // LongIdle1End has finished. While the flag is set, gameplay queries for
    // that layout return "not pressed" so a key that woke the character up can
    // not also jump, dash, attack or open a menu in the same frame. Shield is
    // the explicit interrupt exception and is handled by PlayerShield.
    private static readonly bool[] longIdleBlocked = new bool[GameSettings.LayoutCount];
    private static readonly KeyCode[] additionalReplayKeys =
    {
        KeyCode.Tab, KeyCode.Q,
        KeyCode.Alpha1, KeyCode.Alpha2, KeyCode.Alpha3,
        KeyCode.Keypad1, KeyCode.Keypad2, KeyCode.Keypad3,
        KeyCode.Space, KeyCode.Return, KeyCode.KeypadEnter, KeyCode.E,
        KeyCode.W, KeyCode.A, KeyCode.S, KeyCode.D,
        KeyCode.UpArrow, KeyCode.LeftArrow, KeyCode.DownArrow, KeyCode.RightArrow,
        KeyCode.LeftShift, KeyCode.RightShift,
        KeyCode.Mouse0, KeyCode.Mouse1, KeyCode.Mouse2
    };

    // Owned by the spawn stasis sequence. It blocks every gameplay action while
    // the player is trapped in the crystal without touching GameFlow.InputBlocked,
    // which menus keep using for their own pause/photo state.
    public static bool StasisLocked;

    // Owned by PlayerHealth while the tactility heal runs: the character must
    // stand still and lose every action until the heal finishes.
    public static bool HealingLocked;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        ClearLongIdleInputBlocks();
        legacyInputBroken = false;
        StasisLocked = false;
        HealingLocked = false;
    }

    public static void SetLongIdleInputBlocked(ControlLayout layout, bool blocked)
    {
        if (layout == ControlLayout.None) return;
        int index = (int)layout;
        if (index < 0 || index >= longIdleBlocked.Length) return;
        longIdleBlocked[index] = blocked;
    }

    public static void ClearLongIdleInputBlocks()
    {
        for (int i = 0; i < longIdleBlocked.Length; i++) longIdleBlocked[i] = false;
    }

    /// <summary>
    /// Polls every configured gameplay key even while another system has blocked
    /// gameplay queries. This preserves held-state releases across cutscenes,
    /// dialogue, stasis and other locks during a command replay.
    /// </summary>
    public static void CaptureReplayInputState()
    {
        if (!ReplayManager.IsRecording) return;
        for (int layout = 0; layout < GameSettings.LayoutCount; layout++)
            for (int action = 0; action < GameSettings.ActionCount; action++)
                CaptureKey(GameSettings.GetKey((ControlLayout)layout, (PlayerAction)action));
        for (int i = 0; i < additionalReplayKeys.Length; i++)
            CaptureKey(additionalReplayKeys[i]);
    }

    private static void CaptureKey(KeyCode key)
    {
        if (key == KeyCode.None) return;
        PressedKey(key);
        ReleasedKey(key);
        HeldKey(key);
    }

    /// <summary>Gameplay input is off while a menu owns the frame or this layout is idling.</summary>
    public static bool GameplayInputBlocked(ControlLayout layout) => InputBlockedFor(layout);

    private static bool InputBlockedFor(ControlLayout layout, bool ignoreLongIdleBlock = false,
        bool ignoreShieldBlock = false)
    {
        // The command stream replaces hardware input, but must still respect
        // gameplay-owned cutscene/modal locks (including the pause state).
        if (GameFlow.InputBlocked || GameFlow.Paused || GameFlow.PhotoMode ||
            StasisLocked || HealingLocked) return true;
        if (layout == ControlLayout.None) return true;
        // Love's shield owns the whole Player 1 control layout while it is held
        // or parrying. Shield queries opt out below so RMB can still be released.
        if (!ignoreShieldBlock && layout == ControlLayout.Player1Standard &&
            (PlayerShield.IsShieldHeld || PlayerShield.IsParrying)) return true;
        if (ignoreLongIdleBlock) return false;
        int index = (int)layout;
        return index >= 0 && index < longIdleBlocked.Length && longIdleBlocked[index];
    }

    /// <summary>
    /// True while any gameplay control of this layout is held or was pressed this
    /// frame. Deliberately ignores the long-idle gate: this is what wakes the
    /// character up and cancels the long-idle countdown.
    /// </summary>
    public static bool AnyControlActive(ControlLayout layout)
    {
        if (layout == ControlLayout.None || GameFlow.InputBlocked ||
            GameFlow.Paused || GameFlow.PhotoMode) return false;

        for (int action = 0; action < GameSettings.ActionCount; action++)
        {
            KeyCode key = KeyFor(layout, (PlayerAction)action);
            if (key == KeyCode.None) continue;
            if (HeldKey(key) || PressedKey(key)) return true;
        }

        if (layout == ControlLayout.Player1Standard)
        {
            if (HeldKey(KeyCode.Tab) || PressedKey(KeyCode.Tab)) return true;
            if (HeldKey(KeyCode.Q) || PressedKey(KeyCode.Q)) return true;
            if (HeldKey(KeyCode.Alpha1) || PressedKey(KeyCode.Alpha1)) return true;
            if (HeldKey(KeyCode.Alpha2) || PressedKey(KeyCode.Alpha2)) return true;
            if (HeldKey(KeyCode.Keypad1) || PressedKey(KeyCode.Keypad1)) return true;
            if (HeldKey(KeyCode.Keypad2) || PressedKey(KeyCode.Keypad2)) return true;
        }

        return false;
    }

    // ------------------------------------------------------------- keyboard ---

    private static bool HeldKey(KeyCode key)
    {
        if (key == KeyCode.None) return false;
        if (ReplayManager.TryGetReplayKeyHeld(key, out bool replayHeld)) return replayHeld;
        // Legacy replays are a sampled photo-mode playback, not a live-input
        // simulation. Do not let modal/raw queries mutate the scene underneath it.
        if (ReplayManager.IsPlaying) return false;

        bool held = false;
        if (!legacyInputBroken)
        {
            try { held = Input.GetKey(key); }
            catch (System.InvalidOperationException) { legacyInputBroken = true; }
        }
#if ENABLE_INPUT_SYSTEM
        if (!held && key == KeyCode.Mouse0)
        {
            var mouse0 = Mouse.current;
            held = mouse0 != null && mouse0.leftButton.isPressed;
        }
        else if (!held && key == KeyCode.Mouse1)
        {
            var mouse1 = Mouse.current;
            held = mouse1 != null && mouse1.rightButton.isPressed;
        }
        else if (!held && key == KeyCode.Mouse2)
        {
            var mouse2 = Mouse.current;
            held = mouse2 != null && mouse2.middleButton.isPressed;
        }
        else if (!held)
        {
            var kb = Keyboard.current;
            if (kb != null)
            {
                Key sys = ToSystemKey(key);
                if (sys != Key.None)
                {
                    var control = kb[sys];
                    held = control != null && control.isPressed;
                }
            }
        }
#endif
        ReplayManager.RecordKeyHeld(key, held);
        return held;
    }

    private static bool PressedKey(KeyCode key)
    {
        if (key == KeyCode.None) return false;
        if (ReplayManager.TryGetReplayKeyPressed(key, out bool replayPressed)) return replayPressed;
        if (ReplayManager.IsPlaying) return false;

        bool pressed = false;
        if (!legacyInputBroken)
        {
            try { pressed = Input.GetKeyDown(key); }
            catch (System.InvalidOperationException) { legacyInputBroken = true; }
        }
#if ENABLE_INPUT_SYSTEM
        if (!pressed && key == KeyCode.Mouse0)
        {
            var mouse0 = Mouse.current;
            pressed = mouse0 != null && mouse0.leftButton.wasPressedThisFrame;
        }
        else if (!pressed && key == KeyCode.Mouse1)
        {
            var mouse1 = Mouse.current;
            pressed = mouse1 != null && mouse1.rightButton.wasPressedThisFrame;
        }
        else if (!pressed && key == KeyCode.Mouse2)
        {
            var mouse2 = Mouse.current;
            pressed = mouse2 != null && mouse2.middleButton.wasPressedThisFrame;
        }
        else if (!pressed)
        {
            var kb = Keyboard.current;
            if (kb != null)
            {
                Key sys = ToSystemKey(key);
                if (sys != Key.None)
                {
                    var control = kb[sys];
                    pressed = control != null && control.wasPressedThisFrame;
                }
            }
        }
#endif
        if (pressed) ReplayManager.RecordKeyPressed(key);
        return pressed;
    }

    /// <summary>
    /// Any keyboard key or mouse button pressed this frame. Used by screens that
    /// are not gameplay (the Alpha ending), which must react even while
    /// GameFlow.InputBlocked is set.
    /// </summary>
    public static bool AnyKeyPressedThisFrame()
    {
        if (ReplayManager.IsCommandPlayback) return ReplayManager.CommandAnyKeyPressed;
        if (ReplayManager.IsPlaying) return false;

        bool pressed = false;
        if (!legacyInputBroken)
        {
            try { pressed = Input.anyKeyDown; }
            catch (System.InvalidOperationException) { legacyInputBroken = true; }
        }
#if ENABLE_INPUT_SYSTEM
        if (!pressed)
        {
            var kb = Keyboard.current;
            pressed = kb != null && kb.anyKey.wasPressedThisFrame;
        }
        if (!pressed)
        {
            var mouse = Mouse.current;
            pressed = mouse != null && (mouse.leftButton.wasPressedThisFrame ||
                                        mouse.rightButton.wasPressedThisFrame ||
                                        mouse.middleButton.wasPressedThisFrame);
        }
#endif
        if (pressed) ReplayManager.RecordAnyKeyPressed();
        return pressed;
    }

    private static bool ReleasedKey(KeyCode key)
    {
        if (key == KeyCode.None) return false;
        if (ReplayManager.TryGetReplayKeyReleased(key, out bool replayReleased)) return replayReleased;
        if (ReplayManager.IsPlaying) return false;

        bool released = false;
        if (!legacyInputBroken)
        {
            try { released = Input.GetKeyUp(key); }
            catch (System.InvalidOperationException) { legacyInputBroken = true; }
        }
#if ENABLE_INPUT_SYSTEM
        if (!released && key == KeyCode.Mouse0)
        {
            var mouse0 = Mouse.current;
            released = mouse0 != null && mouse0.leftButton.wasReleasedThisFrame;
        }
        else if (!released && key == KeyCode.Mouse1)
        {
            var mouse1 = Mouse.current;
            released = mouse1 != null && mouse1.rightButton.wasReleasedThisFrame;
        }
        else if (!released && key == KeyCode.Mouse2)
        {
            var mouse2 = Mouse.current;
            released = mouse2 != null && mouse2.middleButton.wasReleasedThisFrame;
        }
        else if (!released)
        {
            var kb = Keyboard.current;
            if (kb != null)
            {
                Key sys = ToSystemKey(key);
                if (sys != Key.None)
                {
                    var control = kb[sys];
                    released = control != null && control.wasReleasedThisFrame;
                }
            }
        }
#endif
        if (released) ReplayManager.RecordKeyReleased(key);
        return released;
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
            case KeyCode.Alpha0: return Key.Digit0;
            case KeyCode.Alpha1: return Key.Digit1;
            case KeyCode.Alpha2: return Key.Digit2;
            case KeyCode.Alpha3: return Key.Digit3;
            case KeyCode.Alpha4: return Key.Digit4;
            case KeyCode.Alpha5: return Key.Digit5;
            case KeyCode.Alpha6: return Key.Digit6;
            case KeyCode.Alpha7: return Key.Digit7;
            case KeyCode.Alpha8: return Key.Digit8;
            case KeyCode.Alpha9: return Key.Digit9;
            case KeyCode.Keypad0: return Key.Numpad0;
            case KeyCode.Keypad1: return Key.Numpad1;
            case KeyCode.Keypad2: return Key.Numpad2;
            case KeyCode.Keypad3: return Key.Numpad3;
            case KeyCode.Keypad4: return Key.Numpad4;
            case KeyCode.Keypad5: return Key.Numpad5;
            case KeyCode.Keypad6: return Key.Numpad6;
            case KeyCode.Keypad7: return Key.Numpad7;
            case KeyCode.Keypad8: return Key.Numpad8;
            case KeyCode.Keypad9: return Key.Numpad9;
        }

        // Most remaining KeyCode names line up with the Input System Key enum.
        if (System.Enum.TryParse(key.ToString(), out Key parsed)) return parsed;
        return Key.None;
    }
#endif

    private static KeyCode KeyFor(ControlLayout layout, PlayerAction action)
    {
        if (ReplayManager.TryGetReplayBinding(layout, action, out KeyCode replayKey))
            return replayKey;
        return GameSettings.GetKey(layout, action);
    }

    // -------------------------------------------------------------- queries ---

    /// <summary>
    /// Reads a raw key edge without gameplay gating. Use for dialogue and other
    /// in-world modal UI; the same input is recorded and replayed as a command.
    /// Mouse buttons are represented by KeyCode.Mouse0/Mouse1/Mouse2.
    /// </summary>
    public static bool KeyPressedRaw(KeyCode key) => PressedKey(key);

    /// <summary>Raw held state paired with <see cref="KeyPressedRaw"/>.</summary>
    public static bool KeyHeldRaw(KeyCode key) => HeldKey(key);

    /// <summary>Raw release edge paired with <see cref="KeyPressedRaw"/>.</summary>
    public static bool KeyReleasedRaw(KeyCode key) => ReleasedKey(key);

    public static float Horizontal(ControlLayout layout)
    {
        if (InputBlockedFor(layout)) return 0f;
        bool right = HeldKey(KeyFor(layout, PlayerAction.Right));
        bool left = HeldKey(KeyFor(layout, PlayerAction.Left));
        return (right ? 1f : 0f) - (left ? 1f : 0f);
    }

    public static bool JumpPressed(ControlLayout layout)
    {
        if (InputBlockedFor(layout)) return false;
        return PressedKey(KeyFor(layout, PlayerAction.Jump));
    }

    public static bool JumpHeld(ControlLayout layout)
    {
        if (InputBlockedFor(layout)) return false;
        return HeldKey(KeyFor(layout, PlayerAction.Jump));
    }

    public static bool CrouchHeld(ControlLayout layout)
    {
        if (InputBlockedFor(layout)) return false;
        return HeldKey(KeyFor(layout, PlayerAction.Crouch));
    }

    public static bool RunHeld(ControlLayout layout)
    {
        if (InputBlockedFor(layout)) return false;
        return HeldKey(KeyFor(layout, PlayerAction.Run));
    }

    public static bool DashPressed(ControlLayout layout)
    {
        if (InputBlockedFor(layout)) return false;
        return PressedKey(KeyFor(layout, PlayerAction.Dash));
    }

    public static bool InteractHeld(ControlLayout layout)
    {
        if (InputBlockedFor(layout)) return false;
        if (PlayerHealth.Instance != null && PlayerHealth.Instance.HasDeadPartner) return false;
        return HeldKey(KeyFor(layout, PlayerAction.Interact));
    }

    public static bool InteractPressed(ControlLayout layout)
    {
        if (InputBlockedFor(layout)) return false;
        if (PlayerHealth.Instance != null && PlayerHealth.Instance.HasDeadPartner) return false;
        return PressedKey(KeyFor(layout, PlayerAction.Interact));
    }

    /// <summary>Raw interaction hold reserved for reviving the fallen partner.</summary>
    public static bool InteractHeldForRevive(ControlLayout layout)
    {
        if (InputBlockedFor(layout)) return false;
        return HeldKey(KeyFor(layout, PlayerAction.Interact));
    }

    public static bool HealPressed()
    {
        if (InputBlockedFor(ControlLayout.Player1Standard)) return false;
        return PressedKey(KeyFor(ControlLayout.Player1Standard, PlayerAction.Heal));
    }

    public static bool MergePressed()
    {
        if (InputBlockedFor(ControlLayout.Player1Standard)) return false;
        return PressedKey(KeyFor(ControlLayout.Player1Standard, PlayerAction.Merge));
    }

    /// <summary>
    /// First movement key pressed this frame, used for the frog tongue mash escape.
    /// </summary>
    public static bool WasdPressed(out KeyCode key)
    {
        key = KeyCode.None;
        if (InputBlockedFor(ControlLayout.Player1Standard)) return false;

        KeyCode[] movement =
        {
            KeyFor(ControlLayout.Player1Standard, PlayerAction.Jump),
            KeyFor(ControlLayout.Player1Standard, PlayerAction.Left),
            KeyFor(ControlLayout.Player1Standard, PlayerAction.Crouch),
            KeyFor(ControlLayout.Player1Standard, PlayerAction.Right)
        };

        for (int i = 0; i < movement.Length; i++)
        {
            if (movement[i] != KeyCode.None && PressedKey(movement[i]))
            {
                key = movement[i];
                return true;
            }
        }

        return false;
    }

    /// <summary>Movement mash input for the selected character layout.</summary>
    public static bool MovementPressed(ControlLayout layout, out KeyCode key)
    {
        key = KeyCode.None;
        if (InputBlockedFor(layout)) return false;
        KeyCode[] movement =
        {
            KeyFor(layout, PlayerAction.Jump), KeyFor(layout, PlayerAction.Left),
            KeyFor(layout, PlayerAction.Crouch), KeyFor(layout, PlayerAction.Right)
        };
        for (int i = 0; i < movement.Length; i++)
            if (movement[i] != KeyCode.None && PressedKey(movement[i]))
            { key = movement[i]; return true; }
        return false;
    }

    /// <summary>
    /// Movement key press (jump / left / crouch / right) that ignores the stasis
    /// gate. The spawn sequence uses the same rebindable keys to crack the
    /// crystal, while every gameplay action stays blocked.
    /// </summary>
    public static bool MovementPressedRaw(out KeyCode key)
    {
        key = KeyCode.None;

        KeyCode[] movement =
        {
            KeyFor(ControlLayout.Player1Standard, PlayerAction.Jump),
            KeyFor(ControlLayout.Player1Standard, PlayerAction.Left),
            KeyFor(ControlLayout.Player1Standard, PlayerAction.Crouch),
            KeyFor(ControlLayout.Player1Standard, PlayerAction.Right)
        };

        for (int i = 0; i < movement.Length; i++)
        {
            if (movement[i] != KeyCode.None && PressedKey(movement[i]))
            {
                key = movement[i];
                return true;
            }
        }

        return false;
    }

    /// <summary>Escape mash input, independent of the captured character's control layout or gameplay lock.</summary>
    public static bool EscapeMovementPressed(out KeyCode key)
    {
        KeyCode[] accepted =
        {
            KeyCode.W, KeyCode.A, KeyCode.S, KeyCode.D,
            KeyCode.UpArrow, KeyCode.LeftArrow, KeyCode.DownArrow, KeyCode.RightArrow
        };
        for (int i = 0; i < accepted.Length; i++)
        {
            if (!PressedKey(accepted[i])) continue;
            key = accepted[i];
            return true;
        }
        key = KeyCode.None;
        return false;
    }

    /// <summary>Escape movement keys for the captured character's configured layout.</summary>
    public static bool EscapeMovementPressed(ControlLayout layout, out KeyCode key)
    {
        key = KeyCode.None;
        if (GameFlow.InputBlocked || GameFlow.Paused || GameFlow.PhotoMode ||
            layout == ControlLayout.None) return false;
        KeyCode[] movement =
        {
            KeyFor(layout, PlayerAction.Jump), KeyFor(layout, PlayerAction.Left),
            KeyFor(layout, PlayerAction.Crouch), KeyFor(layout, PlayerAction.Right)
        };
        for (int i = 0; i < movement.Length; i++)
        {
            if (movement[i] == KeyCode.None || !PressedKey(movement[i])) continue;
            key = movement[i];
            return true;
        }
        return false;
    }

    public static bool AttackPressed()
    {
        if (InputBlockedFor(ControlLayout.Player1Standard)) return false;
        return PressedKey(KeyFor(ControlLayout.Player1Standard, PlayerAction.Attack));
    }

    public static bool AttackHeld()
    {
        if (InputBlockedFor(ControlLayout.Player1Standard)) return false;
        return HeldKey(KeyFor(ControlLayout.Player1Standard, PlayerAction.Attack));
    }

    public static bool AttackReleased()
    {
        if (InputBlockedFor(ControlLayout.Player1Standard)) return false;
        return ReleasedKey(KeyFor(ControlLayout.Player1Standard, PlayerAction.Attack));
    }

    public static bool ShieldPressed()
    {
        // RMB is also the wake-up/interrupt action for LongIdle. Other gameplay
        // actions stay gated until LongIdleEnd, but shield must be able to cancel
        // that sequence instead of being swallowed by its input gate.
        if (InputBlockedFor(ControlLayout.Player1Standard, ignoreLongIdleBlock: true,
            ignoreShieldBlock: true)) return false;
        return PressedKey(KeyFor(ControlLayout.Player1Standard, PlayerAction.Shield));
    }

    public static bool ShieldHeld()
    {
        if (InputBlockedFor(ControlLayout.Player1Standard, ignoreLongIdleBlock: true,
            ignoreShieldBlock: true)) return false;
        return HeldKey(KeyFor(ControlLayout.Player1Standard, PlayerAction.Shield));
    }

    public static bool ShieldReleased()
    {
        if (InputBlockedFor(ControlLayout.Player1Standard, ignoreLongIdleBlock: true,
            ignoreShieldBlock: true)) return false;
        return ReleasedKey(KeyFor(ControlLayout.Player1Standard, PlayerAction.Shield));
    }

    public static bool InventoryTogglePressed()
    {
        if (InputBlockedFor(ControlLayout.Player1Standard)) return false;
        return PressedKey(KeyCode.Tab);
    }

    public static bool QuickSlotNextPressed()
    {
        if (InputBlockedFor(ControlLayout.Player1Standard)) return false;
        return PressedKey(KeyCode.Q);
    }

    public static int QuickSlotNumberPressed()
    {
        if (InputBlockedFor(ControlLayout.Player1Standard)) return -1;
        if (PressedKey(KeyCode.Alpha1) || PressedKey(KeyCode.Keypad1)) return 1;
        if (PressedKey(KeyCode.Alpha2) || PressedKey(KeyCode.Keypad2)) return 2;
        if (PressedKey(KeyCode.Alpha3) || PressedKey(KeyCode.Keypad3)) return 3;
        return -1;
    }

    public static Vector2 MouseScreenPosition()
    {
        if (ReplayManager.TryGetReplayMousePosition(out Vector2 replayPosition))
            return replayPosition;
        if (ReplayManager.IsPlaying)
            return new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);

        Vector2 position = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
#if ENABLE_INPUT_SYSTEM
        var mouse = Mouse.current;
        if (mouse != null) position = mouse.position.ReadValue();
        else
#endif
        if (!legacyInputBroken)
        {
            try { position = Input.mousePosition; }
            catch (System.InvalidOperationException) { legacyInputBroken = true; }
        }
        ReplayManager.RecordMousePosition(position);
        return position;
    }
}
