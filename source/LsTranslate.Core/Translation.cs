using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace LsTranslate.Core;

public record Translation(string? Text, string? Error = null, bool OriginalOnly = false, bool LocalNotice = false)
{
    public static readonly Translation NoTranslation = new(null, OriginalOnly: true);
    public bool ShowOriginal(bool preference) => preference || OriginalOnly || string.IsNullOrEmpty(Text);
}

public interface ITranslator
{
    Task<Translation> TranslateAsync(string text, CancellationToken token);
}

public sealed class AzureTranslatorClient(HttpClient http, string key, string region) : ITranslator
{
    private const string Url = "https://api.cognitive.microsofttranslator.com/translate?api-version=3.0";

    public async Task<Translation> TranslateAsync(string text, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var request = new HttpRequestMessage(HttpMethod.Post, Url + "&from=en&to=ja");
            request.Headers.Add("Ocp-Apim-Subscription-Key", key);
            request.Headers.Add("Ocp-Apim-Subscription-Region", region);
            request.Content = JsonContent.Create(new[] { new { Text = text } }, options: JsonSerializerOptions.Default);
            using var response = await http.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode) return new(null, $"Azure HTTP {(int)response.StatusCode}");
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            string? result = json.RootElement[0].GetProperty("translations")[0].GetProperty("text").GetString();
            return string.IsNullOrWhiteSpace(result) ? new(null, "応答エラー") : new(result);
        }
        catch (OperationCanceledException) { return new(null, token.IsCancellationRequested ? "中止" : "タイムアウト"); }
        catch (Exception) { return new(null, "翻訳エラー"); }
    }
}

public sealed class TranslationPipeline(ITranslator? translator, TermProtector terms, SentenceCache cache, UsageLedger ledger, bool local=false)
{
    // The UI drains its queue in arrival order, so a repeated line sees the previous result.
    public async Task<Translation> TranslateAsync(Message message, int limit, CancellationToken token = default)
    {
        if (!message.NeedsTranslation) return message.LocalResult();
        if (local)
        {
            try
            {
                if(token.IsCancellationRequested) return new(null,"中止");
                var body=message.Line.Body;
                if(body.Length>700) return new(null,"ローカル翻訳・入力上限");
                string key=translator is LocalReceive receive ? receive.CacheIdentity(body) : TermProtector.CacheKey(body,terms.Protect(body));
                if(cache.Find(key) is string hit) return new(hit);
                if(translator==null) return new(null,"ローカルモデルのフォルダー未設定");
                var translated=await translator.TranslateAsync(body,token);
                if(token.IsCancellationRequested) return new(null,"中止");
                if(translated is {Text:{ } text,Error:null}) cache.Store(key,text);
                return translated;
            }
            catch(Exception) { return new(null,"ローカル翻訳エラー"); }
        }
        string cacheKey;
        ProtectedText prepared;
        try
        {
            var body = message.Line.Body;
            prepared = terms.Protect(body);
            cacheKey = TermProtector.CacheKey(body, prepared);
            if (cache.Find(cacheKey) is string hit) return new(hit);
            if (cacheKey.Contains('\n') && cache.FindLegacy(body) is string old &&
                terms.CanReuseCustom(body, prepared, old)) return new(old);
            if (translator == null) return new(null, "キー未設定");
        }
        catch (Exception) { return new(null, "翻訳準備エラー"); }

        if (token.IsCancellationRequested) return new(null, "中止");
        try
        {
            if (!ledger.TryReserve(prepared.Payload.EnumerateRunes().Count(), limit))
                return new(null, "本日の文字数上限");
        }
        catch (Exception) { return new(null, "使用量の保存失敗・送信停止"); }

        try
        {
            var result = await translator.TranslateAsync(prepared.Payload, token);
            if (token.IsCancellationRequested) return new(null, "中止");
            if (result.Text == null) return result;
            var restored = prepared.Restore(result.Text);
            try { cache.Store(cacheKey, restored); if(cache.Failed) return new(restored,"キャッシュ保存失敗"); }
            catch (Exception) { return new(restored, "キャッシュ保存失敗"); }
            return new(restored);
        }
        catch (InvalidDataException) { return new(null, "用語の復元失敗"); }
        catch (Exception) { return new(null, "翻訳エラー"); }
    }
}
