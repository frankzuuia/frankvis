using System.Globalization;
using System.Text.RegularExpressions;
using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Core.Mind;
using Itachi.Hands;

namespace Itachi.Service;

/// <summary>Read RPD locally. Do not send the project dashboard, account or other tabs to a model.</summary>
internal sealed class StudioLimits(Kernel k)
{
    internal const string Url = "https://aistudio.google.com/rate-limit?timeRange=last-1-day";
    const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    static readonly Regex Pair = new(@"(?<![\w.,])(?<used>\d+(?:[.,]\d+)?[kKmM]?)\s*/\s*(?<limit>\d+(?:[.,]\d+)?[kKmM]?|ilimitad[oa]|unlimited)(?!\w)", O);
    internal sealed record Row(string Model, long Used, long? Limit, bool Rounded)
    {
        public string Remaining => Limit == null ? "sin límite diario" :
            (Rounded ? "aprox. " : "") + Math.Max(0, Limit.Value - Used).ToString("N0", CultureInfo.GetCultureInfo("es-MX"));
    }
    internal sealed record Table(string Project, List<Row> Rows);
    internal static bool Active(Win32Window? w) => w != null && HandsService.Browser(w.Handle)
        && w.Title.Contains("Google AI Studio", StringComparison.OrdinalIgnoreCase) && !HandsService.IsPrivateBrowserWindow(w.App, w.Title);


    static long Number(string value)
    {
        var suffix = char.ToUpperInvariant(value[^1]);
        var scale = suffix == 'K' ? 1000 : suffix == 'M' ? 1000000 : 1;
        var digits = value.TrimEnd('k','K','m','M');
        digits = scale == 1 ? digits.Replace(",", "").Replace(".", "") : digits.Replace(',', '.');
        return decimal.TryParse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
            && n <= 1_000_000_000 ? (long)(n * scale) : -1;
    }

    internal static Table? Parse(IEnumerable<string> cells)
    {
        var text = Regex.Replace(string.Join(" ", cells), @"\s+", " ");
        var columns = Regex.Match(text, @"\bRPM(?:\s+arrow_\w+|\s*[↓↑])?\s+TPM\s+RPD\b", O);
        if (!columns.Success) return null;
        var header = text[..columns.Index];
        if (!Regex.IsMatch(header, @"\b(?:1 d[ií]a|[uú]ltimo d[ií]a|1 day|last day|past day|last 1 day)\b", O)
            || Regex.IsMatch(header, @"\b(?:[2-9]|\d{2,}) (?:d[ií]as|days)\b", O)) return null;
        var project = Regex.Match(header, @"\b(?:proyecto|project)\s+((?:(?!\b(?:proyecto|project)\b).){1,80}?)(?=\s+(?:expand_more|importa|import |per[ií]odo|time range|period|l[ií]mites|rate limits))", O);
        var table = text[columns.Index..];
        var starts = Regex.Matches(table, @"\b(?:gemini|gemma|imagen|veo|lyria)\s+(?=[\w.])", O);
        var rows = new List<Row>();
        for (var i = 0; i < starts.Count; i++)
        {
            var row = table[starts[i].Index..(i + 1 < starts.Count ? starts[i + 1].Index : table.Length)];
            var pairs = Pair.Matches(row);
            if (pairs.Count != 3) continue;
            var model = Regex.Split(row[..pairs[0].Index].Trim(),
                @"\s+(?:modelos? de |text.out|other models|otros modelos|api (?:en|de)|live api|decisions api|multimodal|audio generation|image generation)", O)[0].Trim();
            if (model.Length is < 5 or > 65 || rows.Any(x => x.Model.Equals(model, StringComparison.OrdinalIgnoreCase))) continue;
            var used = pairs[2].Groups["used"].Value;
            var limit = pairs[2].Groups["limit"].Value;
            long? cap = char.IsDigit(limit[0]) ? Number(limit) : null;
            var count = Number(used);
            if (count >= 0 && cap is not < 0) rows.Add(new(model, count, cap, char.IsLetter(used[^1])));
        }
        return rows.Count == 0 || !project.Success ? null : new(project.Groups[1].Value.Trim(), rows);
    }

    internal static Reply Report(Table table, string words)
    {
        var selected = table.Rows.Where(r => words.Contains(r.Model, StringComparison.OrdinalIgnoreCase)
            || words.Contains(r.Model.Replace("Gemini ", "", StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase)).ToList();
        if (selected.Count == 0 && Regex.IsMatch(words, @"\b(?:gemini\s+\d|decision \d|flash lite|gemma \d)", O))
            return new("No identifiqué ese modelo en las filas que pude leer. ¿Qué nombre muestra el panel?", Lang: "es", Intent: "studio.limits", Ok: false);
        if (selected.Count == 0) selected = table.Rows;
        var usage = Regex.IsMatch(words, @"\b(?:he usado|llevo|se usaron)\b", O);
        string Value(Row x) => usage ? $"{x.Used} solicitudes registradas" : x.Remaining;
        var lines = selected.Select(x => $"{x.Model} · {Value(x)}").ToArray();
        var main = selected.OrderByDescending(x => x.Model.Contains("Decision") || x.Model.Contains("4 Live") || x.Model.Contains("Flash Lite")).Take(4);
        var spoken = $"En {table.Project}, para hoy: " + string.Join(". ", main.Select(x => $"{x.Model}, {Value(x)}")) + ".";
        if (lines.Length > 4) spoken += " Te muestro las demás filas que pude leer.";
        return new(spoken, new("research", [new Headline(usage ? "Uso diario" : "Solicitudes restantes hoy", table.Project),
            new Notice(string.Join("\n", lines.Take(16)))], "Google AI Studio · RPD · Último día", 55), "es", "studio.limits");
    }

    internal async Task<Reply> Check(string words, CancellationToken c)
    {
        string[] plan = ["Abrir límites en Brave", "Comprobar proyecto y día", "Calcular las solicitudes restantes"];
        void Step(int n, string state = "working") => k.Steps("Google AI Studio", plan, n, state);
        Step(0);
        if (!HandsService.InputArmed || k.Attention.Mode(k.Presence).Mode is Quiet.Recording or Quiet.Privacy or Quiet.Meeting)
            return new("El control de pantalla está en pausa. No consulté datos de tu cuenta.", Lang: "es", Ok: false);
        var existing = Desk.All().Where(Active).OrderByDescending(w => w.Handle == Desk.Front()?.Handle)
            .ThenByDescending(w => Regex.IsMatch(w.Title, "rate limit|frecuencia", O)).FirstOrDefault();
        nint bound = 0;
        if (existing != null)
        {
            var focus = await k.Assistant.Act("window.manage", new { app = existing.App }, $"Restaurar Google AI Studio en {Desk.Name(existing)}", words,
                async x => { var ok = await Desk.Focus(existing.Handle, x); return new(ok, ok ? $"{Desk.Name(existing)} al frente." : $"{Desk.Name(existing)} no tomó el foco.", ok); }, "es", c: c);
            if (focus.Approval != null) return focus;
            if (focus.Ok) bound = existing.Handle;
        }
        if (bound == 0)
        {
            var tab = await k.Assistant.Act("window.manage", new { app = "browser" }, "Localizar la pestaña de Google AI Studio",
                words, x => HandsService.SwitchTab("Google AI Studio", "", x), "es", c: c);
            if (tab.Approval != null) return tab;
            if (tab.Ok && Desk.Front() is { } found && Active(found)) bound = found.Handle;
        }
        var reuse = bound != 0;
        for (int attempt = reuse ? -3 : 0; attempt < 7; attempt++)
        {
            if (attempt == 0)
            {
                if (bound != 0 && Desk.Front()?.Handle != bound) break;
                var opened = await k.Assistant.Act("url.open", new { host = "aistudio.google.com" },
                    "Consultar límites de Google AI Studio", words, x => k.Hands.Browse(Url, x, Desk.All().Any(w => w.App.Equals("brave", StringComparison.OrdinalIgnoreCase))), "es", c: c);
                if (!opened.Ok || opened.Approval != null) { Step(0, "failed"); return opened; }
                bound = 0;
            }
            Step(1);
            await Task.Delay(attempt < 0 ? 180 : 400 + attempt * 160, c);
            var window = Desk.Front();
            if (!Active(window))
            {
                if (bound != 0) break;
                continue;
            }
            if (bound != 0 && bound != window!.Handle) break;
            bound = window!.Handle;
            var table = Parse(await k.Hands.StudioTable(bound, c));
            if (table == null && (attempt >= 2 || attempt == -1))
            {
                var view = await k.Hands.Look(bound, c, show: true);
                table = Parse(view.All.Where(t => !t.Frame).OrderBy(t => t.Cy / 14).ThenBy(t => t.X).Select(t => t.Name));
                if (table == null && (attempt >= 4 || attempt == -1) && Desk.Front()?.Handle == bound)
                    table = Parse(await k.Hands.Text(bound).WaitAsync(c));
            }
            if (table == null || Desk.Front()?.Handle != bound) continue;
            Step(2);
            var result = Report(table, words);
            Step(3, result.Ok ? "done" : "failed");
            return result;
        }
        Step(1, "failed");
        return new("No pude verificar el proyecto, el período de un día y las columnas de la tabla. Dejé el panel abierto en Brave.", Lang: "es", Intent: "studio.limits", Ok: false);
    }
}
