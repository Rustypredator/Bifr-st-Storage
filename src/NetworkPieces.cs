using System.Collections.Generic;
using UnityEngine;

namespace BifrostStorage
{
    /// <summary>Marks a container as part of the network. Keeps a registry so finding chests never needs a scene search.</summary>
    public class NetworkChest : MonoBehaviour
    {
        internal static readonly List<NetworkChest> All = new List<NetworkChest>();

        public const int RouteOff = 0;
        public const int RouteContents = 1;
        public const int RouteItem = 2;
        private const string RouteKey = "sn_route";
        private const string RouteItemKey = "sn_route_item";

        /// <summary>Chest tier (index into Plugin.ChestTiers); serialized on the prefab, copied to every instance.</summary>
        public int Tier;

        internal Container Container { get; private set; }
        private ZNetView _nview;

        private void Awake()
        {
            Container = GetComponent<Container>();
            _nview = GetComponent<ZNetView>();
            if (_nview && _nview.GetZDO() != null)
                _nview.Register<int, string>("sn_SetRoute", RPC_SetRoute);
            All.Add(this);
        }

        /// <summary>Routing mode stored on the chest; counts only while routing is enabled on the server.</summary>
        internal int RouteMode => _nview && _nview.IsValid() ? _nview.GetZDO().GetInt(RouteKey) : RouteOff;

        /// <summary>Item names (m_shared.m_name tokens) of the "selected items" filter, stored comma-separated.</summary>
        internal List<string> RouteItems => ParseItems(_nview && _nview.IsValid() ? _nview.GetZDO().GetString(RouteItemKey) : "");

        internal static List<string> ParseItems(string stored)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(stored)) return list;
            foreach (string s in stored.Split(','))
                if (s.Length > 0 && !list.Contains(s)) list.Add(s);
            return list;
        }

        internal bool IsFiltered => Plugin.Routing.Value && RouteMode != RouteOff;

        internal static NetworkChest Of(Container c) => c ? c.GetComponent<NetworkChest>() : null;

        internal static bool IsFilteredChest(Container c)
        {
            NetworkChest chest = Of(c);
            return chest && chest.IsFiltered;
        }

        /// <summary>Whether a filtered chest takes this item from the terminal (and may keep it when tidying).</summary>
        internal bool Accepts(string itemName)
        {
            switch (RouteMode)
            {
                case RouteContents:
                    foreach (ItemDrop.ItemData it in Container.GetInventory().GetAllItems())
                        if (it.m_shared.m_name == itemName) return true;
                    return false;
                case RouteItem:
                    return RouteItems.Contains(itemName);
                default:
                    return true;
            }
        }

        /// <summary>Whether the local player may change this chest's filter (ward, private chest).</summary>
        internal bool CanEditFilter()
        {
            if (!IsUsable()) return false;
            if (Container.m_checkGuardStone && !PrivateArea.CheckAccess(transform.position)) return false;
            return Container.CheckAccess(Game.instance.GetPlayerProfile().GetPlayerID());
        }

        /// <summary>The owner writes the ZDO, so a filter change goes to it as an RPC.</summary>
        internal void SetRoute(int mode, IEnumerable<string> items)
        {
            if (!_nview || !_nview.IsValid()) return;
            var list = new List<string>();
            foreach (string s in items)
                if (!string.IsNullOrEmpty(s) && !s.Contains(",") && !list.Contains(s)) list.Add(s);
            if (mode == RouteItem && list.Count == 0) mode = RouteOff;
            _nview.InvokeRPC("sn_SetRoute", mode, string.Join(",", list));
        }

        private void RPC_SetRoute(long sender, int mode, string items)
        {
            if (!_nview.IsOwner()) return;
            if (mode != RouteContents && mode != RouteItem) mode = RouteOff;
            _nview.GetZDO().Set(RouteKey, mode);
            // The item list is kept in every mode, so switching modes in the dialog never loses a selection.
            _nview.GetZDO().Set(RouteItemKey, items ?? "");
        }

        internal static string Describe(int mode, List<string> items, bool empty)
        {
            switch (mode)
            {
                case RouteContents:
                    return empty ? "<color=#ffb060>$sn_filter_empty</color>" : "<color=#ffd060>$sn_filter_contents</color>";
                case RouteItem:
                    string names = string.Join(", ", items.GetRange(0, System.Math.Min(3, items.Count)));
                    if (items.Count > 3) names += $" +{items.Count - 3}";
                    return $"<color=#ffd060>$sn_filter_only {names}</color>";
                default:
                    return "$sn_filter_off";
            }
        }

        private void OnDestroy()
        {
            All.Remove(this);
        }

        internal bool IsUsable()
        {
            return Container && Container.m_nview && Container.m_nview.IsValid() && Container.GetInventory() != null;
        }

        /// <summary>Hover line: connected to a terminal or not, and how full the chest is.</summary>
        internal string HoverInfo()
        {
            NetworkTerminal.ShowMarkersNear(transform.position, Plugin.Range.Value);
            Inventory inv = Container ? Container.GetInventory() : null;
            string slots = inv == null ? "" : $"  ·  {inv.NrOfItems()}/{inv.GetWidth() * inv.GetHeight()} $sn_slots";
            string state = NetworkTerminal.AnyInRange(transform.position, Plugin.Range.Value)
                ? "<color=#7fd0ff>$sn_linked</color>"
                : "<color=#b0b0b0>$sn_unlinked</color>";
            string text = state + slots;
            if (Plugin.Routing.Value)
            {
                string mode = Describe(RouteMode, RouteItems, inv != null && inv.NrOfItems() == 0);
                text += $"\n[<color=yellow><b>{Plugin.FilterKeyLabel()}</b></color>] $sn_filter: {mode}";
            }
            return Localization.instance.Localize(text);
        }

        /// <summary>Chests within range by distance only (cheap enough for hover text every frame).</summary>
        internal static int CountInRange(Vector3 center, float range)
        {
            int n = 0;
            float sqr = range * range;
            foreach (var chest in All)
                if (chest.IsUsable() && (chest.transform.position - center).sqrMagnitude <= sqr) n++;
            return n;
        }

        internal static List<Container> FindInRange(Vector3 center, float range)
        {
            var result = new List<Container>();
            float sqr = range * range;
            foreach (var chest in All)
            {
                if (!chest.IsUsable()) continue;
                if ((chest.transform.position - center).sqrMagnitude > sqr) continue;
                if (chest.Container.m_checkGuardStone && !PrivateArea.CheckAccess(chest.transform.position, 0f, false)) continue;
                result.Add(chest.Container);
            }
            return result;
        }
    }

    public class NetworkTerminal : MonoBehaviour, Hoverable, Interactable
    {
        internal static readonly List<NetworkTerminal> All = new List<NetworkTerminal>();

        private ZNetView _nview;
        private CircleProjector _marker;
        private int _baseSegments;
        private float _baseRadius;

        private void Awake()
        {
            _nview = GetComponent<ZNetView>();
            _marker = GetComponentInChildren<CircleProjector>(true);
            if (_marker)
            {
                _baseSegments = Mathf.Max(8, _marker.m_nrOfSegments);
                _baseRadius = Mathf.Max(1f, _marker.m_radius);
                _marker.gameObject.SetActive(false);
            }
            All.Add(this);
        }

        /// <summary>Shows the network range circle for a moment, like a ward or crafting station does.</summary>
        internal void ShowMarker()
        {
            if (!_marker) return;
            float r = Plugin.Range.Value;
            _marker.m_radius = r;
            // Same dash spacing as the workbench circle, whatever the configured range.
            _marker.m_nrOfSegments = Mathf.Max(_baseSegments, Mathf.RoundToInt(_baseSegments * r / _baseRadius));
            _marker.gameObject.SetActive(true);
            CancelInvoke(nameof(HideMarker));
            Invoke(nameof(HideMarker), 0.5f);
        }

        private void HideMarker()
        {
            if (_marker) _marker.gameObject.SetActive(false);
        }

        /// <summary>Shows the circles of all real (placed) terminals near a point.</summary>
        internal static void ShowMarkersNear(Vector3 pos, float distance)
        {
            float sqr = distance * distance;
            foreach (var t in All)
                if (t._nview && t._nview.IsValid() && (t.transform.position - pos).sqrMagnitude <= sqr) t.ShowMarker();
        }

        private void OnDestroy()
        {
            All.Remove(this);
        }

        internal static bool AnyInRange(Vector3 pos, float range)
        {
            float sqr = range * range;
            foreach (var t in All)
                if (t._nview && t._nview.IsValid() && (t.transform.position - pos).sqrMagnitude <= sqr) return true;
            return false;
        }

        public string GetHoverName() => "$sn_terminal";

        public float GetHoverOffset() => 0f;

        public string GetHoverText()
        {
            if (!PrivateArea.CheckAccess(transform.position, 0f, false))
                return Localization.instance.Localize("$sn_terminal\n$piece_noaccess");
            ShowMarker();
            int chests = NetworkChest.CountInRange(transform.position, Plugin.Range.Value);
            return Localization.instance.Localize(
                "$sn_terminal\n[<color=yellow><b>$KEY_Use</b></color>] $sn_open ($sn_hold_stack)" +
                $"\n<color=#7fd0ff>{chests} $sn_chests_linked</color>");
        }

        public bool Interact(Humanoid user, bool hold, bool alt)
        {
            if (hold) return false;
            if (_nview == null || !_nview.IsValid()) return false;
            if (user != Player.m_localPlayer) return false;
            if (!PrivateArea.CheckAccess(transform.position)) return true;
            NetworkSession.Open(this);
            return true;
        }

        public bool UseItem(Humanoid user, ItemDrop.ItemData item)
        {
            if (user != Player.m_localPlayer || item == null) return false;
            // Using an item on the terminal (hotbar key while looking at it) stores it.
            if (!NetworkSession.Active) return false;
            NetworkSession.StoreFromPlayer(item, item.m_stack, unequip: true);
            return true;
        }
    }
}
