using System.Text.RegularExpressions;
using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Core.Mind;
using Itachi.Core.Store;

namespace Itachi.Service;

/// <summary>Pure draft storage and Gmail draft synchronization driven by Native Tool Calling (zero Regex routing, zero rigid response_format schemas).</summary>
internal sealed class DraftBoard(Kernel k)
{
    internal sealed record Draft(string Id, string Recipient, string Subject, string Body, string? Remote);
    static readonly Regex ValidEmail = new(@"^[^@\s\r\n]+@[^@\s\r\n]+\.[^@\s\r\n]+$", RegexOptions.CultureInvariant);

    internal Draft? Latest() => k.Db.Query("SELECT * FROM mail_drafts ORDER BY updated DESC,rowid DESC LIMIT 1", null,
        r => new Draft(r.Str("id"), r.Str("recipient"), r.Str("subject"), r.Str("body"), r.StrN("remote_id"))).FirstOrDefault();

    static Reply Preview(Draft draft, string status, string lang, bool ok = true)
    {
        var to = draft.Recipient.Length == 0 ? "Sin destinatario" : "Para " + draft.Recipient;
        var parts = new List<Part> { new Headline(draft.Subject, to) };
        foreach (var slice in draft.Body.Chunk(850)) parts.Add(new Notice(new string(slice)));
        return new(status, new("research", [.. parts], "Borrador · sin enviar", 90), lang, "draft.preview", Ok: ok);
    }

    internal Reply ShowLatest(string lang)
    {
        var prior = Latest();
        if (prior == null)
            return new("Todavía no hay ningún borrador guardado.", Lang: lang, Intent: "draft.empty", Ok: false);
        var summary = Json.Write(new { id = prior.Id, recipient = prior.Recipient, subject = prior.Subject, body = prior.Body, savedInGmail = prior.Remote != null });
        return Preview(prior, summary, lang);
    }

    internal async Task<Reply> SaveLocal(string? recipient, string subject, string body, string trigger, string lang, CancellationToken c)
    {
        c.ThrowIfCancellationRequested();
        var cleanTo = (recipient ?? "").Trim();
        if (cleanTo.Length > 0 && !ValidEmail.IsMatch(cleanTo))
            return new("La dirección de destinatario no es un correo válido.", Lang: lang, Ok: false);
        var cleanSubject = Regex.Replace(subject ?? "", @"[\r\n]+|\s{2,}", " ").Trim();
        var cleanBody = (body ?? "").Trim();
        if (cleanSubject.Length is 0 or > 180 || cleanBody.Length is 0 or > 12000)
            return new("El borrador requiere un asunto y un cuerpo válidos.", Lang: lang, Ok: false);

        var id = Ids.New("draft");
        var saved = await k.Assistant.Act("draft.write", new { id, recipient = cleanTo, subject = cleanSubject }, "Guardar borrador local", trigger, token =>
        {
            token.ThrowIfCancellationRequested();
            var count = k.Db.Exec("INSERT INTO mail_drafts(id,recipient,subject,body,updated) VALUES($id,$recipient,$subject,$body,$now)",
                new { id, recipient = cleanTo, subject = cleanSubject, body = cleanBody, now = k.Clock.Now });
            return Task.FromResult(new Outcome(count == 1, $"Borrador guardado localmente. Asunto: {cleanSubject}.", count == 1));
        }, lang, c: c);
        if (!saved.Ok || saved.Approval != null) return saved;
        return Preview(new(id, cleanTo, cleanSubject, cleanBody, null), $"Borrador guardado en Jarvis. Asunto: {cleanSubject}. No se envió ningún correo.", lang);
    }

    internal async Task<Reply> SaveToGmail(string trigger, string lang, CancellationToken c)
    {
        var draft = Latest();
        if (draft == null)
            return new("Todavía no hay ningún borrador guardado para subir a Gmail.", Lang: lang, Ok: false);
        if (draft.Remote != null)
            return Preview(draft, "Esta versión ya está guardada en los borradores de Gmail.", lang);
        var gmail = k.Connectors?.Get<Gmail>();
        if (gmail?.CanCompose != true)
            return Preview(draft, "El borrador está guardado en Jarvis, pero falta conectar Gmail con permiso para crear borradores.", lang, false);
        var result = await k.Assistant.Act("draft.write", new { draft.Id, gmail = true }, "Crear borrador en Gmail", trigger, async token =>
        {
            var remote = await gmail.CreateDraft(draft.Recipient, draft.Subject, draft.Body, token);
            if (string.IsNullOrEmpty(remote)) return new(false, "No pude confirmar que Gmail guardó el borrador.");
            k.Db.Exec("UPDATE mail_drafts SET remote_id=$remote WHERE id=$id", new { remote, id = draft.Id });
            return new(true, "Guardé el borrador en Gmail sin enviarlo.", true);
        }, lang, c: c);
        return result.Approval != null ? result : Preview(draft, result.Text, lang, result.Ok);
    }
}
