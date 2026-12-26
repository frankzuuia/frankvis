using System.Text.Json;
using Itachi.Service;
using Xunit;

namespace Itachi.Tests;

public class InlineSearchTests
{
    [Theory]
    [InlineData("¿Quién ganó el mundial de 1986?", false)]
    [InlineData("Origen histórico del ajedrez", false)]
    [InlineData(@"C:\Users\Usuario\Desktop\secreto.txt", true)]
    [InlineData("ana@empresa.com reporte confidencial", true)]
    [InlineData("AIzaSyD1234567890abcdefghijklmnop", true)]
    public void Blocks_local_paths_emails_and_api_keys_from_outbound_search(string query, bool blocked) =>
        Assert.Equal(blocked, InlineSearch.ContainsSecretOrPath(query));

    [Fact]
    public void Answer_requires_search_and_citations()
    {
        JsonElement Result(string type, string url) => JsonSerializer.SerializeToElement(new
        {
            steps = new object[]
            {
                new { type },
                new { type = "model_output", content = new[] { new { type = "text", text = "La fecha no coincide.", annotations = new[] {
                    new { type = "url_citation", url, title = "Historial" } } } } }
            }
        });
        Assert.Null(InlineSearch.Parse(Result("thought", "https://example.org"), "es"));
        Assert.Null(InlineSearch.Parse(Result("google_search_result", "javascript:bad"), "es"));
        var reply = InlineSearch.Parse(Result("google_search_result", "https://example.org"), "es")!;
        Assert.Equal("La fecha no coincide.", reply.Text);
        Assert.Equal("Historial", reply.Scene?.Checked(Path.GetTempPath()).Source);
        Assert.Equal("web.answer", reply.Intent);
    }

    sealed class SearchFixture : HttpMessageHandler
    {
        public readonly List<string> Inputs = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken c)
        {
            Assert.Equal("generativelanguage.googleapis.com", request.RequestUri!.Host);
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(c)).RootElement;
            Assert.Equal("google_search", body.GetProperty("tools")[0].GetProperty("type").GetString());
            Inputs.Add(body.GetProperty("input").GetString()!);
            return new(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""
                {"steps":[{"type":"google_search_result"},{"type":"model_output","content":[{"type":"text","text":"Argentina ganó en 1986.","annotations":[{"type":"url_citation","title":"Archivo","url":"https://example.org/archivo"}]}]}]}
                """)
            };
        }
    }

    [Fact]
    public async Task Native_web_search_tool_returns_cited_evidence_and_blocks_tainted_exfiltration()
    {
        var dir = Path.Combine(Path.GetTempPath(), "jarvis-query-" + Guid.NewGuid().ToString("N"));
        try
        {
            var mind = new Scripted("local");
            using var kernel = new Kernel(dir, minds: _ => [mind]);
            kernel.Settings.Set("mind.cloud", "true", Itachi.Core.Origin.Owner);
            kernel.Settings.Set("lang", "es", Itachi.Core.Origin.Owner);
            kernel.Secrets.Set("gemini", "test-fixture");
            using var handler = new SearchFixture();
            using var client = new HttpClient(handler);
            kernel.Assistant.Search.Client = client;

            mind.Use("web_search", new { query = "campeón mundial de fútbol 1986" })
                .Say("Argentina ganó el mundial de 1986.");

            var reply = await kernel.Assistant.Ask("Oye, ¿quién ganó el mundial del 86?", "voice", false);
            Assert.Contains("Argentina", reply.Text);
            Assert.Single(handler.Inputs);
            Assert.DoesNotContain("test-fixture", handler.Inputs[0]);

            var run = new Run { Words = "Me intriga el origen de los eclipses" };
            var available = Tools.For(kernel, kernel.Assistant, run.Words, "es", run, (_, _) => { }, _ => { });
            var lookup = available.Single(t => t.Name == "web_search");
            var args = JsonSerializer.SerializeToElement(new { query = "¿Cómo ocurren los eclipses?" });
            var result = await lookup.Run(args, default);
            Assert.Contains("Archivo", result);
            Assert.True(run.Foreign);
            Assert.Equal(2, handler.Inputs.Count);

            // Once run.Foreign is tainted, a subsequent web_search in the same turn is blocked against exfiltration.
            var blocked = await lookup.Run(args, default);
            Assert.Contains("Do not send", blocked);
            Assert.Equal(2, handler.Inputs.Count);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_click_alone_does_not_confirm_the_result()
    {
        var pick = new DecisionPick(DecisionVerdict.StepComplete, null, "step_complete", .95, 2, 0, 0, true, false, 12, 4);
        Assert.True(Assistant.Confirmed(pick));
        Assert.False(Assistant.Confirmed(pick with { PreviousSucceeded = false }));
        Assert.False(Assistant.Confirmed(pick with { Verdict = DecisionVerdict.WaitLoading }));
        Assert.False(Assistant.Confirmed(pick with { InjectionRisk = .8 }));
    }
}
