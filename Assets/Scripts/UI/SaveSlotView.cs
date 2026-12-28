using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// One row of the Saves window. Reads the slot state from <see cref="SaveSystem"/>
/// and drives the authored SaveIcon sets:
///  - Empty: slot can be created, icon grows on hover, no rotation,
///  - Launched: shows the last launch date, icon grows and spins on hover,
///  - Completed: shows the completed icon, spins on hover; clicking does not load the save,
///  - Broken: red "Corrupted Save File", no hover reaction, click asks to delete.
/// </summary>
public sealed class SaveSlotView : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler,
    IPointerDownHandler, IPointerUpHandler
{
    /// <summary>Seconds of holding the right button before the save is deleted.</summary>
    public const float DeleteHoldSeconds = 1.2f;

    /// <summary>Raised after a slot file is deleted, so the menu can refresh its backdrop.</summary>
    public static event System.Action SlotsChanged;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        // Domain reload is disabled in this project: a stale subscription from a
        // previous play session would point at a destroyed menu.
        SlotsChanged = null;
    }

    private static readonly Color DeleteFillColor = new Color(0.9f, 0.12f, 0.16f, 0.92f);
    private static readonly Color CompletedColor = new Color(0.72f, 1f, 0.78f, 1f);

    // The authored empty icon is almost the same gray as the window behind it,
    // so an empty slot looked transparent. Keep the "no save yet" look but make
    // it clearly readable.
    private const float EmptyIconGray = 0.44f;

    private Button button;
    private TMP_Text nameLabel;
    private TMP_Text lastLoadLabel;
    private RectTransform icon;
    private GameObject launchedIcon;
    private GameObject emptyIcon;
    private GameObject brokenIcon;
    private GameObject completedIcon;

    private RectTransform row;
    private RectTransform deleteFillRect;
    private GameObject deleteFill;

    private Vector3 iconBaseScale = Vector3.one;
    private Color lastLoadBaseColor = Color.white;
    private float hoverAmount;
    private float spinAngle;
    private bool hovered;

    private bool holding;
    private float holdProgress;

    public int Slot { get; private set; }
    public SaveSlotStatus Status { get; private set; }

    public void Configure(int slot, Button target, TMP_Text name, TMP_Text lastLoadText,
        RectTransform iconRoot, GameObject launched, GameObject empty, GameObject broken,
        GameObject completed)
    {
        Slot = slot;
        button = target;
        nameLabel = name;
        lastLoadLabel = lastLoadText;
        icon = iconRoot;
        launchedIcon = launched;
        emptyIcon = empty;
        brokenIcon = broken;
        completedIcon = completed;
        row = transform as RectTransform;
        EnsureDeleteFill();

        if (icon != null) iconBaseScale = icon.localScale;
        if (lastLoadLabel != null) lastLoadBaseColor = lastLoadLabel.color;

        if (button != null)
        {
            ColorBlock colors = button.colors;
            // Hover must not tint the row: the icon is the only hover feedback.
            colors.highlightedColor = Color.white;
            colors.selectedColor = Color.white;
            colors.pressedColor = new Color(0.86f, 0.86f, 0.9f, 1f);
            button.colors = colors;
        }
    }

    /// <summary>Refreshes icon/text from the slot file. Names stay authored.</summary>
    public SaveSlotInfo Refresh()
    {
        CancelHold();
        SaveSlotInfo info = SaveSystem.Inspect(Slot);
        Status = info.Status;

        if (launchedIcon != null) launchedIcon.SetActive(Status == SaveSlotStatus.Launched);
        if (emptyIcon != null) emptyIcon.SetActive(Status == SaveSlotStatus.Empty);
        if (brokenIcon != null) brokenIcon.SetActive(Status == SaveSlotStatus.Broken);
        if (completedIcon != null) completedIcon.SetActive(Status == SaveSlotStatus.Completed);
        if (Status == SaveSlotStatus.Empty) ApplyEmptyIconTint();

        if (nameLabel != null) nameLabel.color = lastLoadBaseColor;

        if (lastLoadLabel != null)
        {
            switch (Status)
            {
                case SaveSlotStatus.Launched:
                    lastLoadLabel.color = lastLoadBaseColor;
                    lastLoadLabel.text = FormatLaunchTime(info.Data);
                    break;
                case SaveSlotStatus.Completed:
                    lastLoadLabel.color = CompletedColor;
                    lastLoadLabel.text = Localization.T("Прохождение завершено");
                    break;
                case SaveSlotStatus.Broken:
                    lastLoadLabel.color = new Color(1f, 0.22f, 0.22f, 1f);
                    lastLoadLabel.text = "Corrupted Save File";
                    break;
                default:
                    lastLoadLabel.color = lastLoadBaseColor;
                    lastLoadLabel.richText = true;
                    lastLoadLabel.text = string.Empty;
                    break;
            }
        }

        return info;
    }

    private void ApplyEmptyIconTint()
    {
        if (emptyIcon == null) return;

        Image[] images = emptyIcon.GetComponentsInChildren<Image>(true);
        for (int i = 0; i < images.Length; i++)
        {
            Color color = images[i].color;
            color.r = EmptyIconGray;
            color.g = EmptyIconGray;
            color.b = EmptyIconGray;
            color.a = 1f;
            images[i].color = color;
        }
    }

    private static string FormatLaunchTime(SaveData data)
    {
        if (data == null || string.IsNullOrEmpty(data.LastLoadedIso)) return string.Empty;
        if (!System.DateTime.TryParse(data.LastLoadedIso, null,
                System.Globalization.DateTimeStyles.RoundtripKind, out System.DateTime time))
            return string.Empty;
        return time.ToLocalTime().ToString("dd.MM.yyyy  HH:mm");
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        // Corrupted rows do not react to the cursor at all.
        if (Status == SaveSlotStatus.Broken) return;
        hovered = true;
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        hovered = false;
        // Leaving the row aborts a deletion that is still filling.
        if (holding) CancelHold();
    }

    // ---------------------------------------------------------- right-click delete

    public void OnPointerDown(PointerEventData eventData)
    {
        if (eventData.button != PointerEventData.InputButton.Right) return;
        if (Status == SaveSlotStatus.Empty) return;

        EnsureDeleteFill();
        holding = true;
        holdProgress = 0f;
        if (deleteFill != null)
        {
            deleteFill.transform.SetAsFirstSibling();
            deleteFill.SetActive(true);
        }
        ApplyFillWidth(0f);
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        if (eventData.button != PointerEventData.InputButton.Right) return;
        if (holding) CancelHold();
    }

    private void EnsureDeleteFill()
    {
        if (deleteFill != null || row == null) return;

        deleteFillRect = RuntimeUI.Rect(row, "DeleteFill");
        deleteFillRect.anchorMin = new Vector2(0f, 0f);
        deleteFillRect.anchorMax = new Vector2(0f, 1f);
        deleteFillRect.pivot = new Vector2(0f, 0.5f);
        deleteFillRect.anchoredPosition = Vector2.zero;
        deleteFillRect.sizeDelta = new Vector2(0f, 0f);

        Image image = deleteFillRect.gameObject.AddComponent<Image>();
        image.color = DeleteFillColor;
        image.raycastTarget = false;

        deleteFill = deleteFillRect.gameObject;
        deleteFill.transform.SetAsFirstSibling();
        deleteFill.SetActive(false);
    }

    private void ApplyFillWidth(float amount)
    {
        if (deleteFillRect == null || row == null) return;
        float width = row.rect.width * Mathf.Clamp01(amount);
        deleteFillRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
    }

    private void CancelHold()
    {
        holding = false;
        holdProgress = 0f;
        if (deleteFill != null) deleteFill.SetActive(false);
        ApplyFillWidth(0f);
    }

    private void CompleteHold()
    {
        holding = false;
        holdProgress = 0f;
        if (deleteFill != null) deleteFill.SetActive(false);

        // The project's existing UI click is the only confirmation sound.
        GameSfx.Play("UIClick", 0.8f);
        SaveSystem.Delete(Slot);
        Refresh();
        SlotsChanged?.Invoke();
    }

    private void Update()
    {
        if (holding)
        {
            holdProgress += Time.unscaledDeltaTime / DeleteHoldSeconds;
            ApplyFillWidth(holdProgress);
            if (holdProgress >= 1f)
            {
                CompleteHold();
                return;
            }
        }

        UpdateIcon();
    }

    private void UpdateIcon()
    {
        if (icon == null) return;

        bool active = hovered && Status != SaveSlotStatus.Broken;
        hoverAmount = Mathf.MoveTowards(hoverAmount, active ? 1f : 0f, 6f * Time.unscaledDeltaTime);
        Vector3 scale = iconBaseScale * Mathf.Lerp(1f, 1.18f, hoverAmount);
        if (!icon.localScale.Equals(scale)) icon.localScale = scale;

        if (active && (Status == SaveSlotStatus.Launched || Status == SaveSlotStatus.Completed))
            spinAngle -= 220f * Time.unscaledDeltaTime;

        Quaternion rotation = Quaternion.Euler(0f, 0f, spinAngle);
        if (!icon.localRotation.Equals(rotation)) icon.localRotation = rotation;
    }

    private void OnDisable()
    {
        CancelHold();
        hovered = false;
        hoverAmount = 0f;
        spinAngle = 0f;
        if (icon != null)
        {
            icon.localScale = iconBaseScale;
            icon.localRotation = Quaternion.identity;
        }
    }
}
