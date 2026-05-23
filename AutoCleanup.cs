// =============================================================================
//  AutoCleanup - server-side timed cleanup of DROPPED items for Unturned 3.x +
//  RocketMod 4.9.3.18.
//
//  Goal: delete items that fall from players and zombies after a configurable
//  lifetime, while NEVER touching naturally map-spawned loot.
//
//  How items are classified (no Harmony needed):
//    * We subscribe to ItemManager.onItemDropAdded, which Unturned raises
//      synchronously from inside ItemManager.dropItem - so the game code that
//      caused the drop is still on the call stack when our handler runs.
//        - a SDG.Unturned.Zombie frame on the stack  -> ZombieDrop  (120s)
//        - any other origin (manual drop / death drop) -> PlayerDrop (300s)
//    * Natural map / loot-table spawns carry ItemData.isDropped == false. We
//      never register those, so they can never be deleted (requirement C).
//
//  Performance: only registered player/zombie drops are tracked, in a
//  Dictionary keyed by instanceID. The cleanup loop walks that dictionary only -
//  it never scans the whole world (requirement 8).
//
//  Restart safety: the table is in-memory and starts empty on Load(), so any
//  item that existed before this plugin loaded (including legacy map loot) is
//  never tracked and therefore never deleted (requirement 5).
// =============================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using Rocket.Core.Plugins;
using SDG.NetTransport;
using SDG.Unturned;
using UnityEngine;
using Logger = Rocket.Core.Logging.Logger;

namespace AutoCleanup
{
    public enum DropSource { PlayerDrop, ZombieDrop }

    /// <summary>Internal tracking metadata for one registered drop (requirement 3).</summary>
    public sealed class TrackedDrop
    {
        public uint InstanceID;     // unique item instance identifier
        public DropSource Source;   // PlayerDrop / ZombieDrop
        public byte RegionX;        // region/location reference
        public byte RegionY;
        public float SpawnTime;     // Time.realtimeSinceStartup at registration
        public float ExpireTime;    // SpawnTime + configured lifetime
    }

    public sealed class AutoCleanup : RocketPlugin<AutoCleanupConfiguration>
    {
        public static AutoCleanup Instance { get; private set; }

        private const string HarmonyId = "com.imaximum.autocleanup";
        private Harmony _harmony;

        // instanceID -> metadata. ONLY player/zombie drops are ever stored here.
        private readonly Dictionary<uint, TrackedDrop> _tracked =
            new Dictionary<uint, TrackedDrop>();

        public int TrackedCount { get { return _tracked.Count; } }

        // ---------------------------------------------------------------------
        //  Lifecycle
        // ---------------------------------------------------------------------
        protected override void Load()
        {
            Instance = this;

            if (!Configuration.Instance.Enabled)
            {
                Logger.Log("[AutoCleanup] Disabled via config (Enabled=false).");
                return;
            }

            // Requirement 5: empty table on load => legacy/pre-existing items
            // (incl. map loot) are untracked and safe.
            _tracked.Clear();

            // Capture drops via a Harmony postfix on ItemManager.dropItem. The
            // onItemDropAdded EVENT does NOT fire on a dedicated server, but
            // dropItem always runs server-side, so this is the reliable hook.
            try
            {
                _harmony = new Harmony(HarmonyId);
                _harmony.PatchAll(typeof(AutoCleanup).Assembly);
                Logger.Log("[AutoCleanup] Harmony patch applied (ItemManager.dropItem).");
            }
            catch (Exception ex)
            {
                Logger.LogException(ex, "[AutoCleanup] Harmony patch FAILED - drops will NOT be tracked");
            }

            // tier-3 classification: cache zombie deaths to attribute their loot.
            DamageTool.damageZombieRequested += OnZombieDamageRequested;

            float interval = Mathf.Max(1f, Configuration.Instance.CheckIntervalSeconds);
            InvokeRepeating("CleanupTick", interval, interval);

            Logger.Log(string.Format(
                "[AutoCleanup] Loaded. interval={0}s player={1}s zombie={2}s ignoreMap={3} debug={4}",
                interval,
                Configuration.Instance.PlayerDropSeconds,
                Configuration.Instance.ZombieDropSeconds,
                Configuration.Instance.IgnoreMapItems,
                Configuration.Instance.DebugLogs));
        }

        protected override void Unload()
        {
            if (_harmony != null)
            {
                _harmony.UnpatchAll(HarmonyId);
                _harmony = null;
            }
            DamageTool.damageZombieRequested -= OnZombieDamageRequested;
            CancelInvoke("CleanupTick");
            _tracked.Clear();
            _recentZombieDeaths.Clear();
            Instance = null;
            Logger.Log("[AutoCleanup] Unloaded.");
        }

        // ---------------------------------------------------------------------
        //  Registration (runs the moment a drop is added)
        // ---------------------------------------------------------------------
        /// <summary>
        /// Registers a freshly-dropped item. Called from the Harmony postfix on
        /// ItemManager.dropItem (which runs on the dedicated server, unlike the
        /// onItemDropAdded event which does not fire server-side).
        /// </summary>
        public void RegisterDrop(Vector3 point, bool isDropped)
        {
            try
            {
                AutoCleanupConfiguration cfg = Configuration.Instance;

                // Requirement C: natural / map-spawned loot is isDropped == false.
                // Never track it -> it can never be deleted.
                if (cfg.IgnoreMapItems && !isDropped)
                {
                    if (cfg.DebugLogs)
                        Logger.Log("[AutoCleanup] Skipped natural map item");
                    return;
                }

                byte rx, ry;
                ItemData data = FindNewestDrop(point, out rx, out ry);
                if (data == null)
                {
                    if (cfg.DebugLogs)
                        Logger.Log("[AutoCleanup] Drop seen but item not resolved (skipped)");
                    return;
                }

                if (_tracked.ContainsKey(data.instanceID))
                    return; // already registered (defensive)

                string reason;
                DropSource source = ClassifySource(point, out reason);

                if (cfg.DebugLogs)
                {
                    if (source == DropSource.ZombieDrop && reason == "stack")
                        Logger.Log("[AutoCleanup] ZombieDrop classified by stack");
                    else if (source == DropSource.ZombieDrop && reason == "death-cache")
                        Logger.Log("[AutoCleanup] ZombieDrop classified by death-cache");
                    else if (reason == "fallback")
                        Logger.Log("[AutoCleanup] ZombieDrop fallback failed -> PlayerDrop");
                }

                int seconds = source == DropSource.ZombieDrop
                    ? cfg.ZombieDropSeconds
                    : cfg.PlayerDropSeconds;

                float now = Time.realtimeSinceStartup;
                _tracked[data.instanceID] = new TrackedDrop
                {
                    InstanceID = data.instanceID,
                    Source     = source,
                    RegionX    = rx,
                    RegionY    = ry,
                    SpawnTime  = now,
                    ExpireTime = now + seconds,
                };

                if (cfg.DebugLogs)
                    Logger.Log(string.Format(
                        "[AutoCleanup] Registered {0} -> delete in {1}s", source, seconds));
            }
            catch (Exception ex)
            {
                Logger.LogException(ex, "[AutoCleanup] RegisterDrop failed");
            }
        }

        /// <summary>
        /// The just-added drop owns the global-max instanceID, so we return the
        /// ItemData with the highest instanceID in the 3x3 region block around
        /// the drop point (covers ItemManager.dropItem's wideSpread nudging the
        /// item into a neighbouring region), along with its real region coords.
        /// </summary>
        private static ItemData FindNewestDrop(Vector3 point, out byte outX, out byte outY)
        {
            outX = 0;
            outY = 0;

            byte cx, cy;
            if (!Regions.tryGetCoordinate(point, out cx, out cy))
                return null;

            ItemData best = null;
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    int nx = cx + dx;
                    int ny = cy + dy;
                    if (nx < 0 || ny < 0 || nx >= Regions.WORLD_SIZE || ny >= Regions.WORLD_SIZE)
                        continue;

                    ItemRegion region = ItemManager.regions[nx, ny];
                    if (region == null) continue;

                    List<ItemData> items = region.items;
                    for (int i = 0; i < items.Count; i++)
                    {
                        ItemData d = items[i];
                        if (d == null) continue;
                        if (best == null || d.instanceID > best.instanceID)
                        {
                            best = d;
                            outX = (byte)nx;
                            outY = (byte)ny;
                        }
                    }
                }
            }
            return best;
        }

        // ---- ZombieDrop classification (3-tier, no Harmony) -----------------
        //
        // Stack signatures and JIT inlining can hide the expected frame, so we
        // use a layered fallback:
        //   1. stack contains the SDG.Unturned.Zombie type            -> stack
        //   2. stack contains ZombieManager + a drop method
        //      (dropLoot / askDropItem)                               -> stack
        //   3. the drop appears near a recently-cached zombie death    -> death-cache
        //   else                                                       -> PlayerDrop
        //
        // The death cache (tier 3) is fed by DamageTool.damageZombieRequested
        // below, so we never need a Harmony patch.

        private struct ZombieDeath
        {
            public Vector3 Position;
            public float Time;
        }

        private static readonly Dictionary<int, ZombieDeath> _recentZombieDeaths =
            new Dictionary<int, ZombieDeath>();

        private const float ZombieDeathTtl = 2f;            // expire after 2s (spec)
        private const float ZombieDeathRadiusSqr = 8f * 8f; // "nearby" loot radius

        /// <summary>
        /// Attribute a drop to a zombie or a player. <paramref name="reason"/>
        /// reports which tier decided it: "stack", "death-cache", or "fallback".
        /// </summary>
        private static DropSource ClassifySource(Vector3 dropPoint, out string reason)
        {
            // Tier 1 + 2: inspect the live call stack (onItemDropAdded is raised
            // synchronously inside the drop call, so the origin is still on it).
            try
            {
                StackTrace st = new StackTrace(false);
                bool hasZombieType = false;
                bool hasZombieManager = false;
                bool hasDropMethod = false;

                for (int i = 0; i < st.FrameCount; i++)
                {
                    MethodBase m = st.GetFrame(i).GetMethod();
                    if (m == null) continue;

                    Type dt = m.DeclaringType;
                    if (dt != null)
                    {
                        string fullName = dt.FullName;
                        if (fullName == "SDG.Unturned.Zombie")
                            hasZombieType = true; // tier 1
                        else if (fullName != null &&
                                 fullName.IndexOf("ZombieManager", StringComparison.Ordinal) >= 0)
                            hasZombieManager = true;
                    }

                    string name = m.Name;
                    if (name == "dropLoot" || name == "askDropItem")
                        hasDropMethod = true;
                }

                if (hasZombieType || (hasZombieManager && hasDropMethod))
                {
                    reason = "stack";
                    return DropSource.ZombieDrop;
                }
            }
            catch { /* fall through */ }

            // Tier 3: a zombie died near here within the TTL window.
            if (MatchesRecentZombieDeath(dropPoint))
            {
                reason = "death-cache";
                return DropSource.ZombieDrop;
            }

            reason = "fallback";
            return DropSource.PlayerDrop;
        }

        /// <summary>
        /// Records a zombie that is about to die (lethal damage), keyed by its
        /// transform instance id. Pure heuristic; only used to tag nearby loot.
        /// </summary>
        private void OnZombieDamageRequested(ref DamageZombieParameters parameters, ref bool shouldAllow)
        {
            try
            {
                if (!shouldAllow) return;
                Zombie z = parameters.zombie;
                if (z == null || z.isDead || z.transform == null) return;

                float incoming = parameters.damage * parameters.times;
                if (incoming < GetZombieHealth(z)) return; // not lethal -> ignore

                _recentZombieDeaths[z.transform.GetInstanceID()] = new ZombieDeath
                {
                    Position = z.transform.position,
                    Time     = Time.realtimeSinceStartup,
                };
            }
            catch { /* never let classification break combat */ }
        }

        // Zombie.health is a non-public field; read it by reflection. Returns
        // int.MaxValue if it can't be read, so we fail safe (skip caching that
        // hit) rather than over-tagging every zombie that takes damage.
        private static FieldInfo _zombieHealthField;
        private static bool _zombieHealthResolved;

        private static int GetZombieHealth(Zombie z)
        {
            try
            {
                if (!_zombieHealthResolved)
                {
                    _zombieHealthField = typeof(Zombie).GetField("health",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    _zombieHealthResolved = true;
                }
                if (_zombieHealthField != null)
                    return Convert.ToInt32(_zombieHealthField.GetValue(z));
            }
            catch { /* fall through */ }
            return int.MaxValue;
        }

        /// <summary>True if a cached zombie death is within range + TTL of the
        /// drop point. Also prunes expired cache entries.</summary>
        private static bool MatchesRecentZombieDeath(Vector3 dropPoint)
        {
            if (_recentZombieDeaths.Count == 0) return false;

            float now = Time.realtimeSinceStartup;
            bool found = false;
            List<int> stale = null;

            foreach (KeyValuePair<int, ZombieDeath> kv in _recentZombieDeaths)
            {
                if (now - kv.Value.Time > ZombieDeathTtl)
                {
                    if (stale == null) stale = new List<int>();
                    stale.Add(kv.Key);
                    continue;
                }
                if ((kv.Value.Position - dropPoint).sqrMagnitude <= ZombieDeathRadiusSqr)
                    found = true;
            }

            if (stale != null)
                for (int i = 0; i < stale.Count; i++)
                    _recentZombieDeaths.Remove(stale[i]);

            return found;
        }

        // ---------------------------------------------------------------------
        //  Cleanup loop
        // ---------------------------------------------------------------------
        private void CleanupTick()
        {
            RunCleanup();
        }

        /// <summary>
        /// Removes every EXPIRED tracked drop (requirement 4). Missing/invalid
        /// references are skipped safely and their tracking entry is removed.
        /// Returns the number of items actually deleted.
        /// </summary>
        public int RunCleanup()
        {
            int deleted = 0;
            try
            {
                if (_tracked.Count == 0)
                    return 0;

                AutoCleanupConfiguration cfg = Configuration.Instance;
                float now = Time.realtimeSinceStartup;

                // Snapshot expired keys first so we don't mutate while iterating.
                List<uint> expired = new List<uint>();
                foreach (KeyValuePair<uint, TrackedDrop> kv in _tracked)
                    if (now >= kv.Value.ExpireTime)
                        expired.Add(kv.Key);

                for (int i = 0; i < expired.Count; i++)
                {
                    uint id = expired[i];
                    TrackedDrop t = _tracked[id];
                    _tracked.Remove(id); // requirement 4: drop tracking entry regardless

                    if (TryDestroy(t))
                    {
                        deleted++;
                        if (cfg.DebugLogs)
                            Logger.Log("[AutoCleanup] Deleted expired item");
                    }
                    else if (cfg.DebugLogs)
                    {
                        Logger.Log("[AutoCleanup] Skipped missing/invalid item");
                    }
                }

                if (deleted > 0)
                    Logger.Log(string.Format(
                        "[AutoCleanup] Cleanup removed {0} expired drop(s); tracking={1}",
                        deleted, _tracked.Count));
            }
            catch (Exception ex)
            {
                Logger.LogException(ex, "[AutoCleanup] CleanupTick failed");
            }
            return deleted;
        }

        /// <summary>
        /// Destroys one tracked drop on the server and replicates the removal to
        /// every client. Returns false (no-op) if the item no longer exists.
        /// </summary>
        private static bool TryDestroy(TrackedDrop t)
        {
            try
            {
                if (t.RegionX >= Regions.WORLD_SIZE || t.RegionY >= Regions.WORLD_SIZE)
                    return false;

                ItemRegion region = ItemManager.regions[t.RegionX, t.RegionY];
                if (region == null) return false;

                // Confirm the item still exists (it may have been picked up).
                List<ItemData> items = region.items;
                bool exists = false;
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i] != null && items[i].instanceID == t.InstanceID)
                    {
                        exists = true;
                        break;
                    }
                }
                if (!exists) return false;

                return SendDestroy(t.RegionX, t.RegionY, t.InstanceID);
            }
            catch
            {
                return false;
            }
        }

        // ---------------------------------------------------------------------
        //  Replicated single-item destroy.
        //
        //  ItemManager.SendDestroyItem (the ClientStaticMethod that removes an
        //  item on the server AND tells every client) is internal to
        //  Assembly-CSharp, so we bind to it once by reflection and invoke its
        //  InvokeAndLoopback(ENetReliability, IEnumerable<ITransportConnection>,
        //  byte x, byte y, uint instanceID, bool shouldPlayEffect) overload.
        // ---------------------------------------------------------------------
        private static object _sendDestroyObj;
        private static MethodInfo _invokeAndLoopback;
        private static bool _bindReady;
        private static bool _bindFailed;

        private static bool EnsureDestroyBinding()
        {
            if (_bindReady) return true;
            if (_bindFailed) return false;
            try
            {
                FieldInfo field = typeof(ItemManager).GetField("SendDestroyItem",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                _sendDestroyObj = field != null ? field.GetValue(null) : null;
                if (_sendDestroyObj == null) { _bindFailed = true; return false; }

                foreach (MethodInfo mi in _sendDestroyObj.GetType().GetMethods())
                {
                    if (mi.Name != "InvokeAndLoopback") continue;
                    ParameterInfo[] ps = mi.GetParameters();
                    if (ps.Length == 6 && ps[1].ParameterType.Name == "IEnumerable`1")
                    {
                        _invokeAndLoopback = mi;
                        break;
                    }
                }
                if (_invokeAndLoopback == null) { _bindFailed = true; return false; }

                _bindReady = true;
                return true;
            }
            catch
            {
                _bindFailed = true;
                return false;
            }
        }

        private static bool SendDestroy(byte x, byte y, uint instanceID)
        {
            if (!EnsureDestroyBinding()) return false;
            object connections = Provider.GatherRemoteClientConnections();
            _invokeAndLoopback.Invoke(_sendDestroyObj, new object[]
            {
                ENetReliability.Reliable, connections, x, y, instanceID, false
            });
            return true;
        }
    }

    // -------------------------------------------------------------------------
    //  Harmony capture point.
    //
    //  ItemManager.dropItem is the server-side function that spawns every real
    //  drop (player + zombie + death). The onItemDropAdded event does NOT fire
    //  on a dedicated server, so we postfix dropItem instead. The postfix runs
    //  inside the same call stack as the originating game code, so stack-based
    //  classification (tiers 1/2) still works.
    //
    //  Original signature:
    //    dropItem(Item item, Vector3 point, bool playEffect, bool isDropped, bool wideSpread)
    // -------------------------------------------------------------------------
    [HarmonyPatch(typeof(ItemManager), nameof(ItemManager.dropItem))]
    internal static class DropItemPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Vector3 point, bool isDropped)
        {
            AutoCleanup plugin = AutoCleanup.Instance;
            if (plugin != null)
                plugin.RegisterDrop(point, isDropped);
        }
    }
}
