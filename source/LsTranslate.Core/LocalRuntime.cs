using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("ReviewProbe")]
namespace LsTranslate.Core;

public sealed class LocalRuntime(string root) : ILocalModel, IDisposable
{
    private readonly SemaphoreSlim startup=new(1);
    private readonly object lifecycle=new();
    private readonly HttpClient http=new(new HttpClientHandler { UseProxy=false, AllowAutoRedirect=false, UseCookies=false })
        { Timeout=Timeout.InfiniteTimeSpan };
    private Process? child;
    private LoopbackModelClient? client;
    private VerifiedAssets? activeAssets;
    private bool disposed;
    private ChildJob? job;
    private int errors;
    public bool NeedsRetry=>errors>0;
    public volatile string State="";
    internal Func<CancellationToken,Task<ILocalModel>>? SimulateStart;
    private ILocalModel? simulated;
    private void Reset()
    {
        lock(lifecycle)
        {
            if(child!=null) { Stop(child);child=null; }
            job?.Dispose();job=null;
            activeAssets?.Dispose();activeAssets=null;
            client=null;simulated=null;
        }
    }

    public async Task<Translation> TranslateAsync(string text,IReadOnlyList<string[]> glossary,CancellationToken token)
    {
        bool entered=false;
        try
        {
            await startup.WaitAsync(token).ConfigureAwait(false);
            entered=true;
            if(disposed) return new(null,"中止");
            if(errors>=2) return new(null,"起動を停止。設定で保存して再試行してください");
            if(child?.HasExited==true) Reset();
            if(client==null && simulated==null)
            {
                State="モデル照合・起動中";
                using var boot=CancellationTokenSource.CreateLinkedTokenSource(token);
                boot.CancelAfter(TimeSpan.FromSeconds(180));
                if(SimulateStart!=null) simulated=await SimulateStart(boot.Token);
                else client=await StartAsync(boot.Token).ConfigureAwait(false);
            }
            State="推論中";
            var result=await (simulated ?? client!).TranslateAsync(text,glossary,token).ConfigureAwait(false);
            if(result.Error!=null)
            {
                if(!token.IsCancellationRequested) errors++;
                Reset();
            }
            else errors=0;
            return result;
        }
        catch(Exception ex)
        {
            if(entered) { Reset(); if(!token.IsCancellationRequested) errors++; }
            if(ex is SetupException setup) return new(null,new SetupIssue(setup.Kind).Text);
            return new(null,token.IsCancellationRequested?"中止":ex is OperationCanceledException ?
                "ローカル起動タイムアウト":"起動失敗。設定で assets を再確認してください");
        }
        finally { if(entered) { State="";startup.Release(); } }
    }

    private async Task<LoopbackModelClient> StartAsync(CancellationToken token)
    {
        if(!OperatingSystem.IsWindows()) throw new IOException();
        if(!VcRuntime.IsReady()) throw new SetupException(SetupFailure.VcRuntime);
        var assets=await Task.Run(()=>LocalAssets.Open(root,AssetManifest.Official,token),token).ConfigureAwait(false);
        string server;
        try
        {
            var launchRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LsTranslate-Local","cpu-sessions-v024");
            server=await Task.Run(()=>assets.CreateLaunch(launchRoot,token),token).ConfigureAwait(false);
            lock(lifecycle)
            {
                if(disposed) throw new OperationCanceledException(token);
                activeAssets=assets;
            }
        }
        catch
        {
            assets.Dispose();
            throw;
        }
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        for(int attempt=0;attempt<3;attempt++)
        {
            deadline.Token.ThrowIfCancellationRequested();
            int port=Port();
            string access=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            var info=new ProcessStartInfo(server)
            {
                UseShellExecute=false,CreateNoWindow=true, WorkingDirectory=Path.GetDirectoryName(server)!,
                RedirectStandardError=true,RedirectStandardOutput=true
            };
            foreach(var key in info.Environment.Keys.Where(k=>k.StartsWith("LLAMA_",StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith("GGML_",StringComparison.OrdinalIgnoreCase)).ToArray())
                info.Environment.Remove(key);
            info.Environment["PATH"]=Environment.SystemDirectory;
            foreach(var arg in new[]{"-m",assets.Model,"--host","127.0.0.1","--port",port.ToString(),
                "-ngl","0","-t","6","-c","2048","-np","1","--jinja","--no-ui","--no-warmup","--api-key",access})
                info.ArgumentList.Add(arg);
            var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int conflict=0;
            void ReadLine(object sender,DataReceivedEventArgs e)
            {
                if(e.Data is not string line) return;
                if(Regex.IsMatch(line,$@"(?i)listening on.*(?:127\.0\.0\.1|localhost):{port}\b")) ready.TrySetResult(true);
                if(Regex.IsMatch(line,@"(?i)address already in use|bind.*fail|couldn.t bind")) Interlocked.Exchange(ref conflict,1);
            }
            Process process=new(){ StartInfo=info, EnableRaisingEvents=true };
            process.ErrorDataReceived+=ReadLine;
            process.OutputDataReceived+=ReadLine;
            process.Exited+=(_,_)=>ready.TrySetResult(false);
            try
            {
                lock(lifecycle)
                {
                    if(disposed) throw new OperationCanceledException(token);
                    if(!process.Start()) throw new IOException();
                    child=process;
                    job=ChildJob.Attach(process);
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                }
                if(await ready.Task.WaitAsync(deadline.Token).ConfigureAwait(false))
                    return new(http,new Uri($"http://127.0.0.1:{port}/v1/chat/completions"),access);
                process.WaitForExit();
                if(conflict==0) throw new IOException();
            }
            catch
            {
                lock(lifecycle)
                {
                    if(ReferenceEquals(child,process)) { Stop(process);child=null; }
                    else if(!disposed) process.Dispose();
                }
                throw;
            }
            lock(lifecycle)
            {
                if(ReferenceEquals(child,process)) { process.Dispose(); child=null;job?.Dispose();job=null; }
            }
        }
        throw new IOException();
    }

    private static int Port()
    {
        var socket=new TcpListener(IPAddress.Loopback,0);
        socket.Start();
        try { return ((IPEndPoint)socket.LocalEndpoint).Port; }
        finally { socket.Stop(); }
    }

    private static void Stop(Process process)
    {
        try { if(!process.HasExited) { process.Kill(); process.WaitForExit(2000); } }
        catch(InvalidOperationException) {}
        catch(System.ComponentModel.Win32Exception) {}
        finally { process.Dispose(); }
    }
    public void Dispose()
    {
        lock(lifecycle)
        {
            if(disposed) return;
            disposed=true;
            http.Dispose();
            Reset();
        }
    }
}

public sealed class MissingLocalModel : ILocalModel
{
    public Task<Translation> TranslateAsync(string text,IReadOnlyList<string[]> glossary,CancellationToken token)
        => Task.FromResult(new Translation(null,"ローカルモデルのフォルダー未設定"));
}
