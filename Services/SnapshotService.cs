using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using GlamLevels.Core;

namespace GlamLevels.Services
{
    public enum RenameResult { Renamed, NotFound, NameTaken }

    public enum IdentifyResult { Identified, Merged, NotFound }

    public class SnapshotService
    {
        private readonly Configuration _config;
        private readonly PenumbraIpc _penumbra;
        private readonly IPluginLog _log;
        private readonly IChatGui _chat;

        // Priority assigned to mods that didn't exist when a snapshot was taken,
        // pushing them below everything so they can't conflict with the design.
        private const int NewModPriority = -999;

        // Snapshot of the design the player applied most recently this session. The state drifts
        // from the design after gear or job changes, so this is the fallback for "fix the current design".
        // Kept in sync when snapshots are renamed, merged or deleted.
        public string LastAppliedKey { get; set; }

        public SnapshotService(Configuration config, PenumbraIpc penumbra, IPluginLog log, IChatGui chat)
        {
            _config = config;
            _penumbra = penumbra;
            _log = log;
            _chat = chat;
        }

        // Finds the snapshot belonging to the design the player has applied, linking or
        // refreshing its fingerprint along the way. Returns null if no snapshot matches.
        public string FindForDesign(DesignMatch match, string stateHash)
        {
            if (match.Guid == Guid.Empty)
            {
                // Design unknown or ambiguous: fall back to the equipment fingerprint
                return FindKeyByStateHash(stateHash, unlinkedOnly: false);
            }

            var key = FindKeyByDesignGuid(match.Guid);
            if (key != null)
            {
                RefreshFingerprint(key, match.Guid, stateHash);
                return key;
            }

            // A snapshot with the design's name that isn't linked yet (e.g. after a fingerprint reset)
            if (_config.Snapshots.TryGetValue(match.Name, out var named) && string.IsNullOrEmpty(named.DesignGuid))
            {
                RefreshFingerprint(match.Name, match.Guid, stateHash);
                return match.Name;
            }

            // An unlinked snapshot auto-saved for this look before the design could be identified
            key = FindKeyByStateHash(stateHash, unlinkedOnly: true);
            if (key != null)
            {
                Identify(key, match.Guid, match.Name, out var newKey);
                _chat.Print($"[GlamLevels] Linked \"{key}\" to design \"{match.Name}\".");
                return newKey;
            }

            return null;
        }

        // unlinkedOnly skips snapshots tied to a design GUID: when the applied design is known,
        // a GUID-linked snapshot must be found by its GUID, not by a fingerprint it may share.
        public string FindKeyByStateHash(string stateHash, bool unlinkedOnly)
        {
            if (string.IsNullOrEmpty(stateHash)) return null;
            foreach (var (key, snap) in _config.Snapshots)
            {
                if (unlinkedOnly && !string.IsNullOrEmpty(snap.DesignGuid)) continue;
                if (snap.StateHash == stateHash) return key;
            }
            return null;
        }

        public string FindKeyByDesignGuid(Guid designGuid)
        {
            if (designGuid == Guid.Empty) return null;
            var guidStr = designGuid.ToString();
            foreach (var (key, snap) in _config.Snapshots)
                if (snap.DesignGuid == guidStr) return key;
            return null;
        }

        // `name`, or `name (2)`, `name (3)`... if taken. Glamourer design names aren't unique.
        public string UniqueName(string name)
        {
            if (!_config.Snapshots.ContainsKey(name)) return name;
            for (var i = 2; ; i++)
            {
                var candidate = $"{name} ({i})";
                if (!_config.Snapshots.ContainsKey(candidate)) return candidate;
            }
        }

        // Called once the snapshot's design is known for certain: links the GUID if missing and
        // stores the current fingerprint, so the fallback matching stays accurate.
        private void RefreshFingerprint(string key, Guid designGuid, string stateHash)
        {
            if (!_config.Snapshots.TryGetValue(key, out var snap)) return;
            var changed = false;
            if (!string.IsNullOrEmpty(stateHash) && snap.StateHash != stateHash)
            {
                snap.StateHash = stateHash;
                changed = true;
            }
            if (string.IsNullOrEmpty(snap.DesignGuid) && designGuid != Guid.Empty)
            {
                snap.DesignGuid = designGuid.ToString();
                changed = true;
            }
            if (changed)
            {
                _config.Save();
                _log.Debug("[GlamLevels] Refreshed fingerprint for '{Key}'", key);
            }
        }

        // Captures the current priorities of every mod in the collection under `name`.
        // When overwriting an existing snapshot, a design GUID / state hash that isn't
        // provided is kept from the existing snapshot rather than cleared.
        public bool Save(string name, Guid collectionId, string collectionName, Guid designGuid = default, string stateHash = null, bool silent = false)
        {
            if (collectionId == Guid.Empty)
            {
                if (!silent)
                    _chat.Print("[GlamLevels] No Penumbra collection found for your character — is Penumbra installed and enabled?");
                return false;
            }

            var mods = _penumbra.GetMods();
            if (mods.Count == 0)
            {
                if (!silent)
                    _chat.Print("[GlamLevels] Could not reach Penumbra — is it installed and enabled?");
                return false;
            }

            // One call for every mod's priority; null means the collection couldn't be read
            // (deleted, or a temporary collection), in which case recording 0s would be wrong.
            var settings = _penumbra.GetAllModSettings(collectionId);
            if (settings == null)
            {
                if (!silent)
                    _chat.Print($"[GlamLevels] Could not read mod settings from collection [{collectionName}]. Temporary collections can't be snapshotted.");
                return false;
            }

            var entries = new List<ModPriorityEntry>();
            var knownMods = new List<int>();

            foreach (var (dir, _) in mods)
            {
                var idx = _config.GetOrAddModIndex(dir);
                knownMods.Add(idx);
                // Mods without settings anywhere are absent from the result and count as priority 0
                if (settings.TryGetValue(dir, out var s) && s.Priority != 0)
                    entries.Add(new ModPriorityEntry { Mod = idx, Priority = s.Priority });
            }

            _config.Snapshots.TryGetValue(name, out var existing);
            _config.Snapshots[name] = new DesignSnapshot
            {
                Collection = collectionName,
                CollectionGuid = collectionId.ToString(),
                DesignGuid = designGuid != Guid.Empty ? designGuid.ToString() : existing?.DesignGuid,
                StateHash = stateHash ?? existing?.StateHash,
                Priorities = entries,
                KnownMods = knownMods,
                CapturedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            };
            _config.Save();

            if (!silent)
                _chat.Print($"[GlamLevels] Saved \"{name}\": {entries.Count} non-default priorities, {knownMods.Count} mods tracked (collection: {collectionName}).");
            return true;
        }

        // Re-captures priorities for an existing snapshot from the player's current collection,
        // keeping its identity (design GUID and fingerprint).
        public bool UpdatePriorities(string key, Guid collectionId, string collectionName)
        {
            if (!_config.Snapshots.ContainsKey(key))
            {
                _chat.Print($"[GlamLevels] No snapshot named \"{key}\".");
                return false;
            }
            return Save(key, collectionId, collectionName);
        }

        public bool Restore(string name, bool redraw)
        {
            if (!_config.Snapshots.TryGetValue(name, out var snapshot))
            {
                _chat.Print($"[GlamLevels] No snapshot found for \"{name}\".");
                return false;
            }

            Guid collectionId;
            if (!string.IsNullOrEmpty(snapshot.CollectionGuid) && Guid.TryParse(snapshot.CollectionGuid, out var parsed))
                collectionId = parsed;
            else
                collectionId = _penumbra.ResolveCollectionGuid(snapshot.Collection);

            var collectionName = collectionId != Guid.Empty ? _penumbra.GetCollectionName(collectionId) : null;
            if (collectionName == null)
            {
                _chat.Print($"[GlamLevels] Cannot find collection \"{snapshot.Collection}\" — was it deleted? Use Update to re-save this design with your current collection.");
                return false;
            }

            // Current non-temporary settings: the values TrySetModPriority actually changes
            var current = _penumbra.GetAllModSettings(collectionId);
            if (current == null)
            {
                _chat.Print($"[GlamLevels] Could not read mod settings from collection [{collectionName}].");
                return false;
            }

            var installed = _penumbra.GetMods();
            if (installed.Count == 0)
            {
                _chat.Print("[GlamLevels] Could not reach Penumbra — is it installed and enabled?");
                return false;
            }

            var (playerCollectionId, playerCollectionName) = _penumbra.GetPlayerCollectionInfo();
            if (playerCollectionId != collectionId)
                _chat.Print($"[GlamLevels] Note: this design was saved with collection [{collectionName}], but your character currently uses [{playerCollectionName}].");

            _chat.Print($"[GlamLevels] Restoring \"{name}\" using collection [{collectionName}]...");

            var saved = new Dictionary<int, int>();
            foreach (var e in snapshot.Priorities) saved[e.Mod] = e.Priority;

            // Indices of every mod that existed when the snapshot was taken
            var knownAtSaveTime = new HashSet<int>(snapshot.KnownMods);
            bool hasKnownMods = knownAtSaveTime.Count > 0;

            int TargetFor(int idx)
            {
                if (saved.TryGetValue(idx, out var savedPriority)) return savedPriority;
                if (hasKnownMods && !knownAtSaveTime.Contains(idx)) return NewModPriority; // installed after the snapshot
                return 0;
            }

            int restored = 0, reset = 0, excluded = 0, failed = 0;
            int firstFailEc = 0;
            string firstFailDir = null;
            var installedIndices = new HashSet<int>();

            foreach (var (dir, _) in installed)
            {
                var idx = _config.GetOrAddModIndex(dir);
                installedIndices.Add(idx);

                // Only enabled mods affect what renders. Leaving disabled and unconfigured mods alone
                // avoids creating settings entries for them, which would also break inheritance.
                if (!current.TryGetValue(dir, out var cur) || !cur.Enabled) continue;

                var target = TargetFor(idx);
                if (cur.Priority == target) continue;

                var ec = _penumbra.SetModPriority(collectionId, dir, target);
                if (ec == PenumbraIpc.EcSuccess || ec == PenumbraIpc.EcNothingChanged)
                {
                    if (saved.ContainsKey(idx)) restored++;
                    else if (target == NewModPriority) excluded++;
                    else reset++;
                }
                else
                {
                    if (firstFailDir == null) { firstFailDir = dir; firstFailEc = ec; }
                    failed++;
                }
            }

            int missing = 0;
            foreach (var idx in saved.Keys)
                if (!installedIndices.Contains(idx)) missing++;

            var changed = restored + reset + excluded;
            var msg = changed == 0 && failed == 0
                ? $"[GlamLevels] \"{name}\" is already up to date — no priorities needed changing"
                : $"[GlamLevels] Restored \"{name}\": {restored} set, {reset} reset to 0";
            if (excluded > 0) msg += $", {excluded} new mods pushed to {NewModPriority}";
            if (missing > 0) msg += $", {missing} saved mods no longer installed";
            if (failed > 0) msg += $", {failed} failed (first: ec={firstFailEc} [{firstFailDir}])";
            _chat.Print(msg + ".");

            if (changed > 0)
            {
                var overridden = CountTemporaryOverrides(collectionId, TargetFor);
                if (overridden > 0)
                    _chat.Print($"[GlamLevels] {overridden} of these mods have temporary settings (e.g. from a Glamourer design's mod associations) that still override their priority. Re-apply the design in Glamourer to refresh them.");

                if (redraw)
                    _penumbra.RedrawPlayer();
            }

            return failed == 0;
        }

        // Counts enabled mods whose effective (temporary-inclusive) priority still differs from
        // the restored target — those changes stay invisible until the temporary settings go away.
        private int CountTemporaryOverrides(Guid collectionId, Func<int, int> targetFor)
        {
            var effective = _penumbra.GetAllModSettings(collectionId, ignoreTemporary: false);
            if (effective == null) return 0;

            var count = 0;
            foreach (var (dir, s) in effective)
                if (s.Temporary && s.Enabled && s.Priority != targetFor(_config.GetOrAddModIndex(dir)))
                    count++;
            return count;
        }

        public IReadOnlyDictionary<string, DesignSnapshot> GetAll() => _config.Snapshots;

        public bool Delete(string name)
        {
            if (!_config.Snapshots.Remove(name)) return false;
            if (LastAppliedKey == name) LastAppliedKey = null;
            _config.Save();
            return true;
        }

        public RenameResult Rename(string oldName, string newName)
        {
            if (!_config.Snapshots.TryGetValue(oldName, out var snapshot)) return RenameResult.NotFound;
            if (oldName == newName) return RenameResult.Renamed;
            if (_config.Snapshots.ContainsKey(newName)) return RenameResult.NameTaken;
            _config.Snapshots.Remove(oldName);
            _config.Snapshots[newName] = snapshot;
            if (LastAppliedKey == oldName) LastAppliedKey = newName;
            _config.Save();
            return RenameResult.Renamed;
        }

        // Links snapshot `key` to a Glamourer design so future applies match it by GUID, and names
        // it after the design. If an unlinked snapshot (or one for the same design) already has
        // that name, `key` is folded into it: the existing snapshot keeps its saved priorities and
        // takes over `key`'s fingerprint, and `key` is removed. That's how a date-named auto-save
        // gets merged back into the original after a fingerprint reset. If the name belongs to a
        // different design's snapshot, `key` gets a numbered name instead.
        public IdentifyResult Identify(string key, Guid designGuid, string designName, out string newKey)
        {
            newKey = key;
            if (!_config.Snapshots.TryGetValue(key, out var source)) return IdentifyResult.NotFound;
            var guidStr = designGuid != Guid.Empty ? designGuid.ToString() : null;

            if (key != designName && _config.Snapshots.TryGetValue(designName, out var target)
             && (string.IsNullOrEmpty(target.DesignGuid) || target.DesignGuid == guidStr))
            {
                if (!string.IsNullOrEmpty(source.StateHash))
                    target.StateHash = source.StateHash;
                target.DesignGuid ??= guidStr;
                _config.Snapshots.Remove(key);
                newKey = designName;
                if (LastAppliedKey == key) LastAppliedKey = newKey;
                _config.Save();
                return IdentifyResult.Merged;
            }

            if (guidStr != null)
                source.DesignGuid = guidStr;
            if (key != designName)
            {
                _config.Snapshots.Remove(key);
                newKey = UniqueName(designName);
                _config.Snapshots[newKey] = source;
                if (LastAppliedKey == key) LastAppliedKey = newKey;
            }
            _config.Save();
            return IdentifyResult.Identified;
        }

        // Clears the fingerprint (StateHash + DesignGuid) for a single snapshot so it
        // shows as unidentified (yellow) and can be re-identified after the next apply.
        public void ClearFingerprint(string name)
        {
            if (!_config.Snapshots.TryGetValue(name, out var snap)) return;
            snap.StateHash = null;
            snap.DesignGuid = null;
            _config.Save();
        }

        // Clears fingerprints for every snapshot — use after a Glamourer migration or when
        // all stored hashes are known to be stale.
        public void ClearAllFingerprints()
        {
            foreach (var snap in _config.Snapshots.Values)
            {
                snap.StateHash = null;
                snap.DesignGuid = null;
            }
            _config.Save();
        }

    }
}
