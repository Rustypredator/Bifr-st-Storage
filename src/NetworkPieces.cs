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

        /// <summary>Item name (m_shared.m_name token) of the "specific item" filter.</summary>
        internal string RouteItemName => _nview && _nview.IsValid() ? _nview.GetZDO().GetString(RouteItemKey) : "";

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
                    return RouteItemName == itemName;
                default:
                    return true;
            }
        }

        /// <summary>
        /// Shift+E cycles: off -> all contents -> each item currently in the chest (alphabetically) -> off.
        /// The owner writes the ZDO, so the request goes to it as an RPC.
        /// </summary>
        internal void ToggleRoute(Humanoid user)
        {
            if (!_nview || !_nview.IsValid()) return;
            var names = new List<string>();
            foreach (ItemDrop.ItemData it in Container.GetInventory().GetAllItems())
                if (!names.Contains(it.m_shared.m_name)) names.Add(it.m_shared.m_name);
            int mode = RouteMode;
            string current = RouteItemName;
            if (mode == RouteItem && current.Length > 0 && !names.Contains(current)) names.Add(current);
            names.Sort((a, b) => string.Compare(Localization.instance.Localize(a), Localization.instance.Localize(b),
                System.StringComparison.CurrentCultureIgnoreCase));

            // Sequence: [off, contents, item 0, item 1, ...]
            int index = mode == RouteContents ? 1 : mode == RouteItem ? 2 + Mathf.Max(0, names.IndexOf(current)) : 0;
            int next = (index + 1) % (2 + names.Count);
            int nextMode = next == 0 ? RouteOff : next == 1 ? RouteContents : RouteItem;
            string nextItem = nextMode == RouteItem ? names[next - 2] : "";

            _nview.InvokeRPC("sn_SetRoute", nextMode, nextItem);
            user.Message(MessageHud.MessageType.Center, Localization.instance.Localize("$sn_filter: " + Describe(nextMode, nextItem, false)));
        }

        private void RPC_SetRoute(long sender, int mode, string item)
        {
            if (!_nview.IsOwner()) return;
            if (mode != RouteContents && mode != RouteItem) mode = RouteOff;
            _nview.GetZDO().Set(RouteKey, mode);
            _nview.GetZDO().Set(RouteItemKey, mode == RouteItem ? item ?? "" : "");
        }

        private static string Describe(int mode, string item, bool empty)
        {
            switch (mode)
            {
                case RouteContents:
                    return empty ? "<color=#ffb060>$sn_filter_empty</color>" : "<color=#ffd060>$sn_filter_contents</color>";
                case RouteItem:
                    return $"<color=#ffd060>$sn_filter_only {item}</color>";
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
                string mode = Describe(RouteMode, RouteItemName, inv != null && inv.NrOfItems() == 0);
                text += $"\n[<color=yellow><b>$KEY_AltPlace + $KEY_Use</b></color>] $sn_filter: {mode}";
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
