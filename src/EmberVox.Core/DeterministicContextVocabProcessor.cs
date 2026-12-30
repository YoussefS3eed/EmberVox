using System.Text.RegularExpressions;
using EmberVox.STT.Abstractions;

namespace EmberVox.Core;

/// <summary>
/// Applies deterministic Context-Aware Vocabulary replacements when Stage 2 LLM rewrite is offline or disabled.
/// - Always rules apply unconditionally (word-boundary matched, case-insensitive).
/// - WhenItFits rules use lightweight semantic context cues (repo/PR/service/code keywords + note keywords)
///   so ordinary homophones like "the boss wants the report" or "pause all this work" stay untouched!
/// </summary>
public static class DeterministicContextVocabProcessor
{
    private static readonly string[] TechnicalContextHints =
    [
        "pr", "repo", "repository", "git", "github", "branch", "commit", "merge", "deploy",
        "service", "api", "endpoint", "ticket", "issue", "build", "pipeline", "code", "bug",
        "approval", "review", "sprint", "project", "client", "team", "meeting", "design", "figma"
    ];

    private static readonly string[] OrdinaryBossContext =
    [
        "the boss", "my boss", "our boss", "boss wants", "boss asked", "boss said", "boss told"
    ];

    private static readonly string[] OrdinaryPauseVerbContext =
    [
        "let's pause", "lets pause", "pause all", "pause the work", "pause this", "pause for", "take a pause", "need to pause"
    ];

    public static string Apply(string input, IReadOnlyList<VocabEntry> entries, bool applyWhenItFitsHeuristics = true)
    {
        if (string.IsNullOrWhiteSpace(input) || entries.Count == 0)
            return input;

        var result = input;
        var lowerInput = input.ToLowerInvariant();

        foreach (var entry in entries)
        {
            if (!entry.IsEnabled || string.IsNullOrWhiteSpace(entry.ShouldBe))
                continue;

            var noteTokens = ExtractNoteKeywords(entry.Note);

            foreach (var heard in entry.HeardAs)
            {
                if (string.IsNullOrWhiteSpace(heard.HeardAs))
                    continue;

                var pattern = BuildWordBoundaryPattern(heard.HeardAs);
                if (heard.Mode == VocabMatchMode.Always)
                {
                    result = Regex.Replace(result, pattern, entry.ShouldBe, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                }
                else if (applyWhenItFitsHeuristics)
                {
                    result = Regex.Replace(result, pattern, match =>
                    {
                        var start = Math.Max(0, match.Index - 28);
                        var len = Math.Min(result.Length - start, match.Length + 56);
                        var localWindow = result.Substring(start, len).ToLowerInvariant();

                        // Protect obvious ordinary meanings
                        var heardLower = heard.HeardAs.ToLowerInvariant();
                        if (heardLower == "boss" && OrdinaryBossContext.Any(localWindow.Contains))
                            return match.Value;
                        if (heardLower == "pause" && OrdinaryPauseVerbContext.Any(localWindow.Contains) &&
                            !ContainsAnyWord(localWindow, ["pr", "repo", "service", "build", "branch", "pipeline"]))
                            return match.Value;

                        // Check if local window contains any note keyword or technical context clue
                        if (noteTokens.Any(tok => ContainsWholeWord(localWindow, tok)))
                            return entry.ShouldBe;

                        if (ContainsAnyWord(localWindow, TechnicalContextHints))
                            return entry.ShouldBe;

                        // If the note matches broader sentence AND local window is ambiguous noun phrase ("the pause", "of pause")
                        if (noteTokens.Any(tok => ContainsWholeWord(lowerInput, tok)) &&
                            (localWindow.Contains("the " + heardLower) || localWindow.Contains("on " + heardLower)))
                            return entry.ShouldBe;

                        return match.Value;
                    }, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                }
            }
        }

        return result;
    }

    private static string BuildWordBoundaryPattern(string phrase)
    {
        var escaped = Regex.Escape(phrase.Trim());
        // Handle Arabic and Latin words safely
        return $"(?<![\\p{{L}}\\p{{N}}_]){escaped}(?![\\p{{L}}\\p{{N}}_])";
    }

    private static List<string> ExtractNoteKeywords(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return [];
        var stopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "the", "and", "our", "for", "with", "that", "this", "from", "are", "was", "has", "have", "two", "end", "not"
        };

        return Regex.Split(note, @"[^\p{L}\p{N}]+")
            .Where(t => t.Length >= 2 && !stopWords.Contains(t))
            .Select(t => t.ToLowerInvariant())
            .Distinct()
            .ToList();
    }

    private static bool ContainsAnyWord(string text, IEnumerable<string> words) =>
        words.Any(w => ContainsWholeWord(text, w));

    private static bool ContainsWholeWord(string text, string word) =>
        Regex.IsMatch(text, BuildWordBoundaryPattern(word), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
