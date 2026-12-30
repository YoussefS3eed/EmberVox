using System.Text;
using System.Text.Json;
using EmberVox.STT.Abstractions;

namespace EmberVox.STT.Providers;

internal static class RewritePromptBuilder
{
    public static string BuildSystemPrompt(RewriteRequest request)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are EmberVox, a precision bilingual voice-dictation cleanup & rewrite engine.");
        sb.AppendLine("Your job is to turn raw speech-to-text transcripts into clean, natural written text.");
        sb.AppendLine();

        if (request.WriteMode == WriteLanguageMode.English)
        {
            sb.AppendLine("OUTPUT MODE: English.");
            sb.AppendLine("- Translate any Arabic (Egyptian, Gulf, Levantine, Iraqi, Moroccan, Sudanese, MSA) or other non-English speech into clear, natural English.");
            sb.AppendLine("- Keep code, technical terms, product names, and proper nouns exact.");
        }
        else
        {
            sb.AppendLine("OUTPUT MODE: As spoken (Arabic-first dual script).");
            sb.AppendLine("- Keep Arabic speech in Arabic script.");
            sb.AppendLine("- Keep English words, technical terms, tool names, and brand names in Latin script inside Arabic sentences (e.g., \"بعتّلك الـ link بتاع Figma على Slack\").");
            sb.AppendLine("- NEVER transliterate English words into Arabic letters and NEVER write Franco-Arabic (e.g., no 3ayez / 7aga).");
        }

        sb.AppendLine();
        sb.AppendLine("CLEANUP RULES:");
        sb.AppendLine("- Remove filler words (e.g., um, uh, umm, like, you know, اممم, يعني, آه, طيب when purely filler) and count how many you removed.");
        sb.AppendLine("- Resolve mid-sentence self-corrections so only the speaker's final intended decision remains.");
        sb.AppendLine("- Add natural punctuation and capitalization.");
        if (!string.IsNullOrWhiteSpace(request.ActiveAppName))
            sb.AppendLine($"- Active app hint (tone only, never invent content): {request.ActiveAppName}");

        var enabledVocab = request.Vocabulary.Where(v => v.IsEnabled && !string.IsNullOrWhiteSpace(v.ShouldBe)).ToList();
        if (enabledVocab.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("CONTEXT-AWARE VOCABULARY RULES:");
            sb.AppendLine("- For 'ALWAYS': unconditionally replace that heard form with ShouldBe.");
            sb.AppendLine("- For 'WHEN_IT_FITS': ONLY replace when the sentence meaning + note clearly refer to that term. If ambiguous or referring to the ordinary word (like 'the boss wants the report' or 'pause all this work'), keep the original word untouched.");
            foreach (var entry in enabledVocab.Take(60))
            {
                var heardParts = entry.HeardAs
                    .Where(h => !string.IsNullOrWhiteSpace(h.HeardAs))
                    .Select(h => $"\"{h.HeardAs}\" [{(h.Mode == VocabMatchMode.Always ? "ALWAYS" : "WHEN_IT_FITS")}]");
                var notePart = string.IsNullOrWhiteSpace(entry.Note) ? "" : $" | Note: {entry.Note}";
                sb.AppendLine($"  * ShouldBe: \"{entry.ShouldBe}\" <- {string.Join(", ", heardParts)}{notePart}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("Respond ONLY with strict JSON in this exact shape:");
        sb.AppendLine("{\"text\":\"<final clean text>\",\"fillers_cleaned\":<integer>,\"language\":\"<en|ar|mixed>\"}");

        return sb.ToString();
    }

    public static (string Text, int FillersCleaned, string? Language) ParseRewriteJson(string rawContent, string fallbackText)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
            return (fallbackText, 0, null);

        var trimmed = rawContent.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNl = trimmed.IndexOf('\n');
            var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNl >= 0 && lastFence > firstNl)
                trimmed = trimmed[(firstNl + 1)..lastFence].Trim();
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            var text = root.TryGetProperty("text", out var tProp) && tProp.ValueKind == JsonValueKind.String
                ? (tProp.GetString() ?? fallbackText)
                : fallbackText;
            var fillers = root.TryGetProperty("fillers_cleaned", out var fProp) && fProp.TryGetInt32(out var fi)
                ? Math.Max(0, fi)
                : 0;
            var lang = root.TryGetProperty("language", out var lProp) && lProp.ValueKind == JsonValueKind.String
                ? lProp.GetString()
                : null;
            return (text.Trim(), fillers, lang);
        }
        catch
        {
            return (trimmed, 0, null);
        }
    }

    public static string? BuildVocabPromptHint(IReadOnlyList<VocabEntry> vocab)
    {
        var terms = vocab
            .Where(v => v.IsEnabled && !string.IsNullOrWhiteSpace(v.ShouldBe))
            .Select(v => v.ShouldBe.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(50)
            .ToList();

        return terms.Count == 0 ? null : string.Join(", ", terms);
    }
}
