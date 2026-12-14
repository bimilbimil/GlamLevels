using System;
using System.Linq;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using GlamLevels.Core;
using GlamLevels.Services;
using GlamLevels.UI;

namespace GlamLevels
{
    public sealed class GlamLevelsPlugin : IDalamudPlugin
    {
        private const string Command = "/glamlevel";

        private readonly IDalamudPluginInterface _pi;
        private readonly ICommandManager _commands;
        private readonly IChatGui _chat;
        private readonly IPluginLog _log;
        private readonly IFramework _framework;
        private readonly IObjectTable _objectTable;

        public Configuration Configuration { get; }

        private readonly PenumbraIpc _penumbra;
        private readonly GlamourerIpc _glamourer;
        private readonly SnapshotService _snapshots;
        private readonly MainWindow _mainWindow;
        private readonly WindowSystem _windowSystem = new("GlamLevels");

        // Local player's address, refreshed every frame so Glamourer events (which fire for every
        // actor, including ones driven by sync plugins and GPose tools) can be filtered cheaply.
        private nint _playerAddress;
        private volatile bool _pendingSnapshot;

        public GlamLevelsPlugin(
            IDalamudPluginInterface pluginInterface,
            ICommandManager commandManager,
            IPluginLog pluginLog,
            IChatGui chatGui,
            IFramework framework,
            IObjectTable objectTable)
        {
            _pi = pluginInterface;
            _commands = commandManager;
            _log = pluginLog;
            _chat = chatGui;
            _framework = framework;
            _objectTable = objectTable;

            Configuration = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
            Configuration.Initialize(pluginInterface);

            _penumbra = new PenumbraIpc(pluginInterface, pluginLog);
            _glamourer = new GlamourerIpc(pluginInterface, pluginLog, chatGui);
            _snapshots = new SnapshotService(Configuration, _penumbra, pluginLog, chatGui);

            _glamourer.OnDesignApplied += OnDesignApplied;
            _glamourer.OnStateReset += OnStateReset;
            _framework.Update += OnFrameworkUpdate;

            _mainWindow = new MainWindow(Configuration, _snapshots, _penumbra, _glamourer, chatGui);
            _windowSystem.AddWindow(_mainWindow);

            _commands.AddHandler(Command, new CommandInfo(OnCommand)
            {
                HelpMessage = "Open Glam Levels  |  fix [name]  |  update  |  identify <name>  |  list  |  rename \"<old>\" \"<new>\"  |  save <name>  |  delete <name>"
            });

            pluginInterface.UiBuilder.Draw += DrawUi;
            pluginInterface.UiBuilder.OpenMainUi += OpenMainUi;
            pluginInterface.UiBuilder.OpenConfigUi += OpenMainUi;
        }

        public void Dispose()
        {
            _glamourer.OnDesignApplied -= OnDesignApplied;
            _glamourer.OnStateReset -= OnStateReset;
            _glamourer.Dispose();
            _framework.Update -= OnFrameworkUpdate;

            _pi.UiBuilder.Draw -= DrawUi;
            _pi.UiBuilder.OpenMainUi -= OpenMainUi;
            _pi.UiBuilder.OpenConfigUi -= OpenMainUi;

            _commands.RemoveHandler(Command);
            _windowSystem.RemoveAllWindows();
        }

        private void DrawUi() => _windowSystem.Draw();
        private void OpenMainUi() => _mainWindow.IsOpen = true;

        private void OnDesignApplied(nint actor)
        {
            if (actor != 0 && actor == _playerAddress)
                _pendingSnapshot = true;
        }

        private void OnStateReset(nint actor)
        {
            if (actor != 0 && actor == _playerAddress)
                _snapshots.LastAppliedKey = null;
        }

        private void OnFrameworkUpdate(IFramework framework)
        {
            _playerAddress = _objectTable.GetObjectAddress(0);

            if (!_pendingSnapshot) return;
            _pendingSnapshot = false;

            try
            {
                HandleDesignApplied();
            }
            catch (Exception ex)
            {
                _log.Error(ex, "[GlamLevels] Failed to auto-snapshot on design apply");
            }
        }

        // Auto-saves priorities the first time a design is applied, and remembers which
        // snapshot belongs to the applied design.
        private void HandleDesignApplied()
        {
            var state = _glamourer.GetPlayerState();
            if (state == null) return;

            var stateHash = GlamourerIpc.ComputeStateHash(state);
            var match = _glamourer.IdentifyDesign(state);

            var existingKey = _snapshots.FindForDesign(match, stateHash);
            if (existingKey != null)
            {
                _snapshots.LastAppliedKey = existingKey;
                if (_glamourer.DebugMode)
                    _chat.Print($"[GlamLevels] Applied design is tracked as \"{existingKey}\".");
                return;
            }

            var (collectionId, collectionName) = _penumbra.GetPlayerCollectionInfo();

            if (match.Guid != Guid.Empty)
            {
                var name = _snapshots.UniqueName(match.Name);
                if (_snapshots.Save(name, collectionId, collectionName, match.Guid, stateHash))
                    _snapshots.LastAppliedKey = name;
                return;
            }

            // No saved design matches right after an apply: a customization-only design, a look applied
            // from the clipboard or by another plugin, etc. There's nothing to identify it as, so don't
            // create a snapshot nobody can link; /glamlevel save <name> still works for these.
            if (!match.IsAmbiguous || string.IsNullOrEmpty(stateHash))
            {
                _snapshots.LastAppliedKey = null;
                if (_glamourer.DebugMode)
                    _chat.Print("[GlamLevels] Applied look doesn't match any saved Glamourer design, not saving.");
                return;
            }

            var dateName = _snapshots.UniqueName($"Design {DateTime.Now:MM/dd HH:mm}");
            if (!_snapshots.Save(dateName, collectionId, collectionName, stateHash: stateHash)) return;
            _snapshots.LastAppliedKey = dateName;

            _chat.Print($"[GlamLevels] This look matches several designs ({string.Join(", ", match.Candidates.Select(c => $"\"{c}\""))}) — saved as \"{dateName}\".");
            _chat.Print("[GlamLevels] While it is still applied: open /glamlevel and use Identify..., or run /glamlevel identify <design name>.");
        }

        // The snapshot for what the player is wearing now, falling back to the last design
        // applied this session when the current state no longer matches anything.
        private string FindCurrentSnapshot(bool announceFallback)
        {
            var state = _glamourer.GetPlayerState();
            if (state != null)
            {
                var key = _snapshots.FindForDesign(_glamourer.IdentifyDesign(state), GlamourerIpc.ComputeStateHash(state));
                if (key != null) return key;
            }

            if (_snapshots.LastAppliedKey != null && _snapshots.GetAll().ContainsKey(_snapshots.LastAppliedKey))
            {
                if (announceFallback)
                    _chat.Print($"[GlamLevels] Using the design you applied last: \"{_snapshots.LastAppliedKey}\".");
                return _snapshots.LastAppliedKey;
            }
            return null;
        }

        private void OnCommand(string command, string args)
        {
            args = args.Trim();
            if (args.Length == 0)
            {
                _mainWindow.Toggle();
                return;
            }

            var space = args.IndexOf(' ');
            var sub = (space < 0 ? args : args[..space]).ToLowerInvariant();
            // Everything after the subcommand, so names with spaces work; surrounding quotes are optional
            var rest = space < 0 ? "" : args[(space + 1)..].Trim().Trim('"').Trim();

            switch (sub)
            {
                case "fix":
                {
                    var key = rest.Length > 0 ? rest : FindCurrentSnapshot(announceFallback: true);
                    if (key != null)
                        _snapshots.Restore(key, Configuration.RedrawAfterFix);
                    else
                        _chat.Print("[GlamLevels] No snapshot for the current design. Apply it in Glamourer first to auto-save its priorities, or use /glamlevel fix <name>.");
                    break;
                }

                case "update":
                {
                    var key = rest.Length > 0 ? rest : FindCurrentSnapshot(announceFallback: true);
                    if (key == null)
                    {
                        _chat.Print("[GlamLevels] No snapshot for the current design. Apply it in Glamourer first, or use /glamlevel update <name>.");
                        return;
                    }
                    var (cid, cname) = _penumbra.GetPlayerCollectionInfo();
                    _snapshots.UpdatePriorities(key, cid, cname);
                    break;
                }

                case "save":
                {
                    if (rest.Length == 0) { _chat.Print("[GlamLevels] Usage: /glamlevel save <name>"); return; }
                    var (cid, cname) = _penumbra.GetPlayerCollectionInfo();
                    _snapshots.Save(rest, cid, cname);
                    break;
                }

                case "list":
                {
                    var all = _snapshots.GetAll();
                    if (all.Count == 0) { _chat.Print("[GlamLevels] No snapshots saved."); return; }
                    _chat.Print("[GlamLevels] Saved snapshots:");
                    foreach (var (n, s) in all.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
                        _chat.Print($"  {n} — {s.Priorities.Count} mods [{s.Collection}]");
                    break;
                }

                case "delete":
                    if (rest.Length == 0) { _chat.Print("[GlamLevels] Usage: /glamlevel delete <name>"); return; }
                    _chat.Print(_snapshots.Delete(rest)
                        ? $"[GlamLevels] Deleted snapshot \"{rest}\"."
                        : $"[GlamLevels] No snapshot named \"{rest}\".");
                    break;

                case "identify":
                {
                    if (rest.Length == 0) { _chat.Print("[GlamLevels] Usage: /glamlevel identify <design name>"); return; }

                    var designs = _glamourer.GetAllDesignNames();
                    var design = designs.FirstOrDefault(d => string.Equals(d.Value, rest, StringComparison.OrdinalIgnoreCase));
                    if (design.Key == Guid.Empty)
                    {
                        _chat.Print(designs.Count == 0
                            ? "[GlamLevels] Cannot read Glamourer's designs — is Glamourer available?"
                            : $"[GlamLevels] No Glamourer design named \"{rest}\".");
                        return;
                    }

                    // The unidentified snapshot for what's applied now, or the one auto-saved last
                    var state = _glamourer.GetPlayerState();
                    var key = _snapshots.FindKeyByStateHash(GlamourerIpc.ComputeStateHash(state), unlinkedOnly: true);
                    if (key == null && _snapshots.LastAppliedKey != null
                     && _snapshots.GetAll().TryGetValue(_snapshots.LastAppliedKey, out var last) && string.IsNullOrEmpty(last.DesignGuid))
                        key = _snapshots.LastAppliedKey;
                    if (key == null)
                    {
                        _chat.Print("[GlamLevels] No unidentified snapshot for the current look. Apply the design first.");
                        return;
                    }

                    var result = _snapshots.Identify(key, design.Key, design.Value, out var newKey);
                    _chat.Print(result == IdentifyResult.Merged
                        ? $"[GlamLevels] Linked \"{key}\" to the existing snapshot \"{newKey}\" (its saved priorities were kept)."
                        : $"[GlamLevels] Identified \"{key}\" as \"{newKey}\".");
                    break;
                }

                case "rename":
                {
                    // Expects: rename "old name" "new name" — quotes required when names contain spaces
                    var names = ParseQuotedPair(space < 0 ? "" : args[(space + 1)..]);
                    if (names == null) { _chat.Print("[GlamLevels] Usage: /glamlevel rename \"<old name>\" \"<new name>\""); return; }
                    var (oldName, newName) = names.Value;
                    switch (_snapshots.Rename(oldName, newName))
                    {
                        case RenameResult.Renamed:
                            _chat.Print($"[GlamLevels] Renamed \"{oldName}\" → \"{newName}\".");
                            break;
                        case RenameResult.NameTaken:
                            _chat.Print($"[GlamLevels] A snapshot named \"{newName}\" already exists.");
                            break;
                        default:
                            _chat.Print($"[GlamLevels] No snapshot named \"{oldName}\".");
                            break;
                    }
                    break;
                }

                case "debug":
                {
                    _glamourer.DebugMode = !_glamourer.DebugMode;
                    _chat.Print($"[GlamLevels] Debug mode {(_glamourer.DebugMode ? "ON" : "OFF")}");
                    _chat.Print($"  Glamourer: {_glamourer.IsAvailable()}, Penumbra: {_penumbra.IsAvailable()}");
                    var (dbgCid, dbgCname) = _penumbra.GetPlayerCollectionInfo();
                    _chat.Print($"  Player collection: [{dbgCname}] ({dbgCid})");
                    var state = _glamourer.GetPlayerState();
                    var hash = GlamourerIpc.ComputeStateHash(state);
                    _chat.Print($"  State hash: {hash ?? "null"}");
                    var match = _glamourer.IdentifyDesign(state);
                    _chat.Print($"  Design match: {(match.Guid != Guid.Empty ? $"\"{match.Name}\"" : match.IsAmbiguous ? $"ambiguous ({string.Join(", ", match.Candidates)})" : "none")}");
                    var key = _snapshots.FindForDesign(match, hash);
                    _chat.Print($"  Snapshot: {(key != null ? $"\"{key}\"" : "none")}  |  last applied: {(_snapshots.LastAppliedKey != null ? $"\"{_snapshots.LastAppliedKey}\"" : "none")}");
                    break;
                }

                case "statedump":
                    var dumpPath = System.IO.Path.Combine(_pi.ConfigDirectory.FullName, "state_debug.json");
                    _pi.ConfigDirectory.Create();
                    _glamourer.DumpState(dumpPath);
                    _chat.Print($"[GlamLevels] State written to: {dumpPath}");
                    break;

                default:
                    _chat.Print("[GlamLevels] Commands: fix [name] | update [name] | identify <name> | list | rename \"<old>\" \"<new>\" | save <name> | delete <name>");
                    break;
            }
        }

        // Parses "\"old name\" \"new name\"" or "old new" into two tokens.
        private static (string, string)? ParseQuotedPair(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim();
            if (s.StartsWith('"'))
            {
                var close = s.IndexOf('"', 1);
                if (close < 0) return null;
                var first = s.Substring(1, close - 1);
                var rest = s.Substring(close + 1).Trim().Trim('"').Trim();
                return string.IsNullOrEmpty(rest) ? null : (first, rest);
            }
            // No quotes — split on first space
            var sp = s.IndexOf(' ');
            if (sp < 0) return null;
            return (s.Substring(0, sp), s.Substring(sp + 1).Trim());
        }
    }
}
