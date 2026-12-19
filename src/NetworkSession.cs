using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;

namespace BifrostStorage
{
    /// <summary>
    /// One open terminal. The window shows the contents every client already has loaded for the chests in range;
    /// nothing is locked just for looking, so several players can use the same terminal or open single chests.
    ///
    /// Every action (take, store, stack, tidy) briefly claims only the chests it needs with the game's own open
    /// request (RPC_RequestOpen), exactly like opening a chest by hand: the owner grants it unless the chest is in
    /// use, hands over ownership with the latest contents, and the action runs on that fresh data. Right after the
    /// action the chests are released again. Chests someone has open are skipped ("in use").
    /// Actions run one after another in a small queue; chests this client already owns are claimed instantly.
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
            public Vector2i UniquePos;
        }

        /// <summary>One action waiting for its chests.</summary>
        private class Claim
        {
            public string Name;
            public List<Container> Want;
            public Action<List<Container>, int> Run; // ready chests, number of chests that were busy
            public readonly HashSet<Container> Waiting = new HashSet<Container>();
            public readonly Dictionary<Container, float> AwaitOwner = new Dictionary<Container, float>();
            public readonly List<Container> Ready = new List<Container>();
            public int Busy;
            public float Started;
        }

        private const float ResponseTimeout = 3f;
        private const float OwnershipTimeout = 5f;

        public static bool Active { get; private set; }
        public static NetworkTerminal Terminal { get; private set; }

        private static readonly List<Container> Chests = new List<Container>();
        private static readonly Queue<Claim> Queue = new Queue<Claim>();
        private static Claim _current;
        // Claims we sent; answered even after the terminal closed, so a late answer never opens the chest window.
        private static readonly HashSet<Container> Outstanding = new HashSet<Container>();

        private static bool _dirty;
        private static readonly List<Entry> Entries = new List<Entry>();

        public static int ChestCount => Chests.Count;
        /// <summary>True while an action waits for chests (responses from their owners).</summary>
        public static bool Working => _current != null || Queue.Count > 0;

        /// <summary>Chests someone else has open right now (from the shared "in use" flag).</summary>
        public static int BusyCount
        {
            get
            {
                int n = 0;
                foreach (Container c in Chests)
                    if (c && c.m_nview && c.m_nview.IsValid() && !c.IsOwner() && c.m_nview.GetZDO().GetInt(ZDOVars.s_inUse) == 1) n++;
                return n;
            }
        }

        public static IReadOnlyList<Entry> AllEntries
        {
            get { if (_dirty) Recompute(); return Entries; }
        }

        /// <summary>Increases whenever the entry list was rebuilt.</summary>
        public static int Version { get; private set; }

        internal struct Slots
        {
            public int Free, Total;                 // unfiltered chests: room for anything
            public int FilteredFree, FilteredTotal; // filtered chests: room only for what their filter accepts
            public int FilteredChests;
        }

        /// <summary>Free and total slots of the chests in range, split by filter.</summary>
        public static Slots SlotStats()
        {
            var s = new Slots();
            foreach (Container c in Chests)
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

        // ------------------------------------------------------------------ open / close

        public static void Open(NetworkTerminal terminal)
        {
            var sw = Stopwatch.StartNew();
            Close();

            Terminal = terminal;
            Active = true;
            Outstanding.RemoveWhere(c => !c);
            Chests.AddRange(NetworkChest.FindInRange(terminal.transform.position, Plugin.Range.Value));
            foreach (Container c in Chests)
                c.GetInventory().m_onChanged += OnChestChanged;

            InventoryGui.instance.Show(null);
            StorageUI.Ensure().Open();
            _dirty = true;

            if (Chests.Count == 0)
                Player.m_localPlayer?.Message(MessageHud.MessageType.Center, "$sn_no_chests");
            if (Plugin.TimingLog.Value)
                Plugin.Log.LogInfo($"Terminal opened: {Chests.Count} chests in {sw.Elapsed.TotalMilliseconds:F2} ms");
        }

        public static void Close()
        {
            if (!Active) return;
            Active = false;
            if (_current != null) Release(_current.Ready);
            _current = null;
            Queue.Clear();
            foreach (Container c in Chests)
                if (c && c.GetInventory() != null) c.GetInventory().m_onChanged -= OnChestChanged;
            Chests.Clear();
            Entries.Clear();
            Terminal = null;
            StorageUI.Instance?.Close();
        }

        private static void OnChestChanged() => _dirty = true;

        /// <summary>Called every frame while open: drops lost chests, picks up others' changes, advances actions.</summary>
        public static void Validate()
        {
            for (int i = Chests.Count - 1; i >= 0; i--)
            {
                Container c = Chests[i];
                if (c && c.m_nview && c.m_nview.IsValid() && c.GetInventory() != null)
                {
                    // The game reloads changed chests once a second; this shows others' changes at once
                    // (a cheap revision check, and a no-op while a chest is in use).
                    c.Load();
                    continue;
                }
                if (c && c.GetInventory() != null) c.GetInventory().m_onChanged -= OnChestChanged;
                Chests.RemoveAt(i);
                _dirty = true;
            }
            Process();
        }

        // ------------------------------------------------------------------ claims

        private static void Enqueue(string name, IEnumerable<Container> want, Action<List<Container>, int> run)
        {
            if (!Active) return;
            Queue.Enqueue(new Claim { Name = name, Want = want.Where(c => c).Distinct().ToList(), Run = run });
            Process();
        }

        private static void Process()
        {
            // Several instant actions (chests we already own) can finish in one frame.
            for (int guard = 0; guard < 16 && Active; guard++)
            {
                if (_current == null)
                {
                    if (Queue.Count == 0) return;
                    _current = Queue.Dequeue();
                    Start(_current);
                }
                if (!Advance(_current)) return;
                Claim done = _current;
                _current = null;
                Execute(done);
            }
        }

        private static void Start(Claim claim)
        {
            claim.Started = Time.time;
            long playerId = Game.instance.GetPlayerProfile().GetPlayerID();
            foreach (Container c in claim.Want)
            {
                if (!c.m_nview || !c.m_nview.IsValid()) continue;
                if (c.IsOwner())
                {
                    if (c.IsInUse()) claim.Busy++; // open in this client's own chest window
                    else Acquire(claim, c);
                    continue;
                }
                claim.Waiting.Add(c);
                Outstanding.Add(c);
                c.m_nview.InvokeRPC("RPC_RequestOpen", playerId);
            }
        }

        /// <summary>Returns true when every chest of the claim is ready, busy or timed out.</summary>
        private static bool Advance(Claim claim)
        {
            foreach (Container c in claim.AwaitOwner.Keys.ToList())
            {
                if (!c || !c.m_nview || !c.m_nview.IsValid())
                {
                    claim.AwaitOwner.Remove(c);
                }
                else if (c.IsOwner())
                {
                    claim.AwaitOwner.Remove(c);
                    if (c.IsInUse()) claim.Busy++;
                    else Acquire(claim, c);
                }
                else if (Time.time - claim.AwaitOwner[c] > OwnershipTimeout)
                {
                    claim.AwaitOwner.Remove(c);
                    claim.Busy++;
                }
            }
            if (claim.Waiting.Count > 0 && Time.time - claim.Started > ResponseTimeout)
            {
                claim.Busy += claim.Waiting.Count; // owner never answered (left, or chest unloaded there)
                claim.Waiting.Clear();
            }
            return claim.Waiting.Count == 0 && claim.AwaitOwner.Count == 0;
        }

        private static void Acquire(Claim claim, Container c)
        {
            c.Load();         // newest contents first (Load is skipped while in use)
            c.m_inUse = true; // others' open requests are refused until released; no lid animation for this
            claim.Ready.Add(c);
        }

        private static void Release(List<Container> chests)
        {
            foreach (Container c in chests)
                if (c && c.m_nview && c.m_nview.IsValid() && c.IsOwner()) c.m_inUse = false;
        }

        private static void Execute(Claim claim)
        {
            try
            {
                claim.Run(claim.Ready.Where(c => c && c.IsOwner() && c.GetInventory() != null).ToList(), claim.Busy);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"{claim.Name} failed: {e}");
            }
            finally
            {
                Release(claim.Ready);
                _dirty = true;
            }
        }

        /// <summary>Called from the Container.RPC_OpenResponse patch. Returns true if the response was ours.</summary>
        public static bool HandleOpenResponse(Container c, bool granted)
        {
            if (!Outstanding.Remove(c)) return false;
            if (_current == null || !_current.Waiting.Remove(c)) return true;
            // Ownership can arrive a moment after the answer (the game's own chest window waits for it too).
            if (granted) _current.AwaitOwner[c] = Time.time;
            else _current.Busy++;
            Process();
            return true;
        }

        private static void ReportBusy(Player player, int busy, bool nothingDone, string fallback)
        {
            if (!nothingDone) return;
            player.Message(MessageHud.MessageType.Center, busy > 0 ? "$sn_chests_busy" : fallback);
        }

        // ------------------------------------------------------------------ aggregation

        /// <summary>Same grouping the game uses for stacking (ItemData.IsSameType): name, world level, quality.</summary>
        private static string KeyOf(ItemDrop.ItemData item)
        {
            int q = item.m_shared.m_maxQuality > 1 ? item.m_quality : 0;
            return item.m_shared.m_name + "|" + item.m_worldLevel + "|" + q;
        }

        private static void Recompute()
        {
            var sw = Stopwatch.StartNew();
            _dirty = false;
            Entries.Clear();
            var byKey = new Dictionary<string, Entry>();
            foreach (Container c in Chests)
            {
                if (!c || c.GetInventory() == null) continue;
                foreach (ItemDrop.ItemData item in c.GetInventory().GetAllItems())
                {
                    if (item.m_shared.m_maxStackSize <= 1)
                    {
                        // Unstackable items (weapons, armour ...) keep their own durability/data: one entry each.
                        Entries.Add(new Entry { Sample = item, Total = 1, Unique = true, UniqueContainer = c, UniquePos = item.m_gridPos });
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

        /// <summary>Combines stacks and sorts the chests (see ChestTidy). Chests someone has open are left out.</summary>
        public static void Tidy()
        {
            if (!Active || Chests.Count == 0)
            {
                Player.m_localPlayer?.Message(MessageHud.MessageType.Center, "$sn_no_chests");
                return;
            }
            Enqueue("Tidy", Chests, (ready, busy) =>
            {
                Player player = Player.m_localPlayer;
                if (!player) return;
                var sw = Stopwatch.StartNew();
                ChestTidy.Result r = ChestTidy.Run(ready);
                InventoryGui.instance.m_moveItemEffects.Create(player.transform.position, Quaternion.identity);
                string msg = r.Merged + r.Pulled + r.Ejected + r.SlotsFreed > 0
                    ? $"$sn_tidied: {r.SlotsFreed} $sn_slots_freed"
                    : "$sn_tidied";
                if (busy > 0) msg += $" ({busy} $sn_busy)";
                player.Message(MessageHud.MessageType.Center, Localization.instance.Localize(msg));
                if (Plugin.TimingLog.Value)
                    Plugin.Log.LogInfo($"Tidy: {ready.Count} chests ({busy} busy), {r.Ejected} items moved out of item filters, " +
                        $"{r.Pulled} items routed, {r.Merged} stacks merged, {r.SlotsFreed} slots freed in {sw.Elapsed.TotalMilliseconds:F2} ms");
            });
        }

        // ------------------------------------------------------------------ take

        /// <summary>Moves up to <paramref name="amount"/> of an entry into the player's inventory.</summary>
        public static void TakeToPlayer(Entry entry, int amount)
        {
            if (!Active || entry == null || amount <= 0) return;
            List<Container> sources = entry.Unique
                ? new List<Container> { entry.UniqueContainer }
                : Chests.Where(c => c && c.GetInventory() != null && c.GetInventory().GetAllItems().Any(i => KeyOf(i) == entry.Key)).ToList();

            Enqueue("Take", sources, (ready, busy) =>
            {
                Player player = Player.m_localPlayer;
                if (!player) return;
                Inventory pinv = player.GetInventory();
                int moved = 0;

                if (entry.Unique)
                {
                    Container c = entry.UniqueContainer;
                    if (ready.Contains(c))
                    {
                        // The chest was reloaded on claim: find the item again by slot and name.
                        ItemDrop.ItemData item = c.GetInventory().GetItemAt(entry.UniquePos.x, entry.UniquePos.y);
                        if (item != null && item.m_shared.m_name == entry.Sample.m_shared.m_name)
                            moved = ItemMover.Move(c.GetInventory(), pinv, item, 1);
                    }
                }
                else
                {
                    // Smallest stacks first: frees chest slots and keeps full stacks together.
                    var stacks = new List<KeyValuePair<Container, ItemDrop.ItemData>>();
                    foreach (Container c in ready)
                        foreach (ItemDrop.ItemData item in c.GetInventory().GetAllItems())
                            if (KeyOf(item) == entry.Key)
                                stacks.Add(new KeyValuePair<Container, ItemDrop.ItemData>(c, item));
                    stacks.Sort((a, b) => a.Value.m_stack.CompareTo(b.Value.m_stack));

                    foreach (var src in stacks)
                    {
                        int want = Math.Min(amount - moved, src.Value.m_stack);
                        if (want <= 0) break;
                        int got = ItemMover.Move(src.Key.GetInventory(), pinv, src.Value, want);
                        moved += got;
                        if (got < want) break; // inventory full
                    }
                }

                if (moved > 0)
                    InventoryGui.instance.m_moveItemEffects.Create(player.transform.position, Quaternion.identity);
                else
                    ReportBusy(player, busy, true, InventoryRules.SpaceFor(pinv, entry.Sample) <= 0 ? "$sn_inv_full" : "$sn_gone");
            });
        }

        // ------------------------------------------------------------------ store

        /// <summary>Stores up to <paramref name="amount"/> of a player item into the network.</summary>
        public static void StoreFromPlayer(ItemDrop.ItemData item, int amount, bool unequip)
        {
            if (!Active || item == null || amount <= 0 || item.m_shared.m_questItem) return;
            Enqueue("Store", Chests, (ready, busy) =>
            {
                Player player = Player.m_localPlayer;
                if (!player) return;
                int moved = StoreInto(ready, player, item, amount, unequip);
                if (moved > 0) InventoryGui.instance.m_moveItemEffects.Create(player.transform.position, Quaternion.identity);
                else ReportBusy(player, busy, true, "$sn_full");
            });
        }

        private static int StoreInto(List<Container> chests, Player player, ItemDrop.ItemData item, int amount, bool unequip)
        {
            Inventory pinv = player.GetInventory();
            if (!pinv.ContainsItem(item)) return 0; // moved or used up in the meantime

            if (player.IsItemEquiped(item))
            {
                if (!unequip) return 0;
                player.RemoveEquipAction(item);
                player.UnequipItem(item, false);
            }

            amount = Math.Min(amount, item.m_stack);
            int moved = 0;
            foreach (Container c in StoreTargets(chests, item))
            {
                int want = amount - moved;
                if (want <= 0) break;
                moved += ItemMover.Move(pinv, c.GetInventory(), item, want);
                if (!pinv.ContainsItem(item)) break;
            }
            return moved;
        }

        /// <summary>
        /// Chests in the order items should go: ones already holding this item first, then the rest.
        /// With routing enabled, filtered chests come before everything else for items they accept and are
        /// skipped for all other items; unfiltered chests then take the overflow as usual.
        /// </summary>
        private static List<Container> StoreTargets(List<Container> chests, ItemDrop.ItemData item)
        {
            var filteredSpace = new List<Container>();
            var filteredSame = new List<Container>();
            var withSpaceInStack = new List<Container>();
            var withSame = new List<Container>();
            var others = new List<Container>();
            foreach (Container c in chests)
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
            if (!Active) return;
            Enqueue(onlyKnown ? "Stack" : "Store all", Chests, (ready, busy) =>
            {
                Player player = Player.m_localPlayer;
                if (!player) return;
                bool includeHotbar = onlyKnown ? Plugin.StackIncludesHotbar.Value : !Plugin.StoreAllKeepsHotbar.Value;

                HashSet<string> known = null;
                if (onlyKnown)
                {
                    known = new HashSet<string>();
                    foreach (Container c in ready)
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
                    int got = StoreInto(ready, player, item, want, unequip: false);
                    total += got;
                    if (got < want) full = true;
                }

                if (total > 0)
                {
                    InventoryGui.instance.m_moveItemEffects.Create(player.transform.position, Quaternion.identity);
                    string msg = "$sn_stored: " + total + (busy > 0 ? $" ({busy} $sn_busy)" : "");
                    player.Message(MessageHud.MessageType.Center, Localization.instance.Localize(msg));
                }
                else if (full)
                    ReportBusy(player, busy, true, "$sn_full");
                else
                    player.Message(MessageHud.MessageType.Center, "$sn_nothing");
            });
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
