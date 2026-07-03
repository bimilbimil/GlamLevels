using System;
using System.Collections.Generic;
using Dalamud.Configuration;
using Dalamud.Plugin;

namespace GlamLevels.Core
{
    [Serializable]
    public class ModPriorityEntry
    {
        public int Mod { get; set; }       // index into Configuration.ModIndex
        public int Priority { get; set; }
    }

    [Serializable]
    public class DesignSnapshot
    {
        public string Collection { get; set; } = "Default";
        public string CollectionGuid { get; set; } = null;
        public string DesignGuid { get; set; } = null;
        // MD5 hash of equipment ItemIds at save time — used for identification when disk matching fails
        public string StateHash { get; set; } = null;
        // Whether MainHand/OffHand were included when StateHash was computed.
        // Defaults to false (weapons excluded) — only set to true for designs where the weapon matters.
        public bool IncludeWeaponsInHash { get; set; } = false;
        // Non-zero priority mods only — all others were 0 at save time
        public List<ModPriorityEntry> Priorities { get; set; } = new();
        // Indices (into ModIndex) of every mod that existed when this snapshot was taken.
        // Mods whose index is NOT here were installed after the snapshot — set to -999 on restore.
        public List<int> KnownMods { get; set; } = new();
        public long CapturedAt { get; set; }
    }

    [Serializable]
    public class Configuration : IPluginConfiguration
    {
        public int Version { get; set; } = 4;

        // When true, MainHand and OffHand slots are excluded from the equipment hash.
        // Most designs don't set weapon slots, so including them causes hash drift when
        // the player switches jobs between sessions.
        public bool IgnoreWeaponSlotsInHash { get; set; } = true;

        // Global append-only list of mod directories. Snapshots reference mods by index.
        // Never reorder or remove entries — indices must stay stable.
        public List<string> ModIndex { get; set; } = new();

        public Dictionary<string, DesignSnapshot> Snapshots { get; set; } = new();

        [NonSerialized]
        private Dictionary<string, int> _modLookup;

        [NonSerialized]
        public IDalamudPluginInterface PluginInterface;

        public void Initialize(IDalamudPluginInterface pluginInterface)
        {
            PluginInterface = pluginInterface;

            if (Version < 2)
            {
                // Old format stored full strings; incompatible — start clean
                Snapshots.Clear();
                ModIndex.Clear();
                Version = 2;
            }

            if (Version < 3)
            {
                // StateHash was computed including sentinel ItemId values (~4 billion) that
                // Glamourer normalizes differently between sessions. Clear all hashes so they
                // get recomputed with the new sentinel-filtering algorithm on next apply.
                foreach (var snap in Snapshots.Values)
                    snap.StateHash = null;
                Version = 3;
            }

            if (Version < 4)
            {
                // StateHash previously included MainHand/OffHand slots, which change when the
                // player switches jobs. Clear all hashes so they get recomputed without weapon
                // slots on next apply (IgnoreWeaponSlotsInHash now defaults to true).
                foreach (var snap in Snapshots.Values)
                    snap.StateHash = null;
                Version = 4;
            }

            _modLookup = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < ModIndex.Count; i++)
                _modLookup[ModIndex[i]] = i;
        }

        // Returns the index for a mod directory, adding it to the global index if new.
        public int GetOrAddModIndex(string modDir)
        {
            if (_modLookup.TryGetValue(modDir, out var idx)) return idx;
            idx = ModIndex.Count;
            ModIndex.Add(modDir);
            _modLookup[modDir] = idx;
            return idx;
        }

        public void Save()
        {
            PluginInterface?.SavePluginConfig(this);
        }
    }
}
