using System.Text.Json;
using Itachi.Core;
using Itachi.Core.Store;
using Itachi.Service;
using Itachi.Voice;

namespace Itachi.Tests;

public sealed partial class ApplicationResolutionTests
{
    const string InventoryRequest = "Revisa todas las skills que tienes instaladas y enumera cada una de sus herramientas y dependencias. Comprueba cuáles funcionan realmente y dime cuáles faltan. También explícame qué puedes hacer con cada una y dame un ejemplo práctico.";

    [Fact]
    public void Inventory_spoken_status_must_match_each_dependency()
    {
        const string facts = "Detectado sin prueba de funcionamiento. python3. Sin comprobar. node_modules.";
        Assert.True(Conversation.MatchesInventory(facts, "Detectado sin prueba de funcionamiento: Python 3. Sin comprobar: node modules."));
        Assert.False(Conversation.MatchesInventory(facts, "Detectado sin prueba de funcionamiento. Python3 y node_modules."));
        Assert.False(Conversation.MatchesInventory(facts, "Detectado sin prueba de funcionamiento. node_modules. Sin comprobar. python3."));
        Assert.False(Conversation.MatchesInventory(facts, facts + " Todo funciona."));
        var run = new Run { Words = InventoryRequest };
        var first = run.StartInventory(facts + "\nSegunda guía.");
        Assert.Null(run.NextInventory("Otro texto."));
        Assert.Equal("Segunda guía.", run.NextInventory(first));
        var next = run.InventoryLiteral!;
        run.InvalidateInstruction();
        Assert.Null(run.NextInventory(next));
        Assert.Null(run.Literal);
    }

    [Fact]
    public void Inventory_interrupt_preserves_only_delivered_parts()
    {
        using var db = new Db(":memory:");
        var history = new LiveTurns();
        var now = DateTimeOffset.UtcNow;
        var old = history.Token;
        history.Record(db, now, InventoryRequest, "");
        history.Append("Primera guía. ");
        Assert.Equal("Primera guía. Segunda guía.", history.Append("Segunda guía."));
        history.Interrupt(db, now, "", false);
        Assert.True(old.IsCancellationRequested);
        Assert.Equal("", history.Take());
        history.Record(db, now, "", "respuesta tardía");
        Assert.Equal("Primera guía. Segunda guía.", db.Scalar("SELECT text FROM turns WHERE who='itachi'"));
        history.Append("lectura sin verificar");
        history.Interrupt(db, now, "Léemelo", true);
        Assert.Equal("", history.Take());
        Assert.Equal(2L, db.Scalar("SELECT COUNT(*) FROM turns"));
        history.Append("Comprobé");
        history.Interrupt(db, now, "Revisa otra vez", false);
        Assert.Equal("Comprobé", db.Scalar("SELECT text FROM turns ORDER BY id DESC LIMIT 1"));
        Assert.Equal(4L, db.Scalar("SELECT COUNT(*) FROM turns"));
    }

    [Fact]
    public void Inventory_transcript_cannot_cross_a_newer_written_request()
    {
        using var db = new Db(":memory:");
        var history = new LiveTurns();
        var other = new LiveTurns();
        var now = DateTimeOffset.UtcNow;
        history.Record(db, now, InventoryRequest, "Primera parte.");
        history.Append("Fin del informe.");
        other.Record(db, now, "Otra petición", "Otro resultado");
        history.Interrupt(db, now, "", false);
        Assert.Equal("Otro resultado", db.Scalar("SELECT text FROM turns ORDER BY id DESC LIMIT 1"));
        Assert.Equal("Primera parte.", db.Scalar("SELECT text FROM turns WHERE who='itachi' ORDER BY id LIMIT 1"));
    }

    static SkillLibrary.Guide[] LoadInventory(Kernel k)
    {
        var source = Path.GetFullPath(Environment.GetEnvironmentVariable("JARVIS_INVENTORY_QA")!);
        Assert.NotEqual(source, Path.GetFullPath(Paths.Data));
        var real = new SkillLibrary(source);
        var skills = Directory.CreateDirectory(Path.Combine(Paths.Data, "skills"));
        var receipts = Directory.CreateDirectory(Path.Combine(Paths.Data, "skill-runtime"));
        // Limit this regression to the two public runtime guides. Do not copy private guides or credentials.
        var guides = real.Installed().Where(g => g.Name is "excel-live-control" or "Spreadsheets" &&
            g.Source.StartsWith(@".codex\plugins\cache\openai-primary-runtime\spreadsheets\", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, guides.Length);
        foreach (var g in guides)
        {
            var state = Assert.IsType<SkillLibrary.Receipt>(real.Status(g));
            File.WriteAllText(Path.Combine(skills.FullName, g.Key + ".json"), Json.Write(g));
            File.WriteAllText(Path.Combine(receipts.FullName, g.Key + ".json"), Json.Write(state));
        }
        Assert.Equal(2, k.Assistant.Goals.Skills.Installed().Count);
        return guides;
    }

    [LiveFact("JARVIS_INVENTORY_QA")]
    public async Task Inventory_real_receipts_refresh_without_install_or_stale_success()
    {
        var previous = Paths.Data;
        var profile = Directory.CreateTempSubdirectory("jarvis-inventory-");
        try
        {
            using var k = new Kernel(profile.FullName);
            var guides = LoadInventory(k);
            var catalog = k.Assistant.Goals.Skills;
            var run = new Run { Words = InventoryRequest };
            var tool = DesktopTools(k, run)["skill_library"];
            var original = guides.ToDictionary(x => x.Key, x => catalog.Status(x)!);
            var begin = DateTime.UtcNow;
            var response = await tool.Run(Json.Element(new { action = "list" }), default);
            var items = Json.Read<JsonElement[]>(response[response.IndexOf("[{", StringComparison.Ordinal)..]);
            Assert.Equal(2, items.Length);
            Assert.All(items, x => Assert.True(x.GetProperty("checkedUtc").GetDateTime() >= begin));
            var dependencies = items.SelectMany(x => x.GetProperty("dependencies").EnumerateArray()).ToArray();
            Assert.Equal(original.Values.Sum(x => x.Needs.Length), dependencies.Length);
            var tested = Assert.Single(dependencies, x => x.Str("status") == "Función comprobada");
            Assert.Equal(WorkbookRuntime.Package, tested.Str("name"));
            foreach (var requirement in original.Values.SelectMany(x => x.Needs))
            {
                var dependency = Assert.Single(dependencies, x => x.Str("name") == requirement.Name);
                if (requirement.Kind == "program") Assert.Equal("Detectado sin prueba de funcionamiento", dependency.Str("status"));
                if (requirement.Kind is "connection" or "manual") Assert.Equal("Sin comprobar", dependency.Str("status"));
            }
            Assert.DoesNotContain("\"ready\"", response);
            Assert.All(guides, x => Assert.DoesNotContain(x.Description, response));
            var audit = Assert.Single(k.Events.Recent("skills.inspected")).Payload;
            Assert.Equal(2, audit.GetProperty("refreshed").GetInt32());
            Assert.Equal(1, audit.GetProperty("tested").GetInt32());
            Assert.Equal(original.Values.Sum(x => x.Needs.Length), audit.GetProperty("checks").GetInt32());
            Assert.DoesNotContain(InventoryRequest, audit.GetRawText());
            Assert.True(catalog.HasWorkbookEngine());
            foreach (var g in guides)
            {
                var current = catalog.Status(g)!;
                Assert.True(current.CheckedUtc > original[g.Key].CheckedUtc);
                Assert.Equal(original[g.Key].Digest, current.Digest);
                Assert.Equal(current.Needs.Length, current.Checks.Length);
            }
            var book = guides.Single(x => original[x.Key].WorkbookReady);
            var live = guides.Single(x => x != book);
            var bookCheck = catalog.Status(book)!.CheckedUtc;
            var liveCheck = catalog.Status(live)!.CheckedUtc;
            var check = await tool.Run(Json.Element(new { action = "verify", id = live.Key[..16] }), default);
            Assert.Contains(live.Name, check);
            Assert.Equal(bookCheck, catalog.Status(book)!.CheckedUtc);
            Assert.True(liveCheck < catalog.Status(live)!.CheckedUtc);
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => catalog.Inspect(k, guides, cancel.Token));
            var path = Path.Combine(profile.FullName, "skill-runtime", book.Key + ".json");
            File.WriteAllText(path, Json.Write(original[book.Key] with { Digest = "" }));
            Assert.False(catalog.HasWorkbookEngine());
            var invalid = Assert.Single(await catalog.Inspect(k, [book], default));
            Assert.Null(invalid.CheckedUtc);
            Assert.Empty(invalid.Checks);
            Assert.DoesNotContain("XLSX comprobada", invalid.Summary);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                catalog.Provision(k, new(book, original[book.Key].Needs), true, false, default));
            var instructions = original[book.Key] with { IncludeTools = false, Checks = [] };
            File.WriteAllText(path, Json.Write(instructions));
            var guideOnly = Assert.Single(await catalog.Inspect(k, [book], default));
            Assert.Empty(guideOnly.Checks);
            Assert.Null(guideOnly.CheckedUtc);
            Assert.False(catalog.HasWorkbookEngine());
            Assert.False(catalog.Status(book)!.IncludeTools);
            var spoken = new Run { Words = InventoryRequest, LiveInventory = true };
            var native = DesktopTools(k, spoken)["skill_library"];
            await native.Run(Json.Element(new { action = "list", delivery = "lookup", id = live.Key[..16] }), default);
            Assert.Null(spoken.Literal);
            await native.Run(Json.Element(new { action = "verify", delivery = "report", id = live.Key[..16] }), default);
            Assert.Same(spoken.Literal, spoken.InventoryLiteral);
            Assert.Contains("sin comprobar", spoken.Literal);
            spoken.InvalidateInstruction();
            Assert.Null(spoken.InventoryLiteral);
            var parallel = await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => catalog.Inspect(k, [live], default)));
            Assert.All(parallel, result => Assert.NotNull(Assert.Single(result).CheckedUtc));
            Assert.NotNull(catalog.Status(live));
            Assert.Empty(Directory.GetFiles(Path.Combine(profile.FullName, "skill-runtime"), "*.tmp"));
            Assert.Empty(k.Guardian.History());
            Assert.False(Directory.Exists(catalog.Output));
        }
        finally { Paths.Data = previous; profile.Delete(true); }
    }

    [LiveFact("JARVIS_INVENTORY_LIVE_QA")]
    public Task Inventory_real_live_owner_question_uses_current_evidence() => WithProvider(async k =>
    {
        var guides = LoadInventory(k);
        var root = Environment.GetEnvironmentVariable("JARVIS_MODEL_QA")!;
        var model = Environment.GetEnvironmentVariable("JARVIS_INVENTORY_LIVE_QA")!;
        using var session = new LiveSession(new Secrets(Path.Combine(root, "secrets")), k.Settings, k.Usage, model, new());
        using var voice = new Conversation(k);
        var run = new Run { Words = InventoryRequest, LiveInventory = true };
        var tools = DesktopTools(k, run);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var history = new LiveTurns();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int audio = 0, completed = 0, generation = 0;
        session.Run = async (name, args, token) =>
        {
            Interlocked.Increment(ref generation);
            output.WriteLine(name + " " + args.Str("action") + " " + args.Str("delivery"));
            if (name != "skill_library" || args.Str("action") is not ("list" or "verify"))
                throw new InvalidOperationException("Read-only inventory test");
            try
            {
                var response = await tools[name].Run(args, token);
                Interlocked.Increment(ref completed);
                return response;
            }
            catch (Exception ex) { answered.TrySetException(ex); throw; }
        };
        session.Said += part => { Interlocked.Increment(ref generation); if (run.Literal != null) history.Append(part); };
        session.Audio += chunk => { Interlocked.Increment(ref generation); if (run.Literal != null) audio += chunk.Length; };
        // Live may complete its acknowledgement while the native tool response is queued.
        // Observe the same late follow-up that the application's LiveTurns.Record accepts.
        async Task Settle(int at)
        {
            await Task.Delay(TimeSpan.FromSeconds(7));
            if (Volatile.Read(ref generation) == at) answered.TrySetResult();
        }
        session.TurnDone += () =>
        {
            history.Append(" ");
            var at = Interlocked.Increment(ref generation);
            if (Volatile.Read(ref completed) > 0 && audio > 0) _ = Settle(at);
        };
        session.Closed += error => answered.TrySetException(error);
        await session.Connect(voice.Persona(), tools.Values, timeout.Token);
        var begin = DateTime.UtcNow;
        await session.Tell(InventoryRequest);
        var reports = new List<string>();
        do
        {
            await answered.Task.WaitAsync(timeout.Token);
            var section = history.Take();
            var expected = Assert.IsType<string>(run.InventoryLiteral);
            var retried = false;
            while (!Conversation.MatchesInventory(expected, section))
            {
                var rest = Conversation.RemainingReading(expected, section);
                if (rest == null)
                {
                    if (retried) break;
                    retried = true;
                    output.WriteLine("Rejected before playback: " + section);
                    section = "";
                    audio = 0;
                }
                answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                await session.Tell(Conversation.LiteralRequest(SkillLibrary.ForSpeech(rest ?? expected)));
                await answered.Task.WaitAsync(timeout.Token);
                var fragment = history.Take();
                if (string.IsNullOrWhiteSpace(fragment)) break;
                section += fragment;
            }
            output.WriteLine("Expected=" + expected + " transcript=" + section);
            Assert.True(Conversation.MatchesInventory(expected, section), section);
            reports.Add(section);
            Assert.True(audio > 0);
            if (run.NextInventory(expected) is not { } next) break;
            answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            audio = 0;
            await session.Tell(Conversation.LiteralRequest(SkillLibrary.ForSpeech(next)));
        } while (true);
        var speech = string.Join(" ", reports);
        output.WriteLine($"Model={model} checks={completed} ms={clock.ElapsedMilliseconds}");
        Assert.Equal(guides.Length, reports.Count);
        Assert.Contains("Ejemplo hipotético", speech, StringComparison.OrdinalIgnoreCase);
        Assert.All(reports, part => Assert.Contains("Ejemplo", part, StringComparison.OrdinalIgnoreCase));
        Assert.True(audio > 0);
        Assert.False(string.IsNullOrWhiteSpace(speech));
        Assert.All(guides, x => Assert.True(k.Assistant.Goals.Skills.Status(x)!.CheckedUtc >= begin));
        var compact = new string(speech.Where(char.IsLetter).Select(char.ToLowerInvariant).ToArray());
        foreach (var dependency in new[] { "excel", "chatgpt", "spreadsheet", "python", "node" })
            Assert.Contains(dependency, compact);
        Assert.True(compact.Contains("artifact") || compact.Contains("artefact"), speech);
        Assert.DoesNotContain("nopasópruebas", compact);
        Assert.DoesNotContain("nopasólaspruebas", compact);
        Assert.DoesNotContain("excelqueestáverificadoyfuncionando", compact);
        Assert.DoesNotContain("detectedonly", compact);
        Assert.DoesNotContain("functiontested", compact);
        Assert.DoesNotContain("unverified", compact);
        Assert.Empty(k.Guardian.History());
    });
}
