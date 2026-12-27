using System.Text.Json;
using Itachi.Core;
using Itachi.Core.Guardian;
using static Itachi.Service.SkillRuntime;

namespace Itachi.Service;

internal sealed partial class SkillLibrary
{
    internal sealed record Receipt(string Key, string Name, string Source, string Digest, Requirement[] Needs,
        Check[] Checks, DateTime CheckedUtc, bool IncludeTools)
    {
        public bool Complete => IncludeTools && Checks.Length == Needs.Length && Checks.All(x => x.Ready);
        public bool WorkbookReady => IncludeTools && Checks.Any(x => x.Kind == "npm" && x.Name == WorkbookRuntime.Package && x.Ready);
        public string Summary => Name + (WorkbookReady ? " · creación local de XLSX comprobada" : "") + (Complete ? Needs.Length == 0 ? " · guía sin dependencias declaradas" : " · requisitos detectados"
            : IncludeTools ? " · guía guardada, quedan comprobaciones pendientes" : " · solo guía") +
            string.Concat(Checks.Select(x => "\n" + (x.Ready ? "✓ " : "Pendiente · ") + x.Name + " · " + x.Detail));
    }

    readonly SemaphoreSlim setup = new(1, 1);
    readonly string runtime = Path.Combine(data, "skill-runtime");
    internal string Output => Path.Combine(data, "skill-output");

    static void EnsureDirectory(string dir)
    {
        Directory.CreateDirectory(dir);
        if (!Plain(dir)) throw new IOException("Se rechazó un enlace en la ruta de herramientas.");
    }

    internal Receipt? Status(Guide guide)
    {
        var file = Path.Combine(runtime, guide.Key + ".json");
        try
        {
            if (!File.Exists(file) || !Plain(runtime) || !Plain(file)) return null;
            // Receipts are replaced atomically. Readers keep the previous file handle valid
            // without blocking Windows from publishing a new version.
            using var input = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
            var result = Json.Read<Receipt>(input.ReadToEnd());
            if (result is not { Needs: not null, Checks: not null } || result.Key != guide.Key ||
                result.Needs.Any(x => x == null) || result.Checks.Any(x => x == null) ||
                result.Digest != new Plan(guide, result.Needs).Digest) return null;
            if (result.IncludeTools && (result.Needs.Length != result.Checks.Length ||
                !result.Needs.Zip(result.Checks).All(pair => pair.First.Kind == pair.Second.Kind && pair.First.Name == pair.Second.Name))) return null;
            return result;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    internal bool HasWorkbookEngine() => Installed().Any(g => Status(g) is { IncludeTools: true } state &&
        state.Needs.Any(x => x.Kind == "npm" && x.Name == WorkbookRuntime.Package && Grounded(g.Body, x))
        && state.Checks.Any(x => x.Kind == "npm" && x.Name == WorkbookRuntime.Package && x.Ready));

    internal Task<Plan> Prepare(Kernel kernel, Guide guide, CancellationToken c) => kernel.Cortex.PlanSkill(guide, c);

    internal static string ForSpeech(string text) => string.Join(" ", text
        .Split(['@', '/', '_', '-', '\\', ' '], StringSplitOptions.RemoveEmptyEntries));

    internal sealed record InventoryItem(string Id, string Name, string Source, DateTime? CheckedUtc, Check[] Checks, string Summary)
    {
        // Keep marketing descriptions and the installation flag Ready out of the model's evidence.
        // A found executable, a connected tool, and a successful test answer different questions.
        static string State(Check x, bool es) => (x.Ready, x.TestedTool, es) switch
        {
            (false, _, true) => "Sin comprobar",
            (true, null, true) => "Detectado sin prueba de funcionamiento",
            (_, _, true) => "Función comprobada",
            (false, _, _) => "Unverified",
            (_, null, _) => "Detected without a functional test",
            _ => "Function tested"
        };

        internal string Reading(string language, string? example)
        {
            var es = language.StartsWith("es", StringComparison.OrdinalIgnoreCase);
            if (Checks.Length == 0) return Summary;
            var lines = new List<string> { Name };
            foreach (var group in Checks.GroupBy(x => State(x, es)))
                lines.Add(string.Join(", ", group.Select(x => x.Name)) + ", " + group.Key.ToLowerInvariant());
            foreach (var check in Checks.Where(x => x.Ready && x.TestedTool != null))
                lines.Add(check.Detail.TrimEnd('.'));
            if (!string.IsNullOrWhiteSpace(example))
            {
                var tested = Checks.Any(x => x.Ready && x.TestedTool != null);
                var title = tested ? (es ? "Ejemplo" : "Example")
                    : (es ? "Ejemplo hipotético, pendiente de verificación" : "Hypothetical example pending verification");
                lines.Add(title + ". " + example.Trim().TrimEnd('.'));
            }
            return string.Join(". ", lines) + ".";
        }

        internal object Report(int number, string language) => new
        {
            number, Id, Name, Source, CheckedUtc,
            dependencyCount = Checks.Length,
            dependencies = Checks.Select((x, i) => new
            {
                item = i + 1, x.Name,
                status = State(x, language.StartsWith("es", StringComparison.OrdinalIgnoreCase)),
                x.Detail
            }),
            withoutCurrentChecks = Checks.Length == 0 ? Summary : null
        };
    }

    // A list and a diagnostic share the same read-only probes. Never promote a text-only install
    // or fall back to an old success when its plan is unavailable or has changed.
    internal async Task<InventoryItem[]> Inspect(Kernel kernel, IEnumerable<Guide> guides, CancellationToken c)
    {
        List<InventoryItem> items = [];
        foreach (var guide in guides.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Key))
        {
            // Serialize the initial snapshot with the writer. Provision validates the same
            // plan again under the gate in case an installation intervenes.
            await setup.WaitAsync(c);
            Receipt? prior;
            try { prior = Status(guide); }
            finally { setup.Release(); }
            Receipt? fresh = null;
            var summary = guide.Name + " · solo guía, sin inventario de dependencias verificable";
            if (prior is { IncludeTools: true })
            {
                try
                {
                    fresh = await Provision(kernel, new(guide, prior.Needs), true, false, c);
                    summary = fresh.Summary;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    summary = guide.Name + " · no se pudo actualizar la comprobación (" + ex.GetType().Name + ")";
                }
            }
            else if (prior is { IncludeTools: false })
            {
                summary = guide.Name + " · solo guía, sin herramientas habilitadas" +
                    string.Concat(prior.Needs.Select(x => "\nSin comprobar · " + x.Name));
            }
            items.Add(new(guide.Key[..16], guide.Name, guide.Source,
                fresh?.CheckedUtc, fresh?.Checks ?? [], summary));
        }
        return [.. items];
    }

    internal Display SavedPlans() => new([.. Installed().OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
        .Select(g => Status(g) is { } receipt ? new Plan(g, receipt.Needs) : null).OfType<Plan>()],
        Guid.Empty, DateTime.UtcNow.AddMinutes(10));

    internal async Task<Receipt> Provision(Kernel kernel, Plan plan, bool include, bool install, CancellationToken c, bool reinstall = false)
    {
        await setup.WaitAsync(c);
        try
        {
            c.ThrowIfCancellationRequested();
            var guide = plan.Guide;
            if (reinstall)
            {
                if (!install || !Installed().Contains(guide) || Status(guide) is not { } reviewed ||
                    reviewed.Digest != plan.Digest) throw new InvalidOperationException("Cambió el plan revisado.");
                if (!include) return reviewed;
            }
            else if (install)
            {
                var saved = Install(guide);
                if (!saved.Verified) throw new IOException(saved.Message);
            }
            else if (!Installed().Contains(guide) || Status(guide) is not { } prior ||
                prior.Digest != plan.Digest || prior.IncludeTools != include)
                throw new InvalidOperationException("Guía o plan ausente o modificado.");
            EnsureDirectory(runtime);
            var folder = Path.Combine(runtime, plan.Digest);
            EnsureDirectory(folder);
            List<Check> checks = [];
            if (include)
            {
                foreach (var r in plan.Needs)
                {
                    c.ThrowIfCancellationRequested();
                    var localModule = r.Kind == "npm" && SkillRuntime.LocalImports(guide.Body).Any(item => item.Name == r.Name);
                    var allowPackages = install && !localModule && kernel.Guardian.Evaluate(new("software.install",
                        new { guide.Key, plan.Digest, r.Kind, r.Name, r.Version }, Origin.Owner, "skill.install",
                        "Instalar requisito incluido en el plan aprobado", Named: true)).Verdict == Verdict.Allow;
                    var check = Grounded(guide.Body, r)
                        ? await CheckOne(kernel, r, folder, allowPackages, c)
                        : new Check(r.Kind, r.Name, false, "Sin evidencia suficiente para preparar este requisito.");
                    checks.Add(check);
                }
            }
            var record = new Receipt(guide.Key, guide.Name, guide.Source, plan.Digest, plan.Needs, [.. checks], DateTime.UtcNow, include);
            var path = Path.Combine(runtime, guide.Key + ".json");
            var temporary = Path.Combine(runtime, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await File.WriteAllTextAsync(temporary, Json.Write(record), c);
                c.ThrowIfCancellationRequested();
                if (File.Exists(path) && !Plain(path)) throw new IOException("Ruta no válida.");
                File.Move(temporary, path, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            if (Status(guide)?.CheckedUtc != record.CheckedUtc) throw new IOException("El registro de la instalación no se pudo verificar.");
            return record;
        }
        finally { setup.Release(); }
    }

    internal async Task<Outcome> InstallSelection(Kernel k, Cortex.Selection selection, CancellationToken c)
    {
        List<string> notes = [];
        var complete = true;
        foreach (var plan in selection.Plans)
        {
            c.ThrowIfCancellationRequested();
            try
            {
                var result = await Provision(k, plan, selection.IncludeTools, true, c, selection.Saved);
                notes.Add(result.Summary);
                complete &= result.Complete || !selection.IncludeTools;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                notes.Add(plan.Guide.Name + " · instalación sin verificar. " + ex.Message);
                complete = false;
            }
        }
        return new(true, string.Join("\n\n", notes), complete);
    }
}
