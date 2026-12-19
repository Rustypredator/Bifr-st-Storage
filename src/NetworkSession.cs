using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace BifrostStorage
{
    /// <summary>
    /// One open terminal. Chests are claimed with the game's own open request (RPC_RequestOpen), all at once,
    /// so ownership and "in use" work exactly like opening a chest by hand: nobody else can open a claimed
    /// chest until the terminal closes, and a disconnect frees it automatically.
    /// Contents are shown immediately from the data every client already has loaded; taking and storing
    /// only touch chests whose claim was granted.
    /// </summary>
    internal static class NetworkSession
    {
        internal class Entry
        {
            public string Key;
            public ItemDrop.ItemData Sample;
            public int Total;
            public bool Unique;
            public Container UniqueContainer;
            public ItemDrop.ItemData UniqueItem;
        }

        public static bool Active { get; private set; }
        public static NetworkTerminal Terminal { get; private set; }

        private static readonly List<Container> Pending = new List<Container>();
        private static readonly List<Container> Locked = new List<Container>();
        private static readonly List<Container> Busy = new List<Container>();
        private static readonly List<Container> Granted = new List<Container>();
        private static readonly Dictionary<Container, float> GrantedAt = new Dictionary<Container, float>();
        private static readonly HashSet<Container> Outstanding = new HashSet<Container>();

        private static bool _dirty;
        private static readonly List<Entry> Entries = new List<Entry>();

        public static int LockedCount => Locked.Count;
        public static int PendingCount => Pending.Count + Granted.Count;
        public static int BusyCount => Busy.Count;
        public static IReadOnlyList<Entry> AllEntries
        {
            get { if (_dirty) Recompute(); return Entries; }
        }

        internal struct Slots
        {
            public int Free, Total;                 // unfiltered chests: room for anything
            public int FilteredFree, FilteredTotal; // filtered chests: room only for what their filter accepts
            public int FilteredChests;
        }

        /// <summary>Free and total slots of the chests the terminal can use right now, split by filter.</summary>
        public static Slots SlotStats()
        {
            var s = new Slots();
            foreach (Container c in Locked)
            {
                if (!c || c.GetInventory() == null) continue;
                Inventory inv = c.GetInventory();
                int size = inv.GetWidth() * inv.GetHeight();
                if (NetworkChest.IsFilteredChest(c))
                {
                    s.FilteredChests++;
                    s.FilteredTotal += size;
                    s.FilteredFree += inv.GetEmptySlots();
                }
                else
                {
                    s.Total += size;
                    s.Free += inv.GetEmptySlots();
                }
            }
            return s;
        }

        /// <summary>Increases whenever the entry list was rebuilt.</summary>
        public static int Version { get; private set; }

        // ------------------------------------------------------------------ open / close

        public static void Open(NetworkTerminal terminal)
        {
            var sw = Stopwatch.StartNew();
            Close();

            List<Container> chests = NetworkChest.FindInRange(terminal.transform.position, Plugin.Range.Value);
            Terminal = terminal;
            Active = true;

            long playerId = Game.instance.GetPlayerProfile().GetPlayerID();
            Outstanding.RemoveWhere(c => !c);
            foreach (Container c in chests)
            {
                Pending.Add(c);
                Outstanding.Add(c);
                c.m_nview.InvokeRPC("RPC_RequestOpen", playerId);
            }

            InventoryGui.instance.Show(null);
            StorageUI.Ensure().Open();
            _dirty = true;

            if (chests.Count == 0)
                Player.m_localPlayer?.Message(MessageHud.MessageType.Center, "$sn_no_chests");
            if (Plugin.TimingLog.Value)
                Plugin.Log.LogInfo($"Terminal opened: {chests.Count} chests requested in {sw.Elapsed.TotalMilliseconds:F2} ms");
        }

        public static void Close()
        {
            if (!Active) return;
            Active = false;
            foreach (Container c in Locked)
            {
                if (!c) continue;
                c.GetInventory().m_onChanged -= OnChestChanged;
                if (c.m_nview && c.m_nview.IsValid() && c.IsOwner())
                {
                    c.m_inUse = false;
                    c.UpdateUseVisual();
                }
            }
            Locked.Clear();
            Pending.Clear();
            Busy.Clear();
            Granted.Clear();
            GrantedAt.Clear();
            Entries.Clear();
            Terminal = null;
            StorageUI.Instance?.Close();
        }

        /// <summary>Called from the Container.RPC_OpenResponse patch. Returns true if the response was ours.</summary>
        public static bool HandleOpenResponse(Container c, bool granted)
        {
            // Every claim we sent is answered here, even after the terminal closed, so a late answer
            // never pops open the normal chest window.
            if (!Outstanding.Remove(c)) return false;
            if (!Active || !Pending.Remove(c)) return true;
            if (granted)
            {
                // Ownership can arrive a moment after the answer (the game's own chest window waits for it too).
                Granted.Add(c);
                GrantedAt[c] = Time.time;
                PromoteGranted();
            }
            else
            {
                Busy.Add(c);
            }
            _dirty = true;
            return true;
        }

        private static void PromoteGranted()
        {
            for (int i = Granted.Count - 1; i >= 0; i--)
            {
                Container c = Granted[i];
                if (!c || !c.m_nview || !c.m_nview.IsValid())
                {
                    Granted.RemoveAt(i);
                    continue;
                }
                if (c.IsOwner())
                {
                    Granted.RemoveAt(i);
                    // Same state as an opened chest, without the open sound of every chest at once.
                    c.m_inUse = true;
                    c.UpdateUseVisual();
                    c.GetInventory().m_onChanged += OnChestChanged;
                    Locked.Add(c);
                    _dirty = true;
                }
                else if (Time.time - GrantedAt[c] > 5f)
                {
                    Granted.RemoveAt(i);
                    Busy.Add(c);
                    _dirty = true;
                }
            }
        }

        private static void OnChestChanged() => _dirty = true;

        /// <summary>Drops chests that were destroyed or whose ownership we lost. Called every frame while open.</summary>
        public static void Validate()
        {
            if (Granted.Count > 0) PromoteGranted();
            for (int i = Locked.Count - 1; i >= 0; i--)
            {
                Container c = Locked[i];
                if (c && c.m_nview && c.m_nview.IsValid() && c.IsOwner()) continue;
                if (c) c.GetInventory().m_onChanged -= OnChestChanged;
                Locked.RemoveAt(i);
                _dirty = true;
            }
            for (int i = Pending.Count - 1; i >= 0; i--)
            {
                if (Pending[i] && Pending[i].m_nview && Pending[i].m_nview.IsValid()) continue;
                Pending.RemoveAt(i);
                _dirty = true;
            }
        }

        // ------------------------------------------------------------------ aggregation

        /// <summary>Same grouping the game uses for stacking (ItemData.IsSameType): name, world level, quality.</summary>
        private static string KeyOf(ItemDrop.ItemData item)
        {
            int q = item.m_shared.m_maxQuality > 1 ? item.m_quality : 0;
            return item.m_shared.m_name + "|" + item.m_worldLevel + "|" + q;
        }

        private static IEnumerable<Container> Visible()
        {
            foreach (var c in Locked) yield return c;
            foreach (var c in Pending) if (c) yield return c;
            foreach (var c in Granted) if (c) yield return c;
        }

        private static void Recompute()
        {
            var sw = Stopwatch.StartNew();
            _dirty = false;
            Entries.Clear();
            var byKey = new Dictionary<string, Entry>();
            foreach (Container c in Visible())
            {
                if (!c || c.GetInventory() == null) continue;
                foreach (ItemDrop.ItemData item in c.GetInventory().GetAllItems())
                {
                    if (item.m_shared.m_maxStackSize <= 1)
                    {
                        // Unstackable items (weapons, armour ...) keep their own durability/data: one entry each.
                        Entries.Add(new Entry { Sample = item, Total = 1, Unique = true, UniqueContainer = c, UniqueItem = item });
                        continue;
                    }
                    string key = KeyOf(item);
                    if (!byKey.TryGetValue(key, out Entry e))
                    {
                        e = new Entry { Key = key, Sample = item };
                        byKey.Add(key, e);
                        Entries.Add(e);
                    }
                    e.Total += item.m_stack;
                }
            }
            Entries.Sort(CompareEntries);
            if (Plugin.TimingLog.Value)
                Plugin.Log.LogInfo($"Network list rebuilt: {Entries.Count} entries in {sw.Elapsed.TotalMilliseconds:F2} ms");
            Version++;
        }

        private static int CompareEntries(Entry a, Entry b)
        {
            int t = TypeOrder(a.Sample).CompareTo(TypeOrder(b.Sample));
            if (t != 0) return t;
            int n = string.Compare(Localization.instance.Localize(a.Sample.m_shared.m_name),
                Localization.instance.Localize(b.Sample.m_shared.m_name), StringComparison.CurrentCultureIgnoreCase);
            if (n != 0) return n;
            return b.Sample.m_quality.CompareTo(a.Sample.m_quality);
        }

        internal static int TypeOrder(ItemDrop.ItemData item)
        {
            switch (item.m_shared.m_itemType)
            {
                case ItemDrop.ItemData.ItemType.OneHandedWeapon:
                case ItemDrop.ItemData.ItemType.TwoHandedWeapon:
                case ItemDrop.ItemData.ItemType.TwoHandedWeaponLeft:
                case ItemDrop.ItemData.ItemType.Bow:
                case ItemDrop.ItemData.ItemType.Shield:
                case ItemDrop.ItemData.ItemType.Torch:
                    return 0;
                case ItemDrop.ItemData.ItemType.Tool:
                    return 1;
                case ItemDrop.ItemData.ItemType.Helmet:
                case ItemDrop.ItemData.ItemType.Chest:
                case ItemDrop.ItemData.ItemType.Legs:
                case ItemDrop.ItemData.ItemType.Shoulder:
                case ItemDrop.ItemData.ItemType.Utility:
                case ItemDrop.ItemData.ItemType.Trinket:
                    return 2;
                case ItemDrop.ItemData.ItemType.Ammo:
                case ItemDrop.ItemData.ItemType.AmmoNonEquipable:
                    return 3;
                case ItemDrop.ItemData.ItemType.Consumable:
                    return 4;
                case ItemDrop.ItemData.ItemType.Material:
                    return 5;
                case ItemDrop.ItemData.ItemType.Trophy:
                    return 7;
                default:
                    return 6;
            }
        }

        // ------------------------------------------------------------------ tidy

        /// <summary>Combines stacks and sorts the claimed chests (see ChestTidy).</summary>
        public static void Tidy()
        {
            Player player = Player.m_localPlayer;
            if (!Active || player == null) return;
            if (Locked.Count == 0)
            {
                player.Message(MessageHud.MessageType.Center, PendingCount > 0 ? "$sn_waiting..." : "$sn_no_chests");
                return;
            }
            var sw = Stopwatch.StartNew();
            ChestTidy.Result r = ChestTidy.Run(Locked);
            _dirty = true;
            InventoryGui.instance.m_moveItemEffects.Create(player.transform.position, Quaternion.identity);
            string msg = r.Merged + r.Pulled + r.Ejected + r.SlotsFreed > 0
                ? $"$sn_tidied: {r.SlotsFreed} $sn_slots_freed"
                : "$sn_tidied";
            player.Message(MessageHud.MessageType.Center, Localization.instance.Localize(msg));
            if (Plugin.TimingLog.Value)
                Plugin.Log.LogInfo($"Tidy: {Locked.Count} chests, {r.Ejected} items moved out of item filters, {r.Pulled} items routed, {r.Merged} stacks merged, " +
                    $"{r.SlotsFreed} slots freed in {sw.Elapsed.TotalMilliseconds:F2} ms");
        }

        // ------------------------------------------------------------------ take

        /// <summary>Moves up to <paramref name="amount"/> of an entry into the player's inventory. Returns the amount moved.</summary>
        public static int TakeToPlayer(Entry entry, int amount)
        {
            Player player = Player.m_localPlayer;
            if (!Active || player == null || entry == null || amount <= 0) return 0;
            Inventory pinv = player.GetInventory();
            int moved = 0;

            if (entry.Unique)
            {
                Container c = entry.UniqueContainer;
                if (Locked.Contains(c) && c.GetInventory().ContainsItem(entry.UniqueItem))
                    moved = ItemMover.Move(c.GetInventory(), pinv, entry.UniqueItem, 1);
            }
            else
            {
                // Smallest stacks first: frees chest slots and keeps full stacks together.
                var sources = new List<KeyValuePair<Container, ItemDrop.ItemData>>();
                foreach (Container c in Locked)
                    foreach (ItemDrop.ItemData item in c.GetInventory().GetAllItems())
                        if (KeyOf(item) == entry.Key)
                            sources.Add(new KeyValuePair<Container, ItemDrop.ItemData>(c, item));
                sources.Sort((a, b) => a.Value.m_stack.CompareTo(b.Value.m_stack));

                foreach (var src in sources)
                {
                    int want = Math.Min(amount - moved, src.Value.m_stack);
                    if (want <= 0) break;
                    int got = ItemMover.Move(src.Key.GetInventory(), pinv, src.Value, want);
                    moved += got;
                    if (got < want) break; // inventory full
                }
            }

            if (moved < amount && moved == 0)
                player.Message(MessageHud.MessageType.Center, PendingCount > 0 ? "$sn_waiting..." : "$sn_inv_full");
            if (moved > 0)
            {
                InventoryGui.instance.m_moveItemEffects.Create(player.transform.position, Quaternion.identity);
                _dirty = true;
            }
            return moved;
        }

        // ------------------------------------------------------------------ store

        /// <summary>Stores up to <paramref name="amount"/> of a player item into the network. Returns the amount moved.</summary>
        public static int StoreFromPlayer(ItemDrop.ItemData item, int amount, bool unequip)
        {
            Player player = Player.m_localPlayer;
            if (!Active || player == null || item == null || amount <= 0) return 0;
            if (item.m_shared.m_questItem) return 0;
            Inventory pinv = player.GetInventory();
            if (!pinv.ContainsItem(item)) return 0;

            if (player.IsItemEquiped(item))
            {
                if (!unequip) return 0;
                player.RemoveEquipAction(item);
                player.UnequipItem(item, false);
            }

            amount = Math.Min(amount, item.m_stack);
            int moved = 0;
            foreach (Container c in StoreTargets(item))
            {
                int want = amount - moved;
                if (want <= 0) break;
                moved += ItemMover.Move(pinv, c.GetInventory(), item, want);
                if (!pinv.ContainsItem(item)) break;
            }
            if (moved > 0) _dirty = true;
            return moved;
        }

        /// <summary>
        /// Chests in the order items should go: ones already holding this item first, then the rest.
        /// With routing enabled, filtered chests come before everything else for items they hold and are
        /// skipped for all other items; unfiltered chests then take the overflow as usual.
        /// </summary>
        private static List<Container> StoreTargets(ItemDrop.ItemData item)
        {
            var filteredSpace = new List<Container>();
            var filteredSame = new List<Container>();
            var withSpaceInStack = new List<Container>();
            var withSame = new List<Container>();
            var others = new List<Container>();
            foreach (Container c in Locked)
            {
                NetworkChest nc = NetworkChest.Of(c);
                bool filtered = nc && nc.IsFiltered;
                if (filtered && !nc.Accepts(item.m_shared.m_name)) continue;
                bool same = false, stackSpace = false;
                foreach (ItemDrop.ItemData it in c.GetInventory().GetAllItems())
                {
                    if (!it.IsSameType(item)) continue;
                    same = true;
                    if (it.m_stack < it.m_shared.m_maxStackSize) { stackSpace = true; break; }
                }
                if (filtered)
                {
                    if (stackSpace) filteredSpace.Add(c);
                    else filteredSame.Add(c);
                }
                else if (stackSpace) withSpaceInStack.Add(c);
                else if (same) withSame.Add(c);
                else others.Add(c);
            }
            filteredSpace.AddRange(filteredSame);
            filteredSpace.AddRange(withSpaceInStack);
            filteredSpace.AddRange(withSame);
            filteredSpace.AddRange(others);
            return filteredSpace;
        }

        /// <summary>Stores every eligible inventory item. With onlyKnown, only items the network already holds (place stacks).</summary>
        public static void StoreBulk(bool onlyKnown)
        {
            Player player = Player.m_localPlayer;
            if (!Active || player == null) return;
            bool includeHotbar = onlyKnown ? Plugin.StackIncludesHotbar.Value : !Plugin.StoreAllKeepsHotbar.Value;

            HashSet<string> known = null;
            if (onlyKnown)
            {
                known = new HashSet<string>();
                foreach (Container c in Locked)
                {
                    foreach (ItemDrop.ItemData it in c.GetInventory().GetAllItems())
                        known.Add(it.m_shared.m_name);
                    // An empty "specific item" chest still asks for its item.
                    NetworkChest nc = NetworkChest.Of(c);
                    if (nc && nc.IsFiltered && nc.RouteMode == NetworkChest.RouteItem && nc.RouteItemName.Length > 0)
                        known.Add(nc.RouteItemName);
                }
            }

            int total = 0;
            bool full = false;
            foreach (ItemDrop.ItemData item in player.GetInventory().GetAllItems().ToList())
            {
                if (!InventoryRules.CanBulkStore(player, item, includeHotbar)) continue;
                if (known != null && !known.Contains(item.m_shared.m_name)) continue;
                int want = item.m_stack;
                int got = StoreFromPlayer(item, want, unequip: false);
                total += got;
                if (got < want) full = true;
            }

            if (total > 0)
            {
                InventoryGui.instance.m_moveItemEffects.Create(player.transform.position, Quaternion.identity);
                player.Message(MessageHud.MessageType.Center, Localization.instance.Localize("$sn_stored: " + total));
            }
            if (full)
                player.Message(MessageHud.MessageType.Center, PendingCount > 0 ? "$sn_waiting..." : "$sn_full");
            else if (total == 0)
                player.Message(MessageHud.MessageType.Center, "$sn_nothing");
        }
    }

    internal static class ItemMover
    {
        /// <summary>
        /// Moves up to amount of item from one inventory to another, filling existing stacks first and then empty
        /// slots. Uses the game's own MoveItemToThis/FindEmptySlot so other mods' slot rules (e.g. EAQS) apply.
        /// </summary>
        public static int Move(Inventory from, Inventory to, ItemDrop.ItemData item, int amount)
        {
            amount = Math.Min(amount, item.m_stack);
            int moved = 0;
            int max = item.m_shared.m_maxStackSize;

            if (max > 1)
            {
                foreach (ItemDrop.ItemData target in to.GetAllItems().ToList())
                {
                    if (moved >= amount) break;
                    if (target == item || !target.IsSameType(item)) continue;
                    int space = max - target.m_stack;
                    if (space <= 0) continue;
                    int n = Math.Min(space, amount - moved);
                    to.MoveItemToThis(from, item, n, target.m_gridPos.x, target.m_gridPos.y);
                    moved += n;
                }
            }

            while (moved < amount)
            {
                Vector2i slot = to.FindEmptySlot(to.TopFirst(item));
                if (slot.x < 0) break;
                int n = Math.Min(max, amount - moved);
                if (!to.MoveItemToThis(from, item, n, slot.x, slot.y)) break;
                moved += n;
            }
            return moved;
        }
    }
}
