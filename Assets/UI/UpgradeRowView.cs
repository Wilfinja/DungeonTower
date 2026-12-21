using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace DungeonTower.UI
{
    /// <summary>
    /// One row in a town upgrade list: a title, its level, what it does, and
    /// a buy button. It doesn't know what it's selling; each building fills
    /// it in with Bind, so the Blacksmith, Potion Maker and Arcanist can all
    /// share one row prefab.
    /// </summary>
    public sealed class UpgradeRowView : MonoBehaviour
    {
        [SerializeField] private TextMeshProUGUI _titleLabel;
        [SerializeField] private TextMeshProUGUI _levelLabel;
        [SerializeField] private TextMeshProUGUI _effectLabel;
        [SerializeField] private Button _buyButton;
        [SerializeField] private TextMeshProUGUI _buyLabel;

        public void Bind(string title, string level, string effect, string buyText, bool canBuy, Action onBuy)
        {
            if (_titleLabel != null) _titleLabel.text = title;
            if (_levelLabel != null) _levelLabel.text = level;
            if (_effectLabel != null) _effectLabel.text = effect;
            if (_buyLabel != null) _buyLabel.text = buyText;

            _buyButton.interactable = canBuy;
            _buyButton.onClick.RemoveAllListeners();
            _buyButton.onClick.AddListener(() => onBuy?.Invoke());
        }
    }
}
