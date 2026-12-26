using Itachi.Core;
using Itachi.Core.Mind;
using Itachi.Core.Guardian;
using Itachi.Hands;

namespace Itachi.Service;

internal sealed class ChatComposer(Kernel k)
{
    readonly SemaphoreSlim serial = new(1, 1);
    volatile ChatDraft? current;
    Guid consumed;
    internal ChatDraft? Current => current;
    internal void Clear() => current = null;

    internal async Task<Reply> Apply(ChatView view, string? recipient, string? text, Run run, string lang, CancellationToken c)
    {
        Reply Fail(string why) => new(why, Lang: lang, Ok: false);
        var turn = run.InstructionId;
        var words = run.OwnerInstruction;
        await serial.WaitAsync(c);
        try
        {
            bool Fresh() => turn == run.InstructionId && run.OwnerInstruction == words && words.Length > 0 && !c.IsCancellationRequested;
            if (!Fresh() || consumed == turn) return Fail("Orden ausente, interrumpida o ya procesada. No la repetiré.");
            var prior = current;
            var address = view.Address;
            if (prior != null && (prior.Address != address || !HandsService.DraftUnchanged(prior)))
            {
                if (prior.Address == address) Clear();
                return Fail("Cambió la conversación o el borrador. No lo modifiqué ni lo envié.");
            }
            if (prior == null && string.IsNullOrWhiteSpace(recipient) ||
                !string.IsNullOrWhiteSpace(recipient) && !HandsService.SameContact(recipient, address.Recipient))
                return Fail("El destinatario no coincide con la conversación verificada.");
            var mode = await k.Cortex.OwnerReview(words, false, prior != null, c);
            if (!Fresh() || prior != current) return Fail("La instrucción cambió durante la revisión.");
            var revision = mode is "revise" or "revise_send" or "discard";
            if (mode is not ("draft" or "compose_send" or "submit") && !revision ||
                (revision || mode == "submit") != (prior != null))
                return Fail("No pude vincular esa orden con un borrador. No envié nada.");
            var body = mode == "discard" ? "" : mode == "submit" ? prior!.Text : text?.Trim();
            if (body == null || mode != "discard" && body.Length == 0 || mode == "submit" && text != null && text != prior!.Text)
                return Fail("Falta el texto correcto. Conservé el borrador sin enviar.");
            var draft = new ChatDraft(address, body);
            var app = Desk.Name(Desk.Of((nint)address.Window));
            consumed = turn;
            if (mode != "submit")
            {
                var write = await k.Assistant.Act("draft.write", new { app, address, original = prior?.Text, body },
                    "Preparar borrador en " + address.Recipient, words,
                    token => k.Hands.PrepareChat(draft, token, prior), lang, Origin.Model, c: c);
                if (!write.Ok || write.Approval != null) return write;
                current = mode == "discard" ? null : draft;
                if (mode is not ("compose_send" or "revise_send")) return write;
            }
            if (!Fresh() || current != draft) return Fail("Se interrumpió la orden. No envié.");
            // Consume before attempting delivery. An uncertain result must never retry automatically.
            current = null;
            return await k.Assistant.Act("message.send", new { app, address, body, turn },
                "Enviar el texto verificado a " + address.Recipient, words,
                token => Fresh() ? k.Hands.SubmitChat(draft, token) : Task.FromResult(new Outcome(false, "Orden interrumpida.")),
                lang, Origin.Owner, named: true, c: c);
        }
        finally { serial.Release(); }
    }
}
