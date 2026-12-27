using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Core.Mind;
using Itachi.Hands;
using AppTarget = Itachi.Hands.HandsService.ApplicationTarget;
using AppMatch = Itachi.Hands.Match;

namespace Itachi.Service;

/// <summary>Local, instance-scoped memory. A launch request and a verified foreground window are distinct facts.</summary>
internal sealed class Applications(Kernel k)
{
    internal sealed record Selection(string Name, AppTarget? Target = null)
    {
        public string Key => Target?.Identity ?? AppMatch.Norm(Name);
    }
    internal sealed record Resolution(Selection? App, IReadOnlyList<AppTarget> Options, Reply? Response = null);
    sealed record Recent(Selection App, bool Verified, DateTimeOffset Until);
    volatile Recent? last;
    Recent? Current => last is { } prior && k.Clock.Now < prior.Until ? prior : null;
    internal void Forget() => last = null;
    internal bool HasRecent => Current != null;
    internal void RememberFocused(string name) => last = new(new(name), true, k.Clock.Now.AddMinutes(15));

    static Reply Remembered(Recent prior, string lang) =>
        new(prior.Verified ? prior.App.Name : $"{prior.App.Name} · {(lang == "es" ? "inicio solicitado, carga sin verificar" : "launch requested, not verified")}",
            Lang: lang, Intent: "app.recall");

    internal async Task<Reply?> Recall(string text, string lang, CancellationToken c)
    {
        if (Current is not { } prior || !k.Cortex.Available()) return null;
        // The provider sees the current request and a presence bit, never the ledger or previous application.
        var choice = await k.Cortex.ChooseApplication(text, new Dictionary<string, string>(), true, false, c);
        return choice == "recall" && prior == Current ? Remembered(prior, lang) : null;
    }

    internal async Task<Resolution> Resolve(string name, string text, string lang, CancellationToken c)
    {
        c.ThrowIfCancellationRequested();
        if (Onscreen.Denied(text))
            return new(null, [], new Reply(lang == "es" ? "No abrí ninguna aplicación." : "No application opened.",
                Lang: lang, Intent: "app.cancel", Ok: false));
        var prior = Current;
        if (Desk.Find(name) is { } active && AppMatch.Score(name, Desk.Name(active)) >= .9)
            return new(new(name), []);
        var matches = await Task.Run(() => HandsService.FindApplications(name, c), c);
        var same = matches.Where(a => AppMatch.Norm(a.Name) == AppMatch.Norm(name)).ToArray();
        if (same.Length == 1) return new(new(same[0].Name, same[0]), []);
        if (same.Length > 1) return new(null, same);
        if (HandsService.DirectApplication(name))
            return new(new(name), []);
        var options = matches.Select((app, i) => (Id: $"option_{i}", App: app)).ToDictionary(x => x.Id, x => x.App);
        if (prior == null && options.Count == 0) return new(new(name), []);
        var available = options.ToDictionary(p => p.Key, p => p.Value.Name);
        var choice = await k.Cortex.ChooseApplication(text, available, prior != null, true, c);
        c.ThrowIfCancellationRequested();
        if (choice == "previous" && prior != null && prior == Current && matches.Count == 0)
            return new(prior.App, []);
        if (choice == "recall" && prior != null && prior == Current)
            return new(null, [], Remembered(prior, lang));
        if (choice != null && options.TryGetValue(choice, out var selected) &&
            matches.Count(m => AppMatch.Norm(m.Name) == AppMatch.Norm(selected.Name)) == 1)
            return new(new(selected.Name, selected), []);
        return new(null, matches);
    }

    internal async Task<Outcome> Execute(Selection app, CancellationToken c)
    {
        var outcome = app.Target is { } target ? await HandsService.OpenApplication(target, c) : await k.Hands.Open(app.Name, c);
        if (outcome.Ok) last = new(app, outcome.Verified, k.Clock.Now.AddMinutes(15));
        return outcome;
    }
}

public sealed partial class Assistant
{
    internal Applications Apps { get; } = new(k);
    internal void ForgetApplications()
    {
        lastNavigation = null;
        Apps.Forget();
        Offer([]);
    }

    internal async Task<Reply> FocusResolved(Win32Window open, string text, string lang, CancellationToken c, Run? run)
    {
        async Task<Outcome> Focus(CancellationToken token)
        {
            var ok = await Desk.Present(open, token);
            return new(ok, ok ? $"{Desk.Name(open)} está al frente." : $"No pude traer {Desk.Name(open)} al frente.", ok);
        }
        var result = await Act("window.manage", new { app = open.App, op = "front" },
            $"Mostrar {Desk.Name(open)}", text, Focus, lang, run == null ? Origin.Owner : Origin.Model, c: c);
        if (result.Ok && result.Approval == null && Desk.InFront(open)) run?.On(open.Handle);
        return result;
    }

    internal async Task<Reply?> FocusExisting(string name, string text, string lang, CancellationToken c, Run? run)
    {
        if (HandsService.InputArmed && !string.IsNullOrWhiteSpace(text) && !Onscreen.Denied(text) &&
            k.Attention.Mode(k.Presence).Mode is not (Quiet.Privacy or Quiet.Meeting or Quiet.Recording))
        {
            var open = Desk.Find(name);
            if (open != null && !HandsService.IsPrivateBrowserWindow(open.App, open.Title) && (AppMatch.Norm(open.App) == AppMatch.Norm(name) ||
                AppMatch.Score(name, Desk.Name(open)) >= .9))
                return await FocusResolved(open, text, lang, c, run);
            var titles = Desk.All().Where(w => !Desk.Own.Contains(w.Pid) && !HandsService.Browser(w.Handle) &&
                HandsService.DocumentTitle(w.Title, name)).Take(2).ToArray();
            if (titles.Length == 1) return await FocusResolved(titles[0], text, lang, c, run);
            var tabs = (await HandsService.ListTabs(c)).Where(t => HandsService.TabMatches(t.Title, name))
                .OrderByDescending(t => t.ActiveWindow).ThenBy(t => t.Minimized).ToArray();
            if (tabs.Length != 0)
            {
                var browser = tabs[0].Browser;
                var result = await Act("window.manage", new { app = browser, tab = name },
                    $"Mostrar {name}", text, token => HandsService.SwitchTab(name, browser, token),
                    lang, run == null ? Origin.Owner : Origin.Model, c: c);
                if (result.Ok && result.Approval == null && Desk.Front() is { } front) run?.On(front.Handle);
                return result;
            }
        }
        return null;
    }

    internal async Task<Reply> OpenApplication(string name, string text, string lang, CancellationToken c, Run? run = null)
    {
        if (await FocusExisting(name, text, lang, c, run) is { } existing)
        {
            if (existing.Ok && existing.Approval == null) Apps.RememberFocused(name);
            return existing;
        }
        var resolved = await Apps.Resolve(name, text, lang, c);
        if (resolved.Response != null) return resolved.Response;
        Task<Reply> Launch(Applications.Selection app, CancellationToken token) =>
            Act("app.launch", new { app = app.Name, target = app.Target?.Identity }, $"Open {app.Name}", text,
                x => run == null ? Apps.Execute(app, x) : run.FollowOpening(Apps.Execute(app, x)),
                lang, run == null ? Origin.Owner : Origin.Model, run?.Tainted ?? false, c: token, foreign: run?.Foreign ?? false);
        if (resolved.App is { } found)
            return await (run == null ? Launch(found, c) : run.OncePerApplication(found.Key, () => Launch(found, c)));

        var labels = resolved.Options.Select((a, i) => $"{i + 1}. {a.Name} ({a.Source})").ToArray();
        if (run == null && labels.Length > 0)
            Offer(resolved.Options.Select((a, i) => new Choice(labels[i], token => Launch(new(a.Name, a), token))));
        var question = lang == "es" ? "¿Qué aplicación quieres abrir?" : "Which application did you mean?";
        var prompt = string.Join(Environment.NewLine, new[] { question }.Concat(labels));
        return new(prompt, Note(prompt), lang, "app.clarify", Ok: false);
    }

    internal Task<Reply> LaunchShortcut(AppTarget shortcut, string text, string lang, CancellationToken c, Run? run = null)
    {
        var selection = new Applications.Selection(shortcut.Name, shortcut);
        Task<Reply> Launch() => Act("app.launch", new { app = selection.Name, target = shortcut.Identity }, $"Open {selection.Name}", text,
            x => run == null ? Apps.Execute(selection, x) : run.FollowOpening(Apps.Execute(selection, x)),
            lang, run == null ? Origin.Owner : Origin.Model, run?.Tainted ?? false, c: c, foreign: run?.Foreign ?? false);
        return run == null ? Launch() : run.OncePerApplication(selection.Key, Launch);
    }
}
