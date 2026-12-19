using System;
using System.Reflection;
using BepInEx.Bootstrap;

namespace BifrostStorage
{
    /// <summary>Soft integration with Equipment &amp; Quick Slots through its public API (no hard reference).</summary>
    internal static class Eaqs
    {
        public const string Guid = "randyknapp.mods.equipmentandquickslots";

        private static bool _resolved;
        private static MethodInfo _isSlotCell;

        private static void Resolve()
        {
            if (_resolved) return;
            _resolved = true;
            if (!Chainloader.PluginInfos.TryGetValue(Guid, out var info) || info.Instance == null) return;
            Type api = info.Instance.GetType().Assembly.GetType("EquipmentAndQuickSlots.API");
            _isSlotCell = api?.GetMethod("IsSlotCell", BindingFlags.Public | BindingFlags.Static);
            if (_isSlotCell != null)
                Plugin.Log.LogInfo("Equipment & Quick Slots found: its equipment and quick slots are never stored.");
        }

        public static bool IsSlotCell(int x, int y)
        {
            Resolve();
            if (_isSlotCell == null) return false;
            try
            {
                return (bool)_isSlotCell.Invoke(null, new object[] { x, y, null });
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("EAQS IsSlotCell failed, disabling integration: " + e.Message);
                _isSlotCell = null;
                return false;
            }
        }
    }

    internal static class InventoryRules
    {
        /// <summary>
        /// Whether a bulk action (Store all / Stack) may take this item from the player.
        /// No fixed row count: every row of the live inventory counts (vanilla bought rows, ValheimPlus,
        /// EAQS extra rows ...). Only cells that Equipment &amp; Quick Slots reports as its own slots are skipped.
        /// </summary>
        public static bool CanBulkStore(Player player, ItemDrop.ItemData item, bool includeHotbar)
        {
            if (item == null) return false;
            if (item.m_equipped || player.IsItemEquiped(item)) return false;
            if (item.m_shared.m_questItem) return false;
            int x = item.m_gridPos.x, y = item.m_gridPos.y;
            if (y == 0 && !includeHotbar) return false;
            if (Eaqs.IsSlotCell(x, y)) return false;
            return true;
        }

        /// <summary>How many of this item still fit into the inventory: free room in matching stacks plus empty
        /// cells, leaving out cells that Equipment &amp; Quick Slots reserves for its own slots.</summary>
        public static int SpaceFor(Inventory inv, ItemDrop.ItemData item)
        {
            int max = Math.Max(1, item.m_shared.m_maxStackSize);
            long space = 0;
            foreach (ItemDrop.ItemData it in inv.GetAllItems())
                if (it.IsSameType(item) && it.m_stack < max) space += max - it.m_stack;
            for (int y = 0; y < inv.GetHeight(); y++)
                for (int x = 0; x < inv.GetWidth(); x++)
                    if (inv.GetItemAt(x, y) == null && !Eaqs.IsSlotCell(x, y)) space += max;
            return (int)Math.Min(space, int.MaxValue);
        }
    }
}
