using Itachi.Core;
using Itachi.Hands;
using Itachi.Core.Mind;

namespace Itachi.Service;

internal sealed class ChatWatch(Kernel k)
{
    readonly Lock gate = new();
    CancellationTokenSource? current;
    internal bool Active { get { lock (gate) return current != null; } }
    internal void Stop()
    {
        lock (gate) { current?.Cancel(); current = null; }
    }

    internal static ChatLine[]? Arrivals(ChatView before, ChatView after)
    {
        if (before.Address != after.Address || before.Lines.LastOrDefault() is not { } tail) return null;
        var found = after.Lines.ToList().FindIndex(x => x == tail);
        return found < 0 ? null : after.Lines.Skip(found + 1).Where(x => x.Incoming).ToArray();
    }

    internal bool Start(ChatView baseline, string lang)
    {
        if (baseline.Lines.Count == 0 || k.Guardian.Halted) return false;
        lock (gate)
        {
            current?.Cancel();
            var stop = current = CancellationTokenSource.CreateLinkedTokenSource(k.Guardian.Stop);
            _ = Task.Run(() => Follow(baseline, lang, stop));
        }
        return true;
    }

    async Task Follow(ChatView baseline, string lang, CancellationTokenSource stop)
    {
        var c = stop.Token;
        var until = DateTime.UtcNow.AddMinutes(10);
        var incoming = new List<ChatLine>();
        var last = DateTime.MinValue;
        var reason = "Terminó la espera de diez minutos sin una respuesta verificable.";
        try
        {
            while (DateTime.UtcNow < until)
            {
                await Task.Delay(1300, c);
                var view = HandsService.ReadChat((nint)baseline.Address.Window);
                if (view == null || Arrivals(baseline, view) is not { } diff)
                {
                    reason = "Perdí la referencia del chat. Detuve el seguimiento.";
                    break;
                }
                baseline = view;
                if (diff.Length != 0) { last = DateTime.UtcNow; incoming.AddRange(diff); }
                if (incoming.Count != 0 && DateTime.UtcNow - last >= TimeSpan.FromSeconds(3))
                {
                    var exact = string.Join("\n", incoming.Select(m => m.Text));
                    c.ThrowIfCancellationRequested();
                    k.Show(new("research", [new Headline(view.Address.Recipient), new Notice(exact)], "Respuesta recibida", 45));
                    if (k.Voice != null) await k.Voice.ReadEvidence(exact, lang, c);
                    return;
                }
            }
            c.ThrowIfCancellationRequested();
            k.Show(new("notice", [new Notice(reason)], null, 12));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("chat watch", ex); }
        finally
        {
            lock (gate) { if (current == stop) current = null; }
            stop.Dispose();
        }
    }
}
