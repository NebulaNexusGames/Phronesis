/// <summary>
/// Global gameplay gating. While the pause menu, photo mode, or a scene
/// transition is active, gameplay input is ignored so UI and loading never
/// leak actions into the world.
/// </summary>
public static class GameFlow
{
    private static bool inputBlocked;

    /// <summary>
    /// Gameplay-owned input lock. Scene transitions contribute their own lock
    /// so a sceneLoaded handler cannot release input while the new scene is
    /// still streaming or revealing. Assignments retain the caller's value;
    /// the transition lock is released automatically when SceneFade finishes.
    /// </summary>
    public static bool InputBlocked
    {
        get { return inputBlocked || SceneFade.IsTransitioning; }
        set { inputBlocked = value; }
    }

    /// <summary>The caller-owned lock without SceneFade's temporary transition lock.</summary>
    public static bool InputBlockedWithoutTransition => inputBlocked;

    public static bool Paused;
    /// <summary>True while the photo-mode UI owns the screen.</summary>
    public static bool PhotoMode;
    /// <summary>
    /// True while photo mode has paused simulation. This is separate from
    /// <see cref="PhotoMode"/> because P can resume the world while the free
    /// camera and its overlay remain active.
    /// </summary>
    public static bool PhotoModePaused;

    // With "Enter Play Mode Options" the domain is not reloaded, so these
    // statics would keep the previous session's pause state and block input.
    // SubsystemRegistration runs before the first scene loads on every play.
    [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        inputBlocked = false;
        Paused = false;
        PhotoMode = false;
        PhotoModePaused = false;
    }
}
