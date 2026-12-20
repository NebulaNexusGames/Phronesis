/// <summary>
/// Global gate for the death walk (the white, empty "Great Core" scene). While
/// true the party walks slowly, cannot split, run, dash, crouch, attack, use the
/// shield or spend tactility. The scene controller turns it on for its lifetime.
/// </summary>
public static class DeathRunMode
{
    public static bool Active;

    /// <summary>Slow, deliberate walking speed for the death scene.</summary>
    public static float WalkSpeed = 6f;

    [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Active = false;
    }
}
