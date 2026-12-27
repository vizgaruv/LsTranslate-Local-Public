using System.Text;
using LsTranslate.Core;
int n=0;
void Test(bool ok,string name){if(!ok)throw new Exception(name); Console.WriteLine($"PASS {++n} {name}");}
if (Environment.GetEnvironmentVariable("LS_PROBE_ROOT") is not string isolation || Path.GetFullPath(Settings.Folder)!=Path.Combine(Path.GetFullPath(isolation),"LsTranslate-Local") || Directory.Exists(Settings.Folder)) throw new Exception("use a fresh isolated XDG_CONFIG_HOME");
Directory.CreateDirectory(Settings.Folder);
var dir=Directory.CreateTempSubdirectory().FullName;
var s=new Settings{LogFolder=dir,Names="Mock"};
s.Save(); Test(Settings.Load()==s,"settings roundtrip");
(s with {LogFolder=""}).Save();Test(Settings.Load().LogFolder=="" && Settings.Load().Names=="Mock","empty accepted");
File.WriteAllText(Path.Combine(Settings.Folder,"settings.json"),"""{"Names":"Mock"}""");
Test(Settings.Load().LogFolder==""&&Settings.Load().Names=="Mock","missing default");
Test(Settings.Load().SaveDailyLogs && Settings.Load().DailyLimit==20000,"old settings enable logging with intact cap");
(s with { SaveDailyLogs=false }).Save();
Test(Settings.Load()==(s with { SaveDailyLogs=false }),"logging off persists, other settings unchanged");
var savedFile=Path.Combine(Settings.Folder,"settings.json");
File.WriteAllText(savedFile,"{");
bool broken=false;
try { Settings.Load(); } catch(System.Text.Json.JsonException) { broken=true; }
Test(broken && File.ReadAllText(savedFile)=="{","broken settings untouched");
Settings.RetireSettings();
Test(Settings.Load()==new Settings() && File.ReadAllText(Directory.GetFiles(Settings.Folder,"settings.json.*.bak").Single())=="{","explicit backup and restart");
(s with { SaveCache=false }).Save();
Test(!Settings.Load().SaveCache && Settings.Load().SaveDailyLogs,"independent cache choice");
s.Save();
var w=new LogWatcher(dir);
var a=Path.Combine(dir,"a.log");var b=Path.Combine(dir,"b.log");
var enc=LogWatcher.ShiftJis;
string one="[11:22:33] [1]<Mock> hello",two="[11:22:34] [2]<Mock> good day";
File.WriteAllText(a,one+"\r\n"+two,enc);File.WriteAllText(b,two+"\n",enc);
Test(w.Poll().Count==0,"initial EOF");
File.AppendAllText(a,"\n"+one+"\n"+two+"\n[11:22:35] [1]<Mock> 日本語\n[11:22:36] [2]<Mock> {hello}\n[11:22:37] [3]<Mock> hi\n[11:22:38] Tell hi\n",enc);
File.SetLastWriteTimeUtc(b,DateTime.UtcNow.AddHours(-1));
var lines=w.Poll();
var msgs=lines.Select(l=>Preprocessor.Prepare(l,s)).OfType<Message>().ToList();
Test(lines.Count==6&&msgs.Select(m=>m.Line.Channel).SequenceEqual([1,2,1,2])&&w.Poll().Count==0,"append/filter/order/no repeats");
Test(lines.All(l=>Preprocessor.Prepare(l,s with {Ls1=false,Ls2=false})==null),"both disabled");
Test(Preprocessor.Prepare(one,s with{Ls1=false})==null&&Preprocessor.Prepare(two,s with{Ls1=false})!=null,"LS2 only");
byte[] bytes=enc.GetBytes(one+"あ\n");
using(var f=File.Open(a,FileMode.Append)) f.Write(bytes[..^2]);
Test(w.Poll().Count==0,"partial");
using(var f=File.Open(a,FileMode.Append))f.Write(bytes[^2..]);
Test(w.Poll().SequenceEqual([one+"あ"]),"split CP932");
File.AppendAllText(b,two+"\n",enc);File.SetLastWriteTimeUtc(b,DateTime.UtcNow.AddHours(1));
Test(w.Poll().SequenceEqual([two]),"switch");
File.AppendAllText(a,one+"\n",enc);Test(w.Poll().Count==0,"latest only");
File.SetLastWriteTimeUtc(a,DateTime.UtcNow.AddHours(2));Test(w.Poll().SequenceEqual([one]),"delayed");
Test(new LogWatcher(dir).Poll().Count==0,"recreated EOF");
var ledger=new UsageLedger(Path.Combine(dir,"u.json"));
var pipe=new TranslationPipeline(null,TermProtector.Load(),new SentenceCache(Path.Combine(dir,"c.json")),ledger);
Test((await pipe.TranslateAsync(msgs[0],20000)).Error=="キー未設定"&&ledger.Used==0,"no client/no reservation");
using(var demo=new DemoSession()){
 Test(demo.Root!=Settings.Folder && demo.Options.EncryptedKey=="" && demo.Options.LogFolder==demo.Root,"isolated demo");
 var watcher=new LogWatcher(demo.Root);
 Test(watcher.Poll().Count==0 && watcher.FileCount==1,"demo initial cutoff");
 var pipeline=new TranslationPipeline(demo,TermProtector.Load(),new SentenceCache(Path.Combine(demo.Root,"cache.json")),new UsageLedger(Path.Combine(demo.Root,"usage.json")));
 var results=new List<Message>();
 while(demo.AppendNext()){
   foreach(var line in watcher.Poll()){
     if(Preprocessor.Prepare(line,demo.Options) is not Message m)continue;
     results.Add(m);
     var tr=await pipeline.TranslateAsync(m,20000);
     if (m.NeedsTranslation) Test(tr.Text!=null && tr.Text.Any(c=>c>127),"mock translation");
     else if (!tr.OriginalOnly || tr.Error != null) throw new Exception("original-only result");
   }
 }
 Test(results.Count==14 && results.Count(m=>!m.NeedsTranslation)==3 && results.Select(m=>m.Line.Channel).Distinct().Count()==2 && results.Last().Mention!=null,"demo channels, exclusion and mention");
}
var empty=Directory.CreateTempSubdirectory().FullName;
var monitor=new LogWatcher(empty);monitor.Poll();Test(monitor.FileCount==0,"no logs");
try{new LogWatcher(Path.Combine(empty,"missing")).Poll();throw new Exception();}catch(DirectoryNotFoundException){Test(true,"missing folder");}
LsTranslate.App.DiagnosticLog.Root = empty;
LsTranslate.App.DiagnosticLog.Write("Poll.Card", new IOException("secret-test-"+empty));
string log=File.ReadAllText(Path.Combine(empty,"error.log"));
Test(log.Contains("Poll.Card") && log.Contains("IOException") && !log.Contains("secret-test") && !log.Contains(empty),"safe diagnostic");
LsTranslate.App.DiagnosticLog.Root=Path.Combine(empty,"error.log");
LsTranslate.App.DiagnosticLog.Write("Poll.Card", new Exception());
Test(File.ReadAllText(Path.Combine(empty,"error.log"))==log,"diagnostic sink failure");
var ct=new CancellationTokenSource();
var cache=new SentenceCache(Path.Combine(empty,"test.json"));
var late=new TranslationPipeline(new Late(ct),TermProtector.Load(),cache,new UsageLedger(Path.Combine(empty,"use.json")));
var answer=await late.TranslateAsync(msgs[0],20000,ct.Token);
Test(answer.Text==null && cache.Find(msgs[0].Line.Body)==null,"late response after cancel discarded");
var built=Themes.Builtins;
Test(built.Length==4 && built.Select(x=>x.Id).Distinct().Count()==4 && built.Select(x=>x.Colors["Heading"]).Distinct().Count()==4,"four independent themes");
Test(built.All(t=>Themes.Readable(t.Colors)),"all palettes readable across surfaces");
Test(built.All(t=>t.Colors.Values.All(h=>{
 int r=Convert.ToInt32(h[1..3],16),g=Convert.ToInt32(h[3..5],16),b=Convert.ToInt32(h[5..7],16);
 return g>=Math.Min(r,b);
})),"no red-blue dominant purple or pink");
Test(built.All(t=>t.Colors["Token"]!=t.Colors["Muted"] && t.Colors["Token"]!=t.Colors["SpeakerInk"]),"distinct template treatment");
var trRoot=Directory.CreateTempSubdirectory().FullName;
var themes=new Themes(trRoot);
Test(themes.Choose("missing").Id=="hud" && !Directory.Exists(Path.Combine(trRoot,"themes")),"fallback without writes");
var folder=Themes.Folder(trRoot,true);
var sample=File.ReadAllText("examples/lagoon.json");
var orig=Path.Combine(folder,"lagoon.json");
File.WriteAllText(orig,sample);
Test(new Themes(trRoot).Choose("lagoon").Name.Contains("ラグーン"),"packaged theme loads");
var invalid=Path.Combine(folder,"second.json");
void Skip(string x,string label,int count=5)
{
 File.WriteAllText(invalid,x);
 var catalog=new Themes(trRoot);
 Test(catalog.Warning.Length>0 && catalog.Items.Count==count && File.ReadAllText(orig)==sample && File.ReadAllText(invalid)==x,label);
}
Skip(sample,"duplicate custom ID excluded together",4);
Skip(sample.Replace("lagoon","hud"),"built-in ID reserved");
string other=sample.Replace("lagoon","custom");
Skip(other.Replace("{","{\"id\":\"a\","),"duplicate key rejected");
Skip(other.Replace("{","{\"Xaml\":\"<Window/>\","),"unknown code field rejected");
Skip(other.Replace("ラグーン","https://invalid"),"URL rejected");
Skip(other.Replace("custom","../path"),"path ID rejected");
Skip(other.Replace("#031218","Red"),"strict hex");
Skip(other.Replace("#031218","#FFFFFF"),"low contrast rejected");
Skip(other.Replace("  \"Ink\": \"#15201A\",",""),"missing field rejected");
Skip("{","broken JSON");
Skip(new string(' ',16385),"size limit");
File.Delete(invalid);
File.CreateSymbolicLink(invalid,orig);
Test(new Themes(trRoot).Items.Count==5 && new Themes(trRoot).Warning.Length>0,"linked file skipped");
var linkRoot=Directory.CreateTempSubdirectory().FullName;
Directory.CreateSymbolicLink(Path.Combine(linkRoot,"themes"),folder);
Test(new Themes(linkRoot).Items.Count==4 && new Themes(linkRoot).Warning.Length>0,"linked folder rejected");
for(int i=0;i<64;i++) File.WriteAllText(Path.Combine(folder,i+".json"),"{}");
Test(new Themes(trRoot).Items.Count==4,"directory scan bounded");
var installed=new HashSet<string>{"Consolas","メイリオ","file:///evil","x#y"};
Test(Appearance.Resolve("メイリオ",installed)=="メイリオ" && Appearance.Resolve("Consolas",installed)=="Consolas","installed font allowlist");
Test(new[]{"file:///evil","x#y","not installed",""}.All(x=>Appearance.Resolve(x,installed)==null),"font URI or absent fallback");
Test(Appearance.Blocks.Select((b,i)=>Appearance.Valid(i,b.Min)&&Appearance.Valid(i,b.Max)&&!Appearance.Valid(i,b.Min-.1)&&!Appearance.Valid(i,b.Max+.1)).All(x=>x),"six ranges");
Test(Appearance.Parse(0,"15.5",out var value)&&value==15.5&&Appearance.Parse(4,"",out var auto)&&auto==null,"decimal and auto");
Test(new[]{"NaN","1e1","-12","15,5","Infinity","0","abc","99"}.All(x=>!Appearance.Parse(0,x,out _)),"invalid size values");
var settingsPath=Path.Combine(Settings.Folder,"settings.json");
File.WriteAllText(settingsPath,"""{"FontSize":25,"DailyLimit":20000,"SaveDailyLogs":false}""");
var old=Settings.Load();
Test(old.Look==null&&old.FontSize==25&&Appearance.Size(4,null,old.FontSize)==25&&Appearance.Size(4,null,12.5)==12.5,"legacy translation and dual original sizes");
var next=old with {Look=new("night",new("Consolas",17),new(null,14),new(null,15.5),new(null,12),new("メイリオ",19),new(null,23)),FontSize=23};
next.Save();
Test(Settings.Load()==next&&!Settings.Load().SaveDailyLogs&&Settings.Load().DailyLimit==20000,"restart preserves six faces and recording flag");
Test(old.OnlyAppearance(next)&&!old.OnlyAppearance(next with { Ls1=false })&&!old.OnlyAppearance(next with { DailyLimit=10 }),"only appearance bypasses session reset");
File.WriteAllText(settingsPath,"""{"Look":{"Title":{"Size":"bad"}},"DailyLimit":700,"SaveDailyLogs":false}""");
Test(Settings.Load() is { DailyLimit:700,SaveDailyLogs:false,Look.Theme:"" },"bad appearance isolated");
Test(Appearance.Size(4,new(null,18),25)==18&&Appearance.Size(4,new(null,18),12.5)==18&&Appearance.Legacy(-1)==21,"explicit original overrides both sizes");
var grunge=File.ReadAllBytes("LsTranslate.App/Assets/grunge.png");
Test(CardTexture.Inspect(grunge)==("png",2172,724),"same bundled PNG dimensions");
var jpeg=new byte[]{255,216,255,192,0,8,8,0,16,0,32,3};
Test(CardTexture.Inspect(jpeg)==("jpg",32,16),"JPEG header dimensions");
bool Reject(Action action)
{
    try { action(); return false; }
    catch (Exception ex) when (ex is IOException or ArgumentException or InvalidDataException) { return true; }
}
Test(Reject(()=>CardTexture.Inspect(new byte[]{1,2,3})) && Reject(()=>CardTexture.Inspect(jpeg[..9])),"foreign and truncated header rejected");
var large=(byte[])grunge.Clone();
large[16]=127;
Test(Reject(()=>CardTexture.Inspect(large)), "dimensions bounded before decode");
Test(Reject(()=>CardTexture.Read(new MemoryStream(new byte[CardTexture.MaxBytes+1]))),"byte limit before decoding");
Test(Reject(()=>CardTexture.LocalPath("//example/share/image.png")) &&
     Reject(()=>CardTexture.LocalPath("https://example/image.png")) &&
     Reject(()=>CardTexture.LocalPath("relative.png")),"external and relative references rejected");
var imageRoot=Directory.CreateTempSubdirectory().FullName;
var imageName=new string('a',64)+".png";
var managed=CardTexture.ManagedPath(imageRoot,imageName,true);
File.WriteAllBytes(managed,grunge);
Test(CardTexture.Read(managed).AsSpan().SequenceEqual(grunge),"managed copy reads unchanged");
Test(Reject(()=>CardTexture.ManagedPath(imageRoot,"../image.png")),"stored filename cannot escape");
File.Delete(managed);
File.CreateSymbolicLink(managed,Path.Combine(imageRoot,"missing.png"));
Test(Reject(()=>CardTexture.Read(managed)),"linked image rejected");
var imageLink=Path.Combine(imageRoot,"link");
Directory.CreateSymbolicLink(imageLink,Path.Combine(imageRoot,"card-backgrounds"));
Test(Reject(()=>CardTexture.LocalPath(Path.Combine(imageLink,"file.jpg"))),"linked ancestor rejected");
Test(new CardTexture("grunge",101).Opacity==1 && new CardTexture("local",101).Opacity==1 && new CardTexture("grunge",-50).Opacity==0,"opacity clamped");
File.WriteAllText(settingsPath,"""{"FontSize":23,"DailyLimit":920,"SaveDailyLogs":false}""");
var beforeImage=Settings.Load();
Test(beforeImage.Texture==null && beforeImage.DailyLimit==920,"old settings default to off");
var withImage=beforeImage with { Texture=new("local",13,imageName) };
withImage.Save();
Test(Settings.Load()==withImage && beforeImage.OnlyAppearance(withImage),"image settings persist within appearance boundary");
var off=withImage with { Texture=new("off",13,imageName) };
off.Save();
Test(Settings.Load()==off && withImage.OnlyAppearance(off),"off persists and keeps the selected copy");
foreach (var asset in new[]{"01-Obsidian-Cyan.png","02-Amber-Industrial.png","03-Red-Alert.png"})
    Test(CardTexture.Inspect(File.ReadAllBytes("LsTranslate.App/Assets/"+asset))==("png",2172,724),"bundled PNG "+asset);
foreach (var mode in new[]{"off","grunge","local","obsidian","amber","red"})
{
    Test(new CardTexture(mode,0).Opacity==0 && new CardTexture(mode,100).Opacity==1,"opacity endpoints "+mode);
    var saved = beforeImage with { Texture=new(mode,100,imageName) };
    saved.Save();
    Test(Settings.Load()==saved && beforeImage.OnlyAppearance(saved),"texture roundtrip "+mode);
}
var notices = new[]{
 "[20:01:02] [1]<★ Announcer ★> Nova has obtained Amber Ring!",
 "[20:01:02] [1]<★ Announcer ★> Nova has obtained Amber Ring!",
 "[20:01:03] [2]<★ Announcer ★> Something unfamiliar happened!"};
var parsedNotices=notices.Select(x=>Preprocessor.Prepare(x,new Settings())).ToArray();
Test(parsedNotices.All(x=>x?.IsAnnouncer==true && !x.NeedsTranslation),"exact announcer recognized, no external translation");
Test(parsedNotices[0]!.LocalResult() is {Text:"Nova が Amber Ring を手に入れました！",LocalNotice:true},"local obtained template preserves names");
Test(parsedNotices[2]!.LocalResult() is {Text:null,OriginalOnly:true,LocalNotice:true},"unknown notice retains original");
Test(LineClassifier.Parse("[20:01:02] [1]<★ Announcer ✦> hello")==null &&
     LineClassifier.Parse("[20:01:02] [1]<★ Announcer ★> hi\tbad")==null &&
     LineClassifier.Parse("[20:01:02] [1]<★ Other ★> hello")==null &&
     LineClassifier.Parse("[20:01:02] [1]< ★ Announcer ★ > hello")==null,"decorations and controls rejected");
Test(Preprocessor.Prepare(notices[0],new Settings{Ls1=false})==null &&
     Preprocessor.Prepare("[20:01:02] [1]<Nova> hello",new Settings())!.NeedsTranslation,"LS filter and normal translation preserved");
var noticeRoot=Directory.CreateTempSubdirectory().FullName;
var noticeArchive=new DailyArchive(()=>noticeRoot);
var noticeHistory=new DisplayHistory(noticeArchive);
foreach(var notice in parsedNotices)
{
 var item=noticeHistory.Add(notice!.Line);
 item.Complete(notice.LocalResult());
}
Test(noticeHistory.Count==3 && noticeArchive.Saved==3 && noticeArchive.Finished==3 &&
 noticeHistory.Snapshot()[0].Status=="通知・定型訳" && noticeHistory.Snapshot()[2].Status=="通知・原文","duplicates and notice status archived");
var noticeLog=File.ReadAllLines(Directory.GetFiles(LocalExport.Logs(noticeRoot),"*.jsonl").Single());
Test(noticeLog.Length==6 && noticeLog.Count(x=>x.Contains("通知・定型訳"))==2 &&
 noticeLog.Any(x=>x.Contains("通知・原文")) && noticeLog.All(x=>!x.Contains("★ Announcer ★")),"JSONL compatible and excludes speaker metadata");
var noticeCache=new SentenceCache(Path.Combine(noticeRoot,"cache.json"));
var noticeLedger=new UsageLedger(Path.Combine(noticeRoot,"ledger.json"));
var noExternal=new TranslationPipeline(new ThrowingTranslator(),TermProtector.Load(),noticeCache,noticeLedger);
foreach(var notice in parsedNotices)
 Test((await noExternal.TranslateAsync(notice!,20000)).LocalNotice && noticeLedger.Used==0,"announcer pipeline no external call");
var localRoot=Directory.CreateTempSubdirectory().FullName;
var profileRoot=LocalExport.EnsureProfileRoot(Path.Combine(localRoot,"fresh-local-appdata"));
Test(Directory.Exists(profileRoot) && Directory.Exists(LocalExport.Logs(profileRoot)) &&
    File.Exists(LocalExport.Dictionary(profileRoot,TermProtector.LoadLocal())), "fresh profile opens log and writes dictionary");
string linked=Path.Combine(localRoot,"linked-profile");
Directory.CreateDirectory(linked);
Directory.CreateSymbolicLink(Path.Combine(linked,"LsTranslate-Local"),profileRoot);
bool linkRejected=false;
try { LocalExport.EnsureProfileRoot(linked); }
catch(IOException) { linkRejected=true; }
Test(linkRejected,"fresh profile rejects redirected destination");
var freshTerms=Path.Combine(localRoot,"new-terms.json");
var dictionary=TermProtector.LoadLocal(freshTerms);
var termsJson=System.Text.Json.JsonDocument.Parse(File.ReadAllText(freshTerms));
Test(termsJson.RootElement.EnumerateObject().Count()==53,"fresh profile receives all 53 terms");
var customized=Path.Combine(localRoot,"custom-terms.json");
File.WriteAllText(customized,"""{"incursion":"固有のカスタム訳"}""");
Test(TermProtector.LoadLocal(customized).Protect("incursion").Values.Single()=="固有のカスタム訳" &&
    File.ReadAllText(customized)=="""{"incursion":"固有のカスタム訳"}""","existing dictionary stays byte-identical");
Test(TermProtector.MergeLocalDefaults(customized)==52 && TermProtector.MergeLocalDefaults(customized)==0 &&
    TermProtector.LoadLocal(customized).Protect("incursion").Values.Single()=="固有のカスタム訳","merge adds missing entries and keeps custom translations");
var localTerms=new TermProtector(new() { ["incursion"]="インカージョン" });
var localModel=new MockLocalModel();
var localReceive=new LocalReceive(localModel,localTerms);
Test(!new Settings().UseAzure && new Settings().EncryptedKey=="", "local and empty key by default");
Test((await localReceive.TranslateAsync("TY LOL!",default)).Text=="ありがと（笑）" && localModel.Calls.Count==0,
    "short dictionary exact case and punctuation");
Test((await localReceive.TranslateAsync("night o.o/",default)).Text=="おやすみ o.o/" && localModel.Calls.Count==0,
    "contextual greeting dictionary");
var full=await localReceive.TranslateAsync("{戦闘中} Incursion ready {戦闘中}",default);
Test(full.Text=="{戦闘中} 訳 {戦闘中}" && localModel.Calls.Single()=="Incursion ready" &&
    localModel.Glossary.Single().SequenceEqual(["incursion","インカージョン"]),"local protects repeated templates; glossary scoped");
Test((await localReceive.TranslateAsync("hello {壊れた",default)).Text==null &&
     (await localReceive.TranslateAsync(new string('a',701),default)).Text==null &&
     localModel.Calls.Count==1,"malformed and oversized input blocked");
localModel.Result=new("{余分}");
Test((await localReceive.TranslateAsync("{招待} go",default)).Text==null,"unexpected token cannot corrupt template");
localModel.Result=new("訳");
localModel.Result=new("白魔道士か学者でハードモードに行きませんか？");
Test((await localReceive.TranslateAsync("WHM or SCH for T3 hard mode?",default)).Error!=null,"dropped tier rejected");
localModel.Result=new("白魔道士か学者でT3ハードモードに行きませんか？");
Test((await localReceive.TranslateAsync("WHM or SCH for T3 hard mode?",default)).Text==localModel.Result.Text,"tier and alternatives retained");
localModel.Result=new("3/6でヒーラー募集");
Test((await localReceive.TranslateAsync("{冒険} 3/6 still need a healer and DD's",default)).Text==null,"missing damage role rejected");
localModel.Result=new("3/6でヒーラーと火力役を募集");
Test((await localReceive.TranslateAsync("{冒険} 3/6 still need a healer and DD's",default)).Text=="{冒険} 3/6でヒーラーと火力役を募集","party ratio, roles and template retained");
localModel.Result=new("H-8に3人で集合します");
Test((await localReceive.TranslateAsync("meet at H-8",default)).Text==null,"invented count rejected");
localModel.Result=new("H-9で集合します");
Test((await localReceive.TranslateAsync("meet at H-8",default)).Text==null,"changed coordinate rejected");
localModel.Result=new("レベル62で集合してください");
Test((await localReceive.TranslateAsync("don't gather at lv62",default)).Text==null,"lost negation rejected");
localModel.Result=new("62で集合しないでください");
Test((await localReceive.TranslateAsync("don't gather at lv62",default)).Text==null,"level label required");
localModel.Result=new("レベル62では集合しないでください");
Test((await localReceive.TranslateAsync("don't gather at lv62",default)).Text==localModel.Result.Text,"level and negation retained");
localModel.Result=new("訳");
int callsBeforeRules=localModel.Calls.Count;
Test((await localReceive.TranslateAsync("Not yet!",default)).Text=="まだです" &&
    localModel.Calls.Count==callsBeforeRules,"standalone not yet is translated without inference");
Test((await localReceive.TranslateAsync("{集合} 4/6 need a healer and dps",default)).Text==
    "{集合} 4/6でヒーラーと火力役を募集しています。" &&
    localModel.Calls.Count==callsBeforeRules,"fixed recruitment keeps template, ratio and both roles");
Test((await localReceive.TranslateAsync("any sch or whm want to try t2 hard mode incursion?",default)).Text==
    "学者か白魔道士で、T2のハードモードインカージョンに行きませんか？" &&
    localModel.Calls.Count==callsBeforeRules,"fixed recruitment keeps tier, mode, activity and alternatives");
localModel.Result=new("箱から一つ作ってください。");
Test((await localReceive.TranslateAsync("please make one from a box",default)).Text==localModel.Result.Text,
    "kanji counter for counted one is accepted");
localModel.Result=new("箱から2個作ってください。");
Test((await localReceive.TranslateAsync("please make one from a box",default)).Text==null,
    "replacing counted one with two is rejected");
localModel.Result=new("いいえ、指輪を買ってからはしていません。");
Test((await localReceive.TranslateAsync("nope not since i bought the ring",default)).Text==localModel.Result.Text,
    "negative and time clause retained");
localModel.Result=new("いいえ、していません。");
Test((await localReceive.TranslateAsync("nope not since i bought the ring",default)).Text==null,
    "missing time clause is rejected even with negation");
localModel.Result=new("4/6ではヒーラーが必要で、火力役の");
Test((await localReceive.TranslateAsync("{集合} 4/6 still need a healer and dps",default)).Text==null,
    "truncated request rejected even when all role names are present");
localModel.Result=new("あと1、2個が必要です。");
Test((await localReceive.TranslateAsync("need 1 or 2 more people",default)).Text==null,
    "people must not become objects");
localModel.Result=new("あと1、2人必要です。");
Test((await localReceive.TranslateAsync("need 1 or 2 more people",default)).Text==localModel.Result.Text,
    "natural Japanese person counter accepted");
localModel.Result=new("T2インカージョンで白魔道士を募集");
Test((await localReceive.TranslateAsync("Need a WHM for T2 hard mode incursion",default)).Text==null,
    "dropped hard mode rejected even with tier and role");
var customReceive=new LocalReceive(localModel,TermProtector.LoadLocal(customized));
int beforeCustomRule=localModel.Calls.Count;
Test((await customReceive.TranslateAsync("any sch or whm want to try t2 hard mode incursion?",default)).Text?
        .Contains("固有のカスタム訳")==true &&
    localModel.Calls.Count==beforeCustomRule,"fixed recruitment uses the active custom dictionary");
localModel.Result=new("訳");
var localLedger=new UsageLedger(Path.Combine(localRoot,"azure-ledger.json"));
var lp=new TranslationPipeline(localReceive,localTerms,new(Path.Combine(localRoot,"local.json")),localLedger,local:true);
var ap=new TranslationPipeline(null,localTerms,new(Path.Combine(localRoot,"azure.json")),localLedger);
var msg=Preprocessor.Prepare("[20:01:02] [1]<Nova> Hello there!",new Settings())!;
Test((await lp.TranslateAsync(msg,0)).Text=="訳" && localLedger.Used==0, "local consumes zero Azure quota");
int modelCalls=localModel.Calls.Count;
Test((await lp.TranslateAsync(msg,0)).Text=="訳" && localModel.Calls.Count==modelCalls &&
    (await ap.TranslateAsync(msg,20000)).Error=="キー未設定", "local cache separate from Azure");
using var stopped=new CancellationTokenSource();
stopped.Cancel();
Test((await lp.TranslateAsync(msg,0,stopped.Token)).Error=="中止" && localModel.Calls.Count==modelCalls,"cancel before cache or model");
var localHttp=new MockLocalHttp();
using var loopbackHttp=new HttpClient(localHttp);
var loop=new LoopbackModelClient(loopbackHttp,new("http://127.0.0.1:18220/v1/chat/completions"),"synthetic");
Test((await loop.TranslateAsync("hello",[],default)).Text=="日本語" && localHttp.Count==1,
    "loopback completion with bearer token");
var wrong=new LoopbackModelClient(loopbackHttp,new("http://example.invalid:18220/v1/chat/completions"),"synthetic");
Test((await wrong.TranslateAsync("hello",[],default)).Text==null && localHttp.Count==1,"non-loopback rejected before request");
localHttp.Body="""{"choices":[{"finish_reason":"length","message":{"content":"途中"}}]}""";
Test((await loop.TranslateAsync("hello",[],default)).Text==null,"incomplete output rejected");
localHttp.Body="""{"choices":[{"finish_reason":"stop","message":{"content":""}}]}""";
Test((await loop.TranslateAsync("hello",[],default)).Text==null,"empty output rejected");
localHttp.Body="{";
Test((await loop.TranslateAsync("hello",[],default)).Text==null,"malformed response safe");
using var missing=new LocalRuntime(Path.Combine(localRoot,"absent"));
Test((await missing.TranslateAsync("hello",[],default)).Text==null,"missing verified assets fail without a request");
var selfSettings=new Settings{Names="Alias, Nova",SelfName="Nova",Texture=new("amber",33)};
Test(selfSettings.IsSelf(new("12:00:00",1,"nOvA","test")) &&
    !selfSettings.IsSelf(new("12:00:00",1,"NovaX","Nova")) &&
    !selfSettings.IsSelf(new("12:00:00",1,"Alias","Nova")) &&
    !(selfSettings with {SelfName=""}).IsSelf(new("12:00:00",1,"Nova","test")) &&
    !(selfSettings with {SelfName="★ Announcer ★"}).IsSelf(new("12:00:00",1,"★ Announcer ★","test")),
    "self is full speaker match only");
selfSettings.Save();
Test(Settings.Load()==selfSettings && selfSettings.OnlyAppearance(selfSettings with {Texture=new("off")}) &&
    selfSettings.Texture?.Mode=="amber","independent appearance persistence");
File.WriteAllText(settingsPath,"""{"Names":"Nova","Texture":{"Mode":"amber","Strength":33}}""");
Test(!Settings.Load().UseAzure && Settings.Load().SelfName=="" &&
    Settings.Load().Texture==new CardTexture("amber",33),"legacy appearance and aliases preserved without guessing self");
sealed class Late(CancellationTokenSource cancel):ITranslator{
 public Task<Translation> TranslateAsync(string text,CancellationToken token){cancel.Cancel();return Task.FromResult(new Translation("late"));}
}

sealed class ThrowingTranslator:ITranslator {
 public Task<Translation> TranslateAsync(string text,CancellationToken token) => throw new Exception("external call forbidden");
}

sealed class MockLocalModel : ILocalModel
{
    public List<string> Calls { get; }=[];
    public IReadOnlyList<string[]> Glossary { get; private set; }=[];
    public Translation Result { get; set; }=new("訳");
    public Task<Translation> TranslateAsync(string text,IReadOnlyList<string[]> glossary,CancellationToken token)
    {
        Calls.Add(text);Glossary=glossary;return Task.FromResult(Result);
    }
}
sealed class MockLocalHttp : HttpMessageHandler
{
    public int Count;
    public string Body="""{"choices":[{"finish_reason":"stop","message":{"content":"日本語"}}]}""";
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        Count++;
        if(request.RequestUri!.Host!="127.0.0.1" || request.Headers.Authorization?.Parameter!="synthetic")
            throw new Exception("unexpected endpoint");
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content=new StringContent(Body) });
    }
}
