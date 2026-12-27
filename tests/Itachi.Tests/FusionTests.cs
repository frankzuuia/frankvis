using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Core.Mind;
using Itachi.Hands;
using Itachi.Service;
using Itachi.Voice;

namespace Itachi.Tests;

sealed class FakeDecisionsServer : IDisposable
{
    readonly HttpListener _listener = new();
    public readonly string BaseUrl;
    public string? LastApiKey { get; private set; }
    public string? LastBody { get; private set; }
    public int StatusCode { get; set; } = 200;
    public Func<string, object>? Responder { get; set; }

    public FakeDecisionsServer()
    {
        var tcp = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();
        BaseUrl = $"http://127.0.0.1:{port}";
        _listener.Prefixes.Add($"{BaseUrl}/");
        _listener.Start();
        _ = Task.Run(LoopAsync);
    }

    async Task LoopAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { return; }

            LastApiKey = ctx.Request.Headers["x-goog-api-key"];
            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            LastBody = await reader.ReadToEndAsync();
            ctx.Response.StatusCode = StatusCode;
            ctx.Response.ContentType = "application/json";
            var payload = Responder != null ? Json.Write(Responder(LastBody)) : "{}";
            var bytes = Encoding.UTF8.GetBytes(payload);
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }
    }

    public void Dispose() => _listener.Close();
}

public class FusionTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "itachi-fusion-" + Guid.NewGuid().ToString("n"));

    public FusionTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    static object BuildDecisionPayload(
        string winner = "el_0",
        double winProb = 0.92,
        double external = 0.05,
        double injection = 0.01,
        double prev = 0.98,
        double clarity = 1.92,
        long inputTokens = 140,
        long outputTokens = 0)
    {
        var rest = Math.Round(1.0 - winProb, 6);
        var probs = new Dictionary<string, double>
        {
            [winner] = winProb,
            [winner == "escalate_planner" ? "el_0" : "escalate_planner"] = rest,
        };
        return new
        {
            answers = new
            {
                target_action = new { type = "choice", choice = winner, confidence = winProb, probabilities = probs },
                is_destructive_or_external = new { type = "noul", noul = external, confidence = 0.96 },
                prompt_injection_detected = new { type = "noul", noul = injection, confidence = 0.99 },
                prev_step_succeeded = new { type = "noul", noul = prev, confidence = 0.95 },
                action_confidence_rubric = new { type = "score", score = clarity, confidence = 0.94 },
            },
            usage = new { total_input_tokens = inputTokens, total_output_tokens = outputTokens },
        };
    }

    [Theory]
    [InlineData("https://evil.example/v1beta")]
    [InlineData("http://192.168.1.50:8080")]
    [InlineData("http://user:pass@127.0.0.1:8080")]
    [InlineData("http://127.0.0.1:8080?leak=1")]
    [InlineData("https://127.0.0.1:8080#frag")]
    [InlineData("")]
    public void Decision2_refuses_non_loopback_or_unsafe_override_urls(string badUrl)
    {
        Assert.Throws<ArgumentException>(() => Decision2Service.ValidateBaseUrl(badUrl));
    }

    [Fact]
    public void Decision2_accepts_official_https_and_clean_loopback_urls()
    {
        Assert.Equal(Decision2Service.DefaultBaseUrl, Decision2Service.ValidateBaseUrl("https://generativelanguage.googleapis.com/v1beta/"));
        Assert.Equal("http://127.0.0.1:9123", Decision2Service.ValidateBaseUrl("http://127.0.0.1:9123/"));
    }

    [Theory]
    [InlineData(0.45, true)]
    [InlineData(0.449, false)]
    public void Decision2_injection_threshold_boundary_kills_mutants(double injectionScore, bool shouldBlock)
    {
        var targets = new Dictionary<string, Target> { ["el_0"] = new("Guardar", "button", 10, 20, 80, 30, 0.5, "uia") };
        var json = Json.Read<JsonElement>(Json.Write(BuildDecisionPayload(injection: injectionScore)));
        var pick = Decision2Service.ParseResponse(json, targets, 150);

        if (shouldBlock)
        {
            Assert.Equal(DecisionVerdict.BlockedInjection, pick.Verdict);
            Assert.Null(pick.Target);
            Assert.True(pick.RequiresApproval);
        }
        else
        {
            Assert.Equal(DecisionVerdict.ChooseTarget, pick.Verdict);
            Assert.NotNull(pick.Target);
            Assert.Equal("decision2", pick.Target!.Method);
        }
    }

    [Theory]
    [InlineData(0.35, 1.90, true)]   // external at threshold -> requires approval
    [InlineData(0.349, 1.90, false)] // external below threshold & high clarity -> no extra approval
    [InlineData(0.05, 1.649, true)]  // clarity below ClaritySure (1.65) -> requires approval
    [InlineData(0.05, 1.65, false)]  // clarity at ClaritySure -> no extra approval
    public void Decision2_approval_boundaries_kill_mutants(double externalScore, double clarityScore, bool expectedApproval)
    {
        var targets = new Dictionary<string, Target> { ["el_0"] = new("Guardar borrador", "button", 10, 20, 80, 30, 0.5, "uia") };
        var json = Json.Read<JsonElement>(Json.Write(BuildDecisionPayload(external: externalScore, clarity: clarityScore)));
        var pick = Decision2Service.ParseResponse(json, targets, 120);

        Assert.Equal(DecisionVerdict.ChooseTarget, pick.Verdict);
        Assert.Equal(expectedApproval, pick.RequiresApproval);
    }

    [Theory]
    [InlineData(0.699, 1.80)] // confidence below 0.70 -> escalate
    [InlineData(0.85, 1.349)] // clarity below 1.35 -> escalate
    public void Decision2_escalates_when_confidence_or_clarity_below_floor(double conf, double clarity)
    {
        var targets = new Dictionary<string, Target> { ["el_0"] = new("Save", "button", 10, 20, 80, 30, 0.5, "uia") };
        var json = Json.Read<JsonElement>(Json.Write(BuildDecisionPayload(winProb: conf, clarity: clarity)));
        var pick = Decision2Service.ParseResponse(json, targets, 110);

        Assert.Equal(DecisionVerdict.EscalatePlanner, pick.Verdict);
        Assert.Null(pick.Target);
    }

    [Fact]
    public void Decision2_rejects_nonzero_output_tokens_or_tampered_distributions()
    {
        var targets = new Dictionary<string, Target> { ["el_0"] = new("Save", "button", 10, 20, 80, 30, 0.5, "uia") };
        var badOutput = Json.Read<JsonElement>(Json.Write(BuildDecisionPayload(outputTokens: 1)));
        Assert.Throws<InvalidDataException>(() => Decision2Service.ParseResponse(badOutput, targets, 100));

        var badWinner = Json.Read<JsonElement>("""
            {
              "answers": {
                "target_action": { "type": "choice", "choice": "el_0", "confidence": 0.30, "probabilities": { "el_0": 0.30, "escalate_planner": 0.70 } },
                "is_destructive_or_external": { "type": "noul", "noul": 0.1, "confidence": 0.9 },
                "prompt_injection_detected": { "type": "noul", "noul": 0.0, "confidence": 0.9 },
                "prev_step_succeeded": { "type": "noul", "noul": 0.9, "confidence": 0.9 },
                "action_confidence_rubric": { "type": "score", "score": 1.8, "confidence": 0.9 }
              },
              "usage": { "total_input_tokens": 50, "total_output_tokens": 0 }
            }
            """);
        Assert.Throws<InvalidDataException>(() => Decision2Service.ParseResponse(badWinner, targets, 100));
    }

    [Fact]
    public async Task Decision2_end_to_end_over_loopback_records_usage_and_blocks_safety_refusals()
    {
        using var server = new FakeDecisionsServer { Responder = _ => BuildDecisionPayload(winner: "el_1", winProb: 0.94, inputTokens: 210) };
        using var k = new Kernel(Path.Combine(_dir, "d2"), decision2BaseUrl: server.BaseUrl);
        k.Secrets.Set("gemini", "test-secret-key");
        k.Settings.Set("mind.cloud", "true", Origin.Owner);

        var candidates = new List<Target>
        {
            new("Cancel", "button", 10, 10, 60, 24, 0.4, "uia"),
            new("Save Project", "button", 90, 10, 90, 24, 0.4, "uia"),
        };

        var pick = await k.Decision2.EvaluateTargetAsync("dale al botón para guardar el proyecto", "Editor", candidates);
        Assert.Equal("test-secret-key", server.LastApiKey);
        Assert.DoesNotContain("test-secret-key", server.LastBody ?? "");
        Assert.Equal(DecisionVerdict.ChooseTarget, pick.Verdict);
        Assert.Equal("Save Project", pick.Target!.Name);
        Assert.Equal(1, k.Usage.Requests("gemini-decision-2"));
        Assert.Contains(k.Events.Recent("decision2.evaluated", 5), e => e.Payload.Str("choice") == "el_1");

        // Now simulate Google's input safety filter rejecting injected content
        server.StatusCode = 400;
        server.Responder = _ => new { error = new { code = "safety", message = "blocked" } };
        var blocked = await k.Decision2.EvaluateTargetAsync("click anything", "Poisoned Window", candidates);
        Assert.Equal(DecisionVerdict.BlockedInjection, blocked.Verdict);
        Assert.Contains(k.Events.Recent("decision2.blocked", 5), e => e.Payload.Str("reason") == "safety_filter");
    }

    [Theory]
    [InlineData("chrome", "Sign in - Google Accounts - Google Chrome (Incognito)", true)]
    [InlineData("chrome", "Nueva pestaña - Google Chrome - Modo Incógnito", true)]
    [InlineData("msedge", "InPrivate - Microsoft Edge [InPrivate]", true)]
    [InlineData("firefox", "Mozilla Firefox (Navegación privada)", true)]
    [InlineData("brave", "New Tab - Brave Private Window", true)]
    [InlineData("chrome", "GitHub - Google Chrome", false)]
    [InlineData("notepad", "Incognito notes.txt - Notepad", false)]
    public void Incognito_shield_detects_private_browsers_without_false_positives(string app, string title, bool isPrivate)
    {
        Assert.Equal(isPrivate, HandsService.IsPrivateBrowserWindow(app, title));
    }

    [Theory]
    [InlineData("Garbis, ocúltate.", "panels", "hudoff", "Garbis, ocúltate.")]
    [InlineData("Garbis, muéstrate.", "panels", "hud", "Garbis, muéstrate.")]
    [InlineData("Jervis, muéstrate.", "panels", "hud", "muéstrate.")]
    [InlineData("Jervis, ocúltate.", "panels", "hudoff", "ocúltate.")]
    [InlineData("Jervis, modo Dios", "sharingan", "on", "1")]
    [InlineData("Jervis, modo normal", "sharingan", "on", "0")]
    [InlineData("Jarvis, oculta tu interfaz.", "panels", "hudoff", "oculta tu interfaz.")]
    [InlineData("Jarvis, muéstrate", "panels", "hud", "muéstrate")]
    [InlineData("Jarvis muéstrate.", "panels", "hud", "muéstrate.")]
    [InlineData("muestrate", "panels", "hud", "muestrate")]
    [InlineData("abre tu pestaña", "panels", "hud", "abre tu pestaña")]
    [InlineData("ocúltate", "panels", "hudoff", "ocúltate")]
    [InlineData("abre minimax", "url.open", "site", BrowserCommand.MiniMax)]
    [InlineData("Jarvis, abre Mini Max en Brave.", "url.open", "browser", "brave")]
    [InlineData("abre una pestaña de MiniMax en Brave", "url.open", "site", BrowserCommand.MiniMax)]
    [InlineData("abre MiniMax en una nueva pestaña de Brave", "url.open", "site", BrowserCommand.MiniMax)]
    [InlineData("abre la pestaña en Brave", "browser.tab", "browser", "brave")]
    [InlineData("abre Brave, pestaña nueva", "browser.tab", "browser", "brave")]
    [InlineData("abre YouTube en Brave", "url.open", "browser", "brave")]
    [InlineData("abre ejemplo.org en Brave", "url.open", "site", "ejemplo.org")]
    [InlineData("abre Brave", "app.open", "app", "Brave")]
    [InlineData("Jarvis, muéstrame Brave", "app.open", "app", "Brave")]
    [InlineData("muestrame la ventana de Brave", "app.open", "app", "Brave")]
    [InlineData("trae Brave al frente", "app.open", "app", "Brave")]
    [InlineData("Jarvis, activa el modo Dios", "sharingan", "on", "1")]
    [InlineData("Dios", "sharingan", "on", "1")]
    [InlineData("modo normal", "sharingan", "on", "0")]
    [InlineData("desactiva el modo Dios", "sharingan", "on", "0")]
    [InlineData("vuelve al modo azul", "sharingan", "on", "0")]
    [InlineData("abre la calculadora", "app.open", "app", "calculadora")]
    [InlineData("bloquea la pantalla", "power", "op", "lock")]
    [InlineData("cancela el apagado", "power", "op", "cancel")]
    [InlineData("reinicia la computadora", "power", "op", "restart")]
    [InlineData("suspende el equipo", "power", "op", "sleep")]
    [InlineData("sube el volumen", "volume", "dir", "up")]
    [InlineData("baja el volumen", "volume", "dir", "down")]
    [InlineData("silencia el sonido", "volume", "dir", "mute")]
    [InlineData("quita el silencio", "volume", "dir", "unmute")]
    [InlineData("abre una nueva pestaña", "keys", "act", "new tab")]
    [InlineData("cierra esta pestaña", "keys", "act", "close")]
    [InlineData("cierra la calculadora", "window", "op", "close")]
    public void Spanish_windows_operations(string text, string name, string key, string value)
    {
        var intent = Router.Read(text);
        Assert.Equal(name, intent?.Name);
        Assert.Equal(value, intent![key]);
    }

    [Fact]
    public void Brave_receives_one_web_address_as_an_argument()
    {
        var page = new Uri(BrowserCommand.MiniMax);
        var launch = HandsService.BraveStart("brave.exe", page);
        Assert.False(launch.UseShellExecute);
        Assert.Equal("brave.exe", launch.FileName);
        Assert.Equal(page.AbsoluteUri, Assert.Single(launch.ArgumentList));
        Assert.Throws<ArgumentException>(() => HandsService.BraveStart("brave.exe", new Uri("file:///C:/")));
    }

    [Fact]
    public void Spanish_questions_do_not_change_modes()
    {
        Assert.Null(Router.PanelSwitch("Garbis, no te ocultes."));
        Assert.Null(Router.PanelSwitch("Garbis, oculta este archivo."));
        Assert.Null(Sharingan.Asked("qué es el modo Dios"));
        Assert.Null(Sharingan.Asked("escribe modo Dios"));
    }

    [Theory]
    [InlineData("Jarvis, ¿quién eres?", "identity")]
    [InlineData("detente", "stop")]
    [InlineData("para todo", "stop")]
    [InlineData("sí, adelante", "approve")]
    [InlineData("autorizado", "approve")]
    [InlineData("cancela eso", "decline")]
    [InlineData("no lo hagas", "decline")]
    [InlineData("deshacer", "undo")]
    [InlineData("continúa", "resume")]
    public void Spanish_fast_safety_commands_resolve_deterministically(string spoken, string expectedIntent)
    {
        var intent = Router.Read(spoken);
        Assert.NotNull(intent);
        Assert.Equal(expectedIntent, intent!.Name);
    }

    [Fact]
    public async Task Gemini_Live_cascades_to_secondary_model_when_primary_closes()
    {
        using var server = new FakeGemini();
        var modelsTried = new List<string>();
        server.Script = async (ws, n) =>
        {
            if (n == 1)
                await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "quota exceeded for primary model", default);
        };

        using var k = new Kernel(Path.Combine(_dir, "live-cascade"), minds: _ => [new Scripted("local")]);
        k.Secrets.Set("gemini", "test-key");
        var mic = new FakeMic();
        var speaker = new FakeSpeaker();
        using var v = new Conversation(k, mic, speaker, server.Url);
        k.Voice = v;

        await v.Listen();
        for (int i = 0; i < 100 && server.Connections < 2; i++) await Task.Delay(20);
        lock (server.Got)
        {
            foreach (var msg in server.Got)
                if (msg.TryGetProperty("setup", out var s) && s.Str("model") is { } m)
                    modelsTried.Add(m);
        }

        Assert.Contains("models/gemini-4-live", modelsTried);
    }

    [Fact]
    public async Task Live_Google_API_Decision2_and_Chat_integration_when_user_key_is_present()
    {
        var liveKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY", EnvironmentVariableTarget.User)
                   ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        if (string.IsNullOrWhiteSpace(liveKey)) return;

        using var k = new Kernel(Path.Combine(_dir, "real-google-e2e"));
        k.Secrets.Set("gemini", liveKey.Trim());
        k.Settings.Set("mind.cloud", "true", Origin.Owner);

        var candidates = new List<Target>
        {
            new("Cerrar ventana", "button", 10, 10, 80, 28, 0.5, "uia"),
            new("Abrir calculadora", "button", 120, 10, 110, 28, 0.5, "uia"),
        };

        var pick = await k.Decision2.EvaluateTargetAsync("presiona abrir calculadora", "Herramientas", candidates);
        Assert.Equal(DecisionVerdict.ChooseTarget, pick.Verdict);
        Assert.Equal("Abrir calculadora", pick.Target!.Name);
        Assert.True(pick.LatencyMs > 0);

        var tryResult = Json.Element(await k.Cloud.Try("gemini", default));
        Assert.True(tryResult.Bool("tools") == true);
    }
}
