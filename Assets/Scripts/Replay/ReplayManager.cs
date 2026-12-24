using System;
using UnityEngine;

/// <summary>
/// Compatibility hooks for gameplay code that was instrumented for the former
/// project-specific F5 replay. ACE Replay now captures and plays clips; the
/// archive uses ACE tracks with a project-owned menu browser and camera controls.
/// </summary>
public static class ReplayManager
{
    /// <summary>True while the ACE viewer is controlling the scene.</summary>
    public static bool IsPlaying => ACEReplayIntegration.IsPlaying;

    /// <summary>True while the user-requested ACE clip is being recorded.</summary>
    public static bool IsRecording => ACEReplayIntegration.IsRecording;

    /// <summary>ACE does not simulate saved command-stream replays.</summary>
    public static bool IsCommandPlayback => false;

    public static bool CommandAnyKeyPressed => false;

    // These no-op event hooks are retained so gameplay systems do not need to
    // carry the removed save/browser implementation or change their behavior.
    public static void RecordEvent(string eventName, string detail = "") { }

    /// <summary>Forwards a transient visual FX spawn to the active ACE archive capture.</summary>
    public static void RecordFxEvent(string spriteName, Vector3 position, Color color,
        float startScale, float endScale, float duration, float spin, float angle,
        int sortingOrder)
    {
        ACEReplayIntegration.RecordFxEvent(spriteName, position, color, startScale,
            endScale, duration, spin, angle, sortingOrder);
    }

    /// <summary>Forwards a one-shot SFX to the active ACE archive capture.</summary>
    public static void RecordAudioEvent(string clipName, Vector3 position, float volume,
        float pitch, float spatialBlend, float maxDistance)
    {
        ACEReplayIntegration.RecordAudioEvent(clipName, position, volume, pitch,
            spatialBlend, maxDistance);
    }

    public static void RecordActorAction(Component actor, string action,
        string detail = "", float value = 0f) { }

    public static void RecordActorActionAtTarget(Component actor, string action,
        string detail, Vector3 targetPosition, float value = 0f) { }

    /// <summary>Forwards dynamically spawned gameplay actors to ACE's buffer.</summary>
    public static void RegisterCommandReplayActor(Transform actor)
    {
        ACEReplayIntegration.RegisterActor(actor);
    }

    public static bool TryGetReplayKeyHeld(KeyCode key, out bool held)
    {
        held = false;
        return false;
    }

    public static bool TryGetReplayKeyPressed(KeyCode key, out bool pressed)
    {
        pressed = false;
        return false;
    }

    public static bool TryGetReplayKeyReleased(KeyCode key, out bool released)
    {
        released = false;
        return false;
    }

    public static bool TryGetReplayMousePosition(out Vector2 position)
    {
        position = Vector2.zero;
        return false;
    }

    public static bool TryGetReplayBinding(ControlLayout layout, PlayerAction action,
        out KeyCode key)
    {
        key = KeyCode.None;
        return false;
    }

    public static void RecordKeyHeld(KeyCode key, bool held) { }
    public static void RecordKeyPressed(KeyCode key) { }
    public static void RecordKeyReleased(KeyCode key) { }
    public static void RecordAnyKeyPressed() { }
    public static void RecordMousePosition(Vector2 position) { }
}

/// <summary>
/// Legacy action payload kept for gameplay methods that still expose
/// ApplyReplayAction. ACE records visual state and does not dispatch these events.
/// </summary>
[Serializable]
public sealed class ReplayEvent
{
    public float time;
    public string scene = "";
    public string name = "";
    public string detail = "";
    public string actorId = "";
    public string action = "";
    public Vector3 position;
    public Vector3 targetPosition;
    public bool hasTargetPosition;
    public float value;
}
