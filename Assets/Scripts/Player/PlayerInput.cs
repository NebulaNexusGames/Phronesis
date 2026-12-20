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
    // LongIdle1End has finished. While the flag is set, every gameplay query for
    // that layout returns "not pressed" so a key that woke the character up can
    // not also jump, dash, attack or open a menu in the same frame.
    private static readonly bool[] longIdleBlocked = new bool[GameSettings.LayoutCount];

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

    /// <summary>Gameplay input is off while a menu owns the frame or this layout is idling.</summary>
    public static bool GameplayInputBlocked(ControlLayout layout) => InputBlockedFor(layout);

    private static bool InputBlockedFor(ControlLayout layout)
    {
        if (GameFlow.InputBlocked || StasisLocked || HealingLocked) return true;
        if (layout == ControlLayout.None) return true;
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
        if (layout == ControlLayout.None || GameFlow.InputBlocked) return false;

        for (int action = 0; action < GameSettings.ActionCount; action++)
        {
            KeyCode key = GameSettings.GetKey(layout, (PlayerAction)action);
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

        if (!legacyInputBroken)
        {
            try { if (Input.GetKey(key)) return true; }
            catch (System.InvalidOperationException) { legacyInputBroken = true; }
        }
#if ENABLE_INPUT_SYSTEM
        if (key == KeyCode.Mouse0)
        {
            var mouse0 = Mouse.current;
            if (mouse0 != null && mouse0.leftButton.isPressed) return true;
        }
        else if (key == KeyCode.Mouse1)
        {
            var mouse1 = Mouse.current;
            if (mouse1 != null && mouse1.rightButton.isPressed) return true;
        }
        else
        {
            var kb = Keyboard.current;
            if (kb != null)
            {
                Key sys = ToSystemKey(key);
                if (sys != Key.None)
                {
                    var control = kb[sys];
                    if (control != null && control.isPressed) return true;
                }
            }
        }
#endif
        return false;
    }

    private static bool PressedKey(KeyCode key)
    {
        if (key == KeyCode.None) return false;

        if (!legacyInputBroken)
        {
            try { if (Input.GetKeyDown(key)) return true; }
            catch (System.InvalidOperationException) { legacyInputBroken = true; }
        }
#if ENABLE_INPUT_SYSTEM
        if (key == KeyCode.Mouse0)
        {
            var mouse0 = Mouse.current;
            if (mouse0 != null && mouse0.leftButton.wasPressedThisFrame) return true;
        }
        else if (key == KeyCode.Mouse1)
        {
            var mouse1 = Mouse.current;
            if (mouse1 != null && mouse1.rightButton.wasPressedThisFrame) return true;
        }
        else
        {
            var kb = Keyboard.current;
            if (kb != null)
            {
                Key sys = ToSystemKey(key);
                if (sys != Key.None)
                {
                    var control = kb[sys];
                    if (control != null && control.wasPressedThisFrame) return true;
                }
            }
        }
#endif
        return false;
    }

    /// <summary>
    /// Any keyboard key or mouse button pressed this frame. Used by screens that
    /// are not gameplay (the Alpha ending), which must react even while
    /// GameFlow.InputBlocked is set.
    /// </summary>
    public static bool AnyKeyPressedThisFrame()
    {
        if (!legacyInputBroken)
        {
            try { if (Input.anyKeyDown) return true; }
            catch (System.InvalidOperationException) { legacyInputBroken = true; }
        }
#if ENABLE_INPUT_SYSTEM
        var kb = Keyboard.current;
        if (kb != null && kb.anyKey.wasPressedThisFrame) return true;

        var mouse = Mouse.current;
        if (mouse != null && (mouse.leftButton.wasPressedThisFrame ||
                              mouse.rightButton.wasPressedThisFrame ||
                              mouse.middleButton.wasPressedThisFrame)) return true;
#endif
        return false;
    }

    private static bool ReleasedKey(KeyCode key)
    {
        if (key == KeyCode.None) return false;

        if (!legacyInputBroken)
        {
            try { if (Input.GetKeyUp(key)) return true; }
            catch (System.InvalidOperationException) { legacyInputBroken = true; }
        }
#if ENABLE_INPUT_SYSTEM
        if (key == KeyCode.Mouse0)
        {
            var mouse0 = Mouse.current;
            if (mouse0 != null && mouse0.leftButton.wasReleasedThisFrame) return true;
        }
        else if (key == KeyCode.Mouse1)
        {
            var mouse1 = Mouse.current;
            if (mouse1 != null && mouse1.rightButton.wasReleasedThisFrame) return true;
        }
        else
        {
            var kb = Keyboard.current;
            if (kb != null)
            {
                Key sys = ToSystemKey(key);
                if (sys != Key.None)
                {
                    var control = kb[sys];
                    if (control != null && control.wasReleasedThisFrame) return true;
                }
            }
        }
#endif
        return false;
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
        }

        // Most KeyCode names line up with the Input System Key enum.
        if (System.Enum.TryParse(key.ToString(), out Key parsed)) return parsed;
        return Key.None;
    }
#endif

    private static KeyCode KeyFor(ControlLayout layout, PlayerAction action)
    {
        return GameSettings.GetKey(layout, action);
    }

    // -------------------------------------------------------------- queries ---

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
        if (GameFlow.InputBlocked || layout == ControlLayout.None) return false;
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
        if (InputBlockedFor(ControlLayout.Player1Standard)) return false;
        return PressedKey(KeyFor(ControlLayout.Player1Standard, PlayerAction.Shield));
    }

    public static bool ShieldHeld()
    {
        if (InputBlockedFor(ControlLayout.Player1Standard)) return false;
        return HeldKey(KeyFor(ControlLayout.Player1Standard, PlayerAction.Shield));
    }

    public static bool ShieldReleased()
    {
        if (InputBlockedFor(ControlLayout.Player1Standard)) return false;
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
#if ENABLE_INPUT_SYSTEM
        var mouse = Mouse.current;
        if (mouse != null) return mouse.position.ReadValue();
#endif
        if (!legacyInputBroken)
        {
            try { return Input.mousePosition; }
            catch (System.InvalidOperationException) { legacyInputBroken = true; }
        }
        return new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
    }
}
