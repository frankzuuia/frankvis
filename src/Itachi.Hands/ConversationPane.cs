using System.Globalization;
using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using Itachi.Core.Guardian;

namespace Itachi.Hands;

public sealed record ChatAddress(long Window, uint Pid, string Document, string Editor, string Title, string Recipient, bool Assistant);
public sealed record ChatLine(string Id, string Text, string Time, bool Incoming);
public sealed record ChatView(ChatAddress Address, IReadOnlyList<ChatLine> Lines, bool HasDraft);
public sealed record ChatDraft(ChatAddress Address, string Text);

public sealed partial class HandsService
{
    sealed record Pane(ChatView View, IUIAutomationElement Edit);

    static IEnumerable<IUIAutomationElement> Desc(IUIAutomationElement root, int kind)
    {
        var condition = Uia.Auto.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, kind);
        var found = root.FindAll(TreeScope.TreeScope_Descendants, condition);
        for (int i = 0; i < found.Length; i++) yield return found.GetElement(i);
    }

    static string NodeId(IUIAutomationElement el) => string.Join(".", el.GetRuntimeId().Cast<int>());
    public static bool SameContact(string left, string right) =>
        !string.IsNullOrWhiteSpace(left) && CultureInfo.InvariantCulture.CompareInfo.Compare(
            left.Trim(), right.Trim(), CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) == 0;

    // The row text range includes non-control text that a normal walk misses. Only consume the
    // message column between the verified header and its editor. Never use the inbox previews.
    static List<ChatLine> BubbleRows(IUIAutomationElement doc, IUIAutomationElement editor, int top, string contact)
    {
        var lines = new List<ChatLine>();
        if (doc.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId) is not IUIAutomationTextPattern text) return lines;
        var edit = editor.CurrentBoundingRectangle;
        foreach (var row in Desc(doc, UIA_ControlTypeIds.UIA_DataItemControlTypeId))
        {
            var box = row.CurrentBoundingRectangle;
            if (box.top < top || box.bottom > edit.top || box.left > edit.left || box.right < edit.right || row.CurrentIsOffscreen != 0) continue;
            var raw = text.RangeFromChild(row)?.GetText(-1);
            if (string.IsNullOrEmpty(raw)) continue;
            var parts = raw.Replace("\r", "").Split('\n').ToList();
            while (parts.Count > 0 && parts[^1].Trim('\uFFFC', ' ').Length == 0) parts.RemoveAt(parts.Count - 1);
            if (parts.Count < 2) continue;
            var time = parts[^1].Trim();
            var clock = string.Concat(time.Where(ch => !char.IsWhiteSpace(ch) && ch != '.'));
            if (!TimeOnly.TryParse(clock, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) continue;
            parts.RemoveAt(parts.Count - 1);
            // Consecutive messages may omit the author. Use the actual bubble's anchored edge,
            // never the text of the message itself to assign direction.
            var walk = Uia.Auto.RawViewWalker;
            var inner = walk.GetFirstChildElement(row);
            var bubble = inner == null ? null : walk.GetFirstChildElement(inner);
            if (bubble == null) continue;
            var b = bubble.CurrentBoundingRectangle;
            var left = b.left - box.left;
            var right = box.right - b.right;
            if (left < 0 || right < 0 || left == right) continue;
            bool incoming = left < right;
            if (parts.Count > 1 && parts[0].EndsWith(':'))
            {
                if (incoming && !SameContact(parts[0][..^1], contact)) continue;
                parts.RemoveAt(0);
            }
            var body = string.Join("\n", parts).Trim();
            if (body.Length == 0 || body.Contains('\uFFFC')) continue;
            lines.Add(new(NodeId(row), body, time, incoming));
        }
        return lines;
    }

    static Pane? InspectPane(nint h, bool assistant, bool read)
    {
        var w = Desk.Of(h);
        if (h == 0 || w.Minimized || Desk.Own.Contains(w.Pid) || IsPrivateBrowserWindow(w.App, w.Title)) return null;
        var root = Uia.Auto.ElementFromHandle(h);
        var matches = new List<Pane>();
        foreach (var doc in Desc(root, UIA_ControlTypeIds.UIA_DocumentControlTypeId))
        {
            if (doc.CurrentIsOffscreen != 0) continue;
            var title = doc.CurrentName?.Trim() ?? "";
            if (title.Length == 0) continue;
            var edits = Desc(doc, UIA_ControlTypeIds.UIA_EditControlTypeId)
                .Where(x => x.CurrentIsOffscreen == 0 && x.CurrentIsPassword == 0 && x.CurrentIsEnabled != 0).ToList();
            foreach (var e in edits)
            {
                var name = e.CurrentName?.Trim() ?? "";
                var rect = e.CurrentBoundingRectangle;
                if (rect.right <= rect.left) continue;
                string contact;
                int top = 0;
                if (assistant)
                {
                    if (!(w.App.Equals("ChatGPT", StringComparison.OrdinalIgnoreCase) || w.App.Equals("Codex", StringComparison.OrdinalIgnoreCase))
                        || !e.CurrentClassName.Contains("ProseMirror", StringComparison.Ordinal) || name.Length == 0) continue;
                    contact = title;
                }
                else
                {
                    // Match two independently exposed controls, not a fuzzy match in a window title.
                    var headers = Desc(doc, UIA_ControlTypeIds.UIA_ButtonControlTypeId).Where(btn =>
                    {
                        var b = btn.CurrentBoundingRectangle;
                        return b.left <= rect.left && b.right > rect.left && b.bottom < rect.top &&
                            btn.CurrentIsOffscreen == 0 && !string.IsNullOrWhiteSpace(btn.CurrentName);
                    });
                    var labels = Desc(doc, UIA_ControlTypeIds.UIA_TextControlTypeId)
                        .Where(label => label.CurrentIsOffscreen == 0 && label.CurrentName is { Length: > 0 } value
                            && name.EndsWith(" " + value.Trim(), StringComparison.Ordinal)).ToArray();
                    var heads = (from btn in headers from label in labels
                        let box = btn.CurrentBoundingRectangle let pos = label.CurrentBoundingRectangle
                        let value = label.CurrentName.Trim()
                        where pos.top >= box.top && pos.bottom <= box.bottom && pos.left >= box.left && pos.right <= box.right
                            && btn.CurrentName.EndsWith(" " + value, StringComparison.Ordinal)
                        select (Label: value, Button: btn)).ToList();
                    if (heads.Count != 1) continue;
                    contact = heads[0].Label;
                    top = heads[0].Button.CurrentBoundingRectangle.bottom;
                }
                var address = new ChatAddress(h, w.Pid, NodeId(doc), NodeId(e), assistant ? title : contact, contact, assistant);
                var rows = !assistant && read ? BubbleRows(doc, e, top, contact) : [];
                if (doc.CurrentName?.Trim() != title || e.CurrentName?.Trim() != name) return null;
                matches.Add(new(new(address, rows, !string.IsNullOrWhiteSpace(EditorValue(e))), e));
            }
        }
        return matches.Count == 1 ? matches[0] : null;
    }

    public static ChatView? ReadChat(nint h, bool assistant = false, bool read = true)
    {
        try { return InspectPane(h, assistant, read)?.View; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { return null; }
    }

    // Chromium exposes an otherwise empty contenteditable paragraph as a single LF.
    static string? EditorValue(IUIAutomationElement editor) => Value(editor) switch
    {
        "\n" or "\r\n" => "",
        var value => value
    };

    public static bool MatchesDraft(ChatDraft draft, ChatAddress current, string? value) =>
        current == draft.Address && !string.IsNullOrWhiteSpace(draft.Text) &&
        value?.Replace("\r\n", "\n") == draft.Text;

    public static bool DraftUnchanged(ChatDraft draft)
    {
        var pane = InspectPane((nint)draft.Address.Window, draft.Address.Assistant, false);
        return pane != null && MatchesDraft(draft, pane.View.Address, EditorValue(pane.Edit));
    }

    public async Task<Outcome> PrepareChat(ChatDraft draft, CancellationToken c, ChatDraft? previous = null)
    {
        if ((previous == null && string.IsNullOrWhiteSpace(draft.Text)) || draft.Text.Any(char.IsControl))
            return new(false, "El borrador debe ocupar una línea sin teclas de control.");
        var h = (nint)draft.Address.Window;
        await One.WaitAsync(c);
        try
        {
            Guard(h);
            if (!await Desk.Focus(h, c) || InspectPane(h, draft.Address.Assistant, false) is not { } pane || pane.View.Address != draft.Address)
                return new(false, "Cambió la conversación. No escribí.");
            var was = EditorValue(pane.Edit);
            if (MatchesDraft(draft, pane.View.Address, was)) return new(true, "Ya está escrito, sin enviar.", true);
            if (was == null || (previous == null ? was.Length != 0 : !MatchesDraft(previous, pane.View.Address, was))) return new(false, "No pude confirmar que el cuadro estuviera vacío. Conservé el borrador.");
            pane.Edit.SetFocus();
            await Task.Delay(110, c);
            if (InspectPane(h, draft.Address.Assistant, false) is not { } now || now.View.Address != draft.Address || EditorValue(now.Edit) != was)
                return new(false, "Cambió el cuadro de escritura.");
            if (previous != null)
            {
                if (Win.GetForegroundWindow() != h || now.Edit.CurrentHasKeyboardFocus == 0 ||
                    !MatchesDraft(previous, now.View.Address, EditorValue(now.Edit))) return new(false, "El borrador cambió. No lo edité.");
                c.ThrowIfCancellationRequested();
                if (Win.SendInput(4, [Vk(0x11, false), Vk(0x41, false), Vk(0x41, true), Vk(0x11, true)], Marshal.SizeOf<Win.INPUT>()) != 4)
                    return new(false, "No se seleccionó el borrador.");
                await Task.Delay(80, c);
                if (now.Edit.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId) is not IUIAutomationTextPattern tp ||
                    tp.GetSelection() is not { Length: 1 } sel || sel.GetElement(0).GetText(-1) != previous.Text ||
                    Win.GetForegroundWindow() != h || now.Edit.CurrentHasKeyboardFocus == 0)
                    return new(false, "No pude comprobar la selección exacta. No la sustituí.");
                if (draft.Text.Length == 0)
                {
                    c.ThrowIfCancellationRequested();
                    Win.SendInput(2, [Vk(8, false), Vk(8, true)], Marshal.SizeOf<Win.INPUT>());
                    await Task.Delay(150, c);
                    return EditorValue(now.Edit) == "" ? new(true, "Borrador borrado.", true) : new(false, "No pude verificar el borrado.");
                }
            }
            foreach (var part in draft.Text.Chunk(24))
            {
                c.ThrowIfCancellationRequested();
                if (Win.GetForegroundWindow() != h || now.Edit.CurrentHasKeyboardFocus == 0)
                    return new(false, "Perdí el foco. Revisa el borrador parcial.");
                var keys = part.SelectMany(ch => new[] { Uni(ch, false), Uni(ch, true) }).ToArray();
                if (Win.SendInput((uint)keys.Length, keys, Marshal.SizeOf<Win.INPUT>()) != keys.Length)
                    return new(false, "Windows interrumpió la escritura.");
                await Task.Delay(25, c);
            }
            await Task.Delay(160, c);
            var done = InspectPane(h, draft.Address.Assistant, false);
            return done != null && MatchesDraft(draft, done.View.Address, EditorValue(done.Edit))
                ? new(true, "Borrador verificado, sin enviar.", true) : new(false, "No pude verificar el texto. No envié nada.");
        }
        finally { One.Release(); }
    }

    public async Task<Outcome> SubmitChat(ChatDraft draft, CancellationToken c)
    {
        var h = (nint)draft.Address.Window;
        await One.WaitAsync(c);
        try
        {
            Guard(h);
            if (Win.GetForegroundWindow() != h || InspectPane(h, draft.Address.Assistant, false) is not { } pane ||
                !MatchesDraft(draft, pane.View.Address, EditorValue(pane.Edit)) || pane.Edit.CurrentHasKeyboardFocus == 0 ||
                Win.GetForegroundWindow() != h)
                return new(false, "Cambió el chat, el foco o el texto. No envié nada.");
            c.ThrowIfCancellationRequested();
            if (Win.SendInput(2, [Vk(0x0D, false), Vk(0x0D, true)], Marshal.SizeOf<Win.INPUT>()) != 2)
                return new(false, "Windows no confirmó la pulsación. Revisa el chat antes de reintentar.");
            _sight = null;
            for (int i = 0; i < 8; i++)
            {
                await Task.Delay(240, c);
                if (Win.GetForegroundWindow() != h) break;
                var check = InspectPane(h, draft.Address.Assistant, true);
                if (check?.View.Address != draft.Address) break;
                if (EditorValue(check.Edit) != "") continue;
                if (!draft.Address.Assistant && check.View.Lines.LastOrDefault() is { Incoming: false } last && last.Text == draft.Text)
                    return new(true, "Verifiqué el mensaje saliente en la conversación.", true);
                if (draft.Address.Assistant)
                    return new(true, "Se vació el cuadro. Comprueba la respuesta del asistente antes de dar la tarea por hecha.", false);
            }
            return new(true, "Pulsé enviar una vez. No pude comprobar la entrega. No lo repetiré.", false);
        }
        finally { One.Release(); }
    }
}
