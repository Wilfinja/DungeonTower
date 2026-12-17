using DungeonTower.Combat;
using DungeonTower.Core;
using System;
using TMPro;
using UnityEngine;

namespace DungeonTower.UI
{
    public sealed class BeltHudView : MonoBehaviour
    {
        [SerializeField] private Transform _slotContainer;
        [SerializeField] private InventorySlotView _slotPrefab;
        [Tooltip("Optional. Shows the potion effect that's active on the hero, and how many rounds are left.")]
        [SerializeField] private TextMeshProUGUI _activeEffectLabel;

        public event Action<IPotion> PotionClicked;
        public event Action<IScroll> ScrollClicked;

        private InventorySlotPool _pool;

        private void EnsurePool()
        {
            if (_pool == null)
                _pool = new InventorySlotPool(_slotContainer, _slotPrefab, null);
        }

        public void Show(CombatUnit unit, bool canAct)
        {
            EnsurePool();
            gameObject.SetActive(true);

            _pool.Begin();
            for (int i = 0; i < unit.Belt.SlotCount; i++)
            {
                _pool.Next().Configure(BuildSlot(unit, i, canAct));
            }

            _pool.End();

            if (_activeEffectLabel != null)
                _activeEffectLabel.text = unit.ActivePotion != null
                    ? $"Active: {unit.ActivePotion.Name} ({unit.ActivePotionRoundsLeft} rounds left)"
                    : string.Empty;
        }

        public void Hide()
        {
            gameObject.SetActive(false);
        }

        private InventorySlotData BuildSlot(CombatUnit unit, int slot, bool canAct)
        {
            var data = new InventorySlotData
            {
                Placeholder = "Belt",
                Locked = !canAct
            };

            if (unit.Belt.IsSlotEmpty(slot)) return data;

            var item = unit.Belt.GetItem(slot);
            data.Label = item.Name;
            data.Count = unit.Belt.GetCount(slot);

            if (item is IPotion potion)
            {
                data.Kind = InventorySlotKind.Potion;
                data.OnClick = () => PotionClicked?.Invoke(potion);
            }
            else if (item is IScroll scroll)
            {
                data.Kind = InventorySlotKind.Scroll;
                data.OnClick = () => ScrollClicked?.Invoke(scroll);
            }

            return data;
        }
   
    }
}
