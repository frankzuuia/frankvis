using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Itachi.Core;
using Microsoft.Win32;
using static Itachi.Service.SkillLibrary;

namespace Itachi.Service;

// The model selects typed dependencies. Neither its output nor any guide is a command line.
internal static class SkillRuntime
{
    // A detected executable or package is weaker evidence than a successful functional probe.
    internal sealed record Check(string Kind, string Name, bool Ready, string Detail, string? TestedTool = null);
    internal sealed record ProcessResult(int Exit, string Output);
    internal static readonly string Dependencies = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".cache", "codex-runtimes", "codex-primary-runtime", "dependencies");
    internal static string BundledNode => Path.Combine(Dependencies, "node", "bin", "node.exe");
    static string BundledPython => Path.Combine(Dependencies, "python", "python.exe");
    static string Winget => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Microsoft", "WindowsApps", "winget.exe");
    static string SystemNode => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe");
    static string NpmCli => Path.Combine(Path.GetDirectoryName(SystemNode)!, "node_modules", "npm", "bin", "npm-cli.js");

    static bool Token(char ch) => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.' or '/' or '@';
    static bool Component(string s) => s.Length > 0 && char.IsAsciiLetterOrDigit(s[0]) &&
        s.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.') && !s.Contains("..") && !s.EndsWith('.');
    internal static bool PackageName(string kind, string name)
    {
        if (kind == "npm" && name.StartsWith('@'))
            return name[1..].Split('/') is [var scope, var item] && Component(scope) && Component(item);
        return Component(name) && (kind != "winget" || name.Contains('.'));
    }

    // Local package manifests disambiguate scoped imports that a model might label as an MCP tool.
    // Only already present modules qualify here. Discovery never authorizes a registry download.
    internal static IEnumerable<Requirement> LocalImports(string body)
    {
        var modules = Path.Combine(Dependencies, "node", "node_modules");
        if (!Directory.Exists(modules)) yield break;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in body.Replace("\r", "").Split('\n'))
        {
            var spans = line.Split('`');
            for (var i = 1; i < spans.Length - 1; i += 2)
            {
                var name = spans[i];
                if (!name.StartsWith('@') || !PackageName("npm", name) || !seen.Add(name)) continue;
                var manifest = Path.Combine(modules, name.Replace('/', Path.DirectorySeparatorChar), "package.json");
                if (File.Exists(manifest)) yield return new("npm", name, line.Trim());
            }
        }
    }

    internal static bool Grounded(string body, Requirement item)
    {
        if (string.IsNullOrWhiteSpace(item.Name) || item.Name.Any(char.IsControl) || string.IsNullOrWhiteSpace(item.Evidence)
            || !body.Contains(item.Evidence, StringComparison.Ordinal)) return false;
        if (item.Kind is "mcp" or "connection" or "manual") return true;
        if (item.Kind is not ("npm" or "pypi" or "program" or "winget") || !PackageName(item.Kind, item.Name)) return false;
        if (item.Version is { } version && (!Component(version) || !char.IsAsciiDigit(version[0])
            || !item.Evidence.Contains(version, StringComparison.Ordinal))) return false;
        if (item.Kind == "program") return true; // detection only, never runs an arbitrary executable
        var source = item.Evidence;
        for (int i = 0; i < source.Length;)
        {
            var at = source.IndexOf(item.Name, i, StringComparison.Ordinal);
            if (at < 0) return false;
            i = at + item.Name.Length;
            if ((at == 0 || !Token(source[at - 1])) && (i == source.Length || !Token(source[i])
                || item.Version != null && source[i] == '@')) return true;
        }
        return false;
    }

    static string? ProgramPath(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : name + ".exe");
        if (stem.Equals("node", StringComparison.OrdinalIgnoreCase) && File.Exists(BundledNode)) return BundledNode;
        if ((stem.Equals("python", StringComparison.OrdinalIgnoreCase) || stem.Equals("python3", StringComparison.OrdinalIgnoreCase)) &&
            File.Exists(BundledPython)) return BundledPython;
        var exe = stem + ".exe";
        foreach (var hive in new[] { "HKEY_CURRENT_USER", "HKEY_LOCAL_MACHINE" })
            if (Registry.GetValue(hive + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe, "", null)
                is string path && File.Exists(path.Trim('"'))) return path.Trim('"');
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(s => Path.IsPathFullyQualified(s) && !s.StartsWith(@"\\")).Select(s => Path.Combine(s, exe)).FirstOrDefault(File.Exists);
    }

    internal static async Task<ProcessResult> Invoke(string exe, IEnumerable<string> args, string cwd, CancellationToken c, string? input = null)
    {
        var info = new ProcessStartInfo(exe) {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = cwd,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        // No inherited registry credentials, proxy commands, startup modules or project hooks.
        foreach (var key in info.Environment.Keys.ToList())
            if (key.StartsWith("npm_", StringComparison.OrdinalIgnoreCase) || key.StartsWith("PIP_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("PYTHON", StringComparison.OrdinalIgnoreCase) || key.StartsWith("NODE_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase) || key.EndsWith("_TOKEN", StringComparison.OrdinalIgnoreCase) ||
                key.EndsWith("_KEY", StringComparison.OrdinalIgnoreCase)) info.Environment.Remove(key);
        info.Environment["PIP_CONFIG_FILE"] = "NUL";
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        c.ThrowIfCancellationRequested();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(c);
        stop.CancelAfter(TimeSpan.FromMinutes(4));
        using var p = Process.Start(info) ?? throw new IOException("No se pudo iniciar el gestor.");
        using var guard = stop.Token.Register(() => {
            try { if (!p.HasExited) p.Kill(true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        var output = p.StandardOutput.ReadToEndAsync(stop.Token);
        var errors = p.StandardError.BaseStream.CopyToAsync(Stream.Null, stop.Token);
        if (input != null) await p.StandardInput.WriteAsync(input.AsMemory(), stop.Token);
        p.StandardInput.Close();
        await p.WaitForExitAsync(stop.Token);
        await errors;
        return new(p.ExitCode, (await output).Trim());
    }

    static async Task<string?> ModuleVersion(string folder, Requirement r, CancellationToken c)
    {
        if (r.Kind == "npm")
        {
            var module = Path.Combine(folder, "node_modules", r.Name.Replace('/', Path.DirectorySeparatorChar), "package.json");
            if (!File.Exists(module)) return null;
            var package = Json.Read<JsonElement>(await File.ReadAllTextAsync(module, c));
            if (package.Str("name") != r.Name) return null;
            var node = File.Exists(BundledNode) ? BundledNode : SystemNode;
            var probe = await Invoke(node, ["--input-type=module", "-e",
                "import fs from 'node:fs'; if(!fs.existsSync(new URL(import.meta.resolve(process.argv[1]))))process.exitCode=1", r.Name], folder, c);
            return probe.Exit == 0 ? package.Str("version") : null;
        }
        if (!File.Exists(BundledPython)) return null;
        var root = Path.Combine(folder, "python");
        if (folder != Dependencies && !Directory.Exists(root)) return null;
        const string metadata = """
            import sys, importlib.metadata as m
            if sys.argv[1]: sys.path.insert(0,sys.argv[1])
            print(m.version(sys.argv[2]))
            """;
        var py = await Invoke(BundledPython, ["-I", "-B", "-c", metadata, folder == Dependencies ? "" : root, r.Name], Dependencies, c);
        return py.Exit == 0 ? py.Output : null;
    }

    static async Task<bool> Download(string folder, Requirement r, CancellationToken c)
    {
        if (r.Kind == "pypi")
        {
            if (!File.Exists(BundledPython)) return false;
            var spec = r.Name + (r.Version == null ? "" : "==" + r.Version);
            var result = await Invoke(BundledPython, ["-I", "-B", "-m", "pip", "--isolated", "--disable-pip-version-check",
                "--no-input", "install", "--target", Path.Combine(folder, "python"), "--only-binary=:all:", "--no-compile",
                "--index-url", "https://pypi.org/simple", "--report", Path.Combine(folder, r.Name + ".pip.json"), spec], folder, c);
            return result.Exit == 0;
        }
        if (r.Kind != "npm" || !File.Exists(SystemNode) || !File.Exists(NpmCli)) return false;
        var manifest = Path.Combine(folder, "package.json");
        if (!File.Exists(manifest)) await File.WriteAllTextAsync(manifest, """{"private":true}""", c);
        var config = Path.Combine(folder, "isolated.npmrc");
        await File.WriteAllTextAsync(config, "ignore-scripts=true\n", c);
        var package = r.Name + (r.Version == null ? "" : "@" + r.Version);
        var process = await Invoke(SystemNode, [NpmCli, "install", "--ignore-scripts", "--save-exact", "--no-fund",
            "--no-audit", "--no-bin-links", "--registry=https://registry.npmjs.org/", "--prefix", folder, "--userconfig", config,
            "--git=" + Path.Combine(folder, "disabled-git.exe"), "--", package], folder, c);
        return process.Exit == 0;
    }

    internal static bool MatchesMcp(string id, string server, string name, string qualified) =>
        new[] { server, name, qualified }.Contains(id, StringComparer.OrdinalIgnoreCase);
    internal static bool MatchesAccount(string name, string id, string label) =>
        id.Equals(name, StringComparison.OrdinalIgnoreCase) || label.Equals(name, StringComparison.OrdinalIgnoreCase);

    internal static async Task<Check> CheckOne(Kernel k, Requirement r, string folder, bool install, CancellationToken c)
    {
        Check Result(bool ok, string detail) => new(r.Kind, r.Name, ok, detail);
        try
        {
            c.ThrowIfCancellationRequested();
            if (r.Kind is "connection" or "mcp")
            {
                var ready = k.Mcp.ReadyTools().Where(t => MatchesMcp(r.Name, t.Server, t.Name, t.QualifiedName))
                    .Select(t => t.QualifiedName).ToArray();
                if (ready.Length != 0) return Result(true, "Herramientas anunciadas por el servidor activo: " + string.Join(", ", ready));
                if (r.Kind == "connection" && k.Connectors is { } connectors)
                {
                    var account = connectors.All.FirstOrDefault(x => MatchesAccount(r.Name, x.Id, x.Name));
                    if (account != null)
                    {
                        var synced = account.Missing() == null && connectors.State(account.Id) == "connected";
                        return Result(synced, synced ? "Última sincronización correcta." : "Falta una sincronización autenticada.");
                    }
                }
                return Result(false, "Sin sesión compatible registrada en Jarvis. La sesión de Codex no acredita este complemento.");
            }
            if (r.Kind == "manual") return Result(false, "Este requisito no tiene un verificador registrado.");
            if (!PackageName(r.Kind, r.Name)) return Result(false, "Identificador inválido.");
            if (r.Kind == "program")
            {
                var exe = ProgramPath(r.Name);
                if (exe != null && (exe == BundledPython || exe == BundledNode))
                {
                    var runtime = await Invoke(exe, ["--version"], Dependencies, c);
                    return Result(runtime.Exit == 0 && runtime.Output.Length > 0, "Versión local: " + runtime.Output);
                }
                if (exe != null) return Result(true, "Se detectó " + Path.GetFileName(exe) + " en el disco. La prueba de funcionamiento quedó sin ejecutar.");
                return Result(false, "Aplicación no localizada en el sistema. Se volverá a comprobar al verificar.");
            }
            if (r.Kind == "winget")
            {
                if (!File.Exists(Winget)) return Result(false, "No está disponible el gestor de Windows.");
                string[] exact = ["--id", r.Name, "--source", "winget", "--exact", "--disable-interactivity"];
                if (r.Version != null) exact = [.. exact, "--version", r.Version];
                async Task<bool> Exists() => (await Invoke(Winget, ["list", .. exact], folder, c)).Exit == 0;
                if (await Exists()) return Result(true, "Comprobado en Windows.");
                if (!install) return Result(false, "No encontrado en Windows.");
                var attempt = await Invoke(Winget, ["install", .. exact, "--scope", "user", "--silent", "--no-upgrade"], folder, c);
                return attempt.Exit == 0 && await Exists() ? Result(true, "Instalado y comprobado en Windows.") :
                    Result(false, "Windows no confirmó la instalación sin interacción o requiere permisos.");
            }
            if (r.Kind is not ("pypi" or "npm")) return Result(false, "Gestor desconocido.");
            if (r.Kind == "npm" && r.Name == WorkbookRuntime.Package)
            {
                if (r.Version != null) return Result(false, "No se confirmó la versión específica del motor requerida.");
                if (!await WorkbookRuntime.Probe(c)) return Result(false, "Falta el motor local o falló la prueba de cálculo y exportación.");
                return new(r.Kind, r.Name, true,
                    "Motor local comprobado con una suma. Resultado correcto y creación local de XLSX comprobada en un libro nuevo de una hoja.",
                    "skill_workbook");
            }
            bool Fits(string? version) => !string.IsNullOrEmpty(version) && (r.Version == null || version == r.Version);
            var root = r.Kind == "npm" ? Path.Combine(Dependencies, "node") : Dependencies;
            var version = Directory.Exists(root) ? await ModuleVersion(root, r, c) : null;
            if (Fits(version)) return Result(true, "Entorno local " + version);
            version = await ModuleVersion(folder, r, c);
            if (!Fits(version) && install && await Download(folder, r, c))
                version = await ModuleVersion(folder, r, c);
            return Fits(version) ? Result(true, "Paquete local " + version) :
                Result(false, "No se pudo verificar el paquete compatible en el entorno de la skill.");
        }
        catch (OperationCanceledException) when (c.IsCancellationRequested) { throw; }
        catch (Exception ex) { return Result(false, "Comprobación incompleta (" + ex.GetType().Name + ")."); }
    }
}
