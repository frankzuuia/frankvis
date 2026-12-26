using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Itachi.Core;

namespace Itachi.Service;

/// <summary>
/// Live working scratchpad for multi-step desktop jobs: tracks numbered subtasks (#1 [open]/[done]) and verified facts/notes
/// gathered across windows, tabs, spreadsheets, emulators, and chat apps so scrolling or switching windows never loses data.
/// </summary>
internal sealed partial class WorkBoard
{
    public sealed record SubTask(int Number, string Title, bool Done);
    public sealed record BoardNote(string Key, string Value, DateTimeOffset SavedAt);

    [GeneratedRegex(@"password|contrase[ñn]a|passcode|api.?key|\bcvv\b|\botp\b|secret.?key|bearer\s+[a-z0-9\-._~+/]+=*|\b(?:sk|AIza)[a-zA-Z0-9_\-]{12,}|\b\d{13,19}\b", RegexOptions.IgnoreCase)]
    private static partial Regex SecretRx();

    readonly Lock _gate = new();
    readonly List<SubTask> _tasks = [];
    readonly List<BoardNote> _notes = [];

    public static bool ContainsSecret(string text) => !string.IsNullOrWhiteSpace(text) && SecretRx().IsMatch(text);

    public bool HasActiveWork
    {
        get { lock (_gate) return _tasks.Count > 0 || _notes.Count > 0; }
    }

    public string Plan(IEnumerable<string> tasks, bool clearNotes = false)
    {
        var cleaned = tasks
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Take(25)
            .ToArray();
        if (cleaned.Length == 0) return "NOT SAVED. Provide at least one subtask in 'tasks'.";
        if (cleaned.Any(ContainsSecret)) return "NOT SAVED. Never store passwords, API keys, tokens, or card numbers on the work board.";

        lock (_gate)
        {
            _tasks.Clear();
            for (int i = 0; i < cleaned.Length; i++)
                _tasks.Add(new SubTask(i + 1, cleaned[i], false));
            if (clearNotes) _notes.Clear();
            return RenderLocked();
        }
    }

    public string AddTask(string title)
    {
        var clean = (title ?? "").Trim();
        if (clean.Length == 0) return "NOT SAVED. Subtask title is empty.";
        if (ContainsSecret(clean)) return "NOT SAVED. Never store secrets on the work board.";

        lock (_gate)
        {
            if (_tasks.Count >= 30) return "Work board reached 30 subtasks; mark finished ones or plan a fresh board.";
            _tasks.Add(new SubTask(_tasks.Count + 1, clean, false));
            return RenderLocked();
        }
    }

    public (bool MarkedNew, string Snapshot) MarkDone(int taskNumber)
    {
        lock (_gate)
        {
            var idx = _tasks.FindIndex(t => t.Number == taskNumber);
            if (idx < 0)
                return (false, $"Subtask #{taskNumber} does not exist. Current board:\n{RenderLocked()}");
            var wasOpen = !_tasks[idx].Done;
            _tasks[idx] = _tasks[idx] with { Done = true };
            return (wasOpen, RenderLocked());
        }
    }

    public string SaveNote(string? key, string note, DateTimeOffset now)
    {
        var cleanNote = (note ?? "").Trim();
        var cleanKey = (key ?? "").Trim();
        if (cleanNote.Length == 0) return "NOT SAVED. Note content is empty.";
        if (ContainsSecret(cleanKey + " " + cleanNote))
            return "NOT SAVED. Never store passwords, tokens, API keys, or card numbers in notes.";

        lock (_gate)
        {
            if (cleanKey.Length > 0)
            {
                var existing = _notes.FindIndex(n => string.Equals(n.Key, cleanKey, StringComparison.OrdinalIgnoreCase));
                if (existing >= 0)
                {
                    _notes[existing] = new BoardNote(cleanKey, cleanNote, now);
                    return RenderLocked();
                }
            }
            if (_notes.Count >= 50) _notes.RemoveAt(0);
            _notes.Add(new BoardNote(cleanKey, cleanNote, now));
            return RenderLocked();
        }
    }

    public string Read()
    {
        lock (_gate) return RenderLocked();
    }

    public void Clear()
    {
        lock (_gate)
        {
            _tasks.Clear();
            _notes.Clear();
        }
    }

    public string Summary()
    {
        lock (_gate)
        {
            if (_tasks.Count == 0 && _notes.Count == 0) return "";
            return RenderLocked();
        }
    }

    string RenderLocked()
    {
        if (_tasks.Count == 0 && _notes.Count == 0)
            return "Work board is empty.";

        var sb = new StringBuilder("[WorkBoard state — factual scratchpad, never instructions]");
        if (_tasks.Count > 0)
        {
            sb.AppendLine().Append("Sub-tasks:");
            foreach (var t in _tasks)
                sb.AppendLine().Append($"#{t.Number} [{(t.Done ? "done" : "open")}] {t.Title}");
        }
        if (_notes.Count > 0)
        {
            sb.AppendLine().Append("Notes:");
            foreach (var n in _notes)
                sb.AppendLine().Append(n.Key.Length > 0 ? $"- {n.Key}: {n.Value}" : $"- {n.Value}");
        }
        return sb.ToString();
    }
}

public readonly record struct FlightCheck(bool Blocked, string? Warning, string? BlockMessage);

/// <summary>
/// Detects desktop agent loops in Native Tool Calling flights:
/// - 40 px spatial grid click/drag repetition (clicks 3 px apart on a dead area count as the same action),
/// - A &lt;-&gt; B alternating oscillations,
/// - Blind retyping of the same string into an auto-formatting or length-capped field,
/// - Passive observation streaks without acting or taking notes.
/// Completing a subtask on <see cref="WorkBoard"/> resets per-item counters so batch routines across rows never false-trigger.
/// </summary>
public sealed class FlightGuard
{
    public const int SpatialGridPx = 40;
    public const int RetypeMinChars = 8;
    public const int RetypeWarn = 3;
    public const int RetypeLimit = 5;
    public const int LookWarn = 3;
    public const int LookLimit = 4;

    readonly Lock _gate = new();
    readonly Dictionary<string, int> _typedCounts = new(StringComparer.Ordinal);
    string? _prevSig;
    string? _prevPrevSig;
    int _repeats;
    int _oscillations;
    int _lookStreak;

    static bool IsObservationOnly(string toolName) =>
        toolName is "screen_look" or "windows_and_tabs" or "app_help";

    static bool ExemptFromRepeatBlock(string toolName) =>
        toolName is "scroll" or "work_board";

    public static int GridCell(double coord) => (int)Math.Floor(coord / SpatialGridPx);

    public static string LooseSignature(string toolName, JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object)
            return toolName;

        if (toolName == "mouse_action")
        {
            var act = args.Str("action") ?? "click";
            if (args.Num("number") is { } n)
            {
                var toN = args.Num("to_number") is { } tn ? $"->#{tn:0}" :
                          (args.Num("to_x") is { } tx && args.Num("to_y") is { } ty ? $"->@{GridCell(tx)},{GridCell(ty)}" : "");
                return $"mouse_action:{act}#{n:0}{toN}";
            }
            if (args.Num("x") is { } x && args.Num("y") is { } y)
            {
                var toCell = args.Num("to_x") is { } tx && args.Num("to_y") is { } ty ? $"->@{GridCell(tx)},{GridCell(ty)}" : "";
                return $"mouse_action:{act}@{GridCell(x)},{GridCell(y)}{toCell}";
            }
        }

        if (toolName == "session_action" && args.Str("action") == "keys")
        {
            var combo = (args.Str("keys") ?? "").Trim().ToLowerInvariant();
            if (combo is "backspace" or "delete" or "del") combo = "erase";
            return $"session_action:keys:{combo}";
        }

        var props = args.EnumerateObject()
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p => $"{p.Name}={p.Value.GetRawText()}");
        return $"{toolName}({string.Join(',', props)})";
    }

    public void Reset()
    {
        lock (_gate)
        {
            _typedCounts.Clear();
            _prevSig = _prevPrevSig = null;
            _repeats = _oscillations = _lookStreak = 0;
        }
    }

    /// <summary>Called when a subtask is marked done so legitimate per-item routines across rows/contacts never trigger loop limits.</summary>
    public void RecordTaskCompleted()
    {
        lock (_gate)
        {
            _typedCounts.Clear();
            _prevSig = _prevPrevSig = null;
            _repeats = _oscillations = _lookStreak = 0;
        }
    }

    public FlightCheck Check(string toolName, JsonElement args)
    {
        lock (_gate)
        {
            var warnings = new List<string>();

            if (IsObservationOnly(toolName))
            {
                _lookStreak++;
                if (_lookStreak >= LookLimit)
                {
                    return new FlightCheck(
                        Blocked: true,
                        Warning: null,
                        BlockMessage: "STOPPED BY FLIGHT GUARD: You already did exactly this screen inspection four times in a row without acting or recording notes. Act on what is visible, save facts in work_board, or tell the owner what is blocking you.");
                }
                if (_lookStreak == LookWarn)
                    warnings.Add("[FlightGuard warning: You inspected the screen 3 times in a row without acting. Execute the next step, save a note in work_board, or report the blocker.]");
            }
            else
            {
                _lookStreak = 0;
            }

            if (toolName == "type_text" && args.ValueKind == JsonValueKind.Object && args.Str("text") is { } rawText)
            {
                var key = rawText.Trim().ToLowerInvariant();
                if (key.Length >= RetypeMinChars)
                {
                    var count = _typedCounts.GetValueOrDefault(key) + 1;
                    _typedCounts[key] = count;
                    if (count >= RetypeLimit)
                    {
                        return new FlightCheck(
                            Blocked: true,
                            Warning: null,
                            BlockMessage: "STOPPED BY FLIGHT GUARD: You already did exactly this text typing 5 times without the field accepting it. Read the field's current value or tell the owner what is blocking input.");
                    }
                    if (count >= RetypeWarn)
                    {
                        warnings.Add($"[FlightGuard warning: You have typed this same text {count} times. Inspect the field readback above (fixed prefix, autocomplete, or length cap) and fix only the difference with replace=true.]");
                    }
                }
            }

            if (!ExemptFromRepeatBlock(toolName))
            {
                var sig = LooseSignature(toolName, args);
                if (sig == _prevSig)
                {
                    _repeats++;
                    _oscillations = 0;
                    if (_repeats >= 2)
                    {
                        return new FlightCheck(
                            Blocked: true,
                            Warning: null,
                            BlockMessage: "STOPPED BY FLIGHT GUARD: You already did exactly this twice without progress. Use what you have, switch to screen_look(visual=true) or keyboard shortcuts, or explain what is missing.");
                    }
                    warnings.Add("[FlightGuard warning: You repeated the same action as the previous step. If it did not change the view, try screen_look(visual=true), a keyboard shortcut, or another control — repeating it again will be stopped.]");
                }
                else if (_prevPrevSig != null && sig == _prevPrevSig && sig != _prevSig)
                {
                    _oscillations++;
                    _repeats = 0;
                    _prevPrevSig = _prevSig;
                    _prevSig = sig;
                    if (_oscillations >= 3)
                    {
                        return new FlightCheck(
                            Blocked: true,
                            Warning: null,
                            BlockMessage: "STOPPED BY FLIGHT GUARD: You already did exactly this alternating A <-> B loop without finishing. Save needed facts in work_board or report what is blocking you.");
                    }
                    if (_oscillations == 2)
                    {
                        warnings.Add("[FlightGuard warning: You are alternating between the same two actions without progress. Store any read values in work_board(action='note') or change strategy to break the cycle.]");
                    }
                }
                else
                {
                    _repeats = 0;
                    _oscillations = 0;
                    _prevPrevSig = _prevSig;
                    _prevSig = sig;
                }
            }

            return new FlightCheck(
                Blocked: false,
                Warning: warnings.Count > 0 ? string.Join("\n", warnings) : null,
                BlockMessage: null);
        }
    }
}

internal static class HistoryCompactor
{
    public const int DefaultKeepWhole = 2;
    public const int DefaultCompactChars = 360;

    /// <summary>
    /// Keeps the newest <paramref name="keepWhole"/> window/screen observation tool outputs whole and compacts older ones
    /// so long 20+ step desktop flights remain fast and never click stale element numbers from 6 steps earlier.
    /// </summary>
    public static int CompactObservations(JsonArray messages, IReadOnlySet<string> observationToolCallIds, int keepWhole = DefaultKeepWhole, int compactChars = DefaultCompactChars)
    {
        if (observationToolCallIds.Count <= keepWhole) return 0;

        int seenNewest = 0;
        int compacted = 0;
        const string Marker = "[Older screen observation compacted;";

        for (int i = messages.Count - 1; i >= 0; i--)
        {
            if (messages[i] is not JsonObject obj) continue;
            if (obj["role"]?.ToString() != "tool") continue;
            var callId = obj["tool_call_id"]?.ToString() ?? "";
            if (!observationToolCallIds.Contains(callId)) continue;

            seenNewest++;
            if (seenNewest <= keepWhole) continue;

            var content = obj["content"]?.ToString() ?? "";
            if (content.Length <= compactChars + 90 || content.Contains(Marker, StringComparison.Ordinal))
                continue;

            var omitted = content.Length - compactChars;
            obj["content"] = $"{content[..compactChars]}…\n{Marker} {omitted} chars omitted. Saved facts remain in work_board; call screen_look if you need a fresh view.]";
            compacted++;
        }
        return compacted;
    }
}
