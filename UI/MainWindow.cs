using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using GlamLevels.Core;
using GlamLevels.Services;
using ImGui = Dalamud.Bindings.ImGui.ImGui;

namespace GlamLevels.UI
{
    public class MainWindow : Window
    {
        private readonly Configuration _config;
        private readonly SnapshotService _snapshots;
        private readonly PenumbraIpc _penumbra;
        private readonly GlamourerIpc _glamourer;

        // Cached design list: GUID → name, refreshed every 30 seconds
        private Dictionary<Guid, string> _validDesigns = new();
        private DateTimeOffset _validDesignsRefreshedAt = DateTimeOffset.MinValue;

        // Pending deferred operations (so we don't modify the collection mid-loop)
        private (string OldName, Guid DesignGuid, string NewName)? _pendingIdentify;
        private string _pendingResetFingerprint;
        private bool _pendingResetAll;
        private (string Name, bool IncludeWeapons)? _pendingWeaponToggle;

        public MainWindow(Configuration config, SnapshotService snapshots, PenumbraIpc penumbra, GlamourerIpc glamourer)
            : base("Glam Levels")
        {
            _config = config;
            _snapshots = snapshots;
            _penumbra = penumbra;
            _glamourer = glamourer;
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(560, 260),
                MaximumSize = new Vector2(960, 600),
            };
        }

        public override void Draw()
        {
            if (ImGui.CollapsingHeader("How to use"))
            {
                ImGui.Spacing();
                ImGui.TextUnformatted("1. Apply a Glamourer design for the first time.");
                ImGui.TextUnformatted("   Glam Levels will automatically save its mod priorities.");
                ImGui.Spacing();
                ImGui.TextUnformatted("2. If priorities get messed up later, apply the design");
                ImGui.TextUnformatted("   again then run:  /glamlevel fix");
                ImGui.TextUnformatted("   Or click Fix next to the design below.");
                ImGui.Spacing();
                ImGui.TextUnformatted("3. After adjusting priorities intentionally, run:");
                ImGui.TextUnformatted("   /glamlevel update  — or click Update below.");
                ImGui.Spacing();
                ImGui.TextUnformatted("Note: After fixing, use Redraw Self in Penumbra");
                ImGui.TextUnformatted("or re-enter GPose to see the changes take effect.");
                ImGui.Spacing();
                ImGui.Separator();
                ImGui.Spacing();
            }

            // Refresh the live Glamourer design list at most once every 30 seconds
            if (DateTimeOffset.UtcNow - _validDesignsRefreshedAt > TimeSpan.FromSeconds(30))
            {
                var fetched = _glamourer.GetAllDesignNames();
                if (fetched.Count > 0)
                    _validDesigns = fetched;
                _validDesignsRefreshedAt = DateTimeOffset.UtcNow;
            }

            var all = _snapshots.GetAll();
            if (all.Count == 0)
            {
                ImGui.Spacing();
                ImGui.TextUnformatted("No designs saved yet.");
                ImGui.TextUnformatted("Apply a Glamourer design to automatically save its priorities.");
                return;
            }

            var ctrlShift = ImGui.GetIO().KeyCtrl && ImGui.GetIO().KeyShift;

            string toDelete = null;
            foreach (var (name, snapshot) in all)
            {
                var captured = DateTimeOffset.FromUnixTimeSeconds(snapshot.CapturedAt).LocalDateTime;

                // Flag snapshots whose Glamourer design has been deleted
                Guid snapGuid = Guid.Empty;
                var hasGuid = !string.IsNullOrEmpty(snapshot.DesignGuid) && Guid.TryParse(snapshot.DesignGuid, out snapGuid);
                var isOrphan = hasGuid && _validDesigns.Count > 0 && !_validDesigns.ContainsKey(snapGuid);
                // Yellow when StateHash is absent — happens after a migration or weapon-mode change.
                var needsFingerprint = string.IsNullOrEmpty(snapshot.StateHash);
                var needsIdentify = !hasGuid;

                if (isOrphan)
                    ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.45f, 0.45f, 1f));
                else if (needsFingerprint)
                    ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.85f, 0.2f, 1f));
                ImGui.TextUnformatted(name);
                if (isOrphan || needsFingerprint)
                    ImGui.PopStyleColor();

                if (isOrphan && ImGui.IsItemHovered())
                    ImGui.SetTooltip("This design no longer exists in Glamourer. Click X to remove it.");
                if (needsFingerprint && ImGui.IsItemHovered())
                    ImGui.SetTooltip("Apply this design in Glamourer, then use Identify... to refresh its fingerprint.");

                ImGui.SameLine(200);
                ImGui.TextUnformatted(captured.ToString("MM/dd HH:mm"));
                ImGui.SameLine(290);

                if (ImGui.Button($"Fix##{name}"))
                    _snapshots.Restore(name);
                ImGui.SameLine();

                if (ImGui.Button($"Update##{name}"))
                {
                    Guid collId = Guid.Empty;
                    if (!string.IsNullOrEmpty(snapshot.CollectionGuid))
                        Guid.TryParse(snapshot.CollectionGuid, out collId);
                    if (collId == Guid.Empty)
                        collId = _penumbra.ResolveCollectionGuid(snapshot.Collection);

                    var (curGuid, _, curHashNoW, curHashW) = _glamourer.GetCurrentDesignInfo();
                    var curHash = snapshot.IncludeWeaponsInHash ? curHashW : curHashNoW;
                    _snapshots.Save(name, collId, snapshot.Collection, curGuid, curHash, snapshot.IncludeWeaponsInHash);
                }
                ImGui.SameLine();

                if (needsIdentify && _validDesigns.Count > 0)
                {
                    ImGui.SetNextItemWidth(140);
                    if (ImGui.BeginCombo($"##{name}_identify", "Identify..."))
                    {
                        foreach (var (dGuid, dName) in _validDesigns.OrderBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase))
                        {
                            if (ImGui.Selectable(dName))
                                _pendingIdentify = (name, dGuid, dName);
                        }
                        ImGui.EndCombo();
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Pick the Glamourer design this snapshot belongs to.");
                    ImGui.SameLine();
                }

                // Per-row weapon toggle: checking/unchecking clears the hash so it recomputes on next apply
                var includeW = snapshot.IncludeWeaponsInHash;
                if (ImGui.Checkbox($"W##{name}", ref includeW))
                    _pendingWeaponToggle = (name, includeW);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(snapshot.IncludeWeaponsInHash
                        ? "Weapons included in fingerprint.\nUncheck to exclude — apply the design again to recompute."
                        : "Weapons excluded from fingerprint.\nCheck to include — apply the design again to recompute.");
                ImGui.SameLine();

                // Per-row reset: grayed out unless Ctrl+Shift held
                ImGui.BeginDisabled(!ctrlShift);
                if (ImGui.Button($"~##{name}"))
                    _pendingResetFingerprint = name;
                ImGui.EndDisabled();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(ctrlShift
                        ? "Click to clear this design's fingerprint.\nApply it again then use Identify... to re-link it."
                        : "Hold Ctrl+Shift + click to reset this design's fingerprint.");
                ImGui.SameLine();

                if (ImGui.Button($"X##{name}"))
                    toDelete = name;
            }

            if (toDelete != null)
                _snapshots.Delete(toDelete);

            if (_pendingIdentify.HasValue)
            {
                _snapshots.Identify(_pendingIdentify.Value.OldName, _pendingIdentify.Value.DesignGuid, _pendingIdentify.Value.NewName);
                _pendingIdentify = null;
            }

            if (_pendingResetFingerprint != null)
            {
                _snapshots.ClearFingerprint(_pendingResetFingerprint);
                _pendingResetFingerprint = null;
            }

            if (_pendingResetAll)
            {
                _snapshots.ClearAllFingerprints();
                _pendingResetAll = false;
            }

            if (_pendingWeaponToggle.HasValue)
            {
                var (toggleName, includeWeapons) = _pendingWeaponToggle.Value;
                if (_config.Snapshots.TryGetValue(toggleName, out var toggleSnap))
                {
                    toggleSnap.IncludeWeaponsInHash = includeWeapons;
                    toggleSnap.StateHash = null; // must recompute with the new mode
                    _config.Save();
                }
                _pendingWeaponToggle = null;
            }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            // Global reset — grayed out unless Ctrl+Shift held
            ImGui.BeginDisabled(!ctrlShift);
            if (ImGui.Button("Reset All Fingerprints##all"))
                _pendingResetAll = true;
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(ctrlShift
                    ? $"Click to clear fingerprints for all {all.Count} designs.\nEach design will turn yellow and need to be re-applied and re-identified."
                    : "Hold Ctrl+Shift + click to reset all design fingerprints at once.");

            ImGui.SameLine();
            ImGui.Spacing();
            ImGui.SameLine();

            var ignoreWeapons = _config.IgnoreWeaponSlotsInHash;
            if (ImGui.Checkbox("Ignore weapons in fingerprint (default for new designs)##weaponhash", ref ignoreWeapons))
            {
                _config.IgnoreWeaponSlotsInHash = ignoreWeapons;
                _config.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Default weapon mode for newly saved designs.\nUse the W checkbox per design to override individually.");
        }

        public void Dispose() { }
    }
}
