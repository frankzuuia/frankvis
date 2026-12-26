using Itachi.Core.Planning;
using Itachi.Core.Store;

namespace Itachi.Core.Mind;

public sealed record Brief(string Greeting, string Spoken, Scene Scene, bool Serious);

/// <summary>
/// Writes briefings from state. Every clause is there because a fact put it there; with nothing to say it says so.
/// Humour is rationed: never when something is urgent, at most once a day, and no line twice in a row.
/// </summary>
public sealed class Briefer(Settings settings, Db db, IClock clock)
{
    bool Es => settings.Get("lang") == "es";
    string Sir => settings.Get("address", Es ? "señor" : "sir");
    static readonly System.Globalization.CultureInfo EsCulture = new("es-MX");
    string Pick(string slot, params string[] options)
    {
        var last = db.Scalar("SELECT count FROM spoken WHERE key=$k", new { k = "line." + slot }) as long? ?? -1;
        var next = (last + 1) % options.Length;
        db.Exec("INSERT INTO spoken(key,at,count) VALUES($k,0,$next) ON CONFLICT(key) DO UPDATE SET count=$next", new { k = "line." + slot, next });
        return options[next];
    }

    public string Hello(DateTimeOffset now) => Es
        ? now.LocalDateTime.Hour switch { < 5 => "Aún despierto", < 12 => "Buenos días", < 19 => "Buenas tardes", _ => "Buenas noches" }
        : now.LocalDateTime.Hour switch { < 5 => "Still up", < 12 => "Good morning", < 17 => "Good afternoon", _ => "Good evening" };
    bool MayJoke(bool serious) => !serious && settings.Flag("humour", true) && (db.Scalar("SELECT at FROM spoken WHERE key='joke'") as long? ?? 0) < clock.Now.AddHours(-20).ToUnixTimeMilliseconds();
    string Joke(params string[] o) { db.Exec("INSERT INTO spoken(key,at,count) VALUES('joke',$now,1) ON CONFLICT(key) DO UPDATE SET at=$now", new { now = clock.Now }); return Pick("joke", o); }

    public Brief Start(Plan plan, List<Issue> issues, string? cloudNote, DateTimeOffset? lastSeen)
    {
        var now = clock.Now; var top = issues.Where(i => i.Severity != Severity.Info).ToList(); var serious = top.Any(i => i.Severity == Severity.Urgent);
        var hello = $"{Hello(now)}, {Sir}.";
        var said = new List<string> { hello };
        var today = plan.On(now.LocalDateTime.Date).GroupBy(b => b.Task).Select(g => plan.For(g.Key)!).ToList();
        if (cloudNote != null) said.Add(cloudNote);
        if (Es)
        {
            if (top.Count > 0) said.Add($"{(top.Count == 1 ? "Un asunto requiere" : $"{top.Count} asuntos requieren")} tu atención. {top[0].What} {top[0].Recommend}");
            if (today.Count > 0) said.Add(top.Count > 0 ? $"Después de eso: {Quote(today[0].Task.Title)}{(today.Count > 1 ? $", y luego {today[1].Task.Title}" : "")}." : $"Tu día está despejado: {string.Join(" y ", today.Take(2).Select(t => Quote(t.Task.Title)))}.");
            else if (top.Count == 0) said.Add(plan.Outlooks.Count == 0 ? "Aún no hay nada en mi lista. Dime en qué estás trabajando y llevaré el seguimiento." : "No hay pendientes obligatorios para hoy.");
            if (top.Count == 0 && today.Count > 0 && MayJoke(serious)) said.Add(Joke("Un día sospechosamente tranquilo.", "Revisé dos veces. Todo está en orden.", "Disfrútalo mientras dure."));
        }
        else
        {
            if (top.Count > 0) said.Add($"{(top.Count == 1 ? "One thing needs" : $"{Count(top.Count)} things need")} your attention. {top[0].What} {top[0].Recommend}");
            if (today.Count > 0) said.Add(top.Count > 0 ? $"After that: {Quote(today[0].Task.Title)}{(today.Count > 1 ? $", then {Phrase.List(today.Skip(1).Take(1).Select(t => Quote(t.Task.Title)))}" : "")}." : $"Today is clear enough: {Phrase.List(today.Take(2).Select(t => Quote(t.Task.Title)))}.");
            else if (top.Count == 0) said.Add(plan.Outlooks.Count == 0 ? "Nothing is on my list yet. Tell me what you're working on and I'll keep track of it." : "Nothing has to happen today.");
            if (top.Count == 0 && today.Count > 0 && MayJoke(serious)) said.Add(Joke("A suspiciously manageable day.", "I checked twice. It really is that reasonable.", "I'd enjoy it while it lasts."));
        }
        return new(hello, string.Join(" ", said), Mission(plan, issues, hello), serious);
    }

    public Scene Mission(Plan plan, List<Issue> issues, string? hello = null)
    {
        var now = clock.Now; var r = Routine.From(settings); var day = now.LocalDateTime.Date;
        var dateStr = Es ? now.LocalDateTime.ToString("dddd d 'de' MMMM", EsCulture) : now.LocalDateTime.ToString("dddd, d MMMM", System.Globalization.CultureInfo.InvariantCulture);
        var parts = new List<Part> { new Headline(hello ?? $"{Hello(now)}.", dateStr) };
        var blocks = plan.On(day).ToList();
        var items = new List<AgendaItem>();
        foreach (var i in issues.Where(i => i.Severity != Severity.Info).Take(2)) items.Add(new(i.What, i.Critical is { } c && c > now ? (Es ? "antes de " : "by ") + (c.LocalDateTime.Date == day ? Phrase.Clock(c) : Phrase.Day(c, now)) : (Es ? "ahora" : "now"), i.Recommend, "warn"));
        foreach (var b in blocks.GroupBy(b => b.Task).Take(4 - items.Count)) items.Add(new(b.First().Title, Phrase.Clock(b.Min(x => x.Start)), Note(plan.For(b.Key), now, Es)));
        if (items.Count > 0) parts.Add(new Agenda([.. items]));
        else parts.Add(new Notice(plan.Outlooks.Count == 0 ? (Es ? "Sin proyectos aún. Di “nuevo video” o agrega una tarea para empezar." : "No projects yet. Say “new video” to begin.") : (Es ? "No hay pendientes obligatorios para hoy." : "Nothing has to happen today."), "quiet"));
        if (blocks.Count > 0)
        {
            var from = blocks.Min(b => b.Start); var to = blocks.Max(b => b.End); var end = new DateTimeOffset(day + r.End.ToTimeSpan(), now.Offset);
            parts.Add(new Timeline(from < now ? from : now, to > end ? to : end, [.. blocks.Take(8).Select(b => new Mark(b.Start, b.End, b.Title))]));
        }
        return new("mission", [.. parts], Seconds: 24);
    }

    static string? Note(Outlook? o, DateTimeOffset now, bool es = false) => o == null ? null : o.Late ? (es ? "Atrasado" : "Running late") : o.MustFinish is { } d && d - now < TimeSpan.FromDays(6) ? $"{(es ? "Para " : "Needed ")}{Phrase.Day(d, now)}" : $"{(es ? "Aprox. " : "About ")}{Phrase.Length(o.Task.Estimate)}";
    static string Quote(string s) => char.ToLowerInvariant(s[0]) + s[1..];
    static string Count(int n) => n switch { 2 => "Two", 3 => "Three", 4 => "Four", _ => n.ToString() };

    public string Nudge(Intervention i)
    {
        var now = clock.Now; var t = Quote(i.Task.Task.Title); var time = Phrase.Clock(now); var serious = i.Task.Task.Hard && i.Task.Late;
        var effect = i.Task.Late ? "It's already cutting into its deadline." : i.Task.MustFinish is { } d ? $"Leaving it pushes what's due {Phrase.Day(d, now)}." : "";
        return i.Push switch
        {
            Push.Remind => MayJoke(serious) ? Joke($"It's {time}, {Sir}. I admire the commitment to this one, but you still have to {t}. {effect}", $"{time}, {Sir}. The next episode will wait. Your plan to {t} is less patient. {effect}", $"A gentle observation, {Sir}: it's {time}, and you meant to {t}. {effect}") : $"{Sir.ToUpperInvariant()[0] + Sir[1..]}, it's {time}. You still have to {t}. {effect}".Trim(),
            Push.Intervene => $"It's {time}. I'm setting up what you need to {t}. Say “ten minutes” if you want a little longer.",
            _ => $"It's {time}, so I'm pausing this and opening your work, as we agreed. Say “undo” and I'll put it back.",
        };
    }

    public Brief Evening(Plan plan, List<WorkTask> doneToday)
    {
        var now = clock.Now; var tomorrow = plan.On(now.LocalDateTime.Date.AddDays(1)).GroupBy(b => b.Task).Select(g => g.First().Title).ToList();
        var late = plan.Outlooks.Where(o => o.Late).ToList();
        var said = doneToday.Count switch
        {
            0 => "Nothing was marked done today.",
            1 => $"You finished {Quote(doneToday[0].Title)}.",
            _ => $"You finished {doneToday.Count} things today, including {Quote(doneToday[0].Title)}.",
        };
        if (tomorrow.Count > 0) said += $" Tomorrow starts with {Quote(tomorrow[0])}.";
        if (late.Count > 0) said += $" {late[0].Task.Title} still needs a decision.";
        else if (doneToday.Count > 2 && MayJoke(false)) said += " " + Joke($"Remarkable efficiency today, {Sir}.", "I have nothing to complain about. It's unsettling.");
        var parts = new List<Part> { new Headline("That's the day.", said) };
        if (tomorrow.Count > 0) parts.Add(new Agenda([.. tomorrow.Take(4).Select(t => new AgendaItem(t, null, null))], "Tomorrow"));
        return new("", said, new("mission", [.. parts], Seconds: 14), late.Count > 0);
    }
}
