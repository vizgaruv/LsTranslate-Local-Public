using System.Text;
using System.Text.RegularExpressions;

namespace LsTranslate.Core;

internal static class LocalFidelity
{
    private static readonly Regex Number = new(
        @"(?<![A-Za-z0-9])(?:T\s*[0-9]{1,2}|[A-P]-?[0-9]{1,2})(?![A-Za-z0-9])|(?<![A-Za-z0-9])[-+]?[0-9]+(?:[.,/][0-9]+)*(?:[%KM])?|(?:(?<=LV)|(?<=LVL)|(?<=LEVEL))[0-9]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Tier = new(@"(?:ティア|TIER)\s*([0-9]{1,2})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Level = new(@"\b(?:LVL?|LEVEL)\.?\s*([0-9]{1,2})(?![0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Negation = new(
        @"(?<![A-Za-z])(?:no|not|never|without|don't|cannot|can't|won't|isn't|aren't|didn't|doesn't|mustn't)(?![A-Za-z])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly (Regex Source, Regex Target)[] Roles =
    [
        Role(@"whm|white mage", @"白魔道士|白魔|(?<![A-Za-z])whm(?![A-Za-z])"),
        Role(@"sch|scholar", @"学者|(?<![A-Za-z])sch(?![A-Za-z])"),
        Role(@"healers?", @"ヒーラー|回復役|回復担当|回復職|(?<![A-Za-z])healers?(?![A-Za-z])"),
        Role(@"dd|dds|dps|damage dealers?", @"火力|アタッカー|攻撃役|(?<![A-Za-z])(?:dd|dds|dps)(?![A-Za-z])"),
        Role(@"tanks?", @"タンク|盾役|盾職|(?<![A-Za-z])tanks?(?![A-Za-z])"),
        Role(@"support jobs?|support roles?", @"支援|サポート|補助"),
    ];
    private static (Regex, Regex) Role(string from,string to) =>
        (new($@"(?<![A-Za-z])(?:{from})(?![A-Za-z])",RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new(to,RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    private static readonly Regex CountedOne = new(
        @"\b(?:make|craft|buy|find|get|take|need|have|use)\s+(?:just\s+|only\s+)?(one)\b",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex Needs = new(
        @"\b(?:need(?:s|ed)?|looking for|recruit(?:ing)?|lfm|lfg)\b",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    private static string[] Anchors(string text)
    {
        text=Tier.Replace(text," T$1 ").Replace("／","/");
        return Number.Matches(text).Cast<Match>()
            .Select(x=>x.Value.Replace(" ","").ToUpperInvariant())
            .Select(x=>char.IsAsciiLetter(x[0]) ? x.Replace("-","") : x)
            .OrderBy(x=>x,StringComparer.Ordinal).ToArray();
    }

    public static bool Preserves(string source,string target,string incursionTerm)
    {
        source=source.Normalize(NormalizationForm.FormKC).Replace('’','\'');
        target=target.Normalize(NormalizationForm.FormKC);
        if(!Regex.IsMatch(target,@"[\p{IsHiragana}\p{IsKatakana}\p{IsCJKUnifiedIdeographs}]")) return false;
        string countedSource=CountedOne.Replace(source,m=>m.Value[..^3]+"1");
        string countedTarget=CountedOne.IsMatch(source) || Number.IsMatch(source)
            ? Regex.Replace(target,@"一(?:つ|個|人|名|本|枚)","1") : target;
        if(!Anchors(countedSource).SequenceEqual(Anchors(countedTarget))) return false;
        if(Regex.IsMatch(source,@"\bhard[ -]+mode\b",RegexOptions.IgnoreCase) &&
            !Regex.IsMatch(target,@"ハード(?:モード)?|高難度|難易度高|hard[ -]+mode",RegexOptions.IgnoreCase))
            return false;
        if(Number.Matches(source).Cast<Match>().Any(m=>m.Value.StartsWith('T') || m.Value.StartsWith('t')) &&
            Regex.IsMatch(source,@"\bincursion\b",RegexOptions.IgnoreCase) &&
            !Regex.IsMatch(target,@"インカージョン|incursion",RegexOptions.IgnoreCase) &&
            !target.Contains(incursionTerm.Normalize(NormalizationForm.FormKC),StringComparison.OrdinalIgnoreCase)) return false;
        if(Negation.IsMatch(source))
        {
            bool shortNotYet=Regex.IsMatch(source,@"\Anot yet[.!]?\z",RegexOptions.IgnoreCase) &&
                Regex.IsMatch(target,@"\Aまだ(?:です)?[。！!]?\z");
            if(!shortNotYet && !Regex.IsMatch(target,@"ない|なく|ません|ず|不要|禁止|不可|なし|以外|無理|無用|無し|なかった|ませんでした"))
                return false;
            if(Regex.IsMatch(source,@"\bsince\b",RegexOptions.IgnoreCase) &&
                !Regex.IsMatch(target,@"以来|以降|てから|取ってから|後は|あと(?:は|で)|since",RegexOptions.IgnoreCase))
                return false;
        }
        foreach(Match level in Level.Matches(source))
        {
            string n=level.Groups[1].Value;
            if(!Regex.IsMatch(target,$@"(?:レベル|LVL?|LEVEL)\.?\s*{n}(?![0-9])|(?<![0-9]){n}\s*(?:レベル|LVL?)",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)) return false;
        }
        var roles=Roles.Where(x=>x.Source.IsMatch(source)).ToArray();
        if(roles.Any(x=>!x.Target.IsMatch(target))) return false;
        if(Needs.IsMatch(source))
        {
            if((roles.Length>0 || Regex.IsMatch(source,@"\b(?:people|players|members|person)\b",RegexOptions.IgnoreCase))
                && !Regex.IsMatch(target,@"必要|募集|探し|探す|求め|ほしい|欲しい|足り|不足|来て|いませんか|ください"))
                return false;
            if(Regex.IsMatch(target.Trim().TrimEnd('。','！','!','？','?'),@"(?:の|を|が|と|および|または|及び|必要で|必要な|して|[、,：:])\z"))
                return false;
            if(Regex.IsMatch(source,@"\b(?:people|players|members|person)\b",RegexOptions.IgnoreCase) &&
                Number.IsMatch(source) && !Regex.IsMatch(target,@"人|名|メンバー|プレイヤー")) return false;
        }
        if(roles.Length>=2 && Regex.IsMatch(source,@"\bor\b",RegexOptions.IgnoreCase) &&
            !Regex.IsMatch(target,@"または|又は|もしくは|どちら|いずれ|か|[／/]")) return false;
        return true;
    }
}
