using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ACUD.Api.Assistant.Tools.Common;

namespace ACUD.Api.Assistant.Orchestration;

public sealed record NumericVerificationResult(bool Passed, string[] Violations, double[] ExtractedTextNumbers);

/// <summary>
/// Hardened Hallucination Guard (Layer 6) + Sentence-Buffered Verifier.
/// Checks that numbers in model output are present in the tool evidence.
/// </summary>
public sealed partial class NumericFactVerifier
{
    private const double FeddanFactor = 4200.8335;

    public NumericVerificationResult VerifyText(string? narrativeText, ToolExecutionResult toolResult)
    {
        if (string.IsNullOrWhiteSpace(narrativeText))
            return new NumericVerificationResult(true, [], []);

        var allowed = BuildAllowedNumericSet(toolResult);
        var normalized = NormalizeNumerals(narrativeText);
        var evidence = JsonSerializer.SerializeToElement(new
        {
            toolResult.SummaryFacts, toolResult.Facts, toolResult.Sources, toolResult.Kpis, toolResult.Breakdown,
            toolResult.Comparison, toolResult.History, toolResult.QualityAudit, toolResult.AnswerAr, toolResult.AnswerEn
        });
        var recorded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectIdentifiers(evidence, recorded);
        var violations = ReferenceTokens().Matches(normalized).Select(match => match.Value)
            .Where(value => !recorded.Contains(value)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var sanitized = CitationTokens().Replace(IgnorableTokens().Replace(normalized, " "), " ");
        var extracted = new List<double>();

        foreach (Match match in NumericTokenPattern().Matches(sanitized))
        {
            var raw = match.Value.Replace(",", "", StringComparison.Ordinal).Trim();
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var num) || !double.IsFinite(num))
            {
                violations.Add(match.Value);
                continue;
            }

            extracted.Add(num);
            if (!IsNumberGrounded(num, allowed))
                violations.Add(match.Value);
        }

        return new NumericVerificationResult(violations.Count == 0, violations.ToArray(), extracted.ToArray());
    }

    public static bool UsesRecordedCitations(string answer, ToolExecutionResult result)
    {
        var facts = JsonSerializer.SerializeToElement(result.SummaryFacts);
        if (facts.ValueKind != JsonValueKind.Object || !facts.TryGetProperty("excerpts", out var excerpts) || excerpts.ValueKind != JsonValueKind.Array)
            return false;

        var sources = excerpts.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out _))
            .ToDictionary(item => item.GetProperty("id").GetString()!, StringComparer.OrdinalIgnoreCase);
        var citations = CitationTokens().Matches(answer);
        if (citations.Count == 0 || citations.Any(citation => !sources.ContainsKey(citation.Groups[1].Value))) return false;

        var citedNumbers = new HashSet<double>();
        var citedSources = citations.Select(citation => citation.Groups[1].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(id => sources[id]).ToArray();
        var prose = NormalizeNumerals(answer);
        foreach (var source in citedSources)
        {
            if (source.TryGetProperty("Text", out var text)) CollectJsonNumbers(text, citedNumbers);
            if (source.TryGetProperty("file", out var file) && file.GetString() is { Length: > 0 } name)
            {
                var literal = Regex.Escape(NormalizeNumerals(name));
                prose = Regex.Replace(prose, $@"(?<![\p{{L}}\p{{N}}_.-]){literal}(?![\p{{L}}\p{{N}}_-]|\.[\p{{L}}\p{{N}}])",
                    " ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
        }
        prose = IgnorableTokens().Replace(CitationTokens().Replace(prose, " "), " ");
        return NumericTokenPattern().Matches(prose).All(match =>
            double.TryParse(match.Value.Replace(",", "", StringComparison.Ordinal), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            && citedNumbers.Contains(number));
    }

    private static void CollectIdentifiers(JsonElement element, HashSet<string> recorded)
    {
        if (element.ValueKind == JsonValueKind.String)
            foreach (Match match in ReferenceTokens().Matches(NormalizeNumerals(element.GetString() ?? ""))) recorded.Add(match.Value);
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var value in element.EnumerateArray()) CollectIdentifiers(value, recorded);
        else if (element.ValueKind == JsonValueKind.Object)
            foreach (var value in element.EnumerateObject()) CollectIdentifiers(value.Value, recorded);
    }

    public static HashSet<double> BuildAllowedNumericSet(ToolExecutionResult toolResult)
    {
        var values = new HashSet<double>();
        CollectJsonNumbers(JsonSerializer.SerializeToElement(new
        {
            facts = toolResult.SummaryFacts,
            kpis = toolResult.Kpis,
            breakdown = toolResult.Breakdown,
            sources = toolResult.Sources,
            comparison = toolResult.Comparison,
            qualityAudit = toolResult.QualityAudit,
            optimization = toolResult.Optimization
        }), values);

        // Round only values supplied by the tool. Convert only fields that represent square metres.
        var areas = new HashSet<double>();
        CollectAreas(JsonSerializer.SerializeToElement(new { toolResult.SummaryFacts, toolResult.Sources, toolResult.Comparison, toolResult.Optimization }), areas);
        foreach (var area in areas)
            values.Add(area / FeddanFactor);
        var snapshot = values.ToArray();
        foreach (var v in snapshot)
        {
            values.Add(Math.Round(v, 0));
            values.Add(Math.Round(v, 1));
            values.Add(Math.Round(v, 2));
            values.Add(Math.Round(v, 3));
            values.Add(Math.Round(v, 4));
        }
        return values;
    }

    private static bool IsNumberGrounded(double candidate, HashSet<double> allowed) => allowed.Contains(candidate);

    private static void CollectAreas(JsonElement element, HashSet<double> areas)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name.EndsWith("AreaSqM", StringComparison.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetDouble(out var area) &&
                    double.IsFinite(area) && area >= 0)
                    areas.Add(area);
                CollectAreas(property.Value, areas);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                CollectAreas(item, areas);
        }
    }

    private static void CollectJsonNumbers(JsonElement el, HashSet<double> acc)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Number:
                if (el.TryGetDouble(out var n) && double.IsFinite(n))
                    acc.Add(n);
                break;
            case JsonValueKind.String:
                var s = NormalizeNumerals(el.GetString() ?? "");
                var cleaned = CitationTokens().Replace(IgnorableTokens().Replace(s, " "), " ");
                foreach (Match m in NumericTokenPattern().Matches(cleaned))
                {
                    if (double.TryParse(m.Value.Replace(",", "", StringComparison.Ordinal), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                        acc.Add(parsed);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in el.EnumerateArray())
                    CollectJsonNumbers(item, acc);
                break;
            case JsonValueKind.Object:
                foreach (var prop in el.EnumerateObject())
                    if (!prop.Name.Equals("id", StringComparison.OrdinalIgnoreCase)) CollectJsonNumbers(prop.Value, acc);
                break;
        }
    }

    public static string NormalizeNumerals(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            sb.Append(ch switch
            {
                >= '٠' and <= '٩' => (char)('0' + (ch - '٠')),
                >= '۰' and <= '۹' => (char)('0' + (ch - '۰')),
                '٬' => ',',
                '٫' => '.',
                '−' => '-',
                _ => ch
            });
        }
        return sb.ToString();
    }

    /// <summary>
    /// Extracts complete sentences from a streaming buffer so every emitted sentence passes fact check
    /// BEFORE it touches the client stream.
    /// </summary>
    public static List<string> DrainCompleteSentences(StringBuilder buffer, bool flushAll)
    {
        var sentences = new List<string>();
        var text = buffer.ToString();
        if (string.IsNullOrEmpty(text)) return sentences;

        if (flushAll)
        {
            buffer.Clear();
            sentences.Add(text);
            return sentences;
        }

        int lastCut = 0;
        for (int i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '.' or '!' or '?' or '؟' or '\n')
            {
                // A period at the chunk boundary can be the decimal point of the next token.
                if (c == '.' && i + 1 == text.Length)
                    break;
                if (c == '.' && i > 0 && i + 1 < text.Length && char.IsDigit(text[i - 1]) && char.IsDigit(text[i + 1]))
                    continue;
                var piece = text[lastCut..(i + 1)];
                if (!string.IsNullOrWhiteSpace(piece))
                    sentences.Add(piece);
                lastCut = i + 1;
            }
        }

        if (lastCut > 0)
        {
            var remaining = text[lastCut..];
            buffer.Clear();
            buffer.Append(remaining);
        }

        return sentences;
    }

    [GeneratedRegex(@"(?:\b(?:NAC-[A-Z0-9]+-\d{1,3}|R[78]|CBD|MU[\s-]?\d{1,3}|EPSG:\d+|v\d+|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\b|\b\d{4}-\d{2}-\d{2}(?:[T\s]\d{2}:\d{2}(?::\d{2})?)?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IgnorableTokens();

    [GeneratedRegex(@"\b(?:NAC-[A-Z0-9]+-\d{1,3}|R[78]|CBD|MU[\s-]?\d{1,3}|EPSG:\d+|\d{4}-\d{2}-\d{2})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReferenceTokens();

    [GeneratedRegex(@"\[(E\d+)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CitationTokens();

    [GeneratedRegex(@"[+-]?(?:\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?|\.\d+)(?:[eE][+-]?\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex NumericTokenPattern();
}
