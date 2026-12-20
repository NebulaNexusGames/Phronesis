using UnityEngine;

/// <summary>
/// Applies the save loaded from the main menu to the freshly opened gameplay
/// scene: wallet, inventory and respawn position. Runs after the player and the
/// inventory have finished their own Awake/Start.
/// </summary>
[DefaultExecutionOrder(1000)]
public sealed class SaveGameLoader : MonoBehaviour
{
    private void Start()
    {
        // The death walk is not gameplay: applying the save there would teleport
        // the party back to a level respawn point and rebuild dead mobs.
        if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == DeathFlow.DeathScene) return;
        if (!SaveSystem.HasActiveSave) return;
        SaveSystem.ApplyToScene();
    }
}
