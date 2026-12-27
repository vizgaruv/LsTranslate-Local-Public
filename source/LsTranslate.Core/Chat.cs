using System.Text.RegularExpressions;

namespace LsTranslate.Core;

public record ChatLine(string Time, int Channel, string Speaker, string Body) { public bool PaddedNotice {get;init;} }

public static class LineClassifier
{
    private static readonly Regex Format = new(
        @"\A\[(?<time>(?:[01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9])\] *\[(?<ls>[12])\]<(?=[^<>]{1,32}>) *(?<speaker>★ Announcer ★|[A-Za-z][A-Za-z0-9]*(?:[. _\x27-][A-Za-z0-9]+)*) *> *(?<body>[^\r\n]+)\z");

    public static ChatLine? Parse(string raw)
    {
        if (raw.Contains('\uFFFD') || raw.Any(char.IsControl)) return null;
        var m = Format.Match(raw);
        if (!m.Success || m.Groups["body"].Value.Trim() is not { Length: > 0 } body) return null;
        if (m.Groups["speaker"].Value == "★ Announcer ★" && !raw.AsSpan(m.Groups["ls"].Index+2).StartsWith("<★ Announcer ★>",StringComparison.Ordinal)) return null;
        return new(m.Groups["time"].Value, int.Parse(m.Groups["ls"].Value), m.Groups["speaker"].Value, body)
            { PaddedNotice = raw.AsSpan(m.Groups["ls"].Index+2).StartsWith("< Announcer >",StringComparison.Ordinal) };
    }
}

public static class LanguageDetector
{
    public static bool NeedsTranslation(string body)
    {
        // Do not join fragments on opposite sides of an auto-translate token.
        string plain = Regex.Replace(body, Preprocessor.Template, " ");
        if (plain.Contains('{') || plain.Contains('}')) return false;
        foreach (Match word in Regex.Matches(plain, "[A-Za-z]{2,}"))
        {
            string token = word.Value.ToLowerInvariant();
            if (token is "xd" or "dx" or "orz" or "otz" or "uwu" or "owo" or "tt" ||
                token.All(c => c == 'w')) continue;
            return true;
        }
        return false;
    }

    // Retained only for the optional historical English-subset regression.
    public static bool IsEnglish(string body)
    {
        int latin = 0, japanese = 0;
        foreach (char c in body)
        {
            if (char.IsAsciiLetter(c)) latin++;
            if (c is >= '぀' and <= 'ヿ' or >= '㐀' and <= '鿿' or >= 'ｦ' and <= 'ﾟ') japanese++;
        }
        return latin > japanese;
    }
}

public record Message(ChatLine Line, string? Mention)
{
    public bool IsAnnouncer => Line.PaddedNotice || Line.Speaker == "★ Announcer ★";
    public bool NeedsTranslation => !IsAnnouncer && LanguageDetector.NeedsTranslation(Line.Body);

    public Translation LocalResult()
    {
        if (!IsAnnouncer) return Translation.NoTranslation;
        var match = Regex.Match(Line.Body, @"\A(?<player>[A-Za-z][A-Za-z0-9]*(?:[. _'\-][A-Za-z0-9]+)*) has obtained (?<item>[^\r\n]+)!\z");
        return match.Success
            ? new Translation($"{match.Groups["player"].Value} が {match.Groups["item"].Value} を手に入れました！", LocalNotice: true)
            : new Translation(null, OriginalOnly: true, LocalNotice: true);
    }
}

public static class Preprocessor
{
    internal const string Template = @"\{[^{}]*\}";
    public static Message? Prepare(string raw, Settings settings)
    {
        var line = LineClassifier.Parse(raw);
        if (line == null || !(line.Channel == 1 ? settings.Ls1 : settings.Ls2)) return null;
        var mention = settings.Names.Split([',', '、', ' '], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .OrderByDescending(n => n.Length)
            .FirstOrDefault(n => line.Body.Contains(n, StringComparison.OrdinalIgnoreCase));
        return new(line, mention);
    }
}
