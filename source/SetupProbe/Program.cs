using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using LsTranslate.Core;

int count=0;
void Check(bool condition,string name)
{
    if(!condition) throw new Exception(name);
    Console.WriteLine($"PASS SETUP {++count} {name}");
}
async Task<bool> Reject(Func<Task> act)
{
    try { await act(); return false; }
    catch(Exception error) when(error is IOException or InvalidDataException) { return true; }
}
async Task<SetupIssue> Failure(Func<Task> act)
{
    try { await act(); }
    catch(Exception error) when(error is IOException or HttpRequestException or InvalidDataException)
    { return SetupIssue.Classify(error); }
    throw new Exception("Expected a setup failure.");
}
string temp=Directory.CreateTempSubdirectory().FullName;
try
{
    string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    byte[] Zip(string entry)
    {
        using var data=new MemoryStream();
        using(var archive=new ZipArchive(data,ZipArchiveMode.Create,true))
        using(var stream=archive.CreateEntry(entry).Open()) stream.Write(new byte[]{1,2,3});
        return data.ToArray();
    }
    byte[] model=Encoding.UTF8.GetBytes("synthetic-model");
    byte[] zip=Zip("llama-server.exe");
    AssetFile FileSpec(string name,byte[] bytes) => new(name,new Uri("https://github.com/"+name),bytes.Length,Hash(bytes));
    var specs=new AssetManifest(FileSpec("tiny.gguf",model),FileSpec("cpu.zip",zip));
    var http=new Fake(new(){{"tiny.gguf",model},{"cpu.zip",zip}});
    using var client=new HttpClient(http);
    var setup=new AssetsPreparation(specs,client,_=>long.MaxValue);
    string assets=Path.Combine(temp,"assets");
    var paused=Path.Combine(temp,"assets.setup-downloads");
    Directory.CreateDirectory(paused);
    File.WriteAllBytes(Path.Combine(paused,"tiny.gguf.part"),model[..3]);
    await setup.PrepareAsync(assets,null,default);
    Check(http.Starts.SequenceEqual(new long?[]{3,null}),"precise Range resumes a partial file");
    Check(File.ReadAllBytes(Path.Combine(assets,"tiny.gguf")).SequenceEqual(model) &&
        File.ReadAllBytes(Path.Combine(assets,"cpu.zip")).SequenceEqual(zip) && !Directory.Exists(Path.Combine(assets,"cpu")),"verified set published");
    await setup.PrepareAsync(assets,null,default);
    Check(http.Starts.Count==2,"existing verified assets use zero HTTP");
    Directory.CreateDirectory(Path.Combine(temp,"bad"));
    string kept=Path.Combine(temp,"bad","keep.txt");
    File.WriteAllText(kept,"keep");
    Check(await Reject(()=>setup.PrepareAsync(Path.Combine(temp,"bad"),null,default)) &&
        File.ReadAllText(kept)=="keep","occupied invalid destination preserved");
    var low=new AssetsPreparation(specs,client,_=>0);
    Check(await Reject(()=>low.PrepareAsync(Path.Combine(temp,"low"),null,default)) && http.Starts.Count==2,"low capacity stops before HTTP");
    string fallback=Path.Combine(temp,"fallback");
    Directory.CreateDirectory(fallback+".setup-downloads");
    File.WriteAllBytes(Path.Combine(fallback+".setup-downloads","tiny.gguf.part"),model[..4]);
    http.IgnoreRange=true;
    await setup.PrepareAsync(fallback,null,default);
    Check(File.ReadAllBytes(Path.Combine(fallback,"tiny.gguf")).SequenceEqual(model),"200 from Range restarts safely");
    Check(File.ReadAllText(kept)=="keep" && File.Exists(Path.Combine(fallback,"cpu.zip")),"alternate location prepared without touching damaged assets");
    http.IgnoreRange=false;
    string wrong=Path.Combine(temp,"wrong");
    Directory.CreateDirectory(wrong+".setup-downloads");
    File.WriteAllBytes(Path.Combine(wrong+".setup-downloads","tiny.gguf.part"),model[..4]);
    http.BadRange=true;
    Check(await Reject(()=>setup.PrepareAsync(wrong,null,default)) && !Directory.Exists(wrong),"false Content-Range rejected");
    http.BadRange=false;
    http.Files["tiny.gguf"]=new byte[model.Length];
    string corrupt=Path.Combine(temp,"corrupt");
    Check(await Reject(()=>setup.PrepareAsync(corrupt,null,default)) && !Directory.Exists(corrupt),"correct length with wrong digest never publishes");
    http.Files["tiny.gguf"]=model;
    var unsafeZip=Zip("../escape.exe");
    http.Files["cpu.zip"]=unsafeZip;
    var unsafeSetup=new AssetsPreparation(specs with { Cpu=FileSpec("cpu.zip",unsafeZip) },client,_=>long.MaxValue);
    Check(await Reject(()=>unsafeSetup.PrepareAsync(Path.Combine(temp,"escape"),null,default)) &&
        !File.Exists(Path.Combine(temp,"escape.exe")),"ZIP traversal blocked after integrity check");
    byte[] invalidZip=[0,1,2,3,4,5];
    http.Files["cpu.zip"]=invalidZip;
    var invalidSetup=new AssetsPreparation(specs with { Cpu=FileSpec("cpu.zip",invalidZip) },client,_=>long.MaxValue);
    string invalid=Path.Combine(temp,"invalid-zip");
    Check(await Reject(()=>invalidSetup.PrepareAsync(invalid,null,default)) && !Directory.Exists(invalid),
        "malformed archive never publishes");
    http.Files["cpu.zip"]=zip;
    using var cts=new CancellationTokenSource();
    string interrupted=Path.Combine(temp,"interrupted");
    http.Next=new HttpResponseMessage(HttpStatusCode.OK) { Content=new StreamContent(new PauseStream(model[..4],cts)) };
    bool cancelled=false;
    try { await setup.PrepareAsync(interrupted,null,cts.Token); }
    catch(OperationCanceledException) { cancelled=true; }
    Check(cancelled && !Directory.Exists(interrupted) &&
        new FileInfo(Path.Combine(interrupted+".setup-downloads","tiny.gguf.part")).Length==4,"cancellation keeps only the resumable partial");
    int bounce=http.Starts.Count;
    await setup.PrepareAsync(interrupted,null,default);
    Check(http.Starts[bounce]==4,"cancelled download resumes at its on-disk offset");
    string blocked=Path.Combine(temp,"blocked");
    http.Next=new HttpResponseMessage(HttpStatusCode.Redirect);
    http.Next.Headers.Location=new Uri("https://example.invalid/secret");
    int requests=http.Starts.Count;
    Check(await Reject(()=>setup.PrepareAsync(blocked,null,default)) && http.Starts.Count==requests+1,
        "cross-origin hostile redirect rejected before following");
    Check(AssetsPreparation.AllowedHost(new("https://huggingface.co/pinned"),new("https://cas-bridge.xethub.hf.co/a")) &&
        AssetsPreparation.AllowedHost(new("https://github.com/pinned"),new("https://release-assets.githubusercontent.com/a")) &&
        !AssetsPreparation.AllowedHost(new("https://github.com/pinned"),new("http://release-assets.githubusercontent.com/a")) &&
        !AssetsPreparation.AllowedHost(new("https://github.com/pinned"),new("https://release-assets.githubusercontent.com:444/a")),
        "only supported HTTPS CDN hosts and port allowed");
    string locked=Path.Combine(temp,"locked");
    Directory.CreateDirectory(locked+".setup-downloads");
    using(var file=new FileStream(Path.Combine(locked+".setup-downloads","prepare.lock"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
        Check(await Reject(()=>setup.PrepareAsync(locked,null,default)),"second preparation cannot take the same lock");
    string linked=Path.Combine(temp,"linked");
    Directory.CreateSymbolicLink(linked,assets);
    Check(await Reject(()=>setup.PrepareAsync(linked,null,default)) && !LogFolderDiscovery.IsUsable(linked),
        "linked asset and log roots rejected");
    string legacy=Path.Combine(assets,"cpu");
    Directory.CreateDirectory(legacy);
    string extra=Path.Combine(legacy,"vcruntime140.dll");
    File.WriteAllBytes(extra,[0]);
    int beforeLegacy=http.Starts.Count;
    await setup.PrepareAsync(assets,null,default);
    var launchRoot=Path.Combine(temp,"launches");
    string launched;
    using(var verified=LocalAssets.Open(assets,specs,default))
    {
        launched=verified.CreateLaunch(launchRoot,default);
        Check(File.Exists(extra) && http.Starts.Count==beforeLegacy && File.Exists(launched) &&
            !File.Exists(Path.Combine(Path.GetDirectoryName(launched)!,"vcruntime140.dll")),
            "legacy assets reused without transfer or loading app-local VC");
    }
    Check(!File.Exists(launched) && File.ReadAllBytes(extra).SequenceEqual(new byte[]{0}),
        "launch cleanup retains original legacy folder");
    var appLocal=Zip("msvcp140.dll");
    http.Files["cpu.zip"]=appLocal;
    var injected=new AssetsPreparation(specs with {Cpu=FileSpec("cpu.zip",appLocal)},client,_=>long.MaxValue);
    Check(await Reject(()=>injected.PrepareAsync(Path.Combine(temp,"app-local-zip"),null,default)),
        "app-local VC in an archive is rejected before launch");
    http.Files["cpu.zip"]=zip;
    var sample=new SampleModel();
    Check((await SetupDecision.SampleAsync(sample,new(new()),default)).Text=="門で会いましょう。" &&
        sample.Input==SetupDecision.SampleText,"fixed sample goes through production local receiver");
    sample.Result=new(null,"mock offline");
    Check((await SetupDecision.SampleAsync(sample,new(new()),default)).Error=="mock offline",
        "sample failure remains a failure");
    string folder=Path.Combine(temp,"one","chatlogs"), second=Path.Combine(temp,"two","chatlogs");
    Directory.CreateDirectory(folder); Directory.CreateDirectory(second);
    Check(LogFolderDiscovery.Candidates(folder,[second,folder,Path.Combine(temp,"absent")]).SequenceEqual([folder,second]),
        "existing choice first, duplicate paths removed, empty chatlogs allowed");
    Check(LogFolderDiscovery.Candidates("",[]).Count==0,"no candidates prompts manual selection");
    Check(!LogFolderDiscovery.IsUsable("relative"),"relative log paths rejected");
    Check(!SetupDecision.NeedsWizard(new Settings{UseAzure=true},false,false) &&
        !SetupDecision.NeedsWizard(new Settings(),true,true) &&
        SetupDecision.NeedsWizard(new Settings(),true,false),"first-run gate excludes Azure and complete local setup");
    var officialModel=specs.Model with { Url=new Uri("https://huggingface.co/tencent/pinned/tiny.gguf") };
    using var cdnSetup=new AssetsPreparation(specs with { Model=officialModel },client,_=>long.MaxValue);
    string cdn=Path.Combine(temp,"cdn");
    Directory.CreateDirectory(cdn+".setup-downloads");
    File.WriteAllBytes(Path.Combine(cdn+".setup-downloads","tiny.gguf.part"),[]);
    http.Next=new HttpResponseMessage(HttpStatusCode.Found);
    http.Next.Headers.Location=new Uri("https://us.aws.cdn.hf.co/tiny.gguf?fixture=token");
    int startCdn=http.Hosts.Count;
    await cdnSetup.PrepareAsync(cdn,null,default);
    Check(http.Hosts.Skip(startCdn).Take(2).SequenceEqual(["huggingface.co","us.aws.cdn.hf.co"]) &&
        http.Starts.Skip(startCdn).Take(2).All(start=>start==null) &&
        File.ReadAllBytes(Path.Combine(cdn,"tiny.gguf")).SequenceEqual(model),"official 302 to AWS CDN resumes zero-byte partial");
    var origin=officialModel.Url;
    Check(!AssetsPreparation.AllowedHost(origin,new("http://us.aws.cdn.hf.co/tiny.gguf")) &&
        !AssetsPreparation.AllowedHost(origin,new("https://us.aws.cdn.hf.co:444/tiny.gguf")) &&
        !AssetsPreparation.AllowedHost(origin,new("https://us.aws.cdn.hf.co.example.invalid/tiny.gguf")) &&
        !AssetsPreparation.AllowedHost(origin,new("https://x.us.aws.cdn.hf.co/tiny.gguf")) &&
        !AssetsPreparation.AllowedHost(specs.Cpu.Url,new("https://us.aws.cdn.hf.co/tiny.gguf")),
        "AWS CDN exception is exact host, TLS, standard port and HF origin only");

    Check(AssetsPreparation.InspectFolder(Path.Combine(temp,"missing"))?.Kind==SetupFailure.MissingFolder &&
        AssetsPreparation.InspectFolder(linked)?.Kind==SetupFailure.UnsafePath &&
        AssetsPreparation.InspectFolder(assets)==null,"folder inspection distinguishes missing, unsafe and valid roots");
    Check((await Failure(()=>AssetsPreparation.VerifyAsync(Path.Combine(temp,"missing"),default))).Kind==SetupFailure.MissingFolder &&
        (await Failure(()=>AssetsPreparation.VerifyAsync(fallback,default))).Kind==SetupFailure.Integrity,
        "existing verification distinguishes absent and incomplete assets");
    Check((await Failure(()=>low.PrepareAsync(Path.Combine(temp,"low-again"),null,default))).Kind==SetupFailure.Space,
        "insufficient space has a dedicated failure");
    http.Next=new HttpResponseMessage(HttpStatusCode.Found);
    http.Next.Headers.Location=new Uri("https://outside.invalid/tiny.gguf?never-show=secret");
    var denied=await Failure(()=>cdnSetup.PrepareAsync(Path.Combine(temp,"denied"),null,default));
    Check(denied.Kind==SetupFailure.Redirect && !denied.Text.Contains("secret") && !denied.Text.Contains("outside.invalid"),
        "redirect failure text hides the destination and query");
    http.Next=new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { ReasonPhrase="Secret upstream detail" };
    var httpFailure=await Failure(()=>cdnSetup.PrepareAsync(Path.Combine(temp,"http"),null,default));
    Check(httpFailure.Kind==SetupFailure.HttpStatus && httpFailure.HttpCode==503 &&
        httpFailure.Text.Contains("503") && !httpFailure.Text.Contains("Secret"),"HTTP failure shows only the numeric code");
    http.Error=new HttpRequestException("stream closed while reading secret URL");
    var net=await Failure(()=>cdnSetup.PrepareAsync(Path.Combine(temp,"network"),null,default));
    Check(net.Kind==SetupFailure.Network && !net.Text.Contains("secret"),"network errors use a fixed message");
    http.Next=new HttpResponseMessage(HttpStatusCode.OK) { Content=new StreamContent(new ShortStream(model[..4])) };
    Check((await Failure(()=>cdnSetup.PrepareAsync(Path.Combine(temp,"truncated"),null,default))).Kind==SetupFailure.Interrupted,
        "truncated body has a resumable interruption message");
    Check(new SetupIssue(SetupFailure.VcRuntime).Text.Contains("再検査"),"missing VC diagnosis points to setup and recheck");
    Check(VcRuntime.Accepts(true,"v14.44.35211.0",_=>new(14,44)) &&
        VcRuntime.Accepts(true,"14.50.1.0",_=>new(14,50)),"installed compatible or newer x64 versions accepted");
    Check(!VcRuntime.Accepts(false,"14.50.1.0",_=>new(14,50)) &&
        !VcRuntime.Accepts(true,"14.43.1.0",_=>new(14,50)) &&
        !VcRuntime.Accepts(true,"14.50.1.0",name=>name=="vcruntime140_1.dll" ? null : new(14,50)) &&
        !VcRuntime.Accepts(true,"14.50.1.0",_=>new(14,40)),"missing registration, older and incomplete CRT rejected");
    byte[] fixture=[4,5,6];
    string installer=Path.Combine(temp,"installer.exe");
    File.WriteAllBytes(installer,fixture);
    AssetFile installerPin=FileSpec("installer.exe",fixture);
    Check(VcRuntime.VerifyInstaller(installer,installerPin,_=>true,default)==InstallerCheck.Verified &&
        VcRuntime.VerifyInstaller(installer,installerPin,_=>false,default)==InstallerCheck.SignatureUnverified,
        "installer hash and signature are both required");
    File.WriteAllBytes(installer,[0,0,0]);
    Check(VcRuntime.VerifyInstaller(installer,installerPin,_=>throw new Exception("signature should not run"),default)==InstallerCheck.WrongFile,
        "same-size altered installer is rejected before signature checking");
    Check(SetupIssue.Classify(new OperationCanceledException(),true).Kind==SetupFailure.Cancelled &&
        SetupIssue.Classify(new OperationCanceledException()).Kind==SetupFailure.TimedOut,
        "cancellation and timeout have separate messages");

    string raw=Path.Combine(temp,"raw-logs");
    Directory.CreateDirectory(raw);
    File.WriteAllText(Path.Combine(raw,"support.zip"),"synthetic");
    var watcher=new LogWatcher(raw);
    var now=DateTime.UtcNow;
    Check(watcher.Poll().Count==0 && watcher.State(now)==RawLogState.NoFiles,"a support ZIP is not a raw log");
    string log=Path.Combine(raw,"character.log");
    File.WriteAllText(log,"");
    Check(watcher.Poll().Count==0 && watcher.State(now)==RawLogState.Empty,"empty latest raw log is identified");
    File.AppendAllText(log,"new synthetic line\n");
    File.SetLastWriteTimeUtc(log,now.AddMinutes(-31));
    Check(watcher.Poll().Single()=="new synthetic line" && watcher.State(now)==RawLogState.Stale,
        "age is a hint and does not block new lines");
    string moved=Path.Combine(temp,"new-output");
    Directory.CreateDirectory(moved);
    string fresh=Path.Combine(moved,"character.log");
    File.WriteAllText(fresh,"previous line\n");
    File.SetLastWriteTimeUtc(fresh,now);
    var newWatcher=new LogWatcher(moved);
    Check(newWatcher.Poll().Count==0 && newWatcher.State(now)==RawLogState.Current,"new folder starts at its own end");
    File.AppendAllText(fresh,"new line\n");
    Check(newWatcher.Poll().Single()=="new line","log folder switch reads appends without replaying old lines");

}
finally { Directory.Delete(temp,true); }

sealed class Fake(Dictionary<string,byte[]> files) : HttpMessageHandler
{
    public Dictionary<string,byte[]> Files => files;
    public List<long?> Starts { get; }=[];
    public List<string> Hosts { get; }=[];
    public bool IgnoreRange { get; set; }
    public bool BadRange { get; set; }
    public HttpResponseMessage? Next { get; set; }
    public HttpRequestException? Error { get; set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        long? start=request.Headers.Range?.Ranges.Single().From;
        Starts.Add(start);
        Hosts.Add(request.RequestUri!.IdnHost);
        if(Error is {} error) { Error=null; throw error; }
        if(Next is {} responseOverride) { Next=null; return Task.FromResult(responseOverride); }
        byte[] bytes=files[request.RequestUri!.Segments.Last()];
        if(start.HasValue && !IgnoreRange)
        {
            var response=new HttpResponseMessage(HttpStatusCode.PartialContent){Content=new ByteArrayContent(bytes[(int)start.Value..])};
            response.Content.Headers.ContentRange=new ContentRangeHeaderValue(start.Value+(BadRange?1:0),bytes.Length-1,bytes.Length);
            return Task.FromResult(response);
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)});
    }
}

sealed class ShortStream(byte[] contents) : MemoryStream(contents)
{
    public override bool CanSeek => false;
}

sealed class PauseStream(byte[] prefix,CancellationTokenSource cancel) : MemoryStream(prefix)
{
    public override bool CanSeek => false;
    public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancellationToken=default)
    {
        if(Position<Length) return base.ReadAsync(buffer,cancellationToken);
        cancel.Cancel();
        return ValueTask.FromCanceled<int>(cancellationToken);
    }
}

sealed class SampleModel : ILocalModel
{
    public string? Input { get; private set; }
    public Translation Result { get; set; }=new("門で会いましょう。");
    public Task<Translation> TranslateAsync(string text,IReadOnlyList<string[]> glossary,CancellationToken token)
    {
        Input=text;
        return Task.FromResult(Result);
    }
}
