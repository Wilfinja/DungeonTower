using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace DungeonTower.UI
{
    /// <summary>
    /// One column of the Blacksmith's Loadouts tab (Main Hand, Off Hand or Armor).
    /// At the top is a slot that always stays the same size and shows what's
    /// equipped; clicking it empties the slot. Under it is a scrolling list of
    /// the items that could go there. Make this a prefab and use three copies.
    /// BlacksmithView fills it in.
    /// </summary>
    public sealed class LoadoutColumnView : MonoBehaviour
    {
        [SerializeField] private TextMeshProUGUI _headerLabel;
        [Header("The equipped slot")]
        [SerializeField] private Button _slotButton;
        [SerializeField] private TextMeshProUGUI _slotNameLabel;
        [SerializeField] private TextMeshProUGUI _slotDetailLabel;
        [Header("The list")]
        [Tooltip("The Scroll View's Content object. Rows are created here.")]
        [SerializeField] private Transform _listContainer;
        [Tooltip("The same row prefab the Blacksmith's other tabs use.")]
        [SerializeField] private UpgradeRowView _rowPrefab;

        /// <summary>Shows what's equipped. onClear is what clicking the slot does (null = the slot can't be emptied).</summary>
        public void SetSlot(string header, string itemName, string detail, Action onClear)
        {
            if (_headerLabel != null) _headerLabel.text = header;
            if (_slotNameLabel != null) _slotNameLabel.text = itemName;
            if (_slotDetailLabel != null) _slotDetailLabel.text = detail;

            if (_slotButton == null) return;
            _slotButton.onClick.RemoveAllListeners();
            _slotButton.interactable = onClear != null;
            if (onClear != null) _slotButton.onClick.AddListener(() => onClear());
        }

        public void ClearList()
        {
            if (_listContainer == null) return;
            for (int i = _listContainer.childCount - 1; i >= 0; i--)
                Destroy(_listContainer.GetChild(i).gameObject);
        }

        public void AddRow(string title, string points, string detail, string buttonText, bool canEquip, Action onEquip)
        {
            if (_listContainer == null || _rowPrefab == null) return;
            Instantiate(_rowPrefab, _listContainer).Bind(title, points, detail, buttonText, canEquip, onEquip);
        }
    }
}
