using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

[RequireComponent(typeof(Button))]
public class DialogueChoiceButton : MonoBehaviour
{
    [SerializeField] private TextMeshProUGUI label;

    public event UnityAction<int> Clicked;
    public event UnityAction<int, int> ClickedWithShopTarget;

    private int nextLineIndex = -1;
    private int nextShopIndex = -1;
    private bool armed;

    private void Awake()
    {
        if (label == null) label = GetComponentInChildren<TextMeshProUGUI>();
        GetComponent<Button>().onClick.AddListener(HandleClick);
    }

    public void Setup(string text, int targetLineIndex, int targetShopIndex = -1)
    {
        if (label != null) label.text = text;
        nextLineIndex = targetLineIndex;
        nextShopIndex = targetShopIndex;
        armed = true;
        var btn = GetComponent<Button>();
        if (btn != null) btn.interactable = true;
    }

    private void HandleClick()
    {
        if (!armed) return;
        armed = false;
        Clicked?.Invoke(nextLineIndex);
        ClickedWithShopTarget?.Invoke(nextLineIndex, nextShopIndex);
    }
}
