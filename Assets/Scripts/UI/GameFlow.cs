/// <summary>
/// Global gameplay gating. While the pause menu or photo mode is active,
/// gameplay input is ignored so menus never leak actions into the world.
/// </summary>
public static class GameFlow
{
    public static bool InputBlocked;
    public static bool Paused;
    public static bool PhotoMode;

    // With "Enter Play Mode Options" the domain is not reloaded, so these
    // statics would keep the previous session's pause state and block input.
    // SubsystemRegistration runs before the first scene loads on every play.
    [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        InputBlocked = false;
        Paused = false;
        PhotoMode = false;
    }
}
