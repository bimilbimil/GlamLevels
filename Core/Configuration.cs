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
        // Glamourer design this snapshot belongs to — the primary way snapshots are matched
        public string DesignGuid { get; set; } = null;
        // MD5 of the player's equipment ItemIds (weapons excluded) at the last apply.
        // Fallback identification for when the applied design can't be determined uniquely.
        public string StateHash { get; set; } = null;
        // Legacy (config version < 5): whether weapons were included in StateHash. Always false now.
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
        public int Version { get; set; } = 5;

        // Redraw the player through Penumbra after a fix so the restored priorities show immediately
        public bool RedrawAfterFix { get; set; } = true;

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
                // slots on next apply.
                foreach (var snap in Snapshots.Values)
                    snap.StateHash = null;
                Version = 4;
            }

            if (Version < 5)
            {
                // The per-design weapon fingerprint option is gone: weapons are never part of the
                // hash now. Hashes computed with weapons can't match anymore, so clear them — they
                // are refilled on the next apply of a design linked by GUID.
                foreach (var snap in Snapshots.Values)
                {
                    if (!snap.IncludeWeaponsInHash) continue;
                    snap.IncludeWeaponsInHash = false;
                    snap.StateHash = null;
                }
                Version = 5;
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
