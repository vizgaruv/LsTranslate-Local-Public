using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LsTranslate.Core;

public sealed record VoiceOptions(bool Enabled=false,int? Style=null,double Speed=1.3,double Volume=1,bool ReadSpeaker=false)
{
    public VoiceOptions Bounded() => this with
    {
        Speed=double.IsFinite(Speed) ? Math.Clamp(Speed,0.5,2) : 1.3,
        Volume=double.IsFinite(Volume) ? Math.Clamp(Volume,0,2) : 1
    };
}
public static class SpeechText
{
    public static string? For(Message message,Translation result,Settings settings)
    {
        if(result.Error!=null || result.LocalNotice || message.IsAnnouncer || settings.IsSelf(message.Line)) return null;
        string text;
        if(result.OriginalOnly)
        {
            if(message.NeedsTranslation) return null;
            text=message.Line.Body;
            string outside=Regex.Replace(text,Preprocessor.Template," ");
            if(Regex.IsMatch(outside,"[A-Za-z]")) return null;
        }
        else if(result.Text is {Length:>0} translated) text=translated;
        else return null;
        text=Regex.Replace(text,Preprocessor.Template,match =>
        {
            string content=match.Value[1..^1];
            return content.Any(c=>c is >= '\u3041' and <= '\u30FA' or >= '\u3400' and <= '\u9FFF') ? content : " ";
        }).Trim();
        if(text.IndexOfAny(['{','}'])>=0 ||
           !text.Any(c=>c is >= '\u3041' and <= '\u30FA' or >= '\u3400' and <= '\u9FFF')) return null;
        if (settings.Voice.ReadSpeaker)
        {
            string name = message.Line.Speaker.Trim();
            if (name.Length > 0 && !name.EnumerateRunes().Any(r => Rune.IsControl(r) ||
                Rune.GetUnicodeCategory(r) == System.Globalization.UnicodeCategory.Format))
                text = string.Concat(name.EnumerateRunes().Take(40).Select(r => r.ToString())) + "さん、" + text;
        }
        return Regex.Replace(string.Concat(text.EnumerateRunes().Take(180)
            .Select(r=>Rune.IsControl(r) ? " " : r.ToString()))," +"," ");
    }
}
public sealed record VoiceStyle(int Id,string Speaker,string Name)
{
    public string Display => $"{Speaker} / {Name}";
}
public sealed record SpeechWave(byte[] Bytes,TimeSpan Duration);
public interface ISpeechSynthesizer
{
    Task<SpeechWave> SynthesizeAsync(string text,VoiceOptions options,CancellationToken token);
}
public interface ISpeechPlayer
{
    Task PlayAsync(SpeechWave wave,CancellationToken token);
}
public sealed class VoicevoxEngine(HttpClient http,TimeSpan? timeout=null) : ISpeechSynthesizer
{
    private const string Origin="http://127.0.0.1:50021";
    private IReadOnlyList<VoiceStyle>? cached;

    public static HttpClient CreateHttpClient()=>new(new HttpClientHandler
    {
        AllowAutoRedirect=false,UseProxy=false,UseCookies=false
    }) { Timeout=Timeout.InfiniteTimeSpan };

    public async Task<IReadOnlyList<VoiceStyle>> StylesAsync(CancellationToken token)
    {
        using var deadline=Deadline(token);
        var body=await Fetch(HttpMethod.Get,"/speakers",null,1024*1024,deadline.Token).ConfigureAwait(false);
        using var doc=JsonDocument.Parse(body);
        var styles=new List<VoiceStyle>();
        foreach(var speaker in doc.RootElement.EnumerateArray())
        foreach(var style in speaker.GetProperty("styles").EnumerateArray())
        {
            int id=style.GetProperty("id").GetInt32();
            if(id<0 || style.TryGetProperty("type",out var type) && type.GetString() is not (null or "talk" or "streaming_talk")) continue;
            styles.Add(new(id,Label(speaker.GetProperty("name").GetString()),Label(style.GetProperty("name").GetString())));
        }
        if(styles.Count==0) throw new InvalidDataException();
        var list=styles.DistinctBy(s=>s.Id).ToArray();
        Volatile.Write(ref cached,list);
        return list;
    }

    private static string Label(string? value) =>
        value is {Length:>0 and <=120} && !value.Any(char.IsControl) ? value : "音声";

    public static VoiceStyle? Select(IReadOnlyList<VoiceStyle> styles,int? id) =>
        id is int key ? styles.FirstOrDefault(s=>s.Id==key) :
        styles.FirstOrDefault(s=>s.Speaker.Contains("ちび式じい",StringComparison.Ordinal)) ?? styles.FirstOrDefault();

    public async Task<SpeechWave> SynthesizeAsync(string text,VoiceOptions options,CancellationToken token)
    {
        var styles=Volatile.Read(ref cached);
        if(styles==null || options.Style is int key && Select(styles,key)==null)
            styles=await StylesAsync(token).ConfigureAwait(false);
        var style=Select(styles,options.Style) ?? throw new InvalidDataException();
        return await SynthesizeAsync(text,options,style.Id,token).ConfigureAwait(false);
    }

    public async Task<SpeechWave> SynthesizeAsync(string text,VoiceOptions options,int style,CancellationToken token)
    {
        if(string.IsNullOrWhiteSpace(text) || text.Length>400 || style<0) throw new InvalidDataException();
        using var deadline=Deadline(token);
        var ct=deadline.Token;
        var bytes=await Fetch(HttpMethod.Post,$"/audio_query?speaker={style}&text={Uri.EscapeDataString(text)}",
            null,512*1024,ct).ConfigureAwait(false);
        var query=JsonNode.Parse(bytes)?.AsObject() ?? throw new InvalidDataException();
        options=options.Bounded();
        query["speedScale"]=options.Speed;
        query["volumeScale"]=options.Volume;
        using var content=new StringContent(query.ToJsonString(),Encoding.UTF8,"application/json");
        return ValidateWave(await Fetch(HttpMethod.Post,$"/synthesis?speaker={style}",content,4*1024*1024,ct).ConfigureAwait(false));
    }

    private CancellationTokenSource Deadline(CancellationToken token)
    {
        var source=CancellationTokenSource.CreateLinkedTokenSource(token);
        source.CancelAfter(timeout ?? TimeSpan.FromSeconds(8));
        return source;
    }

    private async Task<byte[]> Fetch(HttpMethod method,string path,HttpContent? content,int limit,CancellationToken token)
    {
        using var request=new HttpRequestMessage(method,Origin+path){Content=content};
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if(response.Content.Headers.ContentLength>limit) throw new InvalidDataException();
        using var sink=new MemoryStream();
        await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        byte[] buffer=new byte[8192];
        int read;
        while((read=await input.ReadAsync(buffer,token).ConfigureAwait(false))>0)
        {
            if(sink.Length+read>limit) throw new InvalidDataException();
            sink.Write(buffer,0,read);
        }
        return sink.ToArray();
    }

    private static SpeechWave ValidateWave(byte[] bytes)
    {
        ReadOnlySpan<byte> data=bytes;
        if(data.Length<44 || !data[..4].SequenceEqual("RIFF"u8) ||
            !data.Slice(8,4).SequenceEqual("WAVE"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(data[4..])!=data.Length-8) throw new InvalidDataException();
        int rate=0,alignment=0,audio=0;
        for(int i=12;i<data.Length;)
        {
            if(data.Length-i<8) throw new InvalidDataException();
            var label=data.Slice(i,4);
            uint size=BinaryPrimitives.ReadUInt32LittleEndian(data[(i+4)..]);
            i+=8;
            if(size>(uint)(data.Length-i)) throw new InvalidDataException();
            var chunk=data.Slice(i,(int)size);
            if(label.SequenceEqual("fmt "u8))
            {
                if(rate!=0 || size<16 || BinaryPrimitives.ReadUInt16LittleEndian(chunk)!=1) throw new InvalidDataException();
                int channels=BinaryPrimitives.ReadUInt16LittleEndian(chunk[2..]);
                int samples=BinaryPrimitives.ReadInt32LittleEndian(chunk[4..]);
                rate=BinaryPrimitives.ReadInt32LittleEndian(chunk[8..]);
                alignment=BinaryPrimitives.ReadUInt16LittleEndian(chunk[12..]);
                int bits=BinaryPrimitives.ReadUInt16LittleEndian(chunk[14..]);
                if(channels is <1 or >2 || samples is <8000 or >48000 || bits!=16 ||
                    alignment!=channels*2 || rate!=samples*alignment) throw new InvalidDataException();
            }
            else if(label.SequenceEqual("data"u8))
            {
                if(audio!=0 || size==0) throw new InvalidDataException();
                audio=(int)size;
            }
            i+=(int)size+(int)(size&1);
            if(i>data.Length) throw new InvalidDataException();
        }
        if(rate==0 || audio==0 || audio%alignment!=0 || (double)audio/rate>45) throw new InvalidDataException();
        return new(bytes,TimeSpan.FromSeconds((double)audio/rate));
    }
}

public sealed class SpeechQueue(ISpeechSynthesizer synth,ISpeechPlayer player,TimeProvider? clock=null) : IDisposable
{
    private sealed record Item(string Text,VoiceOptions Options,DateTimeOffset Added,
        TaskCompletionSource? Preview=null,CancellationToken Token=default);
    public const string Sample="こんにちは。リンクシェルの読み上げを試聴しています。";
    private readonly object gate=new();
    private readonly Queue<Item> waiting=new();
    private VoiceOptions options=new();
    private CancellationTokenSource? active;
    private TaskCompletionSource? preview;
    private DateTimeOffset retryAfter;
    private bool running,disposed;
    private volatile string status="未確認";
    public string Status=>status;
    private DateTimeOffset Now=>(clock??TimeProvider.System).GetUtcNow();

    public bool Enqueue(string text)
    {
        lock(gate)
        {
            if(disposed || !options.Enabled || options.Volume<=0 || preview!=null || Now<retryAfter) return false;
            if(waiting.Count>=5) waiting.Dequeue();
            waiting.Enqueue(new(text,options,Now));
            Start();
            return true;
        }
    }

    public Task Preview(VoiceOptions selected,CancellationToken token)
    {
        lock(gate)
        {
            if(disposed || token.IsCancellationRequested) return Task.CompletedTask;
            CancelPending();
            var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            preview=done;
            waiting.Enqueue(new(Sample,selected.Bounded(),Now,done,token));
            Start();
            return done.Task;
        }
    }

    public void Configure(VoiceOptions selected)
    {
        lock(gate)
        {
            if(disposed) return;
            options=selected.Bounded();
            retryAfter=default;
            CancelPending();
        }
    }

    private void CancelPending()
    {
        // Clear first because a cancellation continuation can resume inline.
        while(waiting.TryDequeue(out var item)) item.Preview?.TrySetResult();
        preview=null;
        active?.Cancel();
    }

    private void Start()
    {
        if(running) return;
        running=true;
        _=Task.Run(Drain);
    }

    private async Task Drain()
    {
        while(true)
        {
            Item item;
            CancellationTokenSource source;
            lock(gate)
            {
                if(!waiting.TryDequeue(out item!)) { running=false; return; }
                source=CancellationTokenSource.CreateLinkedTokenSource(item.Token);
                active=source;
            }
            try
            {
                if(item.Preview==null && Now-item.Added>TimeSpan.FromSeconds(30)) continue;
                source.Token.ThrowIfCancellationRequested();
                var wave=await synth.SynthesizeAsync(item.Text,item.Options,source.Token).ConfigureAwait(false);
                source.Token.ThrowIfCancellationRequested();
                await player.PlayAsync(wave,source.Token).ConfigureAwait(false);
                if(!source.IsCancellationRequested) status="読み上げ可能";
            }
            catch(OperationCanceledException) when(source.IsCancellationRequested) {}
            catch(Exception)
            {
                lock(gate)
                {
                    if(!source.IsCancellationRequested)
                    {
                        status="読み上げ失敗。VOICEVOX と音声設定を確認してください。";
                        retryAfter=Now.AddSeconds(15);
                        while(waiting.TryDequeue(out var skipped)) skipped.Preview?.TrySetResult();
                    }
                }
            }
            finally
            {
                lock(gate)
                {
                    active=null;
                    source.Dispose();
                    if(item.Preview!=null && ReferenceEquals(preview,item.Preview)) preview=null;
                    item.Preview?.TrySetResult();
                }
            }
        }
    }

    public void Dispose()
    {
        lock(gate)
        {
            if(disposed) return;
            disposed=true;
            CancelPending();
        }
    }
}
