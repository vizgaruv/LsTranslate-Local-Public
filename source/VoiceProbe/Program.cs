using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using LsTranslate.Core;

int passed=0;
void Test(bool ok,string name)
{
    if(!ok) throw new Exception("FAIL "+name);
    Console.WriteLine("PASS "+name); passed++;
}
async Task Eventually(Func<bool> predicate)
{
    for(int i=0;!predicate() && i<200;i++) await Task.Delay(10);
    if(!predicate()) throw new Exception("operation timeout");
}

var defaults=new Settings();
var received=new Message(new ChatLine("10:00:00",1,"Echo","Hello {Level Sync}!"),null);
var translated=new Translation("こんにちは {Level Sync}！");
Test(defaults.Voice==new VoiceOptions() && !defaults.Voice.Enabled &&
    defaults.Voice.Speed==1.3 && defaults.Voice.Volume==1,"initial OFF and requested values");
Test(SpeechText.For(received,translated,defaults)=="こんにちは ！" &&
    SpeechText.For(received,new("English only"),defaults)==null,"Japanese translation and non-Japanese templates");
Test(SpeechText.For(received,new(null,OriginalOnly:true),defaults)==null &&
    SpeechText.For(received,new("失敗",Error:"test"),defaults)==null &&
    SpeechText.For(received,new("告知",LocalNotice:true),defaults)==null &&
    SpeechText.For(received with { Line=received.Line with { Speaker="★ Announcer ★" }},translated,defaults)==null &&
    SpeechText.For(received,translated,defaults with { SelfName="echo" })==null,
    "failed, untranslated, announcer and own messages excluded");

var japanese = new Message(new ChatLine("10:00:01",1,"Echo","{バフラウ段丘} よろしく！"),null);
Test(SpeechText.For(japanese,Translation.NoTranslation,defaults)=="バフラウ段丘 よろしく！", "original Japanese and template are spoken");
Test(SpeechText.For(received,new("こんにちは {レベルシンク}！"),defaults)=="こんにちは レベルシンク！", "translated Japanese template spoken without braces");
Test(SpeechText.For(received,Translation.NoTranslation,defaults)==null, "untranslated English never spoken");

var named = defaults with { Voice=defaults.Voice with { ReadSpeaker=true } };
var legacyVoice = JsonSerializer.Deserialize<VoiceOptions>("{}")!;
var savedVoice = JsonSerializer.Deserialize<VoiceOptions>(JsonSerializer.Serialize(named.Voice))!;
Test(!legacyVoice.ReadSpeaker && savedVoice.ReadSpeaker, "speaker option defaults off and round trips");
Test(SpeechText.For(japanese,Translation.NoTranslation,named)=="Echoさん、バフラウ段丘 よろしく！" &&
    SpeechText.For(japanese with { Line=japanese.Line with { Speaker="" } },Translation.NoTranslation,named)=="バフラウ段丘 よろしく！" &&
    SpeechText.For(japanese with { Line=japanese.Line with { Speaker="Bad\nName" } },Translation.NoTranslation,named)=="バフラウ段丘 よろしく！",
    "speaker prefix follows eligible Japanese and ignores empty or control-bearing names");
Test(SpeechText.For(received,Translation.NoTranslation,named)==null &&
    SpeechText.For(received,new("エラー",Error:"test"),named)==null &&
    SpeechText.For(japanese,Translation.NoTranslation,named with { SelfName="Echo" })==null &&
    SpeechText.For(japanese with { Line=japanese.Line with { Speaker="★ Announcer ★" } },Translation.NoTranslation,named)==null &&
    SpeechText.For(received,new(new string('あ',200)),named)?.Length==180,
    "speaker name cannot bypass exclusions or total length limit");

var handler=new MockEngine();
using var http=new HttpClient(handler);
var engine=new VoicevoxEngine(http,TimeSpan.FromMilliseconds(250));
handler.SpeakerJson=System.Text.Json.JsonSerializer.Serialize(Enumerable.Range(0,44).Select(i=>new {
    name=i==14?"ちび式じい":"fixture"+i,
    styles=Enumerable.Range(i*3,i==43?0:i==42?2:3).Select(id=>new { id,name="test",type="streaming_talk" })
}));
var catalog=await engine.StylesAsync(default);
Test(catalog.Count==128 && VoicevoxEngine.Select(catalog,null)?.Id==42,"VOICEVOX 0.26.1 synthetic catalog and preferred style");
handler.SpeakerJson="""[{"name":"fixture","styles":[{"id":1,"name":"old"},{"id":2,"name":"talk","type":"talk"},{"id":3,"name":"song","type":"sing"}]}]""";
var compatible=await engine.StylesAsync(default);
Test(compatible.Count==2 && compatible.All(x=>x.Id!=3),"legacy talk allowed and song excluded");
handler.SpeakerJson=null;
var styles=await engine.StylesAsync(default);
Test(VoicevoxEngine.Select(styles,null)?.Id==941 && VoicevoxEngine.Select(styles,9)?.Id==9 &&
    VoicevoxEngine.Select(styles,999)==null,"dynamic preferred style and explicit selection");
var wave=await engine.SynthesizeAsync("こんにちは",new(true,941,1.3,1),941,default);
Test(wave.Duration.TotalMilliseconds==100 && handler.QueryText=="こんにちは" && handler.SynthesisChecked,
    "speaker query, speed/volume and PCM WAV validation");
handler.BadWave=true;
try { await engine.SynthesizeAsync("こんにちは",new(),941,default); throw new Exception("invalid wave accepted"); }
catch(InvalidDataException) { Test(true,"invalid WAV rejected"); }
handler.BadWave=false;
handler.Redirect=true;
try { await engine.StylesAsync(default); throw new Exception("redirect accepted"); }
catch(HttpRequestException) { Test(true,"redirect rejected without second request"); }
handler.Redirect=false;
handler.Wait=true;
try { await engine.StylesAsync(default); throw new Exception("timeout accepted"); }
catch(OperationCanceledException) { Test(true,"engine timeout"); }
handler.Wait=false;

var synth=new FakeSynth();
var player=new FakePlayer();
var clock=new TestClock();
using var queue=new SpeechQueue(synth,player,clock);
Test(!queue.Enqueue("オフ"),"OFF schedules no work");
queue.Configure(new(true,941));
player.Hold=true;
queue.Enqueue("一");
await Eventually(()=>player.Calls.Count==1);
foreach(string text in new[]{"二","三","四","五","六","七","七"}) queue.Enqueue(text);
player.Release.TrySetResult();
player.Hold=false;
await Eventually(()=>player.Calls.Count==6 && player.Active==0);
Test(synth.Calls.ToArray().SequenceEqual(new[]{"一","四","五","六","七","七"}) && player.MaxActive==1,
    "FIFO drops oldest, repeats preserved, one player");
player.Block();
queue.Enqueue("再生");
await Eventually(()=>player.Active==1);
queue.Enqueue("待機");
clock.Now+=TimeSpan.FromSeconds(31);
player.Hold=false;
player.Release.TrySetResult();
await Eventually(()=>player.Active==0);
queue.Enqueue("次");
await Eventually(()=>synth.Calls.Contains("次") && player.Active==0);
Test(!synth.Calls.Contains("待機"),"stale item discarded");
player.Block();
queue.Enqueue("取消対象");
await Eventually(()=>player.Active==1);
queue.Enqueue("取下げ");
queue.Configure(new(false,941));
await Eventually(()=>player.Active==0);
Test(!synth.Calls.Contains("取下げ") && !queue.Enqueue("停止後"),"OFF cancels playback and clears queue");
queue.Configure(new(true,941));
player.Hold=false;
synth.Fail=true;
queue.Enqueue("失敗");
await Eventually(()=>queue.Status.Contains("失敗"));
Test(!queue.Enqueue("冷却"),"engine failure throttles auto requests");
clock.Now+=TimeSpan.FromSeconds(16);
synth.Fail=false;
queue.Enqueue("復旧");
await Eventually(()=>synth.Calls.Contains("復旧") && player.Active==0);
player.Block();
queue.Enqueue("設定変更前");
await Eventually(()=>player.Active==1);
int cancelled=player.Cancelled;
queue.Configure(new(true,9,1.4,1));
await Eventually(()=>player.Cancelled>cancelled && player.Active==0);
Test(player.Active==0,"settings change cancels active playback");
player.Block();
using var previewCancellation=new CancellationTokenSource();
var preview=queue.Preview(new(false,941),previewCancellation.Token);
await Eventually(()=>player.Active==1);
Test(!queue.Enqueue("試聴中") && synth.Calls.Last()==SpeechQueue.Sample,"preview uses fixed sample and excludes concurrent auto playback");
previewCancellation.Cancel();
await preview;
await Eventually(()=>player.Active==0);
player.Block();
queue.Enqueue("終了時");
await Eventually(()=>player.Active==1);
queue.Dispose();
await Eventually(()=>player.Active==0);
Test(!queue.Enqueue("終了後") && player.MaxActive==1,"shutdown cancels and stops queue");
Console.WriteLine($"{passed} VOICEVOX checks passed");

sealed class TestClock : TimeProvider
{
    public DateTimeOffset Now=DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow()=>Now;
}
sealed class FakeSynth : ISpeechSynthesizer
{
    public volatile bool Fail;
    public System.Collections.Concurrent.ConcurrentQueue<string> Calls {get;}=new();
    public Task<SpeechWave> SynthesizeAsync(string text,VoiceOptions options,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Calls.Enqueue(text);
        if(Fail) throw new HttpRequestException();
        return Task.FromResult(new SpeechWave([],TimeSpan.Zero));
    }
}
sealed class FakePlayer : ISpeechPlayer
{
    public int Active,MaxActive,Cancelled;
    public volatile bool Hold;
    public TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public System.Collections.Concurrent.ConcurrentQueue<int> Calls {get;}=new();
    public void Block() { Release=new(TaskCreationOptions.RunContinuationsAsynchronously); Hold=true; }
    public async Task PlayAsync(SpeechWave wave,CancellationToken token)
    {
        MaxActive=Math.Max(MaxActive,Interlocked.Increment(ref Active));
        Calls.Enqueue(1);
        try { if(Hold) await Release.Task.WaitAsync(token); }
        catch(OperationCanceledException) { Interlocked.Increment(ref Cancelled); throw; }
        finally { Interlocked.Decrement(ref Active); }
    }
}
sealed class MockEngine : HttpMessageHandler
{
    public bool Wait,Redirect,BadWave,SynthesisChecked;
    public string? SpeakerJson;
    public string? QueryText;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        if(request.RequestUri!.Authority!="127.0.0.1:50021") throw new Exception("non-loopback");
        if(Wait) await Task.Delay(Timeout.Infinite,token);
        if(Redirect) return new(HttpStatusCode.Redirect)
            {Headers={Location=new Uri("http://example.invalid/")}};
        if(request.RequestUri.AbsolutePath=="/speakers")
            return Json(SpeakerJson ?? """[{"name":"他","styles":[{"id":9,"name":"通常"}]},{"name":"ちび式じい","styles":[{"id":941,"name":"ノーマル"}]}]""");
        if(request.RequestUri.AbsolutePath=="/audio_query" && request.Method==HttpMethod.Post)
        {
            QueryText=Uri.UnescapeDataString(request.RequestUri.Query.Split("text=")[1]);
            return Json("""{"speedScale":1.0,"volumeScale":1.0,"accent_phrases":[]}""");
        }
        if(request.RequestUri.AbsolutePath=="/synthesis" && request.Method==HttpMethod.Post)
        {
            using var doc=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            SynthesisChecked=request.RequestUri.Query=="?speaker=941" &&
                doc.RootElement.GetProperty("speedScale").GetDouble()==1.3 &&
                doc.RootElement.GetProperty("volumeScale").GetDouble()==1;
            var wav=new byte[4844];
            "RIFF"u8.CopyTo(wav); "WAVEfmt "u8.CopyTo(wav.AsSpan(8)); "data"u8.CopyTo(wav.AsSpan(36));
            void I32(int offset,int value)=>BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(offset),value);
            void I16(int offset,short value)=>BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(offset),value);
            I32(4,4836); I32(16,16); I16(20,1); I16(22,1); I32(24,24000); I32(28,48000);
            I16(32,2); I16(34,16); I32(40,4800);
            if(BadWave) wav[0]=0;
            return new(HttpStatusCode.OK){Content=new ByteArrayContent(wav)};
        }
        throw new Exception("unexpected route");
    }
    private static HttpResponseMessage Json(string text)=>new(HttpStatusCode.OK)
        {Content=new StringContent(text,Encoding.UTF8,"application/json")};
}
