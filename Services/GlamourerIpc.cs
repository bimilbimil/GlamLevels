using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Newtonsoft.Json.Linq;

namespace GlamLevels.Services
{
    // Result of working out which Glamourer design the player's current state came from.
    // Guid is Empty when no design matched, or when several matched equally well (Candidates).
    public sealed record DesignMatch(Guid Guid, string Name, IReadOnlyList<string> Candidates)
    {
        public static readonly DesignMatch None = new(Guid.Empty, null, Array.Empty<string>());
        public bool IsAmbiguous => Candidates.Count > 1;
    }

    public class GlamourerIpc : IDisposable
    {
        // Glamourer registers its state events under the "Penumbra." prefix (the Glamourer.Api
        // LabelU8 constants say "Glamourer." but are not what gets registered).
        private const string EventLabel = "Penumbra.StateChangedWithType";
        // Glamourer.Api.Enums.StateChangeType — fired once per design application, after all slots changed
        private const int StateChangeTypeDesign = 9;
        private const int StateChangeTypeReset = 10;

        private readonly IDalamudPluginInterface _pi;
        private readonly IPluginLog _log;
        private readonly IChatGui _chat;
        private readonly Action<nint, int> _handler;

        public bool DebugMode { get; set; } = false;

        // Raised for every actor; the argument is the game object address.
        public event Action<nint> OnDesignApplied;
        public event Action<nint> OnStateReset;

        public GlamourerIpc(IDalamudPluginInterface pi, IPluginLog log, IChatGui chat)
        {
            _pi = pi;
            _log = log;
            _chat = chat;
            _handler = OnStateChanged;
            Subscribe();
        }

        private void Subscribe()
        {
            try
            {
                _pi.GetIpcSubscriber<nint, int, object>(EventLabel).Subscribe(_handler);
                _log.Info("[GlamLevels] Subscribed to {Label}", EventLabel);
            }
            catch (Exception ex)
            {
                _log.Warning(ex, "[GlamLevels] Could not subscribe to {Label}", EventLabel);
            }
        }

        private void OnStateChanged(nint objectPtr, int changeType)
        {
            if (changeType == StateChangeTypeDesign)
                OnDesignApplied?.Invoke(objectPtr);
            else if (changeType == StateChangeTypeReset)
                OnStateReset?.Invoke(objectPtr);
        }

        public bool IsAvailable()
        {
            try
            {
                _pi.GetIpcSubscriber<(int, int)>("Glamourer.ApiVersion.V2").InvokeFunc();
                return true;
            }
            catch { return false; }
        }

        // GUID → display name for every design. Empty if Glamourer is unavailable —
        // callers must not treat that as "every design was deleted".
        public Dictionary<Guid, string> GetAllDesignNames()
        {
            try
            {
                return _pi.GetIpcSubscriber<Dictionary<Guid, string>>("Glamourer.GetDesignList.V2").InvokeFunc()
                    ?? new Dictionary<Guid, string>();
            }
            catch { return new Dictionary<Guid, string>(); }
        }

        // Glamourer's current state for the local player (object index 0), or null if unavailable.
        public JObject GetPlayerState()
        {
            try
            {
                var (ec, state) = _pi
                    .GetIpcSubscriber<int, uint, (int, JObject)>("Glamourer.GetState")
                    .InvokeFunc(0, 0u);
                if (ec != 0 || state == null)
                {
                    _log.Debug("[GlamLevels] GetState returned ec={Ec}, null state={Null}", ec, state == null);
                    return null;
                }
                return state;
            }
            catch (Exception ex)
            {
                _log.Warning(ex, "[GlamLevels] GetState failed");
                return null;
            }
        }

        // MD5 of the state's equipment ItemIds, weapons excluded (they depend on the current job).
        // "Nothing"/smallclothes ids (>= 1,000,000,000) are left out. Keep this algorithm stable:
        // changing it invalidates every stored StateHash.
        public static string ComputeStateHash(JObject state)
        {
            if (state?["Equipment"] is not JObject equipment) return null;
            var sorted = new SortedDictionary<string, long>(StringComparer.Ordinal);
            foreach (var prop in equipment.Properties())
            {
                if (IsWeaponSlot(prop.Name)) continue;
                var itemId = (prop.Value as JObject)?["ItemId"]?.Value<long>() ?? 0;
                if (itemId > 0 && itemId < 1_000_000_000L)
                    sorted[prop.Name] = itemId;
            }
            if (sorted.Count == 0) return null;
            var raw = string.Join(";", sorted.Select(kv => $"{kv.Key}:{kv.Value}"));
            var bytes = System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(raw));
            return Convert.ToHexString(bytes);
        }

        // Works out which design the player's state came from by comparing it with every design.
        //
        // A design matches when every armour/accessory slot it applies has exactly the item in the
        // state. Weapons never disqualify a design: Glamourer skips a design's weapon when it
        // doesn't fit the current job, so the state keeps the job's own weapon. Among matching
        // designs, the one applying the most slots wins; matching dyes and glasses break ties,
        // then matching weapons. Equally good matches are reported as ambiguous.
        public DesignMatch IdentifyDesign(JObject state)
        {
            if (state?["Equipment"] is not JObject stateEquipment) return DesignMatch.None;
            var stateSlots = BySlot(stateEquipment);
            var stateBonus = BySlot(state["Bonus"] as JObject);

            var designs = GetAllDesignNames();
            var best = new List<(Guid Guid, string Name)>();
            var bestScore = (Armour: 0, Extra: 0, Weapons: 0);

            foreach (var (guid, name) in designs)
            {
                JObject design;
                try
                {
                    design = _pi.GetIpcSubscriber<Guid, JObject>("Glamourer.GetDesignJObject").InvokeFunc(guid);
                }
                catch { continue; }

                var score = ScoreDesign(design, stateSlots, stateBonus);
                if (score == null) continue;

                var cmp = score.Value.CompareTo(bestScore);
                if (cmp > 0)
                {
                    bestScore = score.Value;
                    best.Clear();
                    best.Add((guid, name));
                }
                else if (cmp == 0)
                {
                    best.Add((guid, name));
                }
            }

            if (DebugMode)
                _chat.Print($"[GlamLevels] Design match: {(best.Count == 0 ? "none" : string.Join(", ", best.Select(b => $"\"{b.Name}\"")))} "
                          + $"(armour={bestScore.Armour}, dyes/glasses={bestScore.Extra}, weapons={bestScore.Weapons}, checked {designs.Count})");

            if (best.Count == 1)
                return new DesignMatch(best[0].Guid, best[0].Name, new[] { best[0].Name });
            if (best.Count > 1)
                return new DesignMatch(Guid.Empty, null, best.Select(b => b.Name).ToList());
            return DesignMatch.None;
        }

        // Null when the design doesn't match the state (or applies no armour slots).
        private static (int Armour, int Extra, int Weapons)? ScoreDesign(JObject design, Dictionary<string, JObject> stateSlots, Dictionary<string, JObject> stateBonus)
        {
            if (design?["Equipment"] is not JObject equipment) return null;

            int armour = 0, extra = 0, weapons = 0;
            foreach (var prop in equipment.Properties())
            {
                // Hat/Visor/Weapon visibility toggles live here too, without an ItemId
                if (prop.Value is not JObject slot || slot["ItemId"] == null) continue;
                if (slot["Apply"]?.Value<bool>() != true) continue;

                stateSlots.TryGetValue(NormalizeSlot(prop.Name), out var stateSlot);
                var designItem = slot["ItemId"].Value<long>();
                var stateItem = stateSlot?["ItemId"]?.Value<long>();

                if (IsWeaponSlot(prop.Name))
                {
                    if (stateItem == designItem) weapons++;
                    continue;
                }

                if (stateItem != designItem) return null;
                armour++;

                // Dyes only add to the score — a stain the game normalizes away shouldn't reject the design
                if (slot["ApplyStain"]?.Value<bool>() == true
                 && JToken.DeepEquals(slot["Stain"], stateSlot["Stain"])
                 && JToken.DeepEquals(slot["Stain2"], stateSlot["Stain2"]))
                    extra++;
            }

            if (design["Bonus"] is JObject bonus)
            {
                foreach (var prop in bonus.Properties())
                {
                    if (prop.Value is not JObject slot || slot["Apply"]?.Value<bool>() != true) continue;
                    if (stateBonus.TryGetValue(NormalizeSlot(prop.Name), out var stateSlot)
                     && JToken.DeepEquals(slot["BonusId"], stateSlot["BonusId"]))
                        extra++;
                }
            }

            return armour > 0 ? (armour, extra, weapons) : null;
        }

        private static Dictionary<string, JObject> BySlot(JObject block)
        {
            var result = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
            if (block == null) return result;
            foreach (var prop in block.Properties())
                if (prop.Value is JObject slot)
                    result[NormalizeSlot(prop.Name)] = slot;
            return result;
        }

        private static string NormalizeSlot(string name) => name.Replace(" ", "");

        private static bool IsWeaponSlot(string name)
        {
            var n = NormalizeSlot(name);
            return n.Equals("MainHand", StringComparison.OrdinalIgnoreCase) || n.Equals("OffHand", StringComparison.OrdinalIgnoreCase);
        }

        public void DumpState(string filePath)
        {
            try
            {
                var (ec, state) = _pi
                    .GetIpcSubscriber<int, uint, (int, JObject)>("Glamourer.GetState")
                    .InvokeFunc(0, 0u);
                var content = $"ec={ec}\n" + (state?.ToString(Newtonsoft.Json.Formatting.Indented) ?? "null");
                File.WriteAllText(filePath, content);
            }
            catch (Exception ex)
            {
                File.WriteAllText(filePath, $"Exception: {ex}");
            }
        }

        public void Dispose()
        {
            try { _pi.GetIpcSubscriber<nint, int, object>(EventLabel).Unsubscribe(_handler); } catch { }
        }
    }
}
