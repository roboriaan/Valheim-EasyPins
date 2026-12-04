using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace RCGaming
{
    [BepInPlugin(PluginGUID, PluginName, PluginVersion)]
    public class EasyPins : BaseUnityPlugin
    {
        public const string PluginGUID = "RCGaming.EasyPins";
        public const string PluginName = "EasyPins";
        public const string PluginVersion = "1.3.0";

        /// <summary>How far the aim ray used by the fallback detection travels.</summary>
        private const float aimRayDistance = 100f;

        /// <summary>Distance within which two pickable pins are considered the same pin.</summary>
        private const float pickablePinSpacing = 1.0f;

        /// <summary>Clamp range for the "one pin per vein" spacing of mineables.</summary>
        private const float mineablePinSpacingMin = 3.0f;
        private const float mineablePinSpacingMax = 15.0f;

        public static ConfigEntry<KeyCode> configMapKey;
        private static ConfigEntry<bool> modEnabled;
        private static ConfigEntry<bool> enableMineables;
        private static ConfigEntry<float> maxPinDistance;
        private static ConfigEntry<float> mineableSearchRadius;

        private static readonly RaycastHit[] aimHits = new RaycastHit[64];
        private static readonly Collider[] overlapColliders = new Collider[128];
        private static readonly List<Minimap.PinData> emptyPinList = new List<Minimap.PinData>();
        private static int aimMask;
        private static FieldInfo minimapPinsField;
        private static EasyPins s_instance;

        /// <summary>
        /// Everything the mod can pin. Pickables use their own transform as identity,
        /// mineables use the center of the whole deposit so one pin marks one vein.
        /// </summary>
        private class PinTarget
        {
            public string Name;
            public Vector3 Position;
            public float Spacing;
        }

        private class RaycastDistanceComparer : IComparer<RaycastHit>
        {
            public static readonly RaycastDistanceComparer Instance = new RaycastDistanceComparer();

            public int Compare(RaycastHit x, RaycastHit y)
            {
                return x.distance.CompareTo(y.distance);
            }
        }

        private static void LogInfo(string message)
        {
            if (s_instance != null) s_instance.Logger.LogInfo(message);
        }

        private static void LogDebug(string message)
        {
            if (s_instance != null) s_instance.Logger.LogDebug(message);
        }

        internal static bool ModEnabled
        {
            get { return modEnabled != null && modEnabled.Value; }
        }

        internal static bool MineablesEnabled
        {
            get { return enableMineables != null && enableMineables.Value; }
        }

        private void Awake()
        {
            s_instance = this;

            configMapKey = Config.Bind("Hotkeys", "HotKey", KeyCode.F8,
                "Key to press to pin the pickable or mineable you are pointing at.");
            modEnabled = Config.Bind("General", "ModEnabled", true,
                "Enable or disable the mod.");
            enableMineables = Config.Bind("General", "EnableMineables", true,
                "Also allow pinning mineable resources such as ore veins and large rock formations.");
            maxPinDistance = Config.Bind("General", "MaxPinDistance", 10f,
                "Maximum distance (in meters) between you and the spot you are pinning.");
            mineableSearchRadius = Config.Bind("General", "MineableSearchRadius", 6f,
                "When you aim at terrain instead of a mineable (for example a silver vein that is still " +
                "buried), pin the closest mineable within this radius. Set to 0 to disable.");

            try
            {
                Harmony.CreateAndPatchAll(typeof(EasyPins).Assembly, PluginGUID);
            }
            catch (Exception e)
            {
                Logger.LogError("EasyPins failed to apply its Harmony patches: " + e);
            }
        }

        private void Update()
        {
            if (!ModEnabled) return;

            if (!ZInput.GetKeyDown(configMapKey.Value)) return;

            // Don't steal the hotkey while the player is typing (chat, sign text, ...)
            if (IsTyping()) return;

            Player player = Player.m_localPlayer;
            if (player == null || player.IsDead()) return;

            PinTarget target;
            if (!TryFindPinTarget(player, out target)) return;

            AddTargetToMap(player, target);
        }

        private static bool IsTyping()
        {
            if (TextInput.IsVisible()) return true;
            return Chat.instance != null && Chat.instance.HasFocus();
        }

        /// <summary>
        /// Resolves what the player is currently indicating, in order of trust:
        /// 1. The object the game itself reports as hovered (identical to the crosshair hover text).
        /// 2. Our own aim ray, which is not limited by the game's 5 m hover limit and can see
        ///    through characters and dropped items.
        /// 3. A proximity search around the aim point, which finds mineables that are hidden
        ///    behind terrain (buried silver veins) or behind another collider.
        /// </summary>
        private static bool TryFindPinTarget(Player player, out PinTarget target)
        {
            target = null;

            GameObject hoverObject = player.GetHoverObject();
            if (hoverObject != null)
            {
                Hoverable hovered = hoverObject.GetComponentInParent<Hoverable>();
                if (hovered != null && TryCreateTarget(hovered, out target)) return true;
                target = null;
                LogInfo("Nothing pinable on the crosshair: " + DescribeObject(hoverObject) +
                        (hovered == null
                            ? " (no Hoverable component)"
                            : " (Hoverable " + hovered.GetType().Name + " is not a supported type)"));
            }

            Transform cameraTransform = GetCameraTransform();
            if (cameraTransform == null) return false;

            float range = Mathf.Max(1f, maxPinDistance.Value);
            int count = Physics.RaycastNonAlloc(cameraTransform.position, cameraTransform.forward,
                aimHits, aimRayDistance, GetAimMask());
            if (count <= 0) return false;

            Array.Sort(aimHits, 0, count, RaycastDistanceComparer.Instance);

            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = aimHits[i];
                Collider collider = hit.collider;
                if (collider == null || collider.isTrigger) continue;

                // Skip the player's own colliders.
                if (collider.transform.IsChildOf(player.transform)) continue;

                if (Vector3.Distance(player.transform.position, hit.point) > range) continue;

                Hoverable hoverable = collider.GetComponentInParent<Hoverable>();
                if (hoverable != null)
                {
                    // Something known: never look past it.
                    if (TryCreateTarget(hoverable, out target)) return true;
                    LogInfo("Aim ray hit " + DescribeObject(collider.gameObject) +
                            " (Hoverable " + hoverable.GetType().Name + " is not a supported type)");
                    return false;
                }

                // We hit plain world geometry (terrain, static solids). A mineable may be
                // hiding right behind it, so look around the impact point.
                if (!MineablesEnabled) return false;
                if (TryFindNearbyMineable(hit.point, out target)) return true;

                LogInfo("Aim ray hit " + DescribeObject(collider.gameObject) +
                        " and no mineable was within " + mineableSearchRadius.Value + " m of it");
                return false;
            }

            return false;
        }

        private static bool TryFindNearbyMineable(Vector3 point, out PinTarget target)
        {
            target = null;

            float radius = mineableSearchRadius.Value;
            if (radius <= 0f) return false;

            int count = Physics.OverlapSphereNonAlloc(point, radius, overlapColliders, GetAimMask());

            Component best = null;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                Collider collider = overlapColliders[i];
                if (collider == null || collider.isTrigger) continue;

                Component mineable = GetResourceNode(collider.transform);
                if (mineable == null) continue;

                float distance = Vector3.Distance(point, collider.bounds.center);
                if (distance >= bestDistance) continue;

                bestDistance = distance;
                best = mineable;
            }

            if (best == null) return false;

            LogDebug("Nearby mineable: " + DescribeObject(best.gameObject));
            return TryCreateTarget(best as Hoverable, out target);
        }

        private static bool TryCreateTarget(Hoverable hoverable, out PinTarget target)
        {
            target = null;

            Pickable pickable = hoverable as Pickable;
            if (pickable != null)
            {
                target = new PinTarget
                {
                    Name = GetDisplayName(hoverable),
                    Position = pickable.transform.position,
                    Spacing = pickablePinSpacing
                };
                return true;
            }

            if (!MineablesEnabled) return false;

            Component hoverableComponent = hoverable as Component;
            Component mineable = hoverableComponent != null ? GetResourceNode(hoverableComponent.transform) : null;
            if (mineable != null)
            {
                Bounds bounds;
                Vector3 center = mineable.transform.position;
                float spacing = mineablePinSpacingMin;

                if (TryGetMineableBounds(mineable, out bounds))
                {
                    center = bounds.center;
                    spacing = Mathf.Max(bounds.extents.x, bounds.extents.z);

                    // The pin may be placed at a height that is inside the deposit; the map is
                    // flat so only x/z matter, but keep y near the top of the deposit anyway.
                    center.y = bounds.max.y;
                }

                target = new PinTarget
                {
                    Name = GetDisplayName(hoverable),
                    Position = center,
                    Spacing = Mathf.Clamp(spacing, mineablePinSpacingMin, mineablePinSpacingMax)
                };
                return true;
            }

            return false;
        }

        /// <summary>
        /// Finds the object that represents a whole resource node, walking up from the part that
        /// was hit or hovered. Up to Valheim 0.2x the mineables were the dedicated MineRock5 /
        /// MineRock components; the 1.0 update models them as a plain game object carrying
        /// Destructible + DropOnDestroyed + HoverText, with one or more mesh colliders below it.
        /// Both shapes are recognised here, so new deposits of either kind just work.
        /// </summary>
        private static Component GetResourceNode(Transform start)
        {
            for (Transform t = start; t != null; t = t.parent)
            {
                MineRock5 mineRock5 = t.GetComponent<MineRock5>();
                if (mineRock5 != null) return mineRock5;

                MineRock mineRock = t.GetComponent<MineRock>();
                if (mineRock != null) return mineRock;

                Destructible destructible = t.GetComponent<Destructible>();
                if (destructible != null) return destructible;
            }

            return null;
        }

        /// <summary>True when the hover text belongs to a mineable resource node.</summary>
        internal static bool IsResourceNode(Component component)
        {
            if (component == null || !ModEnabled || !MineablesEnabled) return false;
            return GetResourceNode(component.transform) != null;
        }

        /// <summary>Combined bounds of every collider of a deposit that is still breakable.</summary>
        private static bool TryGetMineableBounds(Component mineable, out Bounds bounds)
        {
            bounds = new Bounds(mineable.transform.position, Vector3.zero);

            Collider[] colliders = mineable.GetComponentsInChildren<Collider>(true);
            bool any = false;
            for (int i = 0; i < colliders.Length; i++)
            {
                Collider collider = colliders[i];
                if (collider == null) continue;

                // Destroyed areas of a deposit are deactivated by MineRock5.UpdateMesh().
                if (!collider.enabled || !collider.gameObject.activeInHierarchy) continue;

                if (!any)
                {
                    bounds = collider.bounds;
                    any = true;
                }
                else
                {
                    bounds.Encapsulate(collider.bounds);
                }
            }

            return any;
        }

        /// <summary>Readable component chain, used to identify what an object actually is.</summary>
        private static string DescribeObject(GameObject go)
        {
            if (go == null) return "<nothing>";

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append('"').Append(go.name).Append('"');

            Transform t = go.transform;
            for (int depth = 0; t != null && depth < 4; depth++)
            {
                sb.Append(depth == 0 ? " [" : " <- [");
                sb.Append(t.name).Append(": ");

                Component[] components = t.GetComponents<Component>();
                bool first = true;
                for (int i = 0; i < components.Length; i++)
                {
                    if (components[i] == null) continue;
                    if (!first) sb.Append(", ");
                    sb.Append(components[i].GetType().Name);
                    first = false;
                }
                sb.Append(']');
                t = t.parent;
            }

            return sb.ToString();
        }

        private static string GetDisplayName(Hoverable hoverable)
        {
            string name = null;

            try
            {
                name = hoverable.GetHoverName();
            }
            catch (Exception)
            {
                // Some hoverables don't like GetHoverName() being called on them.
            }

            if (string.IsNullOrEmpty(name))
            {
                string hoverText = hoverable.GetHoverText();
                if (!string.IsNullOrEmpty(hoverText))
                {
                    name = hoverText.Split('\n')[0];
                }
            }

            if (!string.IsNullOrEmpty(name))
            {
                name = Localization.instance != null
                    ? Localization.instance.Localize(name).Trim()
                    : name.Trim();
            }

            return string.IsNullOrEmpty(name) ? "Resource" : name;
        }

        private static Transform GetCameraTransform()
        {
            if (GameCamera.instance != null) return GameCamera.instance.transform;
            Camera mainCamera = Camera.main;
            return mainCamera != null ? mainCamera.transform : null;
        }

        /// <summary>
        /// Same kind of world mask the game uses for interaction, minus characters and dropped
        /// items so that mobs and loot piles don't block the aim ray.
        /// </summary>
        private static int GetAimMask()
        {
            if (aimMask == 0)
            {
                aimMask = LayerMask.GetMask("piece", "piece_nonsolid", "Default", "static_solid",
                    "Default_small", "vehicle", "terrain");
                if (aimMask == 0)
                {
                    aimMask = Physics.DefaultRaycastLayers;
                }
            }
            return aimMask;
        }

        private static bool PinExistsNear(Vector3 position, float maxDistance)
        {
            List<Minimap.PinData> pins = GetMinimapPins();
            for (int i = 0; i < pins.Count; i++)
            {
                Minimap.PinData pin = pins[i];
                if (Vector2.Distance(new Vector2(pin.m_pos.x, pin.m_pos.z),
                    new Vector2(position.x, position.z)) < maxDistance)
                {
                    return true;
                }
            }
            return false;
        }

        private static List<Minimap.PinData> GetMinimapPins()
        {
            Minimap minimap = Minimap.instance;
            if (minimap == null) return emptyPinList;

            if (minimapPinsField == null)
            {
                minimapPinsField = typeof(Minimap).GetField("m_pins", BindingFlags.NonPublic | BindingFlags.Instance);
            }
            if (minimapPinsField == null) return emptyPinList;

            List<Minimap.PinData> pins = minimapPinsField.GetValue(minimap) as List<Minimap.PinData>;
            return pins ?? emptyPinList;
        }

        private void AddTargetToMap(Player player, PinTarget target)
        {
            Minimap minimap = Minimap.instance;
            if (minimap == null || target == null) return;

            if (PinExistsNear(target.Position, target.Spacing))
            {
                player.Message(MessageHud.MessageType.TopLeft, "A pin already exists here!");
                return;
            }

            minimap.AddPin(target.Position, Minimap.PinType.Icon3, target.Name, true, false);

            player.Message(MessageHud.MessageType.TopLeft, $"Pin `{target.Name}` added!");
        }

        /// <summary>
        /// Appends the hotkey hint to the game's hover text. Mineables implement Hoverable
        /// directly (they are not Pickable), so their hover text has to be patched separately.
        /// </summary>
        internal static void AppendPinHint(ref string hoverText)
        {
            if (string.IsNullOrEmpty(hoverText)) return;
            if (configMapKey == null) return;
            if (!ModEnabled || !MineablesEnabled) return;

            hoverText = hoverText + $"\n[<color=yellow>{configMapKey.Value}</color>] Map";
        }
    }

    [HarmonyPatch(typeof(Pickable), nameof(Pickable.GetHoverText))]
    public static class PickableGetHoverTextPatch
    {
        public static void Postfix(ref string __result)
        {
            if (!EasyPins.ModEnabled || EasyPins.configMapKey == null) return;
            if (string.IsNullOrEmpty(__result)) return;

            __result = __result + $"\n[<color=yellow>{EasyPins.configMapKey.Value}</color>] Map";
        }
    }

    [HarmonyPatch(typeof(MineRock5), nameof(MineRock5.GetHoverText))]
    public static class MineRock5GetHoverTextPatch
    {
        public static void Postfix(ref string __result)
        {
            EasyPins.AppendPinHint(ref __result);
        }
    }

    [HarmonyPatch(typeof(HoverText), nameof(HoverText.GetHoverText))]
    public static class HoverTextGetHoverTextPatch
    {
        public static void Postfix(HoverText __instance, ref string __result)
        {
            // HoverText is used all over the game (signs, tombstones, ...), so only add the
            // hint when this object really is a mineable resource node.
            if (!EasyPins.IsResourceNode(__instance)) return;

            EasyPins.AppendPinHint(ref __result);
        }
    }

    [HarmonyPatch(typeof(MineRock), nameof(MineRock.GetHoverText))]
    public static class MineRockGetHoverTextPatch
    {
        public static void Postfix(ref string __result)
        {
            EasyPins.AppendPinHint(ref __result);
        }
    }
}
