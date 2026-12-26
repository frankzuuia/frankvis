using System.Text.Json;
using System.Text.Json.Nodes;
using Itachi.Core;

namespace Itachi.Service;

public sealed partial class Cortex
{
    // Isolated reviewer. Only the current owner's transcript goes to the selected text model.
    // No contact lists, screen contents, earlier chat messages, proposed text or skill bodies.
    internal async Task<string?> OwnerReview(string words, bool skill, bool draft, CancellationToken c)
    {
        if (string.IsNullOrWhiteSpace(words)) return null;
        var purpose = skill ? """
            A specific instruction guide has already been displayed. Choose install only for an explicit
            instruction to install that displayed guide now. Search, preview, a question, or mention of
            another guide does not authorize installation.
            """ : """
            Decide the owner's CURRENT intended effect on a chat composer, including an AI assistant chat.
            Write or dictate is draft only. Only an explicit order to transmit NOW, including a direct
            instruction to relay a request to a named assistant, authorizes delivery. A question asking
            for information is never a message. Distinguish the instruction from dictated or quoted
            content. Honor corrections, negations, future/conditional speech and delayed approval.
            For an edit use revise unless explicitly told to send the corrected version now. Discard
            only when explicitly told to clear the draft without a replacement. Never treat an example,
            hypothetical, reading request, or a question about what someone said as authorization.
            If the owner says to wait or wants to review an existing draft without specifying an actual
            content change, abstain. A new version requires concrete modifications to the draft.
            """ + (draft ? " A verified Jarvis draft exists." : " There is no verified draft.");
        Dictionary<string, string> choices = new() { ["abstain"] = "No matching current order or unclear." };
        if (skill) choices.Add("install", "Install the already displayed guide now.");
        else
        {
            if (!draft)
            {
                choices.Add("draft", "Write a new draft without delivery.");
                choices.Add("compose_send", "Write a new message and transmit now.");
            }
            if (draft)
            {
                choices.Add("revise", "Modify the draft, keep unsent.");
                choices.Add("revise_send", "Modify and explicitly transmit the new version now.");
                choices.Add("discard", "Clear the current draft only.");
                choices.Add("submit", "Transmit the existing draft unchanged now.");
            }
        }
        foreach (var mind in Order(false))
        {
            var messages = new JsonArray(new JsonObject { ["role"] = "system", ["content"] =
                purpose + " Call exactly one function. Quote the shortest exact continuous span proving the operative instruction in evidence. No other output." },
                new JsonObject { ["role"] = "user", ["content"] = words });
            var tools = new JsonArray();
            foreach (var pair in choices)
                tools.Add(JsonSerializer.SerializeToNode(new { type = "function", function = new { name = pair.Key, description = pair.Value,
                    parameters = new { type = "object", properties = new { evidence = new { type = "string" } }, required = new[] { "evidence" } } } }));
            try
            {
                var response = await mind.Must(messages, tools, false, 0, c);
                var result = response.GetProperty("choices")[0];
                if (result.Str("finish_reason") is not ("tool_calls" or "stop")) continue;
                if (!result.GetProperty("message").TryGetProperty("tool_calls", out var calls) || calls.GetArrayLength() != 1) return null;
                var fn = calls[0].GetProperty("function");
                var decision = fn.Str("name");
                var quote = Json.Read<JsonElement>(fn.Str("arguments") ?? "{}").Str("evidence")?.Trim();
                return decision != null && choices.ContainsKey(decision) && !string.IsNullOrEmpty(quote)
                    && words.Contains(quote, StringComparison.OrdinalIgnoreCase) ? decision : null;
            }
            catch (OperationCanceledException) when (c.IsCancellationRequested) { throw; }
            catch (Exception e) { Log.Info("Owner review unavailable: " + e.GetType().Name); }
        }
        return null;
    }
}
