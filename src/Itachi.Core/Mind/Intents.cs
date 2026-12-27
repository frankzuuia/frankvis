using System.Globalization;
using System.Text.RegularExpressions;

namespace Itachi.Core.Mind;

public sealed record Intent(string Name, string Lang, Dictionary<string, string> Slots, double Confidence = 1)
{
    public string? this[string slot] => Slots.GetValueOrDefault(slot);
}

/// <summary>Reads dates the way they are spoken in English, Hindi and Hinglish.</summary>
public static partial class When
{
    static readonly (string[] Words, DayOfWeek Day)[] Week =
    [
        (["monday", "lunes", "somvar", "somwar", "सोमवार"], DayOfWeek.Monday), (["tuesday", "martes", "mangalvar", "mangalwar", "मंगलवार"], DayOfWeek.Tuesday), (["wednesday", "miércoles", "miercoles", "budhvar", "budhwar", "बुधवार"], DayOfWeek.Wednesday),
        (["thursday", "jueves", "guruvar", "guruwar", "गुरुवार"], DayOfWeek.Thursday), (["friday", "viernes", "shukravar", "shukrawar", "शुक्रवार"], DayOfWeek.Friday), (["saturday", "sábado", "sabado", "shanivar", "shaniwar", "शनिवार"], DayOfWeek.Saturday), (["sunday", "domingo", "ravivar", "raviwar", "itvaar", "रविवार"], DayOfWeek.Sunday),
    ];
    static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];
    static readonly Dictionary<string, int> EsMonths = new() { ["ene"] = 1, ["feb"] = 2, ["mar"] = 3, ["abr"] = 4, ["may"] = 5, ["jun"] = 6, ["jul"] = 7, ["ago"] = 8, ["sep"] = 9, ["set"] = 9, ["oct"] = 10, ["nov"] = 11, ["dic"] = 12 };
    static readonly Dictionary<string, int> Small = new() { ["a"] = 1, ["an"] = 1, ["one"] = 1, ["un"] = 1, ["uno"] = 1, ["una"] = 1, ["ek"] = 1, ["एक"] = 1, ["two"] = 2, ["dos"] = 2, ["do"] = 2, ["दो"] = 2, ["three"] = 3, ["tres"] = 3, ["teen"] = 3, ["तीन"] = 3, ["four"] = 4, ["cuatro"] = 4, ["char"] = 4, ["चार"] = 4, ["five"] = 5, ["cinco"] = 5, ["paanch"] = 5, ["panch"] = 5, ["पांच"] = 5, ["पाँच"] = 5, ["six"] = 6, ["seis"] = 6, ["chhe"] = 6, ["seven"] = 7, ["siete"] = 7, ["saat"] = 7, ["सात"] = 7, ["eight"] = 8, ["ocho"] = 8, ["nine"] = 9, ["nueve"] = 9, ["ten"] = 10, ["diez"] = 10, ["das"] = 10, ["दस"] = 10, ["fifteen"] = 15, ["quince"] = 15, ["pandrah"] = 15, ["twenty"] = 20, ["veinte"] = 20, ["bees"] = 20, ["thirty"] = 30, ["treinta"] = 30, ["tees"] = 30 };
    public static int? Number(string s) => int.TryParse(s, out var n) ? n : Small.TryGetValue(s.ToLowerInvariant(), out var v) ? v : null;

    [GeneratedRegex(@"\b(?:a las\s+)?(\d{1,2})(?::(\d{2}))?\s*(am|pm|a\.m\.|p\.m\.|de la mañana|de la tarde|de la noche|baje|बजे|o'?clock)", RegexOptions.IgnoreCase)] private static partial Regex Clock();
    [GeneratedRegex(@"\b(?:in |after |en |dentro de )?(\d+|a|an|one|two|three|four|five|six|seven|ten|un|uno|una|dos|tres|cuatro|cinco|seis|siete|ocho|nueve|diez|quince|veinte|treinta|ek|do|teen|char|paanch|panch|das|एक|दो|तीन|चार|पांच|पाँच|सात|दस)\s+(minutes?|mins?|minutos?|hours?|horas?|days?|días?|dias?|weeks?|semanas?|din|hafte|ghante|minat|दिन|हफ्ते|घंटे|मिनट)(?!\w)(?:\s+(?:mein|me|baad|में|बाद))?", RegexOptions.IgnoreCase)] private static partial Regex Relative();
    [GeneratedRegex(@"\b(\d{1,2})(?:st|nd|rd|th)?\s+(?:of\s+|de\s+)?(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec|ene|abr|ago|dic)[a-z]*\b|\b(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*\s+(\d{1,2})(?:st|nd|rd|th)?\b", RegexOptions.IgnoreCase)] private static partial Regex Date();
    [GeneratedRegex(@"\b(20\d\d)-(\d\d)-(\d\d)\b")] private static partial Regex Iso();

    /// <returns>The moment, plus the text with the date words removed. A bare day means the end of that working day.</returns>
    public static (DateTimeOffset? At, string Text, bool HasTime) Parse(string text, DateTimeOffset now, TimeOnly? dayEnd = null)
    {
        DateTime? day = null; TimeOnly? time = null; var rest = text; DateTimeOffset? exact = null;
        void Cut(Match m) => rest = rest.Remove(m.Index, m.Length).Insert(m.Index, " ");
        static Match Word(string s, string w) => Regex.Match(s, $@"(?<!\w)({w})(?!\w)", RegexOptions.IgnoreCase);
        var today = now.LocalDateTime.Date;

        if (Clock().Match(rest) is { Success: true } c && int.Parse(c.Groups[1].Value) is var h and <= 24)
        {
            var min = c.Groups[2].Success ? int.Parse(c.Groups[2].Value) : 0; var half = c.Groups[3].Value.ToLowerInvariant();
            if ((half.StartsWith('p') || half.Contains("tarde") || half.Contains("noche")) && h < 12) h += 12; else if ((half.StartsWith('a') || half.Contains("mañana")) && h == 12) h = 0;
            else if (half is "baje" or "बजे" && h < 9) h += 12; // "5 baje" in this owner's day means the afternoon
            if (h < 24 && min < 60) { time = new(h, min); Cut(c); }
        }
        if (Iso().Match(rest) is { Success: true } i) { day = new(int.Parse(i.Groups[1].Value), int.Parse(i.Groups[2].Value), int.Parse(i.Groups[3].Value)); Cut(i); }
        else if (Date().Match(rest) is { Success: true } d)
        {
            var dd = int.Parse(d.Groups[1].Success ? d.Groups[1].Value : d.Groups[4].Value); var mKey = (d.Groups[2].Success ? d.Groups[2].Value : d.Groups[3].Value).ToLowerInvariant()[..3]; var mm = EsMonths.TryGetValue(mKey, out var em) ? em : Array.IndexOf(Months, mKey) + 1;
            if (mm >= 1 && dd >= 1 && dd <= DateTime.DaysInMonth(now.Year, mm)) { day = new(now.Year, mm, dd); if (day < today.AddDays(-30)) day = day.Value.AddYears(1); Cut(d); }
        }
        else if (Relative().Match(rest) is { Success: true } r && Number(r.Groups[1].Value) is { } n)
        {
            var unit = r.Groups[2].Value.ToLowerInvariant();
            if (unit.StartsWith("mi") || unit.StartsWith("मि")) exact = now.AddMinutes(n);
            else if (unit.StartsWith("ho") || unit.StartsWith("gh") || unit.StartsWith("घ")) exact = now.AddHours(n);
            else day = today.AddDays(unit.StartsWith('w') || unit.StartsWith("sem") || unit.StartsWith("haf") || unit.StartsWith("ह") ? 7 * n : n);
            Cut(r);
        }
        else if (Word(rest, "day after tomorrow|pasado mañana|parso|परसों") is { Success: true } p) { day = today.AddDays(2); Cut(p); }
        else if (Word(rest, "tomorrow|tmrw|mañana|kal|कल") is { Success: true } k) { day = today.AddDays(1); Cut(k); }
        else if (Word(rest, "today|tonight|hoy|esta noche|aaj|आज") is { Success: true } a) { day = today; Cut(a); }
        else foreach (var (words, dow) in Week)
            if (Word(rest, $@"(next\s+|el\s+|próximo\s+|proximo\s+)?({string.Join('|', words)})") is { Success: true } w)
            {
                var add = ((int)dow - (int)now.LocalDateTime.DayOfWeek + 7) % 7;
                day = today.AddDays(add == 0 ? 7 : add); Cut(w); break;
            }
        if (exact == null && day == null && time == null) return (null, text.Trim(), false);
        // Remove the little words that only existed to attach the date.
        const string Glue = "by|on|at|before|for|due|till|until|para el|para|el|a las|antes del|antes de|hasta el|hasta|tak|ko|ke liye|तक|को";
        rest = Regex.Replace(rest, @"\s{2,}", " ").Trim(' ', ',', '.');
        for (string was = ""; was != rest;) { was = rest; rest = Regex.Replace(rest, $@"(^|\s)({Glue})$|^(तक|को|tak)\s", " ", RegexOptions.IgnoreCase).Trim(' ', ',', '.'); }
        if (exact != null) return (exact, rest, true);
        var dt = (day ?? today) + (time ?? dayEnd ?? new TimeOnly(21, 0)).ToTimeSpan();
        if (day == null && dt < now.LocalDateTime) dt = dt.AddDays(1);
        return (new DateTimeOffset(dt, TimeZoneInfo.Local.GetUtcOffset(dt)), rest, time != null);
    }
}

/// <summary>
/// The fast path: understands everyday commands in well under a millisecond with no model and no network. Anything it
/// isn't sure about returns null and goes to the deep path; it never guesses.
/// </summary>
public static class Router
{
    const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;
    const string N = @"\d+|five|ten|fifteen|twenty|thirty|cinco|diez|quince|veinte|treinta|das|paanch|bees|दस|पांच|पाँच";
    static readonly (string Name, Regex Rx)[] Rules = Daily.First.Concat(new (string, string)[]
    {


        ("settings.open", @"^(open |show |go to )?(your |itachi('s)? |the )?(settings|preferences|options|control cent(er|re))( kholo| khol do)?[.!]*$|^(abre |abrir |muestra |ir a )?(los |la |tus )?(ajustes|preferencias|centro de control|(configuración|configuracion) de (itachi|jarvis))[.!]*$|^(सेटिंग्स?|सेटिंग) (खोलो|खोल दो)[.!]*$"),
        ("stop", @"^(stop[.,]? stop.{0,12}|stop talking|stop|stop it|stop everything|abort|freeze|detente|alto|para|para todo|deja de hablar|cállate|callate|basta|ruko|ruk jao|ruk ja|bas|bas karo|रुको|रुक जाओ|बस|बस करो)[.!]*$"),
        ("identity", @"^¿?(?:qui[eé]n eres|c[oó]mo te llamas|cu[aá]l es tu nombre)[?!.]*$"),
        ("resume", @"^(resume|you can continue|start working again|reanuda|reanudar|continúa|continua|puedes continuar|sigue trabajando|phir se shuru karo)[.!]*$"),
        ("undo", @"^(undo|undo that|put it back|deshacer|deshaz|deshaz eso|reviértelo|wapas karo|वापस करो)[.!]*$"),
        ("approve", @"^(?:(?:yes|sí|si|claro|ok|okay|arre|are|bhai|haan?|ji|maine kaha(?: na)?|mene kaha|अरे|हाँ|हां|जी|ओके|भाई|मैंने कहा(?: ना)?|मैंने बोला)[, ]+)*(?:(?:approved?|go ahead|do it|allowed|allow it|permission granted|you have (?:my )?permission|adelante|aprobado|autorizado|hazlo|dale|procede|tienes mi permiso|kar (?:do|de|na)|karo|कर (?:दो|दे|ना)|करो)(?: na| ना| bhai| भाई| please| por favor)*|(?:(?:meri|mera|mere|taraf se|meri taraf se|मेरी|मेरी तरफ से)[, ]+)*(?:anumati|permission|parmishan|sahmati|ijaa?zat|approval|अनुमति|परमिशन|पर्मिशन|सहमति|इजाज़त|इजाजत|मंज़ूरी|मंजूरी) (?:hai|he|di|de di|dee|है|हैं|दी|दे दी|दिया|दे रहा हूँ)(?:[,.। ]+.{2,24})?)[.!।]*$"),
        ("decline", @"^(no[, ]*)?(decline|don'?t|don'?t do it|cancel that|cancela|cancela eso|no lo hagas|rechazar|rechazo|mejor no|mat karo|nahi|रहने दो|मत करो|नहीं)[.!]*$"),
        ("quiet.off", @"\b(you can (talk|speak)( again)?|unmute|(quiet|silent|do not disturb|dnd|privacy|recording|meeting|gaming) mode off|turn off (quiet|dnd|do not disturb|privacy|recording|meeting|gaming)|ya puedes hablar|puedes hablar( de nuevo)?|desactiva (el )?(modo )?(silencio|no molestar|privacidad|grabación)|ab bol sakte ho)\b|(अब बोल सकते हो)"),
        ("quiet.on", @"^(please |por favor )?(go to |turn on |enable |start |activa |activar |pon )?(?<mode>quiet|silent|do not disturb|dnd|privacy|recording|meeting|gaming|modo silencio|silencio|no molestar|modo privacidad|modo grabación|modo reunión|modo juego)( mode)?( on| karo| please| por favor)?(?: (?:for|por|durante) (?<for>.+))?[.!]*$|^(be quiet|shut up|guarda silencio|chup|chup raho|chup ho jao|चुप|चुप रहो)(?: (?:for|por|durante) (?<for>.+))?[.!]*$|^(i'?m|estoy) (?<mode>recording|grabando)( now| ahora)?[.!]*$"),
        ("break", $@"^(?<n>{N}) ?(more |más )?(minutes?|mins?|minutos?|minat|मिनट)( more| más| aur| please| por favor| break| de descanso| और)?[.!]*$|\b(take|taking|need|give me|dame|tomar|tomaré) (a |un )?(?:(?<n>{N})[ -](?:minutes?|minutos?)(?: de)? )?(break|descanso)\b|\bbreak le raha\b"),
        ("profile", @"^(switch to |use |turn on |go |cambia a |cambiar a |pon |activa )?(the |el )?(mode |modo |perfil )?(?<p>eco|power saving|ahorro|balanced|equilibrado|performance|rendimiento|full power)( mode| profile)?( on| karo)?[.!]*$"),
        ("time", @"^[¿¡]*(what('?s| is) (the )?)?(time|date|day)( is it| now| today)?( right now)?\??$|^what time is it.*|^[¿¡]*(qué hora (es|son)|que hora (es|son)|dime la hora|qué (día|fecha) es( hoy)?|que (dia|fecha) es( hoy)?)\b.*|^(kitne baje|kya time|time kya|kitna baja)\b.*|^(कितने बजे|टाइम क्या|क्या समय|क्या टाइम|समय क्या|अभी (कितने|क्या) )"),
        ("agenda", @"\bwhat should i (do|work on)\b( today| now| first)?|\b(my |the )?(plan|agenda|priorities|schedule) (for )?today\b|\btoday'?s (plan|agenda|priorities|work)\b|^(brief me|briefing|what'?s (on )?(my plate|today))|[¿¡]*\b(qué (debo|tengo que|hay que) hacer( hoy| ahora)?|que (debo|tengo que) hacer( hoy| ahora)?|(cuál|cual) es (mi |el )?(plan|agenda|horario)( de hoy| para hoy)?|mi (agenda|plan|horario) de hoy|qué tengo (pendiente|en mi agenda)( hoy)?|dame (el |mi )?resumen( del día| de hoy)?)\b|\b(aaj|abhi) (mujhe )?kya (karna|kaam)\b|\baaj ka (plan|kaam|schedule)\b|आज (मुझे )?क्या (करना|काम)|आज का (प्लान|काम)"),
        ("next.video", @"\b(which|what) video (should|do) i (work on|do|make) ?(next|first)?|\bnext video\b.*\?|[¿¡]*\b(qué|que|cuál|cual) video (sigue|debo hacer|toca)\b|^(?!.*(\bkis\b|\btopic\b|\bidea|\babout\b|किस|विषय|आइडिया|टॉपिक)).*(\b(kaunsi|konsi|kaun si|agla|agli) video\b|कौन ?सी वीडियो|(अगला|अगली|नेक्स्ट|next) (वीडियो|video))"),
        ("blocking", @"\bwhat('?s| is)( currently)? (blocking|stopping|holding)( me| us)?|[¿¡]*\b(qué|que) me (está )?(bloqueando|frenando|deteniendo)\b|\bkya (atka|ruka|ruk)\b|क्या (अटका|रुका)"),
        ("issues", @"\b(any|what) (problems?|issues?|risks?)\b|\bwhat needs (my )?attention\b|[¿¡]*\b(hay algún|qué) (problema|riesgo|pendiente urgente)\b|\bqué requiere mi atención\b|\bkoi (problem|dikkat|issue)\b|कोई (प्रॉब्लम|दिक्कत|समस्या)"),
        ("replies", @"\b(which|what) (sponsors?|brands?) (need|needs|is waiting|are waiting).*|\bwho (do i|should i) (need to )?reply\b|[¿¡]*\b(a )?(qué|cuál) (patrocinador|marca|sponsor) (debo|tengo que|falta) responder\b|\bkis(ko| brand ko)? reply\b|किस ?को (रिप्लाई|जवाब)"),
        ("capacity", @"\b(can i (accept|take( on)?)|do i have (time|room) for|puedo aceptar|tengo (tiempo|espacio) para|le sakta hu(n|ng)?|kar paunga)\b.*|(ले सकता|ले पाऊंगा|ले पाऊँगा|कर पाऊंगा|कर पाऊँगा).*"),
        ("delay", @"\bwhat (happens|if)\b.*?\b(i )?(delay|push|move|skip|postpone)\b\s*(?<task>.*)|[¿¡]*\bqué pasa si (retraso|pospongo|muevo)\b\s*(?<task>.*)|\b(?<task>.+?) (delay|late|postpone) (kar(u|oon|un)?|ho|kiya)( to| toh)? kya hoga\b"),
        ("remaining", @"\bhow much (work|time) (is )?(left|remains?|remaining)\b|[¿¡]*\bcuánto (trabajo|tiempo) (queda|falta)\b|\bkitna (kaam|time) (bacha|baaki|baki)\b|कितना काम (बचा|बाकी)"),
        ("delegate", @"\b(which|what) (tasks? )?can you (handle|do|take)( yourself| for me)\b|\b(which|what) tasks? can you (handle|do|take)\b|[¿¡]*\bqué tareas puedes hacer (tú|por mí)\b|\btum kya sambhal sakte ho\b|तुम क्या सँभाल"),
        ("ideas", @"\b(video ideas?|content ideas?|what should i make|ideas de (videos?|contenido)|dame ideas de videos?|ideas? (do|batao|dikhao))\b|(वीडियो आइडिया|आइडिया)"),
        ("video.new", @"^(start |plan |create |add |make )?(a )?new (?<sp>sponsored )?video( project)?[ :,]*(called |named |about |on )?(?<title>.+)$|^(inicia |planifica |crea |agrega )?(un )?nuevo video(?<sp> patrocinado)?[ :,]*(llamado |sobre )?(?<title>.+)$|^(nayi|naya|नया|नयी|नई|new|न्यू) (video|वीडियो)[ :,]*(?<title>.+)$"),
        ("task.add", @"^(add( a)? task|new task|todo|to-?do|remind me( to)?|i (need|have) to|agrega( una)? tarea|añade( una)? tarea|nueva tarea|recuérdame|recuerdame|tengo que|necesito hacer|mujhe yaad (dilana|dila dena)|yaad dilana)[ :,]*(?<title>.+)$|^(?<title>.+?) (yaad dila(na| dena| do)|याद दिला(ना| देना| दो))[.!]*$"),
        ("task.done", @"^(i('?ve| have)? )?(finished|completed|done with|just finished) (with )?(?<task>.+)$|^(ya )?(terminé|termine|completé|complete|acabé|acabe)( con| de)? (?<task>.+)$|^marca (?<task>.+?) como (hecho|terminad[oa]|completad[oa]|list[oa])[.!]*$|^(?<task>.+?) (is )?(done|finished|complete|ho gaya|ho gayi|khatam|हो गया|हो गई|हो गयी|ख़त्म|खत्म)[.!]*$"),
        ("task.start", @"^(i'?m |i am )?(starting|started|working on|beginning) (work on |with |on )?(?<task>.+)$|^(empiezo|empezando|estoy trabajando en|inicio) (?<task>.+)$|^(?<task>.+?) (shuru kar (raha|rahi) (hu|hun|hoon)|शुरू (कर रहा हूँ|करता हूँ))[.!]*$"),
        ("deals", @"^[¿¡]*(show |list |muestra |muéstrame )?(me )?(my |mis )?(sponsorships?|sponsors|sponsor status|deals|collaborations|collabs|patrocinios|patrocinadores|colaboraciones)( status)?\??$|\bsponsor(s)? ka (status|kya)\b"),
        ("payments", @"^[¿¡]*(show |list |any |muestra |muéstrame )?(me )?(my |mis )?(pending |unpaid |overdue )?(payments?|invoices?|pagos?( pendientes)?|facturas?( pendientes)?)( status| pending)?\??$|\b(who owes me|quién me debe)\b|\bmoney (owed|pending)\b|\b(paise|payment) (kab|kahan|pending|aaya)\b|(पेमेंट|पैसे)"),
        ("workspace", @"\b(prepare|set ?up|open|prepara|abre) (my |the |mi |el )?(editing |recording )?(workspace|work ?space|espacio de trabajo|entorno de trabajo|latest project|current project|project|proyecto actual|último proyecto)\b|\b(mera )?(workspace|project) (khol|kholo|ready|taiyar)|(वर्कस्पेस|प्रोजेक्ट) (खोलो|तैयार)"),
        ("workspace.set", @"^(set|save|remember|configura|guarda) (my |the |mi |el )?(?<stage>idea|research|script|recording|editing|thumbnail|seo|general|work)(ing)? (workspace|espacio de trabajo)[ :,]*(to|as|is|with|con)?[ :]*(?<apps>.+)$"),
        ("silence", @"\b(remove|cut|trim|delete|quita|elimina|corta) (the |all |los |todos los )?(silences?|pauses|dead air|silencios|pausas)\b|\bsilence (hatao|nikalo|remove karo)\b|(साइलेंस|खामोशी) (हटाओ|निकालो)"),
        ("subtitles", @"\b(transcribe|make (the )?(subtitles|captions|a transcript)|(subtitles|captions) (for|from|of)|add (subtitles|captions)|crea (los )?subtítulos|genera (los )?subtítulos|subtitula)\b|\b(subtitles?|captions?) (banao|bana do|nikalo)\b|(सबटाइटल|कैप्शन) (बनाओ|बना दो)"),
        ("find.recording", @"\b(find|busca|encuentra) (the |my |la |mi )?(latest |last |última |ultima )?(recording|footage|clip|grabación|grabacion)\b(?<when>.*)|\b(?<when>kal|aaj) (wali|ki) recording\b|(?<when>कल|आज) (वाली|की) रिकॉर्डिंग"),
        ("media.pause", @"^(pause|play|pausa|pausar|reanuda|reanudar|pause (the )?(video|music|song|playback|this)|pausa (el |la )?(video|música|musica|canción|cancion|reproducción)|(video|music|gaana) (roko|pause karo)|(वीडियो|गाना|म्यूजिक|म्यूज़िक|video|music) (को )?(रोको|रोक दो|पॉज़? (करो|कर दो)|pause (करो|कर दो)))[.!]*$"),
        ("show.where", @"^[¿¡]*(where('?s| is)|show me( where)?|point (to|at)|dónde está|donde esta|muéstrame dónde está|señala)\s+(the |el |la )?(botón |boton |opción |opcion |menú |menu |pestaña |icono |campo )?(de )?(?<label>.+?)( button| setting| option| menu| tab| icon| link| field| box)?( is)?\??$|^(?<label>.+?) (button|option|setting|menu|tab|icon) (kahan|kaha|kidhar|कहाँ|कहां) (hai|है)\??$"),
        ("click", @"^(click|press|tap|select|haz clic|dale clic|presiona|pulsa|selecciona)( on| en| a| al)?( the| el| la)?( botón| boton| enlace| pestaña)? (?<label>.+?)( button| link| tab| por favor| please)?[.!]*$|^(?<label>.+?) (par|pe|per|पर|पे) (click|क्लिक|tap|press)( kar\w*| करो| कर| कीजिए)?( do| de| दो| दे| दीजिए)?[.!।]*$|^(?<label>.+?) (ko )?(dabao|daba do|दबाओ|दबा दो)[.!।]*$"),
        ("type", @"^(type|escribe el texto que dice|escribe|escribir|pon el texto)[ :]+(?<text>.+)$"),
        ("sync", @"^(sync|refresh|sincroniza|sincronizar|revisa mi correo|check (my )?(mail|email|inbox|calendar)|(mail|email) check karo|मेल चेक करो)( now| ahora)?[.!]*$"),
        ("remember", @"^(remember( that)?|note( that)?|recuerda( que)?|anota( que)?|guarda en memoria( que)?|yaad rakho( ki)?|yaad rakhna( ki)?|याद रखो( कि)?|याद रखना( कि)?)[ :,]+(?<fact>.+)$"),
        ("remember", @"^(?<fact>my [\w ]{2,30}'s [\w ]{2,24} (is|are) [^?]+?)[.!]*$"), // a stated attribute, not a complaint like "my PC is slow"
        ("correct", @"^(actually|correction|no,? actually|en realidad|corrección|no,? en realidad|galat,?)[ :,]+(?<fact>.+)$"),
        ("recall", @"^[¿¡]*(what do you (know|remember) about|what did (i|we) (say|decide) about|do you remember|qué (sabes|recuerdas) (de|sobre)|que (sabes|recuerdas) (de|sobre)|te acuerdas de|tumhe yaad hai)\s*(?<topic>.*?)\??$"),
        ("status", @"^[¿¡]*(status|system status|estado del sistema|cómo estás|como estas|estás (ahí|en línea|activo)|how are you( doing)?|are you (there|online|working)|kaise ho|कैसे हो|sab theek)\??[.!]*$"),
        ("help", @"^[¿¡]*(help|what can you do|commands|ayuda|qué puedes hacer|que puedes hacer|comandos|(tum )?kya kar sakte ho|(तुम )?क्या कर सकते हो)\??$"),
        ("panels", @"^(please |por favor )?(?<all>close|hide|clear|dismiss|remove|cierra|oculta|limpia|quita)( all| every| todas| todos| todo)?( of)?( the| my| your| las| los| mis| tus)? ?(everything|all|windows|panels|screen|todo|ventanas|paneles|la pantalla)( please| por favor)?[.!]*$|^(?<all>sab|saari|सब|सारी) (windows? |विंडो )?(band|hata|बंद|हटा) ?(karo|kar do|o|do|करो|कर दो|ओ|दो)?[.!]*$"),
        ("panels", @"^(please |por favor )?(?<last>close|hide|dismiss|cierra|oculta)( this| that| the| the last| esta| esa| la última)? (window|panel|ventana)[.!]*$|^(?<last>ye|yeh|यह|ये) (window |विंडो )?(band|hata|बंद|हटा) ?(karo|kar do|o|do|करो|कर दो|ओ|दो)?[.!]*$"),
        ("panels", @"^(please |por favor )?(?<shut>close|hide|dismiss|cierra|oculta)( the| my| la| el)? (ventana de |panel de )?(?<kind>system|today|knowledge|research|task|answer|prototype controls?|controls|sistema|hoy|conocimiento|investigación|controles)( status| awareness)?( window| panel)?[.!]*$"),
        ("panels", @"^(please |por favor )?(?<open>show|open|muestra|abre)( me)?( the| my| la| el)? (ventana de |panel de )?(?<kind>system|prototype controls?|controls|sistema|controles)( status| awareness)?( window| panel)?[.!]*$"),
        ("hide", @"^(hide|dismiss|go away|close( it| this)?|ocúltate|ocultate|esóndete|eso es todo|gracias|muchas gracias|chhupo|hat jao|हट जाओ|that'?s all|thanks?( you)?|shukriya|dhanyavaad|धन्यवाद|शुक्रिया)[.!]*$"),
    }).Concat(Daily.Last).Concat(new (string, string)[]
    {
        ("url.open", @"^(por favor )?(abre|abrir|ábreme|abreme|inicia) (una )?(nueva )?(pestaña|pestana|página|pagina|ventana) (de |en |con )?(?<site>google|youtube|gmail|github|whatsapp|chatgpt)( por favor)?[.!]*$"),
        ("url.open", @"^(open|go to|launch|visit|abre|abrir|ábreme|ve a|entra a|visita)\s+(up )?(?<site>(https?://)?[\w-]+(\.[\w-]+)+(/\S*)?)[.!]*$|^(?<site>[\w-]+(\.[\w-]+)+) (kholo|khol do|खोलो)[.!]*$"),
        ("search", @"^(search|google|look up|busca|buscar|búscame|buscame|googlea)( (on |in |en )?(?<where>youtube|google))?( for| sobre)?\s+(?<q>.+?)$|^(busca|buscar|búscame|buscame)\s+(?<q>.+?)\s+en\s+(?<where>youtube|google)[.!]*$|^(?<where>youtube|google) (par|pe|पर) (?<q>.+?) (search karo|dhundo|ढूंढो|सर्च करो)$|^(?<q>.+?) (search karo|dhundo|ढूंढो|सर्च करो)$"),
        ("app.open", @"^(please |por favor )?(open|launch|start|run|go to|abre|abrir|ábreme|abreme|inicia|iniciar|ejecuta|lanza)( up)?( the| my| el| la| mi)? (?<app>[\wáéíóúüñÁÉÍÓÚÜÑ+.#&' -]{2,40}?)( app| application| aplicación| programa| please| por favor)?[.!]*$|^(?<app>[\wऀ-ॿ+.#&' -]{2,40}?) (khol|kholo|khol do|chalu karo|open karo|open kar do|खोलो|खोल दो|चालू करो|ओपन करो|ओपन कर दो|open करो|open कर दो)[.!]*$"),
        ("knowledge", @"^[¿¡]*(tell me about|who (is|was|are)|what (is|are|was)( an?| the)?|explain|define|quién (es|fue|son|eran)|quien (es|fue)|qué (es|son|fue)( un| una| el| la)?|que (es|son)( un| una| el| la)?|háblame de|hablame de|explícame|explicame|define)\s+(?<topic>.+?)[?.!]*$|^(?<topic>.+?) (kaun (hai|the|tha|thi)|kya (hai|hota hai|hoti hai)|ke baare mein batao|ke bare me batao|कौन (है|थे|था|थी)|क्या (है|होता है|होती है)|के बारे में बताओ)[?.!।]*$"),
    }).Select(r => (r.Item1, new Regex(r.Item2.Normalize(), O))).ToArray();

    static readonly Regex Wake = new(@"^\s*(hey|ey|oye|hola|ok|okay|hi|arre|sun|suno|अरे|सुनो)?[ ,]*(?:(j[ae]rvis|जार्विस|जारविस|itachi|itaachi|इताची|इटाची)(?!\w)[ ,.!:।]*)+", O);
    static readonly Regex Chain = new(@"(?<!\w)(and then|then|after that|y luego|y después|después de eso|luego|aur phir|uske baad|और फिर|उसके बाद)(?!\w)", O);
    static readonly Regex Join = new(@"(?<!\w)(and|y|aur|और)(?!\w)", O);
    static readonly HashSet<string> HinglishWords = ["hai", "karo", "kar", "kya", "mujhe", "mera", "meri", "kholo", "khol", "ka", "ki", "ke", "ko", "aaj", "kal", "batao", "nahi", "haan", "aur", "mein", "yaad", "kaun", "kahan", "kitna", "raha", "gaya", "gayi", "abhi", "tum", "bhai", "dikhao", "wala", "wali", "chahiye", "dena", "lagao", "band", "ruko", "ruk", "jao", "bas", "chup", "raho"];
    static readonly HashSet<string> SpanishWords = ["abre", "abrir", "abreme", "pestana", "navegador", "cierra", "cerrar", "cierrame", "minimiza", "maximiza", "sube", "baja", "volumen", "silencia", "silencio", "pausa", "pausar", "reanuda", "reproduce", "pon", "cancion", "siguiente", "anterior", "busca", "buscar", "buscame", "haz", "clic", "presiona", "pulsa", "escribe", "pantalla", "escritorio", "captura", "apaga", "reinicia", "suspende", "bloquea", "temporizador", "alarma", "recuerdame", "recuerda", "agrega", "tarea", "termine", "hoy", "manana", "ayer", "hora", "clima", "ciudad", "configuracion", "ajustes", "cabina", "activate", "desactivate", "modo", "dios", "azul", "rojo", "ayuda", "hola", "oye", "gracias", "favor", "que", "cual", "como", "donde", "cuanto", "quien", "estas", "puedes", "quiero", "necesito", "dime", "muestrame", "muestra", "detente", "adelante", "cancela", "deshacer", "continua"];

    /// <summary>en, es, hi (Devanagari) or hinglish. Replies follow the language that was spoken.</summary>
    public static string Language(string text)
    {
        if (text.Any(c => c is >= 'ऀ' and <= 'ॿ')) return "hi";
        var lower = text.ToLowerInvariant();
        if (lower.IndexOfAny(['á', 'é', 'í', 'ó', 'ú', 'ü', 'ñ', '¿', '¡']) >= 0) return "es";
        var words = lower.Split([' ', ',', '.', '?', '!', ':', ';'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Count(HinglishWords.Contains) >= (words.Length <= 4 ? 1 : 2)) return "hinglish";
        if (words.Any(SpanishWords.Contains)) return "es";
        return "en";
    }

    public static string Strip(string text) => Wake.Replace(text.Normalize(), "").Trim();
    /// <summary>The separate commands in one request, when every part is clearly a command; otherwise null.</summary>
    public static string[]? Several(string text) => Edit(Strip(text)) != null ? null : Daily.Split(text);

    static readonly Regex EditRepeatRx = new(@"^(?:sobrescr[ií]belo|b[oó]rralo y (?:vu[eé]lvelo a escribir|escr[ií]belo de nuevo))[.! ]*$", O);
    static readonly Regex EditReplaceRx = new(@"^(?:por favor[, ]+)?(?:no[, ]+)?(?:b[oó]rra(?:lo| eso| lo anterior| lo que (?:acabas de escribir|escribiste|pusiste)| el texto| todo)?(?:[, ]+(?:y |mejor )?(?:pon|escribe|ponle)[ :,]+(?<text>.+)|[.! ]*)|(?:sobrescr[ií]belo con|c[aá]mbialo por|reempl[aá]zalo (?:por|con)|mejor (?:pon|escribe)|pon mejor|en su lugar (?:pon|escribe))[ :,]+(?<text>.+))$", O);
    static readonly Regex NamedAppRx = new(@"^(?:por favor[, ]+)?(?:(?:abre|abrir|[aá]breme|inicia|lanza|ejecuta|puedes abrir|quiero que abras)\s+(?:(?:el|la|mi)\s+)?(?:aplicaci[oó]n|app|programa|acceso directo)(?: de| que se llama| llamado| llamada)?\s+|en (?:mi|el) escritorio hay una (?:aplicaci[oó]n|app) que se llama )(?<app>[\w .+#&'()-]{1,75}?)(?:[, ]+(?:[aá]brel[ao]|por favor|del escritorio|en mi escritorio))?[.!?]*$", O);
    static readonly Regex EntraPrefixRx = new(@"^(?:t[uú] )?(?:entra|m[eé]tete|ve|vete|ingresa) (?:a |al |en )(?:la página de |el sitio de )?", O);
    static readonly Regex EntraSuffixRx = new(@"(?:,? yo te estoy diciendo|,? por favor)?[.! ]*$", O);
    static readonly Regex VisualPunctRx = new(@"[.?!।,]+", O);
    static readonly Regex VisualExcludeRx = new(@"(visuals?|विज़?ुअल\S*) (effects?|studio|novels?|code|design\w*|arts?|bugs?|basic|इफ़?ेक्ट\S*)".Normalize(), O);
    static readonly Regex VisualSpacesRx = new(@"\s+", O);
    static readonly Regex VisualPronounRx = new(@"^(it|this|that|effects?|studio( code)?|style|ye|yeh|isko|इसको|ये|यह)$", O);

    static Intent? Edit(string s)
    {
        if (EditRepeatRx.IsMatch(s))
            return new("type", "es", new() { ["text"] = "", ["replace"] = "repeat" });
        var m = EditReplaceRx.Match(s);
        if (m.Success) return new("type", "es", new() { ["text"] = m.Groups["text"].Value, ["replace"] = "1" });
        return null;
    }

    static readonly Regex ShowBraveRx = new(@"^(?:por favor,? )?(?:mu[eé]strame|muestra|ens[eé]ñame|trae(?:me| al frente)?|pon) (?:la ventana de |el navegador )?brave(?: al frente| en primer plano)?(?: por favor)?[.!]*$", O);

    public static Intent? Read(string text)
    {
        var stripped = Strip(text);
        if (ShowBraveRx.IsMatch(stripped))
            return new("app.open", "es", new() { ["app"] = "Brave" });
        if (Edit(stripped) is { } edit) return edit;
        var namedApp = NamedAppRx.Match(stripped);
        if (namedApp.Success && !Chain.IsMatch(stripped) && !Join.IsMatch(namedApp.Groups["app"].Value))
            return new("app.open", "es", new() { ["app"] = namedApp.Groups["app"].Value.Trim(), ["installed"] = "1" });
        var original = stripped;
        stripped = EntraPrefixRx.Replace(stripped, "abre ");
        if (original != stripped) stripped = EntraSuffixRx.Replace(stripped, "");
        var intent = One(stripped);
        if (original != stripped && intent?.Name == "app.open") intent.Slots["navigate"] = "1";
        if (intent is { Name: not ("knowledge" or "app.open" or "search" or "pick" or "file.open" or "youtube" or "show.where") })
            return intent;
        return Visual(stripped) is { } topic
            ? new("explain", Language(text), new() { ["topic"] = topic })
            : intent;
    }

    static readonly Regex Looks = new(@"(?<![\w\p{M}])(?:(?:in|with) )?(?:a |an )?(?:visual(?:ly|s|ise|ize)?|विज़?ुअल\S*|विज़?ुली|विजुअली)(?:[ -]?(?:style|way|form|format|mode|manner|view|स्टाइल|तरीके|तरीक़े|फॉर्म|फॉर्मेट|मोड|व्यू))?(?: (?:mein|me|main|se|में|मे|से))?(?![\w\p{M}])".Normalize(), O);
    static readonly Regex Front = new(@"^(?:(?:can|could|will) you |please |mujhe |मुझे |प्लीज़? )*(?:(?:give|show|tell|teach|explain|open|make|get)(?: me| us)? )?(?:(?:the|some|all|full|more|complete) )*(?:(?:information|info|details?|facts|knowledge|everything) )?(?:(?:about|on|of|regarding|for) )?(?:the |an? )?".Normalize(), O);
    static readonly Regex Tail = new(@"(?:[ ,]+(?:ke|ki|ka|के|की|का|को|ko|baare|bare|baarey|बारे|mein|me|में|मे|information|info|jaankari|jankari|jaankaari|जानकारी|इन्फॉर्मेशन|इंफॉर्मेशन|इनफार्मेशन|इन्फॉरमेशन|इनफॉरमेशन|details?|डिटेल्?स?|batao|bata|bataiye|samjhao|samjha|dikhao|dikha|do|de|dena|dedo|please|बताओ|बता|बताइए|समझाओ|समझा|दिखाओ|दिखा|दो|दे|देना|कर|करो|प्लीज़?|about it))+$".Normalize(), O);
    /// <summary>The topic of "give me information about X in visual style", in any order and either script; null when it isn't such a wish.</summary>
    public static string? Visual(string text)
    {
        text = VisualPunctRx.Replace(text.Normalize(), " "); if (!Looks.IsMatch(text)) return null; if (VisualExcludeRx.IsMatch(text)) return null; var t = VisualSpacesRx.Replace(Looks.Replace(text, " "), " ").Trim(); t = Front.Replace(t, ""); t = Tail.Replace(" " + t, "").Trim(); t = Front.Replace(t, "").Trim();
        return t.Length is >= 2 and <= 60 && t.Split(' ').Length <= 7 && !VisualPronounRx.IsMatch(t) ? t : null;
    }

    internal static Intent? One(string t)
    {
        var lang = Language(t);
        // A request with two steps is a plan, not a command. Let the planner or the deep path take it apart.
        if (t.Length is 0 or > 220 || Chain.IsMatch(t)) return null;
        // "No, I meant yesterday's recording" corrects the last request; what follows the first word is the new one.
        if (Daily.Fix.Match(t) is { Success: true } f && Match(t[f.Length..], lang) is { } better && Daily.Fixable.Contains(better.Name)) { better.Slots["fix"] = "1"; return better; }
        return Match(t, lang);
    }

    static readonly Regex PanelOn = new(@"^[¡¿]*(?:por favor[, ]+)?(?:mu[eé]strate|mu[eé]stra te|aparece|hazte visible|act[ií]vate|despierta|despi[eé]rtate|in[ií]ciate|enci[eé]ndete|(?:abre|muestra|despliega) (?:(?:la|tu) (?:cabina|interfaz|hud)|(?:el |tu )?panel(?: principal)?|tu (?:pesta[ñn]a|ventana)|cabina|interfaz|hud)|modo cabina|activar cabina|encender cabina)(?:[, ]+por favor)?[.!?]*$", O);
    static readonly Regex PanelOff = new(@"^(?:por favor[, ]+)?(?:oc[uú]lta ?te|esc[oó]ndete|desact[ií]vate|(?:oculta|cierra) (?:la |tu )?(?:cabina|interfaz|hud)|sal de (?:la )?cabina)(?:[, ]+por favor)?[.!?]*$", O);

    // Live Spanish transcripts sometimes spell the wake word "Garbis" or "Jervis".
    // Only accept these phonetic variants for panel visibility.
    static readonly Regex PanelName = new(@"^(?:(?:oye|hola|hey)[, ]+)?(?:[gjyh][ae]r[bv]is)[, .!:]+", O);
    public static bool? PanelSwitch(string stripped)
    {
        var words = PanelName.Replace(stripped.TrimStart('¡', '¿'), "");
        return PanelOn.IsMatch(words) ? true : PanelOff.IsMatch(words) ? false : null;
    }

    static Intent? Match(string t, string lang)
    {
        if (PanelSwitch(t) is { } visible) return new("panels", "es", new() { [visible ? "hud" : "hudoff"] = t });
        if (BrowserCommand.Read(t) is { } web) return web;
        if (Sharingan.Asked(t) is { } eye) return new("sharingan", lang, new() { ["on"] = eye ? "1" : "0" });
        if (Sums.Read(t) is { } sum) return new("sum", lang, new() { ["shown"] = sum.Shown, ["value"] = sum.Value.ToString("R", CultureInfo.InvariantCulture) });
        foreach (var (name, rx) in Rules)
        {
            var m = rx.Match(t);
            if (!m.Success) continue;
            var slots = new Dictionary<string, string>();
            // "next" and "back" may match nothing: then they only say which shape the sentence had.
            foreach (var g in rx.GetGroupNames()) if (!char.IsDigit(g[0]) && m.Groups[g].Success) { var v = m.Groups[g].Value.Trim(); if (v.Length > 0 || g is "next" or "back") slots[g] = v.Length > 0 ? v : "1"; }
            if (name is "app.open" or "click" or "window" && slots.Values.Any(Join.IsMatch)) return null;
            if (name is "workspace" && Join.IsMatch(t)) return null; // two wishes; one of them must not be dropped
            // The Windows handlers consume canonical operations. Leave user content unchanged.
            var key = name switch { "window" or "power" => "op", "keys" => "act", "volume" => "dir", _ => null };
            if (key != null && slots.TryGetValue(key, out var value))
                slots[key] = (name, value.ToLowerInvariant()) switch
                {
                    ("power", "cancela" or "detén") => "cancel",
                    ("power", "bloquea" or "bloquear") => "lock",
                    ("power", "reinicia" or "reiniciar") => "restart",
                    ("power", "apaga" or "apagar") => "shutdown",
                    ("power", "suspende" or "suspender") => "sleep",
                    ("power", "hiberna") => "hibernate",
                    ("window", "cierra" or "cerrar" or "ciérrame") => "close",
                    ("window", "restaura") => "restore",
                    ("window", "izquierda") => "left", ("window", "derecha") => "right",
                    ("window", "cambia a" or "enfoca") => "focus",
                    ("volume", "sube" or "subir" or "aumenta" or "más fuerte") => "up",
                    ("volume", "baja" or "bajar" or "disminuye" or "más bajo") => "down",
                    ("volume", "silencia" or "silenciar" or "mutea" or "mutear") => "mute",
                    ("volume", "quita el silencio" or "activa el sonido") => "unmute",
                    ("keys", "nueva pestaña" or "nueva pestana" or "pestaña nueva" or "pestana nueva") => "new tab",
                    ("keys", "cierra" or "cerrar") => "close",
                    ("keys", "siguiente pestaña" or "pestaña siguiente") => "next tab",
                    ("keys", "pestaña anterior") => "previous tab",
                    ("keys", "reabre" or "restaura") => "reopen",
                    ("keys", "regresa") => "back", ("keys", "copiar" or "copia") => "copy",
                    ("keys", "pegar" or "pega") => "paste", ("keys", "seleccionar todo" or "selecciona todo") => "select all",
                    ("keys", "guardar" or "guarda") => "save", ("keys", "acercar") => "zoom in",
                    ("keys", "alejar") => "zoom out", ("keys", "pantalla completa") => "fullscreen",
                    ("keys", "página" or "pagina" or "pestaña") => "page",
                    _ => value
                };
            return new(name, lang, slots);
        }
        return null;
    }
}
