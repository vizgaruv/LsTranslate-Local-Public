using System.Diagnostics;
using System.Text.Json;
using LsTranslate.Core;

bool flex=args.Contains("--flex");
args=args.Where(a=>a!="--flex").ToArray();
if (!OperatingSystem.IsWindows() || args.Length is <3 or >4 ||
    (args.Length==4 && args[3]!="--private-translations"))
{
    Console.Error.WriteLine("Usage: LsTranslate-Local-Replay assets cases.json new-results.json [--private-translations] [--flex]");
    return 2;
}

try
{
    string assets=Path.GetFullPath(args[0]);
    string input=CardTexture.LocalPath(Path.GetFullPath(args[1]));
    string output=CardTexture.LocalPath(Path.GetFullPath(args[2]));
    if(File.Exists(output) || new FileInfo(input).Length>524288) return 2;
    using var file=File.OpenRead(input);
    using var json=await JsonDocument.ParseAsync(file);
    var rows=json.RootElement.EnumerateArray().Select(row=>(
        Id:row.GetProperty("id").GetInt32(), Needs:row.GetProperty("needs").GetBoolean(),
        Text:row.GetProperty("source").GetString() ?? throw new InvalidDataException())).ToArray();
    int needed=rows.Count(r=>r.Needs);
    if(!ReplayRules.Accept(flex,rows.Length,needed,rows.Select(r=>r.Id).Distinct().Count())) return 2;

    using var cancelled=new CancellationTokenSource();
    Console.CancelKeyPress+=(_,e)=> { e.Cancel=true; cancelled.Cancel(); };
    using var runtime=new LocalRuntime(assets);
    var translator=new LocalReceive(runtime,TermProtector.LoadLocal());
    var warmup=await runtime.TranslateAsync("The weather is nice today.",[],cancelled.Token);
    if(warmup is not {Text:{Length:>0},Error:null})
    {
        Console.Error.WriteLine("Warm-up failed. Check the prepared assets and model.");
        return 1;
    }
    var results=new List<object>();
    var valid=new List<double>();
    foreach(var row in rows)
    {
        cancelled.Token.ThrowIfCancellationRequested();
        if(!row.Needs)
        {
            results.Add(new {id=row.Id,status="not-required"});
            continue;
        }
        var timer=Stopwatch.StartNew();
        var result=await translator.TranslateAsync(row.Text,cancelled.Token);
        cancelled.Token.ThrowIfCancellationRequested();
        var elapsed=timer.Elapsed.TotalSeconds;
        if(result.Text!=null && result.Error==null) valid.Add(elapsed);
        results.Add(new {id=row.Id,status=result.Error ?? "translated",seconds=Math.Round(elapsed,4),
            translation=args.Length==4 ? result.Text : null});
    }
    valid.Sort();
    double? p95=valid.Count==0 ? null : valid[(int)Math.Ceiling(.95*valid.Count)-1];
    await using(var destination=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        await JsonSerializer.SerializeAsync(destination,new {count=rows.Length,needs=needed,translated=valid.Count,
            errors=needed-valid.Count,p95_seconds=p95,rows=results},new JsonSerializerOptions {WriteIndented=true});
    Console.WriteLine($"{rows.Length}件中、翻訳成功 {valid.Count}/{needed} 件。p95（成功件のみ） {p95:F4} 秒。");
    return valid.Count==needed ? 0 : 1;
}
catch(OperationCanceledException) { Console.Error.WriteLine("中止しました。");return 1; }
catch(Exception) { Console.Error.WriteLine("入力・出力パス、ケース形式、モデルを確認してください。");return 1; }
