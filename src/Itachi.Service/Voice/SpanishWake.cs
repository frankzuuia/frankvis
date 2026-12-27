using System.Text.Json;
using Itachi.Core;
using Vosk;

namespace Itachi.Voice;

// Entirely local. Only the keyword decision leaves this object. Short utterances are
// decoded again slightly slower to cover fast pronunciations without widening the vocabulary.
internal sealed class SpanishWake : IDisposable
{
    readonly Model model;
    readonly VoskRecognizer decoder;
    readonly string name;
    readonly List<short> recent = [];
    readonly short[] pcm = new short[Mic.Frame];
    int tick, stable;

    internal SpanishWake(string directory, string keyword)
    {
        Vosk.Vosk.SetLogLevel(-1);
        model = new Model(directory);
        name = keyword.ToLowerInvariant();
        try
        {
            if (model.FindWord(name) < 0) throw new InvalidOperationException("Keyword outside the local model.");
            decoder = new(model, Mic.Rate);
            decoder.SetMaxAlternatives(12);
        }
        catch { model.Dispose(); throw; }
    }

    bool Named(string? text) => text?.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Contains(name, StringComparer.OrdinalIgnoreCase) == true;

    bool Matches(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var result = doc.RootElement;
        if (!result.TryGetProperty("alternatives", out var alternatives)) return Named(result.Str("text"));
        if (alternatives.GetArrayLength() == 0) return false;
        var best = alternatives[0].Num("confidence");
        return alternatives.EnumerateArray().Any(a => Named(a.Str("text")) &&
            (best == null || best - a.Num("confidence") <= 4));
    }

    internal void Reset()
    {
        recent.Clear();
        tick = stable = 0;
        decoder.Reset();
    }

    internal bool Hear(float[] frame, bool pause)
    {
        for (int i = 0; i < frame.Length; i++)
            pcm[i] = (short)(Math.Clamp(frame[i], -1, 1) * short.MaxValue);
        recent.AddRange(pcm);
        if (recent.Count > 3 * Mic.Rate) recent.RemoveRange(0, Mic.Frame);
        bool endpoint = decoder.AcceptWaveform(pcm, pcm.Length);
        if (!endpoint && !pause)
        {
            if (++tick % 4 != 0) return false;
            using var partial = JsonDocument.Parse(decoder.PartialResult());
            stable = Named(partial.RootElement.Str("partial")) ? stable + 1 : 0;
            if (stable < 2) return false;
            Reset();
            return true;
        }
        bool found = Matches(decoder.FinalResult());
        if (!found && recent.Count > 0)
        {
            decoder.Reset();
            const double speed = .90;
            var slow = new short[(int)(recent.Count / speed)];
            for (int n = 0; n < slow.Length; n++) slow[n] = recent[(int)(n * speed)];
            decoder.AcceptWaveform(slow, slow.Length);
            found = Matches(decoder.FinalResult());
        }
        Reset();
        return found;
    }

    public void Dispose() { decoder.Dispose(); model.Dispose(); }
}
