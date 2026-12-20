using TMPro;
using UnityEngine;

/// <summary>
/// Localizes the few user-facing labels that live directly in the scene instead
/// of being assigned by a script (death screen, shop Exit label).
/// </summary>
public static class SceneTextLocalization
{
    public static void Apply()
    {
        GameObject canvas = GameObject.Find("Canvas");
        if (canvas == null) return;

        ApplyPath(canvas.transform, "DeathScreen/Text (TMP)", "You Are Dead, not big surprise");
        ApplyPath(canvas.transform, "DeathScreen/Text (TMP) (1)", "Press R to restart");
        ApplyPath(canvas.transform, "Dialogue/Items/Text/Exit/ItemName", "Exit ");
    }

    private static void ApplyPath(Transform root, string path, string source)
    {
        Transform target = root.Find(path);
        if (target == null) return;
        TMP_Text text = target.GetComponent<TMP_Text>();
        if (text == null) return;

        // The authored death-screen labels use a Latin-only font; the Cyrillic
        // font (with a Latin fallback for digits) keeps both languages readable.
        TMP_FontAsset font = RuntimeUI.Font;
        if (font != null && text.font != font) text.font = font;

        text.text = Localization.T(source);
    }
}
