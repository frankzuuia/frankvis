namespace Itachi.Hands;

public readonly record struct FieldInputPlan(
    string ToType,
    bool SelectAllFirst,
    bool ClearWithBackspace,
    bool AlreadyMatches,
    bool StrippedPrefix);

public readonly record struct FieldReadbackResult(
    bool Verified,
    string Message,
    bool ExactMatch,
    bool ModifiedOrTruncated);

/// <summary>
/// Pre-typing prefix/search analysis and post-typing UIA value readback so models see fixed prefixes,
/// autocomplete changes, or maxlength truncation instead of retyping the same string blindly.
/// </summary>
public static class FieldTyping
{
    public static string Preview(string? value, int maxChars = 120)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var flat = value.Replace("\r\n", "⏎").Replace('\n', '⏎').Replace('\r', '⏎');
        return flat.Length <= maxChars ? flat : flat[..maxChars] + "…";
    }

    public static FieldInputPlan PlanInput(string? existingValue, string requestedText, bool replace, bool isSearch)
    {
        requestedText ??= "";
        if (replace)
            return new FieldInputPlan(requestedText, SelectAllFirst: true, ClearWithBackspace: requestedText.Length == 0, AlreadyMatches: false, StrippedPrefix: false);

        if (!string.IsNullOrEmpty(existingValue) && string.Equals(existingValue, requestedText, StringComparison.Ordinal))
            return new FieldInputPlan("", SelectAllFirst: false, ClearWithBackspace: false, AlreadyMatches: true, StrippedPrefix: false);

        if (isSearch && !string.IsNullOrWhiteSpace(existingValue))
            return new FieldInputPlan(requestedText, SelectAllFirst: true, ClearWithBackspace: requestedText.Length == 0, AlreadyMatches: false, StrippedPrefix: false);

        // If the input already pre-populates a prefix (e.g. "https://", "+52 ", "I will "), type only the missing suffix to avoid doubling.
        if (!string.IsNullOrEmpty(existingValue) &&
            requestedText.Length > existingValue.Length &&
            requestedText.StartsWith(existingValue, StringComparison.OrdinalIgnoreCase))
        {
            return new FieldInputPlan(
                requestedText[existingValue.Length..],
                SelectAllFirst: false,
                ClearWithBackspace: false,
                AlreadyMatches: false,
                StrippedPrefix: true);
        }

        return new FieldInputPlan(requestedText, SelectAllFirst: false, ClearWithBackspace: false, AlreadyMatches: false, StrippedPrefix: false);
    }

    public static FieldReadbackResult EvaluateReadback(string? before, string requested, string? after, bool replace)
    {
        requested ??= "";
        if (after == null)
        {
            return replace
                ? new FieldReadbackResult(false, "No pude verificar el cambio.", false, false)
                : new FieldReadbackResult(false, "Typed, but I couldn't read the field back to check.", false, false);
        }

        if (replace)
        {
            if (after == requested)
            {
                return new FieldReadbackResult(
                    true,
                    requested.Length == 0 ? "Texto borrado." : $"Texto actualizado. El campo ahora muestra: «{Preview(after)}».",
                    true,
                    false);
            }

            return new FieldReadbackResult(
                false,
                $"No pude verificar el cambio exacto. El campo ahora muestra: «{Preview(after)}» (longitud {after.Length}). Corrige solo la diferencia.",
                false,
                true);
        }

        if (after == requested || (!string.IsNullOrEmpty(before) && after == before + requested))
            return new FieldReadbackResult(true, $"Typed. Field now reads: “{Preview(after)}”.", true, false);

        var normReq = Match.Norm(requested.Length > 200 ? requested[..200] : requested);
        var normAfter = Match.Norm(after);

        if (requested.Length > after.Length && after.Length > 0 && requested.StartsWith(after, StringComparison.OrdinalIgnoreCase))
        {
            return new FieldReadbackResult(
                false,
                $"Typed, but the field truncated at {after.Length} characters and now reads: “{Preview(after)}”. Adjust to fit the field limit; do not retype the same long text.",
                false,
                true);
        }

        if (after != before && normReq.Length > 0 && normAfter.Contains(normReq, StringComparison.Ordinal))
            return new FieldReadbackResult(true, $"Typed. Field now reads: “{Preview(after)}”.", normAfter == normReq, normAfter != normReq);

        if (after != before)
        {
            return new FieldReadbackResult(
                false,
                $"Typed, and the field formatted or modified the input to: “{Preview(after)}” (expected “{Preview(requested)}”). Inspect before retyping; use replace=true only for the difference.",
                false,
                true);
        }

        return new FieldReadbackResult(
            false,
            $"The field did not accept the text and still reads: “{Preview(after)}”. Focus the editable control or use replace=true.",
            false,
            false);
    }
}
