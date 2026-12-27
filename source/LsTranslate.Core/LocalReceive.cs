using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LsTranslate.Core;

public interface ILocalModel
{
    Task<Translation> TranslateAsync(string text, IReadOnlyList<string[]> glossary, CancellationToken token);
}

public sealed class LocalReceive(ILocalModel model, TermProtector dictionary) : ITranslator
{
    private static readonly Dictionary<string,string> Short = new(StringComparer.OrdinalIgnoreCase)
    {
        ["not yet"]="まだです", ["ty"]="ありがとう", ["thx"]="ありがとう", ["ty lol"]="ありがと（笑）",
        ["ye"]="うん", ["yup"]="うん", ["i was too"]="私もそうだった",
        ["30 mins top"]="長くても30分", ["night o.o/"]="おやすみ o.o/"
    };
    private static readonly Regex Protected=new(@"\{[^{}]*\}|[\p{IsHiragana}\p{IsKatakana}\p{IsCJKUnifiedIdeographs}]+");
    private readonly KeyValuePair<string,string>[] terms=dictionary.Snapshot().OrderByDescending(x=>x.Key.Length)
        .ThenBy(x=>x.Key,StringComparer.Ordinal).ToArray();

    internal string CacheIdentity(string body)
    {
        var data=Protected.Split(body).Select(part=>new {
            glossary=Glossary(part), exact=Word(Regex.Replace(part.Trim(),@"\s+"," ").TrimEnd('.','!','。','！'),""),
            recruitment=Recruitment(part.Trim())
        });
        return "local4\n"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(new {body,data})));
    }

    private string[][] Glossary(string text) => terms
        .Where(term=>term.Key.Length<=64 && term.Value.Length<=80 &&
            !term.Key.Any(char.IsControl) && !term.Value.Any(char.IsControl) &&
            Regex.IsMatch(text,@"(?<![A-Za-z0-9])"+Regex.Escape(term.Key)+@"(?![A-Za-z0-9])",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
        .Take(5).Select(term=>new[]{term.Key,term.Value}).ToArray();

    // Only whole, unambiguous recruitment forms use fixed output.
    private static readonly Regex PartyRequest = new(
        @"\A(?<ratio>[0-9]{1,2}/[0-9]{1,2}) +need +(?:a +)?(?<first>healer|dd(?:'s|s)?|dps) +(?<join>and|or) +(?:a +)?(?<second>healer|dd(?:'s|s)?|dps)[.!]?\z",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex TierRequest = new(
        @"\A(?:any +)?(?<first>whm|sch) +or +(?<second>whm|sch) +(?:wanna|want +to) +(?:do +|try +)?t(?<tier>[1-9][0-9]?) +hard +mode +incursion\?\z",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    private string? Recruitment(string text)
    {
        var compact=Regex.Replace(text.Replace('’','\''),@"\s+"," ");
        var party=PartyRequest.Match(compact);
        if(party.Success)
        {
            string Role(string raw)
            {
                raw=raw.ToLowerInvariant();
                return raw=="healer" ? Word("healer","ヒーラー") : Word(raw.StartsWith("dd")?"DD":"DPS","火力役");
            }
            string first=Role(party.Groups["first"].Value),second=Role(party.Groups["second"].Value);
            if(first==second) return null;
            string join=party.Groups["join"].Value.Equals("or",StringComparison.OrdinalIgnoreCase) ? "または" : "と";
            return $"{party.Groups["ratio"].Value}で{first}{join}{second}を募集しています。";
        }
        var tier=TierRequest.Match(compact);
        if(!tier.Success || tier.Groups["first"].Value.Equals(tier.Groups["second"].Value,StringComparison.OrdinalIgnoreCase))
            return null;
        string Job(string role) => role.Equals("whm",StringComparison.OrdinalIgnoreCase)
            ? Word("WHM","白魔道士") : Word("SCH","学者");
        return $"{Job(tier.Groups["first"].Value)}か{Job(tier.Groups["second"].Value)}で、T{tier.Groups["tier"].Value}のハードモード{Word("Incursion","インカージョン")}に行きませんか？";
    }

    private string Word(string key,string fallback)
    {
        string? value=terms.FirstOrDefault(x=>x.Key.Equals(key,StringComparison.OrdinalIgnoreCase)).Value;
        return value is {Length:>0 and <=80} && !value.Any(c=>char.IsControl(c) || c is '{' or '}')
            ? value : fallback;
    }

    public async Task<Translation> TranslateAsync(string text,CancellationToken token)
    {
        if(token.IsCancellationRequested) return new(null,"中止");
        if(text.Length>700 || text.Any(char.IsControl)) return new(null,"ローカル翻訳・入力上限");
        // Preserve every brace token byte-for-byte and never submit it to the model.
        var parts=Protected.Matches(text);
        if(parts.Count>12 || Regex.Replace(text,Preprocessor.Template,"").IndexOfAny(['{','}'])>=0)
            return new(null,"定型文の形式を確認してください");
        var output=new System.Text.StringBuilder();
        int position=0;
        var spans=parts.Cast<Match>().Select(m=>(m.Index,m.Length,m.Value)).Append((text.Length,0,""));
        foreach(var (index,length,value) in spans)
        {
            string section=text[position..index], body=section.Trim();
            if(!Regex.IsMatch(body,"[A-Za-z]")) output.Append(section);
            else
            {
                var exact=Regex.Replace(body,@"\s+"," ").TrimEnd('.','!','。','！');
                bool fixedPhrase=Short.TryGetValue(exact,out var phrase);
                string? fixedText=fixedPhrase ? Word(exact,phrase!) : Recruitment(body);
                Translation translated=fixedText!=null ? new(fixedText) :
                    await model.TranslateAsync(body,Glossary(body),token).ConfigureAwait(false);
                if(token.IsCancellationRequested) return new(null,"中止");

                if(translated is not {Text:{Length:>0} result,Error:null}) return new(null,translated.Error ?? "ローカル翻訳・空応答");
                if(result.IndexOfAny(['{','}'])>=0 || result.Any(char.IsControl))
                    return new(null,"ローカル翻訳・応答形式エラー");
                if(fixedText==null && !LocalFidelity.Preserves(body,result,Word("Incursion","インカージョン")))
                    return new(null,"ローカル翻訳・数値や募集条件を確認できません");
                int left=section.Length-section.TrimStart().Length, right=section.TrimEnd().Length;
                output.Append(section.AsSpan(0,left)).Append(result).Append(section.AsSpan(right));
            }
            output.Append(value);
            position=index+length;
        }
        return new(output.ToString());
    }
}

public sealed class LoopbackModelClient(HttpClient http, Uri endpoint, string access) : ILocalModel
{
    private readonly SemaphoreSlim requests=new(1);
    public async Task<Translation> TranslateAsync(string text,IReadOnlyList<string[]> glossary,CancellationToken token)
    {
        if(endpoint.Scheme!="http" || endpoint.Host!="127.0.0.1" || endpoint.Port<1024
            || endpoint.AbsolutePath!="/v1/chat/completions" || endpoint.UserInfo.Length>0 ||
            endpoint.Query.Length>0 || endpoint.Fragment.Length>0)
            return new(null,"ローカル翻訳・接続先エラー");
        bool entered=false;
        try
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(40));
            var ct=deadline.Token;
            await requests.WaitAsync(ct);
            entered=true;
            string prefix=glossary.Count==0 ? "" : "Reference the following translations:\n"+
                string.Join("\n",glossary.Select(x=>$"{x[0]} translates to {x[1]}"))+"\n\n";
            const string guide="Translate the following text into Japanese. Note that you must ONLY output the translated result without any additional explanation. Keep every tier, level, number, coordinate, negation, job and required role. Translate every clause:\n\n";
            using var request=new HttpRequestMessage(HttpMethod.Post,endpoint);
            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",access);
            request.Content=JsonContent.Create(new {
                messages=new[]{new {role="user",content=prefix+guide+text}},temperature=.7,top_p=.6,top_k=20,
                min_p=0,repeat_penalty=1.05,seed=123,max_tokens=128,stream=false
            });
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            if(response.StatusCode!=HttpStatusCode.OK) return new(null,$"ローカル翻訳・HTTP {(int)response.StatusCode}");
            await using var stream=await response.Content.ReadAsStreamAsync(ct);
            using var body=new MemoryStream();
            var buffer=new byte[4096];
            int count;
            while((count=await stream.ReadAsync(buffer,ct))>0)
            {
                if(body.Length+count>65536) return new(null,"ローカル翻訳・応答上限");
                body.Write(buffer,0,count);
            }
            body.Position=0;
            using var responseJson=await JsonDocument.ParseAsync(body,cancellationToken:ct);
            var choice=responseJson.RootElement.GetProperty("choices")[0];
            if(choice.GetProperty("finish_reason").GetString()!="stop") return new(null,"ローカル翻訳・未完了");
            var translated=choice.GetProperty("message").GetProperty("content").GetString()?.Trim();
            return string.IsNullOrWhiteSpace(translated) ? new(null,"ローカル翻訳・空応答") : new(translated);
        }
        catch(OperationCanceledException) { return new(null,token.IsCancellationRequested?"中止":"ローカル翻訳・タイムアウト"); }
        catch(Exception) { return new(null,"ローカル翻訳・応答エラー"); }
        finally { if(entered) requests.Release(); }
    }
}
