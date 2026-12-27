using System.Text.RegularExpressions;

namespace Itachi.Core.Mind;

public static partial class BrowserCommand
{
    public const string GoogleStudio = "https://aistudio.google.com/";
    public const string MiniMax = "https://agent.minimax.io/";

    [GeneratedRegex(@"^(?:por favor[, ]+)?(?:abre|abrir|abra|[aá]breme|visita|entra a|ve a|inicia|open)\s+(?:(?:en )?(?<brave>brave)(?:[, ]+en)?[, ]+)?(?:(?:una? |la )?(?<fresh>nueva )?(?:pesta[ñn]a|ventana)(?<fresh> nueva)?(?: de| con| para)?\s+)?(?<site>google\s+(?:(?:a[ .]?i|i[ .]?a|ey ai)\s*)?i?e?studio|mini[ -]?max(?: agent| code)?|google|youtube|gmail|github|chatgpt|whatsapp|gemini|(?:https?://)?[\w-]+(?:\.[\w-]+)+(?:/\S*)?)(?: en (?:una |la )?(?<fresh>pesta[ñn]a nueva|nueva pesta[ñn]a))?(?: (?:en|con|de) (?:el navegador )?(?<brave>brave))?(?: por favor)?[.!]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Site();

    [GeneratedRegex(@"^(?:(?:abre|abrir|[aá]breme) )?(?:brave[, ]+)?(?:una |la )?(?:nueva )?pesta[ñn]a(?: nueva)? (?:en|de) brave[.!]*$|^(?:abre |abrir )?brave[, ]+(?:una )?(?:pesta[ñn]a nueva|nueva pesta[ñn]a)[.!]*$", RegexOptions.IgnoreCase)]
    private static partial Regex Tab();

    [GeneratedRegex(@"^en (?:el )?(?:navegador )?brave(?: que est[aá] abierto)?[, ]+(?:abre|[aá]breme) ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BravePrefix();

    public static Intent? Read(string text)
    {
        text = BravePrefix().Replace(text, "abre Brave ");
        if (Tab().IsMatch(text)) return new("browser.tab", "es", new() { ["browser"] = "brave" });
        var m = Site().Match(text);
        if (!m.Success) return null;
        var site = m.Groups["site"].Value;
        if (site.StartsWith("google ", StringComparison.OrdinalIgnoreCase) && site.EndsWith("studio", StringComparison.OrdinalIgnoreCase))
            site = GoogleStudio;
        else if (!site.Contains('.') && site.StartsWith("mini", StringComparison.OrdinalIgnoreCase)) site = MiniMax;
        else if (!m.Groups["brave"].Success) return null;
        var command = new Intent("url.open", "es", new() { ["site"] = site, ["browser"] = "brave" });
        if (m.Groups["fresh"].Success) command.Slots["new_tab"] = "1";
        return command;
    }
}
