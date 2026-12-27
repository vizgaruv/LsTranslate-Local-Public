using LsTranslate.Core;
using System.Net;
using System.Text.Json;

string? replay = args.FirstOrDefault() ?? Environment.GetEnvironmentVariable("LS_REPLAY_LOG");
string temp = Directory.CreateTempSubdirectory("ls-tests").FullName;
int passed = 0, failed = 0;

static void Check(bool value, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(value))] string? test = null)
{
    if (!value) throw new Exception(test);
}

async Task Run(string name, Func<Task> test)
{
    try { await test(); Console.WriteLine($"PASS {name}"); passed++; }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL {name} {ex}"); failed++; }
}

void Unit(string name, Action test) => Run(name, () => { test(); return Task.CompletedTask; }).GetAwaiter().GetResult();
string FileFor(string name) => Path.Combine(temp, name);
const string prefix = "[12:34:56] [2]<Alpha> ";
var settings = new Settings { Names = "Demohero, Dem" };
var terms = TermProtector.Load();

Unit("Only timestamped LS1 and LS2 with speakers", () =>
{
    Check(LineClassifier.Parse(prefix + "hello") == new ChatLine("12:34:56", 2, "Alpha", "hello"));
    Check(LineClassifier.Parse("[00:00:00] [1]<Beta>hi")?.Channel == 1);
    foreach (var raw in new[] { "[3]<A> hi", ">> Bob: hi", "[2]< System: info >", "Alice: [1]<B> hi", "(Bob) hi", "hits for 10", "[2]<A> " })
        Check(LineClassifier.Parse("[00:00:00] " + raw) == null);
    Check(Preprocessor.Prepare(prefix + "hello", settings with { Ls2 = false }) == null);
});

Unit("English majority and nonverbal messages", () =>
{
    Check(LanguageDetector.IsEnglish("hello 世界"));
    foreach (var body in new[] { "はい ok", "お疲れ様でした lol", "ｶﾀｶﾅ", "123?!", "漢字" })
        Check(!LanguageDetector.IsEnglish(body));
});

Unit("Aliases, templates and overlapping terms", () =>
{
    var m = Preprocessor.Prepare(prefix + "dEM, bring {remedy} {魔法} to SAN D'ORIA", settings)!;
    Check(m.Mention == "Dem" && Preprocessor.Prepare(prefix + "Demohero!", settings)?.Mention == "Demohero");
    Check(Preprocessor.Prepare(prefix + "{Hello}", settings) is { NeedsTranslation: false });
    Check(Preprocessor.Prepare(prefix + "hello", settings)?.Mention == null);
    var p = terms.Protect(m.Line.Body);
    Check(!p.Payload.Contains("remedy") && !p.Payload.Contains("魔法") && !p.Payload.Contains("Alpha"));
    Check(p.Restore(p.Payload) == "dEM, bring {remedy} {魔法} to サンドリア");
    var q = terms.Protect("ZXQ1QXZ white mage remedies remedy home point limit break quest warrior warriors tank run cure rep");
    Check(q.Restore(q.Payload) == "ZXQ1QXZ 白魔道士 レメディ レメディ ホームポイント 限界突破クエスト 戦士 warriors tank run cure rep");
    try { q.Restore("missing"); throw new Exception("accepted missing tokens"); } catch (InvalidDataException) { }
});

Unit("Editable dictionary", () =>
{
    var file = FileFor("terms.json");
    TermProtector.Load(file);
    File.WriteAllText(file, """{"tank":"盾役"}""");
    var p = TermProtector.Load(file).Protect("tank");
    Check(p.Restore(p.Payload) == "盾役");
});

Unit("Daily limit survives restart and rolls over", () =>
{
    string file = FileFor("daily.json");
    var today = new DateOnly(2026, 12, 21);
    var ledger = new UsageLedger(file, () => today);
    Check(ledger.TryReserve(8, 10) && !ledger.TryReserve(3, 10) && ledger.TryReserve(2, 10));
    Check(new UsageLedger(file, () => today).Used == 10 && !ledger.TryReserve(1, 10));
    today = today.AddDays(1);
    Check(ledger.Used == 0 && ledger.TryReserve(1, 10));
});

await Run("Mock translation, normalized cache and dispatch cap", async () =>
{
    var mock = new MockTranslator();
    string file = FileFor("cache.json");
    var ledger = new UsageLedger(FileFor("usage.json"));
    var pipeline = new TranslationPipeline(mock, terms, new(file), ledger);
    var m = Preprocessor.Prepare(prefix + "bring remedy {hi}", settings)!;
    var result = await pipeline.TranslateAsync(m, 100);
    Check(result.Text == "訳 bring レメディ {hi}");
    Check(mock.Calls.Single() == terms.Protect(m.Line.Body).Payload && mock.Calls.Single().Length == ledger.Used);
    Check(new SentenceCache(file).Find("  bring remedy {hi} ") == result.Text);
    Check(await pipeline.TranslateAsync(m, 0) == result);
    Check((await pipeline.TranslateAsync(Preprocessor.Prepare(prefix + "other", settings)!, ledger.Used)).Text == null);
    Check(mock.Calls.Count == 1);
});

await Run("Preparation failures do not reserve usage or dispatch", async () =>
{
    var mock = new MockTranslator();
    var ledger = new UsageLedger(FileFor("prepare-usage.json"));
    // Invariant regex matches the Kelvin sign as k, but ordinal dictionary lookup fails.
    var protector = new TermProtector(new() { ["k"] = "ケー" });
    var pipeline = new TranslationPipeline(mock, protector, new(FileFor("prepare-cache.json")), ledger);
    foreach (var body in new[] { "hello \uD800", "hello \u212A" })
    {
        var message = Preprocessor.Prepare(prefix + body, settings)!;
        Check(await pipeline.TranslateAsync(message, 100) == new Translation(null, "翻訳準備エラー"));
    }
    Check(ledger.Used == 0 && mock.Calls.Count == 0);
});

await Run("Translator exception returns a controlled error after reservation", async () =>
{
    var ledger = new UsageLedger(FileFor("failure-usage.json"));
    var translator = new StubTranslator(Task.FromException<Translation>(new HttpRequestException()));
    var pipeline = new TranslationPipeline(translator, terms, new(FileFor("failure-cache.json")), ledger);
    var message = Preprocessor.Prepare(prefix + "hello", settings)!;
    Check(await pipeline.TranslateAsync(message, 100) == new Translation(null, "翻訳エラー"));
    Check(ledger.Used > 0);
});

await Run("Failed reservation blocks dispatch and failed cache write preserves translation", async () =>
{
    var mock = new MockTranslator();
    var message = Preprocessor.Prepare(prefix + "hello", settings)!;
    var ledger = new UsageLedger(FileFor("reserve.json"));
    var cache = new SentenceCache(FileFor("store.json"));
    var pipeline = new TranslationPipeline(mock, terms, cache, ledger);
    // A directory at the final path blocks atomic replacement even when running as root.
    Directory.CreateDirectory(FileFor("reserve.json"));
    Check(await pipeline.TranslateAsync(message, 100) == new Translation(null, "使用量の保存失敗・送信停止"));
    Check(mock.Calls.Count == 0 && ledger.Used == 0);
    Directory.Delete(FileFor("reserve.json"));
    Directory.CreateDirectory(FileFor("store.json"));
    Check(await pipeline.TranslateAsync(message, 100) == new Translation("訳 hello", "キャッシュ保存失敗"));
    Check(mock.Calls.Count == 1 && ledger.Used > 0);
});

await Run("Missing protected terms return an error without caching", async () =>
{
    var cache = new SentenceCache(FileFor("restore-cache.json"));
    var pipeline = new TranslationPipeline(new StubTranslator(Task.FromResult(new Translation("訳"))),
        terms, cache, new(FileFor("restore-usage.json")));
    var message = Preprocessor.Prepare(prefix + "bring {remedy}", settings)!;
    Check(await pipeline.TranslateAsync(message, 100) == new Translation(null, "用語の復元失敗"));
    Check(cache.Find(message.Line.Body) == null);
});

Unit("Read-only CP932 tail, startup cutoff, character switch and rollover", () =>
{
    var a = FileFor("a.log");
    var b = FileFor("b.log");
    File.WriteAllText(a, "past\npartial");
    File.WriteAllText(b, "past\n");
    var watcher = new LogWatcher(temp);
    Check(watcher.Poll().Count == 0);
    var bytes = LogWatcher.ShiftJis.GetBytes("end\nあ\r\n");
    using (var f = File.Open(a, FileMode.Append)) f.Write(bytes, 0, 5);
    File.SetLastWriteTimeUtc(b, DateTime.UtcNow.AddHours(-1));
    Check(watcher.Poll().Count == 0);
    using (var f = File.Open(a, FileMode.Append)) f.Write(bytes, 5, bytes.Length - 5);
    Check(watcher.Poll().SequenceEqual(["あ"]));
    File.AppendAllText(b, "next\n");
    File.SetLastWriteTimeUtc(b, DateTime.UtcNow.AddHours(1));
    Check(watcher.Poll().SequenceEqual(["next"]));
    File.WriteAllText(FileFor("c.log"), "new\n");
    File.SetLastWriteTimeUtc(FileFor("c.log"), DateTime.UtcNow.AddHours(2));
    Check(watcher.Poll().SequenceEqual(["new"]) && watcher.Poll().Count == 0);
});

await Run("Azure request shape and failures through in-memory handler", async () =>
{
    using var http = new HttpClient(new StubHandler());
    var client = new AzureTranslatorClient(http, Guid.NewGuid().ToString(), "japaneast");
    Check((await client.TranslateAsync("hello", default)).Text == "こんにちは");
    Check((await client.TranslateAsync("again", default)).Error?.Contains("429") == true);
    Check((await client.TranslateAsync("timeout", default)).Error == "タイムアウト");
});

// Synthetic only. No real log or Azure client.
string Round(string raw, TermProtector? custom = null)
{
    var p = (custom ?? terms).Protect(raw);
    return p.Restore(p.Payload);
}

foreach (var (raw, expected) in new (string,string)[] {
    ("nerf incirsion", "弱体化 インカージョン"),
    ("Venture 53 sync 4/6", "ベンチャー 53 レベルシンク 4/6"),
    ("BLU64/DNC32", "青魔道士64/踊り子32"),
    ("hornetneedle", "ホーネットニードル"),
    ("InCuRsIoNs VENTURES hornet needle", "インカージョン ベンチャー ホーネットニードル"),
    ("level sync {incirsion} blu1 WAR99", "レベルシンク {incirsion} 青魔道士1 戦士99"),
    ("WHM BLM RDM", "白魔道士 黒魔道士 赤魔道士")
})
    await Run("v4 protected " + raw, async () =>
    {
        var mock = new MockTranslator();
        var p = new TranslationPipeline(mock, terms, new(FileFor("qa.json")), new(FileFor("qa-count.json")));
        var result = await p.TranslateAsync(Preprocessor.Prepare(prefix+raw, settings)!, 20000);
        Check(result.Text == "訳 " + expected && mock.Calls.Single() != raw);
        Check(!mock.Calls.Single().Contains("Alpha"));
    });

Unit("v4 no substring or ambiguous standalone jobs", () =>
{
    const string raw = "WAR war RUN SAM HP ACE trust RNG cor PUP syncopate async adventure xBLU64 BLU00 BLU100 DNC09 DNC32x _WAR99 1THF9 WHM20_";
    Check(Round(raw) == raw);
    Check(terms.Protect("level sync").Values.Count == 1);
});
Unit("v4 missing, duplicated, unknown placeholders rejected", () =>
{
    var p = terms.Protect("incirsion {BLU64}");
    foreach (var broken in new[] { "", p.Payload+p.Payload, p.Payload+"ZXQ99QXZ" })
    {
        try { p.Restore(broken); throw new Exception("token accepted"); } catch (InvalidDataException) {}
    }
});
Unit("v4 merge existing dictionary without modifying it", () =>
{
    var path = FileFor("custom.json");
    const string custom = """{"SyNc":"同期","blu":"青","extra":"追加"}""";
    File.WriteAllText(path, custom);
    for (int i=0;i<2;i++)
        Check(Round("SYNC BLU64 extra incirsion",TermProtector.Load(path)) == "同期 青64 追加 インカージョン");
    Check(File.ReadAllText(path) == custom);
});
Unit("v4 malformed or duplicated dictionary stops safely", () =>
{
    var path = FileFor("broken.json");
    foreach (var text in new[]{"{","null","[]","{\"A\":\"1\",\"A\":\"2\"}","{\"a\":\"1\",\"A\":\"2\"}","{\"x\":null}"})
    {
        File.WriteAllText(path,text);
        try { TermProtector.Load(path); throw new Exception("bad dictionary accepted"); } catch (JsonException) {}
        Check(File.ReadAllText(path) == text);
    }
});
await Run("v4 selective legacy cache, offline, restart and custom change", async () =>
{
    var path = FileFor("legacy.json");
    var old = new SentenceCache(path);
    old.Store("incirsion","旧訳");
    old.Store("bring remedy","維持");
    old.Store("hello","挨拶");
    var mock = new MockTranslator();
    var meter = new UsageLedger(FileFor("qa-usage.json"));
    Message Msg(string raw) => Preprocessor.Prepare(prefix+raw,settings)!;
    TranslationPipeline Open(ITranslator? t, TermProtector dictionary) => new(t,dictionary,new(path),meter);
    var offline=Open(null,terms);
    Check((await offline.TranslateAsync(Msg("incirsion"),20000)).Text==null);
    Check((await offline.TranslateAsync(Msg("bring remedy"),0)).Text=="維持");
    Check((await offline.TranslateAsync(Msg("hello"),0)).Text=="挨拶" && meter.Used==0);
    Check((await Open(mock,terms).TranslateAsync(Msg("incirsion"),20000)).Text=="訳 インカージョン");
    Check((await Open(null,terms).TranslateAsync(Msg("incirsion"),0)).Text=="訳 インカージョン");
    var custom = new TermProtector(new(){["incirsion"]="特別"});
    Check((await Open(mock,custom).TranslateAsync(Msg("incirsion"),20000)).Text=="訳 特別");
    Check(new SentenceCache(path).Find("incirsion")=="旧訳" && mock.Calls.Count==2);
});
await Run("v4 daily cap and pre-cancel prevent dispatch",async () =>
{
    Check(settings.DailyLimit==20000);
    var meter = new UsageLedger(FileFor("cap.json"));
    var mock = new MockTranslator();
    var p = new TranslationPipeline(mock,terms,new(FileFor("cap-cache.json")),meter);
    var msg = Preprocessor.Prepare(prefix+"BLU64/DNC32",settings)!;
    Check((await p.TranslateAsync(msg,20000,new CancellationToken(true))).Text==null && meter.Used==0);
    Check(meter.TryReserve(20000,20000));
    Check((await p.TranslateAsync(msg,20000)).Text==null && mock.Calls.Count==0 && meter.Used==20000);
});


Unit("v4 paired level punctuation stays inside protected span", () =>
{
    var p = terms.Protect("BLU64/DNC32");
    Check(p.Values.Count == 1 && p.Restore(p.Payload) == "青魔道士64/踊り子32");
    Check(Round("WAR1/RUN99 SAM2/GEO33 RNG75") == "戦士1/魔導剣士99 侍2/風水士33 狩人75");
    Check(Round("BLU64/DNC32",new TermProtector(new(){["DNC32"]="サブ32"})) == "青魔道士64/サブ32");
});

await Run("v4 production overlay never writes old cache or dictionary", async () =>
{
    var v3 = FileFor("v3.json");
    var v4 = FileFor("v4.json");
    var dict = FileFor("local.json");
    File.WriteAllText(dict, """{"tank":"盾役","remedy":"レメディ"}""");
    var old = new SentenceCache(v3);
    old.Store("nerf incirsion","誤訳");
    old.Store("hello","挨拶");
    old.Store("bring remedy","レメディを持ってきて");
    old.Store("need tank","盾役が必要");
    var baseline = File.ReadAllBytes(v3);
    var custom = File.ReadAllBytes(dict);
    var meter = new UsageLedger(FileFor("overlay-usage.json"));
    var mock = new MockTranslator();
    TranslationPipeline Open(ITranslator? t) => new(t, TermProtector.Load(dict), new(v4,v3), meter);
    Message Msg(string raw) => Preprocessor.Prepare(prefix+raw,settings)!;
    var offline = Open(null);
    Check((await offline.TranslateAsync(Msg("hello"),0)).Text=="挨拶");
    Check((await offline.TranslateAsync(Msg("bring remedy"),0)).Text=="レメディを持ってきて");
    Check((await offline.TranslateAsync(Msg("need tank"),0)).Text=="盾役が必要");
    Check((await offline.TranslateAsync(Msg("nerf incirsion"),0)).Text==null && meter.Used==0);
    var result = await Open(mock).TranslateAsync(Msg("nerf incirsion"),20000);
    Check(result.Text=="訳 弱体化 インカージョン");
    Check((await Open(null).TranslateAsync(Msg("nerf incirsion"),0)) == result && mock.Calls.Count==1);
    Check(File.ReadAllBytes(v3).SequenceEqual(baseline) && File.ReadAllBytes(dict).SequenceEqual(custom));
    File.WriteAllText(v4,"{");
    try { Open(mock); throw new Exception("bad cache accepted"); } catch (JsonException) {}
    Check(File.ReadAllBytes(v3).SequenceEqual(baseline) && mock.Calls.Count==1);
});

await Run("v4 demo checks four visible translations from synthetic tail", async () =>
{
    using var demo = new DemoSession();
    var w = new LogWatcher(demo.Root);
    Check(w.Poll().Count==0);
    var t = TermProtector.Load(Path.Combine(demo.Root,"terms.json"));
    var p = new TranslationPipeline(demo,t,new(Path.Combine(demo.Root,"cache.v4.json"),Path.Combine(demo.Root,"cache.json")),
        new(Path.Combine(demo.Root,"usage.json")));
    var answers = new List<string?>();
    while (demo.AppendNext())
        foreach (var raw in w.Poll())
            if (Preprocessor.Prepare(raw,demo.Options) is Message msg)
                answers.Add((await p.TranslateAsync(msg,demo.Options.DailyLimit)).Text);
    Check(answers.Count==14 && answers.Skip(2).Take(4).SequenceEqual(new [] {
        "弱体化 インカージョン", "ベンチャー 53 レベルシンク 4/6", "青魔道士64/踊り子32", "ホーネットニードル" }));
    Check(!File.Exists(Path.Combine(demo.Root,"cache.json")));
});


Unit("export: active map includes defaults, override and no on-disk changes", () =>
{
    using var demo = new DemoSession();
    var path = Path.Combine(demo.Root,"terms.json");
    const string custom = """{"SyNc":"同期","abc":"任意"}""";
    File.WriteAllText(path,custom);
    var active = TermProtector.Load(path);
    Check(!Directory.Exists(Path.Combine(demo.Root,"exports")));
    var first = LocalExport.Dictionary(demo.Root, active);
    var map = JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(first))!;
    Check(map["SyNc"]=="同期" && map["incirsion"]=="インカージョン" && map["abc"]=="任意");
    Check(File.ReadAllText(path)==custom && map.Count==26);
    Check(Round("level sync",TermProtector.Load(first))=="レベルシンク");
    var all=LocalExport.Dictionary(demo.Root,TermProtector.Load());
    Check(JsonDocument.Parse(File.ReadAllBytes(all)).RootElement.EnumerateObject().Count()==53);
    Check(!map.ContainsKey("BLU64") && !map.ContainsKey("WAR"));
});
Unit("export: absent dictionary and empty session produce nothing", () =>
{
    using var demo = new DemoSession();
    try { LocalExport.Dictionary(demo.Root,null); throw new Exception(); } catch(InvalidOperationException) {}
    Check(new DisplayHistory(new DailyArchive(()=>demo.Root)).Count==0);
    Check(!Directory.Exists(Path.Combine(demo.Root,"exports")));
});
Unit("export: repeated rows, pending, translated, cancelled, error and UTF8", () =>
{
    using var demo = new DemoSession();
    var archive = new DailyArchive(()=>demo.Root);
    var history = new DisplayHistory(archive);
    var msg = new ChatLine("01:02:03",2,"SecretSpeaker","hello \"again\" 日本語");
    var a=history.Add(msg);
    var b=history.Add(msg);
    var c=history.Add(msg);
    var d=history.Add(msg);
    var e=history.Add(msg);
    var f=history.Add(msg);
    b.Complete(new(null,"設定変更・中止"));
    a.Complete(new("こんにちは\n次の行"));
    d.Complete(new(null,"Azure HTTP 429"));
    e.Complete(new(null,"SecretKey "+demo.Root));
    f.Complete(new("完了","キャッシュ保存失敗"));
    string path=Daily(demo.Root);
    Check(archive.Saved==6 && archive.Finished==5 && archive.Pending==1);
    var utf8=new System.Text.UTF8Encoding(false,true);
    var json=utf8.GetString(File.ReadAllBytes(path));
    Check(json.Contains("こんにちは") && !json.Contains("Secret") && !json.Contains(demo.Root));
    var events=Events(path);
    Check(events.Length==11 && events.Take(6).All(r=>Field(r,"イベント")=="受付"));
    Check(events.All(r=>r.EnumerateObject().All(p=>new[]{"ID","イベント","受信日時","時刻","LS","原文","訳文","状態"}.Contains(p.Name))));
    Check(Field(events[6],"状態")=="設定変更・中止" && Field(events[8],"状態")=="Azure HTTP 429");
    Check(Field(events[9],"状態")=="翻訳エラー" && Field(events[10],"状態")=="キャッシュ保存失敗");
    var rows=JsonSerializer.SerializeToElement(history.Snapshot());
    Check(rows.GetArrayLength()==6);
    Check(rows[0].GetProperty("原文").GetString()==msg.Body && rows[0].GetProperty("訳文").GetString()=="こんにちは\n次の行");
    Check(rows[1].GetProperty("状態").GetString()=="設定変更・中止" && rows[2].GetProperty("状態").GetString()=="翻訳待ち");
    Check(rows[3].GetProperty("状態").GetString()=="Azure HTTP 429" && rows[4].GetProperty("状態").GetString()=="翻訳エラー");
    Check(rows[5].GetProperty("訳文").GetString()=="完了" && rows[5].GetProperty("状態").GetString()=="キャッシュ保存失敗");
    Check(rows.EnumerateArray().All(row=>row.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(new[]{"時刻","LS","原文","訳文","状態"}.Order())));
    c.Complete(new("後で完了"));
    Check(File.ReadAllText(path).StartsWith(json) && Field(Events(path)[11],"訳文")=="後で完了");
});
Unit("export: bounded history and distinct sessions", () =>
{
    var h=new DisplayHistory();
    for(int i=0;i<=DisplayHistory.MaxRows;i++) h.Add(new("12:00:00",1,"Speaker",i.ToString()));
    Check(h.Count==DisplayHistory.MaxRows && h.Dropped==1 && h.Snapshot()[0].Original=="1");
    Check(new DisplayHistory().Count==0);
});
Unit("export: collision never replaces a completed file and failed folder recovers", () =>
{
    using var demo = new DemoSession();
    string folder=Path.Combine(demo.Root,"exports");
    File.WriteAllText(folder,"obstacle");
    try { LocalExport.Dictionary(demo.Root,terms); throw new Exception(); } catch(IOException) {}
    Check(File.ReadAllText(folder)=="obstacle");
    File.Delete(folder);
    Directory.CreateDirectory(folder);
    var old=Path.Combine(folder,"effective-terms-20261224.json");
    var oldLog=Path.Combine(folder,"translations-20261224.json");
    File.WriteAllText(old,"old"); File.WriteAllText(oldLog,"old log");
    var first=LocalExport.Dictionary(demo.Root,terms);
    var second=LocalExport.Dictionary(demo.Root,new TermProtector(new(){["a"]="別"}));
    Check(first==second && File.ReadAllText(first).Contains("別") && Directory.GetFiles(folder).Length==3);
    Check(File.ReadAllText(old)=="old" && File.ReadAllText(oldLog)=="old log");
});
Unit("export: direct Explorer argument list and full executable path", () =>
{
    string windows = Path.Combine(temp,"Windows");
    string file = Path.Combine(temp,"test & echo, 日本語","selected.json");
    var start = LocalExport.Explorer(windows,file);
    Check(start.FileName==Path.Combine(windows,"explorer.exe") && !start.UseShellExecute);
    Check(start.ArgumentList.SequenceEqual(new[]{"/select,",file}) && start.Arguments.Length==0);
    try { LocalExport.Explorer("",file); throw new Exception(); } catch(ArgumentException) {}
});
await Run("export: isolated demo tail through translation and journal", async () =>
{
    using var demo = new DemoSession();
    var history = new DisplayHistory(new DailyArchive(()=>demo.Root));
    var w = new LogWatcher(demo.Root);
    Check(w.Poll().Count==0);
    var p = new TranslationPipeline(demo,TermProtector.Load(),new(Path.Combine(demo.Root,"cache.v4.json")),new(Path.Combine(demo.Root,"usage.json")));
    while(demo.AppendNext())
        foreach(var line in w.Poll())
            if(Preprocessor.Prepare(line,demo.Options) is Message m)
                history.Add(m.Line).Complete(await p.TranslateAsync(m,20000));
    Check(Events(Daily(demo.Root)).Length==28 && history.Count==14);
    var json=File.ReadAllText(Daily(demo.Root));
    Check(json.Contains("青魔道士64/踊り子32") && !json.Contains("Echo") && !json.Contains("Luna") && json.Contains("Nova,"));
});


// Reproducers intentionally use synthetic LS rows only.
foreach (var (label,raw) in new (string,string)[]{
    ("Japanese",prefix+"集合しました"),
    ("English template",prefix+"{Hello everyone} 5/6"),
    ("recruitment plus suffix",prefix+"{バフラウ段丘} Venture 53 sync 5/6 {戦闘中なんです。}"),
    ("recruitment with many templates",prefix+"{バフラウ段丘} {レベルシンク} 54 {いりませんか？} 5/6 need a DD {戦闘中なんです。}"),
    ("dotted speaker","[11:00:01] [2]<demo.name> hello"),
    ("LS announcement","[11:00:01] [1]< Announcer > ready"),
    ("symbols",prefix+"(^_^)/ 123!")
}) Unit("viewer accepts "+label,()=>Check(Preprocessor.Prepare(raw,settings)!=null));




Unit("viewer strict channel and speaker syntax", () =>
{
    Check(LineClassifier.Parse("[11:00:00] [2]< Announcer > hi")?.Speaker=="Announcer");
    Check(LineClassifier.Parse("[11:00:00] [1]<Team One> hi")?.Speaker=="Team One");
    foreach(string row in new[]{"[3]<Announcer> hello","[1]<  > text","[2]<bad..name> hello",
        "[1]<../bad> hi","[2]<Bad: system> hello","[1]<> hello","[2]<Demo> \t","[2]<Demo> a\nb",
        "[2]<Demo> hi\uFFFD","[2]<Demo> hi\0","PartyFinder [2]<Demo> test","[1]<a>","[2]<bad>  "})
        Check(LineClassifier.Parse("[11:00:00] "+row)==null);
    Check(LineClassifier.Parse("[24:00:00] [1]<A> hi")==null);
    Check(LineClassifier.Parse("[11:00:00] [1]<"+new string('A',33)+"> hi")==null);
    Check(Preprocessor.Prepare(prefix+"こんにちは",settings with {Ls2=false})==null);
    Check(Preprocessor.Prepare("[11:00:00] [1]<Demo> {Hello}",settings with {Ls1=false})==null);
});
await Run("viewer original only never reads through to translation or writes cache or ledger",async () =>
{
    var mock = new MockTranslator();
    var ledger = new UsageLedger(FileFor("skip-meter.json"));
    var cache = new SentenceCache(FileFor("skip-cache.json"));
    var pipe = new TranslationPipeline(mock,terms,cache,ledger);
    var history = new DisplayHistory();
    foreach(var raw in new[]{"こんばんは","{Hello}","{Level Sync} 5/6","(・ω・)ノ","(^o^)/","orz","XD",":D","ｗｗｗ","www","123!?","{broken hello","{nested {hi}}","OK?"})
    {
        if(raw=="OK?") { Check(Preprocessor.Prepare(prefix+raw,settings)!.NeedsTranslation); continue; }
        var m=Preprocessor.Prepare(prefix+raw,settings)!;
        Check(m.Line.Body==raw && !m.NeedsTranslation);
        var result=await pipe.TranslateAsync(m,0);
        Check(result.OriginalOnly && result.Error==null && result.ShowOriginal(false));
        history.Add(m.Line).Complete(result);
    }
    Check(history.Snapshot().All(r=>r.Status=="翻訳不要" && r.Japanese==null));
    Check(mock.Calls.Count==0 && ledger.Used==0 && !File.Exists(FileFor("skip-cache.json")) && !File.Exists(FileFor("skip-meter.json")));
});
await Run("viewer protects Japanese, braces and speaker in one dispatch, invalidates changed old entry", async () =>
{
    var mock=new MockTranslator();
    var meter=new UsageLedger(FileFor("mix-meter.json"));
    var cache=new SentenceCache(FileFor("mix-cache.json"));
    var pipe=new TranslationPipeline(mock,terms,cache,meter);
    const string raw="集合場所はここです need a DD {Hello} {戦闘中なんです。} 了解";
    cache.Store(raw,"旧訳");
    var msg=Preprocessor.Prepare("[11:11:11] [2]<demo.name> "+raw,settings)!;
    Check(msg.NeedsTranslation);
    var answer=await pipe.TranslateAsync(msg,20000);
    Check(answer.Text=="訳 "+raw && !answer.ShowOriginal(false) && answer.ShowOriginal(true));
    Check(mock.Calls.Single().All(char.IsAscii) && mock.Calls[0].Contains("need a DD") && !mock.Calls[0].Contains("Hello") && !mock.Calls[0].Contains("demo.name"));
    Check(meter.Used==mock.Calls[0].Length);
    Check(await pipe.TranslateAsync(msg,0)==answer && mock.Calls.Count==1);
    Check(cache.Find(raw)=="旧訳");
});
await Run("viewer recruitment templates survive before and after English",async () =>
{
    var mock=new MockTranslator();
    var pipe=new TranslationPipeline(mock,terms,new(FileFor("rec.json")),new(FileFor("rec-used.json")));
    foreach(var text in new[]{"{バフラウ段丘} Venture 53 sync 5/6","{バフラウ段丘} Venture 53 sync 5/6 {戦闘中なんです。}",
       "{バフラウ段丘} {レベルシンク} 54 {いりませんか？} 5/6 need a DD {戦闘中なんです。}"})
    {
        var msg=Preprocessor.Prepare(prefix+text,settings)!;
        var result=await pipe.TranslateAsync(msg,20000);
        Check(result.Text=="訳 "+text.Replace("Venture","ベンチャー").Replace("sync","レベルシンク"));
    }
    Check(mock.Calls.Count==3 && mock.Calls.All(s=>s.All(char.IsAscii) && !s.Contains('{')));
});
await Run("viewer same-time rows stay ordered in history and use one translation",async () =>
{
    var mock=new MockTranslator();
    var pipe=new TranslationPipeline(mock,terms,new(FileFor("repeat.json")),new(FileFor("repeat-used.json")));
    using var demo=new DemoSession();
    var history=new DisplayHistory(new DailyArchive(()=>demo.Root));
    var watcher=new LogWatcher(demo.Root);
    Check(watcher.Poll().Count==0);
    var bodies=new[]{"hello","はい","hello","{Hello}","5/6","hello"};
    File.AppendAllLines(Path.Combine(demo.Root,"synthetic.log"),bodies.Select(s=>prefix+s),LogWatcher.ShiftJis);
    foreach(var raw in watcher.Poll())
    {
        var m=Preprocessor.Prepare(raw,settings)!;
        history.Add(m.Line).Complete(await pipe.TranslateAsync(m,20000));
    }
    var rows=JsonSerializer.SerializeToElement(history.Snapshot());
    Check(Events(Daily(demo.Root)).Where(r=>Field(r,"イベント")=="受付").Select(r=>Field(r,"原文")).SequenceEqual(bodies));
    Check(rows.EnumerateArray().Select(r=>r.GetProperty("原文").GetString()).SequenceEqual(bodies));
    Check(rows.EnumerateArray().Count(r=>r.GetProperty("状態").GetString()=="翻訳不要")==3);
    Check(mock.Calls.Count==1 && rows.EnumerateArray().All(r=>!r.TryGetProperty("Speaker",out _)));
});
await Run("viewer no key, limit, cancellation, restoration failure keep original",async () =>
{
    var msg=Preprocessor.Prepare(prefix+"こんにちは please {wait}",settings)!;
    var mock=new MockTranslator();
    var meter=new UsageLedger(FileFor("failed-meter.json"));
    TranslationPipeline Open(ITranslator? t)=> new(t,terms,new(FileFor("failed-viewer.json")),meter);
    var answers=new[]{
        await Open(null).TranslateAsync(msg,20000),
        await Open(mock).TranslateAsync(msg,0),
        await Open(mock).TranslateAsync(msg,20000,new CancellationToken(true)),
        await Open(new StubTranslator(Task.FromResult(new Translation("訳")))).TranslateAsync(msg,20000)};
    Check(answers.Select(r=>r.Error).SequenceEqual(new[]{"キー未設定","本日の文字数上限","中止","用語の復元失敗"}));
    Check(answers.All(r=>!r.OriginalOnly && r.ShowOriginal(false)) && mock.Calls.Count==0);
});


Unit("archive: one stable dictionary across repeated openings", () =>
{
    using var demo = new DemoSession();
    var first = LocalExport.Dictionary(demo.Root, terms);
    File.SetLastWriteTimeUtc(first,new DateTime(2020,1,1,0,0,0,DateTimeKind.Utc));
    var stamp = File.GetLastWriteTimeUtc(first);
    for(int i=0;i<5;i++) Check(LocalExport.Dictionary(demo.Root,terms)==first);
    Check(File.GetLastWriteTimeUtc(first)==stamp && Path.GetFileName(first)=="effective-terms.json");
});
Unit("archive: original survives without result or button click", () =>
{
    using var demo = new DemoSession();
    var h = new DisplayHistory(new DailyArchive(()=>demo.Root));
    h.Add(new("23:59:58",1,"Omitted","hello"));
    Check(Directory.GetFiles(demo.Root,"*.jsonl",SearchOption.AllDirectories).Length==1);
});

static JsonElement[] Events(string path) => File.ReadLines(path, new System.Text.UTF8Encoding(false,true))
    .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
static string Daily(string root) => Directory.GetFiles(LocalExport.Logs(root),"*.jsonl").Single();
static string Field(JsonElement row,string field) => row.GetProperty(field).GetString()!;

Unit("archive: same day restart, duplicates, late completion and next day", () =>
{
    using var demo = new DemoSession();
    var now = new DateTimeOffset(2026,12,25,23,59,59,TimeSpan.FromHours(9));
    var m = new ChatLine("23:59:58",2,"NeverExport","exact repeat");
    var archive = new DailyArchive(()=>demo.Root,()=>now);
    var h = new DisplayHistory(archive);
    var first=h.Add(m);
    h.Add(m).Complete(new("二番"));
    var yesterday=Daily(demo.Root);
    Check(Path.GetFileName(yesterday)=="ls-2026-12-25.jsonl");
    var again = new DisplayHistory(new DailyArchive(()=>demo.Root,()=>now));
    again.Add(m).Complete(Translation.NoTranslation);
    Check(Daily(demo.Root)==yesterday);
    now=now.AddSeconds(2);
    first.Complete(new("一番"));
    first.Complete(new("重複不可"));
    var rows=Events(yesterday);
    Check(rows.Length==6 && Field(rows[5],"訳文")=="一番" && Field(rows[4],"状態")=="翻訳不要");
    Check(rows.Select(x=>Field(x,"ID")).Distinct().Count()==3 && Field(rows[0],"ID")==Field(rows[5],"ID"));
    Check(rows.All(x=>Field(x,"受信日時").StartsWith("2026-12-25")) && archive.Saved==2 && archive.Finished==2);
    h.Add(m).Complete(new(null,"キー未設定"));
    Check(Events(Path.Combine(LocalExport.Logs(demo.Root),"ls-2026-12-26.jsonl")).Length==2 && Events(yesterday).Length==6);
});
Unit("archive: disabled period, close and settings cancellation are final", () =>
{
    using var demo = new DemoSession();
    var m = new ChatLine("12:34:56",1,"Hidden","ping");
    var a = new DailyArchive(()=>demo.Root){Enabled=false};
    var h = new DisplayHistory(a);
    var before=h.Add(m);
    Check(!Directory.Exists(Path.Combine(demo.Root,"exports")));
    a.Enabled=true;
    before.Complete(new("記録対象外"));
    var old=h.Add(m);
    a.CancelPending(true);
    old.Complete(new("古い結果"));
    h.Add(m);
    a.CancelPending();
    var rows=Events(Daily(demo.Root));
    Check(rows.Length==4 && Field(rows[1],"状態")=="設定変更・中止" && Field(rows[3],"状態")=="中止");
    Check(a.Saved==2 && a.Finished==2 && a.Pending==0 && a.Failures==0);
});
Unit("archive: large interrupted file remains byte-preserved and appendable", () =>
{
    using var demo = new DemoSession();
    var now=new DateTimeOffset(2026,12,25,12,0,0,TimeSpan.Zero);
    string path=Path.Combine(LocalExport.Logs(demo.Root),"ls-2026-12-25.jsonl");
    var prefixBytes=new byte[1024*1024+37];
    Array.Fill(prefixBytes,(byte)'x');
    prefixBytes[^1]=0xe3;
    File.WriteAllBytes(path,prefixBytes);
    var a=new DailyArchive(()=>demo.Root,()=>now);
    new DisplayHistory(a).Add(new("12:00:01",1,"Hidden","hello")).Complete(new("訳"));
    var bytes=File.ReadAllBytes(path);
    Check(bytes.AsSpan(0,prefixBytes.Length).SequenceEqual(prefixBytes) && bytes[prefixBytes.Length]==10);
    var lines=System.Text.Encoding.UTF8.GetString(bytes[(prefixBytes.Length+1)..]).Split('\n',StringSplitOptions.RemoveEmptyEntries);
    Check(lines.Length==2 && Field(JsonSerializer.Deserialize<JsonElement>(lines[1]),"訳文")=="訳");
});
Unit("archive: failed receipt recovers, failed result preserves original", () =>
{
    using var demo=new DemoSession();
    var a=new DailyArchive(()=>demo.Root);
    var h=new DisplayHistory(a);
    var obstacle=Path.Combine(demo.Root,"exports");
    File.WriteAllText(obstacle,"untouched");
    var m=new ChatLine("03:04:05",2,"Hidden","hello");
    var e=h.Add(m);
    Check(a.Failures==1 && a.Saved==0 && File.ReadAllText(obstacle)=="untouched");
    File.Delete(obstacle);
    e.Complete(new("回復"));
    string path=Daily(demo.Root);
    var rows=Events(path);
    Check(rows.Length==1 && Field(rows[0],"イベント")=="復旧" && Field(rows[0],"原文")=="hello");
    var next=h.Add(m);
    using(var locked=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        next.Complete(new("画面に残る"));
    Check(a.Saved==2 && a.Finished==1 && a.Failures==2 && h.Snapshot()[1].Japanese=="画面に残る");
    Check(Field(Events(path)[1],"状態")=="翻訳待ち");
    h.Add(m).Complete(new("再開"));
    Check(a.Finished==2 && Events(path).Length==4);
});
Unit("archive: links cannot redirect dictionary, folder or daily data", () =>
{
    using var demo=new DemoSession();
    var outside=Path.Combine(demo.Root,"outside");
    Directory.CreateDirectory(outside);
    var sentinel=Path.Combine(outside,"original.json");
    File.WriteAllText(sentinel,"preserved");
    string folder=Path.Combine(demo.Root,"exports");
    Directory.CreateSymbolicLink(folder,outside);
    try { LocalExport.Dictionary(demo.Root,terms); throw new Exception(); } catch(IOException) {}
    Check(Directory.GetFiles(outside).Length==1);
    Directory.Delete(folder);
    var daily=LocalExport.Logs(demo.Root);
    File.CreateSymbolicLink(Path.Combine(folder,"effective-terms.json"),sentinel);
    try { LocalExport.Dictionary(demo.Root,terms); throw new Exception(); } catch(IOException) {}
    File.CreateSymbolicLink(Path.Combine(daily,"ls-2026-12-25.jsonl"),sentinel);
    var a=new DailyArchive(()=>demo.Root,()=>new DateTimeOffset(2026,12,25,0,0,0,TimeSpan.Zero));
    new DisplayHistory(a).Add(new("12:00:01",1,"Hidden","hello")).Complete(new("訳"));
    Check(a.Failures==2 && File.ReadAllText(sentinel)=="preserved");
});
Unit("archive: Explorer opens only the log folder, even before reception", () =>
{
    using var demo = new DemoSession();
    string logs = LocalExport.Logs(demo.Root);
    var start=LocalExport.Explorer(Path.Combine(temp,"Windows"),logs,select:false);
    Check(!start.UseShellExecute && start.ArgumentList.SequenceEqual(new[]{logs}) && start.Arguments=="");
    Check(Directory.GetFiles(logs).Length==0 && LocalExport.Logs(demo.Root)==logs);
});

if (!string.IsNullOrEmpty(replay))
    await Run("December 21 replay, 149 targets in log order", async () =>
    {
        var mock = new MockTranslator();
        var pipeline = new TranslationPipeline(mock, terms, new(FileFor("sentences.json")), new(FileFor("counts.json")));
        var targets = File.ReadLines(replay, LogWatcher.ShiftJis).Select(l => Preprocessor.Prepare(l, settings)).OfType<Message>()
            .Where(m => LanguageDetector.IsEnglish(m.Line.Body) && m.NeedsTranslation).ToList();
        Console.WriteLine($"Extracted {targets.Count} targets");
        Check(targets.Count == 149);
        foreach (var m in targets)
            Check((await pipeline.TranslateAsync(m, settings.DailyLimit)).Text != null);
        Check(mock.Calls.SequenceEqual(targets.Select(m => m.Line.Body).Distinct().Select(terms.Protect).Select(p => p.Payload)));
    });
else Console.WriteLine("SKIP replay (set LS_REPLAY_LOG or pass a path to dotnet run)");
Directory.Delete(temp, true);
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

sealed class MockTranslator : ITranslator
{
    public List<string> Calls { get; } = [];
    public Task<Translation> TranslateAsync(string text, CancellationToken token)
    {
        Calls.Add(text);
        return Task.FromResult(new Translation("訳 " + text));
    }
}

sealed class StubTranslator(Task<Translation> response) : ITranslator
{
    public Task<Translation> TranslateAsync(string text, CancellationToken token) => response;
}

sealed class StubHandler : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Method != HttpMethod.Post || request.RequestUri?.PathAndQuery != "/translate?api-version=3.0&from=en&to=ja"
            || !request.Headers.Contains("Ocp-Apim-Subscription-Key")
            || request.Headers.GetValues("Ocp-Apim-Subscription-Region").Single() != "japaneast") throw new Exception();
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        return json.RootElement[0].GetProperty("Text").GetString() switch
        {
            "hello" => new(HttpStatusCode.OK) { Content = new StringContent("""[{"translations":[{"text":"こんにちは"}]}]""") },
            "again" => new(HttpStatusCode.TooManyRequests),
            _ => throw new TaskCanceledException()
        };
    }
}
