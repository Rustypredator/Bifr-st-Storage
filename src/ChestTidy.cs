using System;
using System.Collections.Generic;
using System.Linq;

namespace BifrostStorage
{
    /// <summary>
    /// "Tidy chests": reorganises the chests the terminal holds, so they are also neat for manual access.
    /// 1. With routing on, "specific item" chests hand over everything else, then filtered chests pull their item
    ///    types out of unfiltered chests (as far as they have room).
    /// 2. Partial stacks of the same item are combined, preferring chests that already hold most of that item
    ///    (filtered chests first), so items gather where they already are and slots are freed.
    /// 3. Each chest is sorted by type and name, top left first.
    /// Only chests claimed by this terminal are touched (we own them and they are "in use"), and every move is
    /// count-preserving within the game's own stacking rules (same name, world level and quality).
    /// </summary>
    internal static class ChestTidy
    {
        public struct Result
        {
            public int Ejected;
            public int Pulled;
            public int Merged;
            public int SlotsFreed;
        }

        public static Result Run(IReadOnlyList<Container> chests)
        {
            var result = new Result();
            var valid = chests.Where(c => c && c.GetInventory() != null && c.IsOwner()).ToList();
            int emptyBefore = valid.Sum(c => c.GetInventory().GetEmptySlots());

            if (Plugin.Routing.Value)
            {
                result.Ejected = EjectFromItemFilters(valid);
                result.Pulled = PullIntoFilteredChests(valid);
            }
            result.Merged = MergePartialStacks(valid);
            foreach (Container c in valid) SortChest(c.GetInventory());

            result.SlotsFreed = valid.Sum(c => c.GetInventory().GetEmptySlots()) - emptyBefore;
            return result;
        }

        private static string KeyOf(ItemDrop.ItemData item)
        {
            int q = item.m_shared.m_maxQuality > 1 ? item.m_quality : 0;
            return item.m_shared.m_name + "|" + item.m_worldLevel + "|" + q;
        }

        /// <summary>
        /// "Specific item" chests hand everything else over: first to filtered chests that accept it, then to
        /// unfiltered chests. What finds no room stays where it is.
        /// </summary>
        private static int EjectFromItemFilters(List<Container> chests)
        {
            int moved = 0;
            foreach (Container src in chests)
            {
                NetworkChest nc = NetworkChest.Of(src);
                if (!nc || !nc.IsFiltered || nc.RouteMode != NetworkChest.RouteItem) continue;
                Inventory sinv = src.GetInventory();
                foreach (ItemDrop.ItemData item in sinv.GetAllItems().ToList())
                {
                    string name = item.m_shared.m_name;
                    if (nc.Accepts(name)) continue;
                    IEnumerable<Container> targets = chests.Where(c => c != src && AcceptsFiltered(c, name))
                        .Concat(chests.Where(c => c != src && !NetworkChest.IsFilteredChest(c)));
                    foreach (Container dst in targets)
                    {
                        moved += ItemMover.Move(sinv, dst.GetInventory(), item, item.m_stack);
                        if (!sinv.ContainsItem(item)) break;
                    }
                }
            }
            return moved;
        }

        private static bool AcceptsFiltered(Container c, string name)
        {
            NetworkChest nc = NetworkChest.Of(c);
            return nc && nc.IsFiltered && nc.Accepts(name);
        }

        /// <summary>Filtered chests take what they accept out of unfiltered chests, as far as they have room.</summary>
        private static int PullIntoFilteredChests(List<Container> chests)
        {
            int moved = 0;
            List<Container> unfiltered = chests.Where(c => !NetworkChest.IsFilteredChest(c)).ToList();
            foreach (Container f in chests.Where(NetworkChest.IsFilteredChest))
            {
                NetworkChest nc = NetworkChest.Of(f);
                Inventory finv = f.GetInventory();
                var names = new HashSet<string>(nc.RouteMode == NetworkChest.RouteItem
                    ? new[] { nc.RouteItemName }
                    : finv.GetAllItems().Select(i => i.m_shared.m_name));
                foreach (Container u in unfiltered)
                {
                    Inventory uinv = u.GetInventory();
                    foreach (ItemDrop.ItemData item in uinv.GetAllItems().ToList())
                    {
                        if (!names.Contains(item.m_shared.m_name)) continue;
                        moved += ItemMover.Move(uinv, finv, item, item.m_stack);
                    }
                }
            }
            return moved;
        }

        /// <summary>Fills partial stacks from the most preferred chest down, taking from the least preferred. Returns stacks emptied.</summary>
        private static int MergePartialStacks(List<Container> chests)
        {
            var partials = new Dictionary<string, List<(Container c, ItemDrop.ItemData item)>>();
            var amountIn = new Dictionary<(Container, string), int>();
            foreach (Container c in chests)
            {
                foreach (ItemDrop.ItemData item in c.GetInventory().GetAllItems())
                {
                    if (item.m_shared.m_maxStackSize <= 1) continue;
                    string key = KeyOf(item);
                    amountIn.TryGetValue((c, key), out int a);
                    amountIn[(c, key)] = a + item.m_stack;
                    if (item.m_stack >= item.m_shared.m_maxStackSize) continue;
                    if (!partials.TryGetValue(key, out var list)) partials[key] = list = new List<(Container, ItemDrop.ItemData)>();
                    list.Add((c, item));
                }
            }

            int emptied = 0;
            var changed = new HashSet<Inventory>();
            foreach (KeyValuePair<string, List<(Container c, ItemDrop.ItemData item)>> group in partials)
            {
                List<(Container c, ItemDrop.ItemData item)> list = group.Value;
                if (list.Count < 2) continue;
                string key = group.Key;
                list.Sort((a, b) =>
                {
                    int f = Preference(b.c, b.item).CompareTo(Preference(a.c, a.item));
                    if (f != 0) return f;
                    int amt = amountIn[(b.c, key)].CompareTo(amountIn[(a.c, key)]);
                    if (amt != 0) return amt;
                    return b.item.m_stack.CompareTo(a.item.m_stack);
                });

                int max = list[0].item.m_shared.m_maxStackSize;
                int i = 0, j = list.Count - 1;
                while (i < j)
                {
                    ItemDrop.ItemData target = list[i].item, source = list[j].item;
                    int space = max - target.m_stack;
                    if (space <= 0) { i++; continue; }
                    int n = Math.Min(space, source.m_stack);
                    target.m_stack += n;
                    source.m_stack -= n;
                    changed.Add(list[i].c.GetInventory());
                    changed.Add(list[j].c.GetInventory());
                    if (source.m_stack <= 0)
                    {
                        list[j].c.GetInventory().RemoveItem(source);
                        emptied++;
                        j--;
                    }
                }
            }
            foreach (Inventory inv in changed) inv.Changed();
            return emptied;
        }

        /// <summary>Filtered chest that accepts the item: 1, unfiltered: 0, filtered chest that doesn't (leftover): -1.</summary>
        private static int Preference(Container c, ItemDrop.ItemData item)
        {
            NetworkChest nc = NetworkChest.Of(c);
            if (!nc || !nc.IsFiltered) return 0;
            return nc.Accepts(item.m_shared.m_name) ? 1 : -1;
        }

        /// <summary>Same order as the terminal's "type" sort, packed row by row from the top left.</summary>
        private static void SortChest(Inventory inv)
        {
            List<ItemDrop.ItemData> items = inv.GetAllItems();
            if (items.Count == 0 || items.Count > inv.GetWidth() * inv.GetHeight()) return; // shrunk chest: leave as is
            var names = items.ToDictionary(i => i, i => Localization.instance.Localize(i.m_shared.m_name));
            List<ItemDrop.ItemData> ordered = items
                .OrderBy(i => NetworkSession.TypeOrder(i))
                .ThenBy(i => names[i], StringComparer.CurrentCultureIgnoreCase)
                .ThenByDescending(i => i.m_quality)
                .ThenByDescending(i => i.m_stack)
                .ToList();
            int width = inv.GetWidth();
            for (int k = 0; k < ordered.Count; k++)
                ordered[k].m_gridPos = new Vector2i(k % width, k / width);
            inv.Changed();
        }
    }
}
