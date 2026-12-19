using System.Collections.Generic;
using Jotunn.Managers;
using UnityEngine;

namespace BifrostStorage
{
    /// <summary>
    /// The terminal's range circle: a copy of the workbench circle whose dash segments use their own tinted
    /// material, so it can't be mistaken for the white circles of crafting stations. The workbench is untouched.
    /// </summary>
    internal static class RangeMarker
    {
        private static readonly string[] ColorProperties = { "_Color", "_TintColor", "_BaseColor", "_EmissionColor" };
        private static readonly List<Material> Materials = new List<Material>();
        private static readonly Dictionary<(Material, string), Color> Originals = new Dictionary<(Material, string), Color>();
        private static readonly List<ParticleSystem> Particles = new List<ParticleSystem>();

        public static void AddTo(GameObject terminalPrefab)
        {
            GameObject bench = PrefabManager.Instance.GetPrefab("piece_workbench");
            GameObject src = bench ? bench.GetComponent<CraftingStation>()?.m_areaMarker : null;
            CircleProjector srcCircle = src ? src.GetComponent<CircleProjector>() : null;
            if (!srcCircle || !srcCircle.m_prefab)
            {
                Plugin.Log.LogWarning("Workbench range marker not found; the terminal will show no range circle.");
                return;
            }

            GameObject marker = Object.Instantiate(src, terminalPrefab.transform, false);
            marker.name = "sn_range";
            marker.transform.localPosition = Vector3.zero;
            marker.transform.localRotation = Quaternion.identity;
            marker.SetActive(false);
            // The workbench marker carries a particle system that draws the floating hammer symbol above the
            // station; the terminal only wants the circle.
            foreach (ParticleSystem ps in marker.GetComponentsInChildren<ParticleSystem>(true))
                Object.DestroyImmediate(ps.gameObject);

            // Own segment prefab with own materials (Jotunn keeps the clone out of the world).
            GameObject segment = PrefabManager.Instance.CreateClonedPrefab("sn_range_segment", srcCircle.m_prefab);
            Materials.Clear();
            Originals.Clear();
            Particles.Clear();
            foreach (Renderer r in segment.GetComponentsInChildren<Renderer>(true))
            {
                Material[] mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (!mats[i]) continue;
                    mats[i] = new Material(mats[i]) { name = mats[i].name + " (sn)" };
                    Materials.Add(mats[i]);
                    foreach (string prop in ColorProperties)
                        if (mats[i].HasProperty(prop)) Originals[(mats[i], prop)] = mats[i].GetColor(prop);
                }
                r.sharedMaterials = mats;
            }
            Particles.AddRange(segment.GetComponentsInChildren<ParticleSystem>(true));
            marker.GetComponent<CircleProjector>().m_prefab = segment;

            ApplyColor();
            Plugin.RangeColor.SettingChanged += (_, __) => ApplyColor();
        }

        /// <summary>Recolours the shared segment materials, so circles already in the world change too.</summary>
        private static void ApplyColor()
        {
            Color c = Plugin.RangeColor.Value;
            bool tinted = false;
            foreach (Material m in Materials)
            {
                foreach (string prop in ColorProperties)
                {
                    if (!Originals.TryGetValue((m, prop), out Color old)) continue;
                    // Keep the material's own brightness/alpha (emission is often > 1), only change the hue.
                    float strength = Mathf.Max(old.r, old.g, old.b, 0.0001f);
                    var col = new Color(c.r * strength, c.g * strength, c.b * strength, prop == "_EmissionColor" ? old.a : c.a * old.a);
                    m.SetColor(prop, col);
                    tinted = true;
                }
            }
            foreach (ParticleSystem ps in Particles)
            {
                ParticleSystem.MainModule main = ps.main;
                main.startColor = c;
                tinted = true;
            }
            if (!tinted)
            {
                var names = new List<string>();
                foreach (Material m in Materials) names.Add(m.name + " [" + (m.shader ? m.shader.name : "?") + "]");
                Plugin.Log.LogWarning("Range circle could not be tinted, no colour property found on: " + string.Join(", ", names));
            }
        }
    }
}
