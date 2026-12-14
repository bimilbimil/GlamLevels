using System;
using System.Collections.Generic;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace GlamLevels.Services
{
    public class PenumbraIpc
    {
        // PenumbraApiEc values used by this plugin (Penumbra.Api.Enums.PenumbraApiEc)
        public const int EcSuccess = 0;
        public const int EcNothingChanged = 1;
        public const int EcCollectionMissing = 2;
        public const int EcModMissing = 3;

        // ApiCollectionType.Default — the base collection everyone falls back to
        private const byte CollectionTypeDefault = 224;
        // RedrawType.Redraw
        private const int RedrawTypeRedraw = 0;

        private readonly IDalamudPluginInterface _pi;
        private readonly IPluginLog _log;

        public PenumbraIpc(IDalamudPluginInterface pi, IPluginLog log)
        {
            _pi = pi;
            _log = log;
        }

        public bool IsAvailable()
        {
            try
            {
                _pi.GetIpcSubscriber<(int, int)>("Penumbra.ApiVersion.V5").InvokeFunc();
                return true;
            }
            catch { return false; }
        }

        public List<(string Dir, string Name)> GetMods()
        {
            try
            {
                var raw = _pi.GetIpcSubscriber<Dictionary<string, string>>("Penumbra.GetModList").InvokeFunc();
                var result = new List<(string, string)>();
                foreach (var kv in raw) result.Add((kv.Key, kv.Value));
                return result;
            }
            catch (Exception ex)
            {
                _log.Error(ex, "[GlamLevels] Penumbra.GetModList failed");
                return new List<(string, string)>();
            }
        }

        // Returns the Guid+Name of the collection Penumbra uses for the local player (object index 0).
        public (Guid Id, string Name) GetPlayerCollectionInfo()
        {
            try
            {
                var (valid, _, collection) = _pi
                    .GetIpcSubscriber<int, (bool, bool, (Guid, string))>("Penumbra.GetCollectionForObject.V5")
                    .InvokeFunc(0);
                return valid ? collection : GetDefaultCollectionInfo();
            }
            catch { return GetDefaultCollectionInfo(); }
        }

        private (Guid Id, string Name) GetDefaultCollectionInfo()
        {
            try
            {
                var collection = _pi
                    .GetIpcSubscriber<byte, (Guid, string)?>("Penumbra.GetCollection")
                    .InvokeFunc(CollectionTypeDefault);
                return collection ?? (Guid.Empty, "Default");
            }
            catch { return (Guid.Empty, "Default"); }
        }

        // Resolves a collection name (or GUID string) to its Guid for V5 endpoints.
        public Guid ResolveCollectionGuid(string identifier)
        {
            if (string.IsNullOrEmpty(identifier)) return Guid.Empty;
            try
            {
                var matches = _pi.GetIpcSubscriber<string, List<(Guid, string)>>("Penumbra.GetCollectionsByIdentifier").InvokeFunc(identifier);
                return matches?.Count > 0 ? matches[0].Item1 : Guid.Empty;
            }
            catch { return Guid.Empty; }
        }

        // Current name of a collection, or null if it no longer exists.
        public string GetCollectionName(Guid collectionId)
        {
            try
            {
                var all = _pi.GetIpcSubscriber<Dictionary<Guid, string>>("Penumbra.GetCollections.V5").InvokeFunc();
                return all != null && all.TryGetValue(collectionId, out var name) ? name : null;
            }
            catch { return null; }
        }

        // Settings of every mod that has settings in the collection, in one call. Values come from
        // the collection's own or inherited settings. By default temporary settings (e.g. applied by
        // Glamourer for a design's mods) are ignored, since TrySetModPriority only ever writes the
        // non-temporary value; with ignoreTemporary=false the effective values are returned instead.
        // Mods without any settings are absent. Returns null if the call failed.
        public Dictionary<string, (bool Enabled, int Priority, bool Inherited, bool Temporary)> GetAllModSettings(Guid collectionId, bool ignoreTemporary = true)
        {
            try
            {
                var (ec, settings) = _pi
                    .GetIpcSubscriber<Guid, bool, bool, int, (int, Dictionary<string, (bool, int, Dictionary<string, List<string>>, bool, bool)>)>
                    ("Penumbra.GetAllModSettings")
                    .InvokeFunc(collectionId, false, ignoreTemporary, 0);

                if (ec != EcSuccess || settings == null)
                {
                    _log.Warning("[GlamLevels] GetAllModSettings returned ec={Ec} for collection {Id}", ec, collectionId);
                    return null;
                }

                var result = new Dictionary<string, (bool, int, bool, bool)>(settings.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var (dir, (enabled, priority, _, inherited, temporary)) in settings)
                    result[dir] = (enabled, priority, inherited, temporary);
                return result;
            }
            catch (Exception ex)
            {
                _log.Warning(ex, "[GlamLevels] GetAllModSettings failed");
                return null;
            }
        }

        // V5: takes Guid, returns int (0=Success, 1=NothingChanged, other=error).
        public int SetModPriority(Guid collectionId, string modDir, int priority)
        {
            try
            {
                return _pi
                    .GetIpcSubscriber<Guid, string, string, int, int>("Penumbra.TrySetModPriority.V5")
                    .InvokeFunc(collectionId, modDir, "", priority);
            }
            catch (Exception ex)
            {
                _log.Warning(ex, "[GlamLevels] SetModPriority exception for {Dir}", modDir);
                return -1;
            }
        }

        // Redraws the local player so priority changes become visible.
        public void RedrawPlayer()
        {
            try
            {
                _pi.GetIpcSubscriber<int, int, object>("Penumbra.RedrawObject.V5").InvokeAction(0, RedrawTypeRedraw);
            }
            catch (Exception ex)
            {
                _log.Warning(ex, "[GlamLevels] RedrawObject failed");
            }
        }
    }
}
