using System.Text;
using System.Text.RegularExpressions;

namespace Palsys.Server.Data;

public static class ChatMessageRules
{
    public const int MaximumLength = 2000;

    private static readonly Regex InnerPunctuation = new(
        @"(?<=[\p{L}\p{N}])[^\p{L}\p{N}\s]+(?=[\p{L}\p{N}])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex NonWordCharacters = new(
        @"[^\p{L}\p{N}\s]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex RepeatedWhitespace = new(
        @"\s+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SpacedLetters = new(
        @"(?<![\p{L}\p{N}])(?:[\p{L}\p{N}]\s+){2,}[\p{L}\p{N}](?![\p{L}\p{N}])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly string[] BlockedTerms =
    [
        "ass", "asshole", "assholes", "arsehole", "bastard", "bastards", "bitch",
        "bitches", "bitching", "bullshit", "bullshitting", "cock", "cocks", "crap",
        "cunt", "cunts", "damn", "dick", "dickhead", "dickheads", "fuck", "fucked",
        "fucker", "fuckers", "fucking", "fucks", "goddamn", "hell", "motherfucker",
        "motherfuckers", "motherfucking", "piss", "pissed", "pissing", "shit",
        "shitty", "shitting", "shits", "twat", "wtf",
        "bobo", "gago", "gaga", "inutil", "kantot", "kantutan", "leche",
        "lintik", "pakshet", "pakyu", "putang ina", "putangina", "putangina mo",
        "puta", "punyeta", "tanga", "tang ina", "tang ina mo", "tangina",
        "tangina mo", "tarantado", "ulol",
        "burat", "iyot", "puke",
        "blowjob", "blowjobs", "cum", "cumming", "cumshot", "dildo", "dildos",
        "erotic", "fetish", "handjob", "handjobs", "horny", "masturbate",
        "masturbated", "masturbating", "masturbation", "naked pics", "nude",
        "nudes", "orgasm", "orgasms", "porn", "pornography", "pornographic", "xxx",
        "chink", "fag", "fags", "faggot", "faggots", "gook", "gooks", "kike",
        "kikes", "nigga", "niggas", "nigger", "niggers", "pussy", "pussies",
        "raghead", "retard", "retarded", "spic", "spics", "tranny", "wetback",
    ];
    private static readonly Regex[] BlockedTermPatterns = BlockedTerms
        .Select(term => new Regex(
            $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(NormalizeForModeration(term))}(?![\p{{L}}\p{{N}}])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant))
        .ToArray();

    public static bool TryNormalize(string? value, out string message)
    {
        message = value?.Trim() ?? "";
        return message.Length is > 0 and <= MaximumLength
            && !message.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t'));
    }

    public static bool ContainsBlockedContent(string message)
    {
        var normalized = NormalizeForModeration(message);
        var spacedLettersCollapsed = SpacedLetters.Replace(
            normalized,
            match => string.Concat(match.Value.Where(character => !char.IsWhiteSpace(character))));
        return BlockedTermPatterns.Any(pattern =>
            pattern.IsMatch(normalized) || pattern.IsMatch(spacedLettersCollapsed));
    }

    private static string NormalizeForModeration(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormKD).ToLowerInvariant();
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            var category = char.GetUnicodeCategory(character);
            if (category is System.Globalization.UnicodeCategory.NonSpacingMark
                or System.Globalization.UnicodeCategory.SpacingCombiningMark
                or System.Globalization.UnicodeCategory.EnclosingMark)
                continue;

            builder.Append(character switch
            {
                '0' => 'o',
                '1' => 'i',
                '3' => 'e',
                '4' or '@' => 'a',
                '5' or '$' => 's',
                '7' => 't',
                '!' => 'i',
                _ => character,
            });
        }

        var punctuationJoined = InnerPunctuation.Replace(builder.ToString(), "");
        var wordsOnly = NonWordCharacters.Replace(punctuationJoined, " ");
        return RepeatedWhitespace.Replace(wordsOnly, " ").Trim();
    }
}
