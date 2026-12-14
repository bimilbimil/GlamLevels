using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using GlamLevels.Core;
using GlamLevels.Services;
using ImGui = Dalamud.Bindings.ImGui.ImGui;

namespace GlamLevels.UI
{
    public class MainWindow : Window
    {
        private static readonly Vector4 OrphanColor = new(1f, 0.45f, 0.45f, 1f);
        private static readonly Vector4 NoFingerprintColor = new(1f, 0.85f, 0.2f, 1f);

        private readonly Configuration _config;
        private readonly SnapshotService _snapshots;
        private readonly PenumbraIpc _penumbra;
        private readonly GlamourerIpc _glamourer;
        private readonly IChatGui _chat;

        // Cached Glamourer design list and plugin availability, refreshed every 30 seconds and on open
        private Dictionary<Guid, string> _designs = new();
        private DateTimeOffset _refreshedAt = DateTimeOffset.MinValue;
        private bool _glamourerAvailable = true;
        private bool _penumbraAvailable = true;

        private string _filter = string.Empty;
        private string _identifyFilter = string.Empty;

        // Deferred operations, so the snapshot collection isn't modified while iterating it
        private Action _pending;

        public MainWindow(Configuration config, SnapshotService snapshots, PenumbraIpc penumbra, GlamourerIpc glamourer, IChatGui chat)
            : base("Glam Levels")
        {
            _config = config;
            _snapshots = snapshots;
            _penumbra = penumbra;
            _glamourer = glamourer;
            _chat = chat;
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(520, 260),
                MaximumSize = new Vector2(1200, 1000),
            };
        }

        public override void OnOpen() => _refreshedAt = DateTimeOffset.MinValue;

        public override void Draw()
        {
            if (DateTimeOffset.UtcNow - _refreshedAt > TimeSpan.FromSeconds(30))
                Refresh();

            DrawHelp();

            if (!_glamourerAvailable)
                ImGui.TextColored(OrphanColor, "Glamourer is not available — designs can't be detected.");
            if (!_penumbraAvailable)
                ImGui.TextColored(OrphanColor, "Penumbra is not available — priorities can't be saved or restored.");

            var all = _snapshots.GetAll();
            if (all.Count == 0)
            {
                ImGui.Spacing();
                ImGui.TextUnformatted("No designs saved yet.");
                ImGui.TextUnformatted("Apply a Glamourer design to automatically save its priorities.");
                DrawFooter(0);
                return;
            }

            ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
            ImGui.InputTextWithHint("##filter", "Filter designs...", ref _filter, 128);

            var ctrlShift = ImGui.GetIO().KeyCtrl && ImGui.GetIO().KeyShift;
            var rows = all
                .Where(kv => _filter.Length == 0 || kv.Key.Contains(_filter, StringComparison.OrdinalIgnoreCase))
                .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (ImGui.BeginTable("##snapshots", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingFixedFit))
            {
                ImGui.TableSetupColumn("Design", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Saved");
                ImGui.TableSetupColumn("##actions");
                ImGui.TableHeadersRow();

                foreach (var (name, snapshot) in rows)
                {
                    ImGui.PushID(name);
                    ImGui.TableNextRow();
                    DrawRow(name, snapshot, ctrlShift);
                    ImGui.PopID();
                }

                ImGui.EndTable();
            }

            _pending?.Invoke();
            _pending = null;

            DrawFooter(all.Count);
        }

        private void Refresh()
        {
            _glamourerAvailable = _glamourer.IsAvailable();
            _penumbraAvailable = _penumbra.IsAvailable();
            var fetched = _glamourer.GetAllDesignNames();
            if (fetched.Count > 0 || !_glamourerAvailable)
                _designs = fetched;
            _refreshedAt = DateTimeOffset.UtcNow;
        }

        private static void DrawHelp()
        {
            if (!ImGui.CollapsingHeader("How to use")) return;

            ImGui.Spacing();
            ImGui.TextUnformatted("1. Apply a Glamourer design for the first time.");
            ImGui.TextUnformatted("   Glam Levels automatically saves its mod priorities.");
            ImGui.Spacing();
            ImGui.TextUnformatted("2. If priorities get messed up later, apply the design");
            ImGui.TextUnformatted("   again and run /glamlevel fix — or click Fix below.");
            ImGui.Spacing();
            ImGui.TextUnformatted("3. After adjusting priorities on purpose, run");
            ImGui.TextUnformatted("   /glamlevel update — or click Update below.");
            ImGui.Spacing();
            ImGui.TextUnformatted("Fixing only changes enabled mods, and redraws your character");
            ImGui.TextUnformatted("afterwards (see the option at the bottom).");
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
        }

        private void DrawRow(string name, DesignSnapshot snapshot, bool ctrlShift)
        {
            var hasGuid = Guid.TryParse(snapshot.DesignGuid, out var designGuid);
            // Only flag deleted designs when the design list was actually read
            var isOrphan = hasGuid && _designs.Count > 0 && !_designs.ContainsKey(designGuid);
            var noFingerprint = string.IsNullOrEmpty(snapshot.StateHash);

            // Design name
            ImGui.TableNextColumn();
            if (isOrphan)
                ImGui.TextColored(OrphanColor, name);
            else if (noFingerprint)
                ImGui.TextColored(NoFingerprintColor, name);
            else
                ImGui.TextUnformatted(name);

            if (ImGui.IsItemHovered())
            {
                if (isOrphan)
                    ImGui.SetTooltip("This design no longer exists in Glamourer. Hold Ctrl+Shift and click X to remove it.");
                else if (noFingerprint)
                    ImGui.SetTooltip(hasGuid
                        ? "Fingerprint missing. It is filled in the next time you apply this design."
                        : "Not linked to a design. Apply the design in Glamourer, then use Identify... to link it.");
                else
                    ImGui.SetTooltip($"{snapshot.Priorities.Count} mods with non-default priority  |  collection [{snapshot.Collection}]");
            }

            if (name == _snapshots.LastAppliedKey)
            {
                ImGui.SameLine();
                ImGui.TextDisabled("(applied)");
            }

            // Capture time
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(DateTimeOffset.FromUnixTimeSeconds(snapshot.CapturedAt).LocalDateTime.ToString("MM/dd HH:mm"));

            // Actions
            ImGui.TableNextColumn();
            if (ImGui.Button("Fix"))
                _pending = () => _snapshots.Restore(name, _config.RedrawAfterFix);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Restore this design's saved priorities.");
            ImGui.SameLine();

            if (ImGui.Button("Update"))
                _pending = () =>
                {
                    var (collectionId, collectionName) = _penumbra.GetPlayerCollectionInfo();
                    _snapshots.UpdatePriorities(name, collectionId, collectionName);
                };
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Replace this design's saved priorities with the current ones.");
            ImGui.SameLine();

            if (!hasGuid && _designs.Count > 0)
            {
                DrawIdentifyCombo(name);
                ImGui.SameLine();
            }

            // Destructive actions are grayed out unless Ctrl+Shift is held
            ImGui.BeginDisabled(!ctrlShift);
            if (ImGui.Button("~"))
                _pending = () => _snapshots.ClearFingerprint(name);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(ctrlShift
                    ? "Click to unlink this snapshot from its design and clear its fingerprint.\nApply the design again to re-link it."
                    : "Hold Ctrl+Shift and click to unlink this snapshot from its design.");
            ImGui.SameLine();

            ImGui.BeginDisabled(!ctrlShift);
            if (ImGui.Button("X"))
                _pending = () => _snapshots.Delete(name);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(ctrlShift ? "Click to delete this snapshot." : "Hold Ctrl+Shift and click to delete this snapshot.");
        }

        private void DrawIdentifyCombo(string name)
        {
            ImGui.SetNextItemWidth(140 * ImGuiHelpers.GlobalScale);
            if (ImGui.BeginCombo("##identify", "Identify..."))
            {
                if (ImGui.IsWindowAppearing())
                {
                    _identifyFilter = string.Empty;
                    Refresh();
                    ImGui.SetKeyboardFocusHere();
                }
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##identifyFilter", "Search...", ref _identifyFilter, 128);

                foreach (var (designGuid, designName) in _designs
                             .Where(d => _identifyFilter.Length == 0 || d.Value.Contains(_identifyFilter, StringComparison.OrdinalIgnoreCase))
                             .OrderBy(d => d.Value, StringComparer.OrdinalIgnoreCase))
                {
                    if (ImGui.Selectable($"{designName}##{designGuid}"))
                        _pending = () => Identify(name, designGuid, designName);
                }
                ImGui.EndCombo();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Pick the Glamourer design this snapshot belongs to.");
        }

        private void Identify(string key, Guid designGuid, string designName)
        {
            if (_snapshots.Identify(key, designGuid, designName, out var newKey) == IdentifyResult.Merged)
                _chat.Print($"[GlamLevels] Linked \"{key}\" to the existing snapshot \"{newKey}\" (its saved priorities were kept).");
        }

        private void DrawFooter(int snapshotCount)
        {
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            var redraw = _config.RedrawAfterFix;
            if (ImGui.Checkbox("Redraw character after Fix", ref redraw))
            {
                _config.RedrawAfterFix = redraw;
                _config.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Redraw your character through Penumbra after restoring priorities,\nso the changes show without using Redraw Self.");

            if (snapshotCount == 0) return;

            ImGui.SameLine();
            ImGui.Dummy(new Vector2(12 * ImGuiHelpers.GlobalScale, 0));
            ImGui.SameLine();

            var ctrlShift = ImGui.GetIO().KeyCtrl && ImGui.GetIO().KeyShift;
            ImGui.BeginDisabled(!ctrlShift);
            if (ImGui.Button("Reset All Fingerprints"))
                _snapshots.ClearAllFingerprints();
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(ctrlShift
                    ? $"Click to unlink all {snapshotCount} snapshots from their designs.\nEach one is re-linked the next time its design is applied."
                    : "Hold Ctrl+Shift and click to unlink every snapshot from its design.");
        }
    }
}
