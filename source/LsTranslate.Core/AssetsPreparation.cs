using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;

namespace LsTranslate.Core;

public sealed record AssetProgress(long Received,long Total,string Stage);

public sealed class AssetsPreparation : IDisposable
{
    private readonly AssetManifest manifest;
    private readonly HttpClient http;
    private readonly Func<string,long> freeSpace;
    private readonly bool ownsClient;
    public static long DownloadSize => AssetManifest.Official.Files.Sum(file=>file.Bytes);

    internal AssetsPreparation(AssetManifest manifest,HttpClient http,
        Func<string,long> freeSpace)
    {
        this.manifest=manifest;
        this.http=http;
        this.freeSpace=freeSpace;
    }

    public AssetsPreparation() : this(AssetManifest.Official,new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect=false,UseCookies=false,UseProxy=false,AutomaticDecompression=DecompressionMethods.None
    }) { Timeout=Timeout.InfiniteTimeSpan },
        path=>new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace)
    {
        ownsClient=true;
    }

    public void Dispose()
    {
        if(ownsClient) http.Dispose();
    }

    public static SetupIssue? InspectFolder(string path)
    {
        try
        {
            LocalAssetPaths.DirectoryPath(path);
            return null;
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return SetupIssue.Classify(error);
        }
    }

    public static bool IsPresent(string path)
    {
        try
        {
            string root=LocalAssetPaths.DirectoryPath(path);
            var files=AssetManifest.Official;
            if(!files.Files.All(p=>LocalAssetPaths.FileExists(Path.Combine(root,p.Name)) &&
                new FileInfo(Path.Combine(root,p.Name)).Length==p.Bytes))
                return false;
            using var zip=ZipFile.OpenRead(Path.Combine(root,files.Cpu.Name));
            var entries=LocalAssets.Entries(zip).ToArray();
            return entries.Any(e=>e.Name.Equals("llama-server.exe",StringComparison.OrdinalIgnoreCase));
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidDataException)
        {
            return false;
        }
    }

    public static Task VerifyAsync(string path,CancellationToken token) => Task.Run(()=>
    {
        using var verified=LocalAssets.Open(path,AssetManifest.Official,token);
    },token);

    public Task PrepareAsync(string path,IProgress<AssetProgress>? progress,CancellationToken token) =>
        Task.Run(()=>Prepare(path,progress,token),token);

    private async Task Prepare(string path,IProgress<AssetProgress>? progress,CancellationToken token)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromHours(4));
        token=deadline.Token;
        var parent=LocalAssetPaths.DirectoryPath(Path.GetDirectoryName(path)!,create:true);
        string name=Path.GetFileName(path);
        if(string.IsNullOrEmpty(name) || name is "." or "..") throw new SetupException(SetupFailure.UnsafePath);
        path=Path.Combine(parent,name);
        long total=manifest.Files.Sum(file=>file.Bytes);
        if(PathExists(path))
        {
            progress?.Report(new(0,total,"既存ファイルを照合中"));
            using var verified=LocalAssets.Open(path,manifest,token);
            progress?.Report(new(total,total,"既存ファイルを再利用"));
            return;
        }
        string downloads=LocalAssetPaths.DirectoryPath(path+".setup-downloads",create:true);
        string lockPath=Path.Combine(downloads,"prepare.lock");
        _=LocalAssetPaths.FileExists(lockPath);
        using var gate=new FileStream(lockPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        if(PathExists(path))
        {
            using var verified=LocalAssets.Open(path,manifest,token);
            return;
        }

        long available=freeSpace(parent);
        // Include the new files, a second copy in the final staging set, and capped extraction.
        long staged=manifest.Files.Sum(asset=>
        {
            string partial=Path.Combine(downloads,asset.Name+".part");
            return LocalAssetPaths.FileExists(partial) ? Math.Min(asset.Bytes,new FileInfo(partial).Length) : 0;
        });
        long reserve=1_000_000_000L+total-staged+manifest.Model.Bytes+manifest.Cpu.Bytes+512L*1024*1024;
        if(available<reserve) throw new SetupException(SetupFailure.Space);
        long received=0;
        foreach(var asset in manifest.Files)
        {
            await Download(asset,Path.Combine(downloads,asset.Name+".part"),received,total,progress,token).ConfigureAwait(false);
            received+=asset.Bytes;
        }
        progress?.Report(new(total,total,"モデルとCPU ZIPを照合中"));
        string stage=Path.Combine(parent,".assets-publish-"+Guid.NewGuid().ToString("N"));
        if(PathExists(stage)) throw new IOException("準備フォルダーが競合しました。");
        LocalAssetPaths.DirectoryPath(stage,create:true);
        try
        {
            foreach(var asset in new[]{manifest.Model,manifest.Cpu})
            {
                using var input=OpenVerifiedPart(downloads,asset,token);
                await using var output=new FileStream(Path.Combine(stage,asset.Name),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                await CopyLength(input,output,asset.Bytes,null,token).ConfigureAwait(false);
            }
            using(var verified=LocalAssets.Open(stage,manifest,token)) { }
            token.ThrowIfCancellationRequested();
            LocalAssetPaths.DirectoryPath(parent);
            Directory.Move(stage,path);
        }
        finally
        {
            if(Directory.Exists(stage)) Directory.Delete(stage,true);
        }
        // Remove only exact app-managed files after publishing. A failed cleanup cannot invalidate assets.
        foreach(var asset in manifest.Files)
        {
            string partial=Path.Combine(downloads,asset.Name+".part");
            try { if(LocalAssetPaths.FileExists(partial)) File.Delete(partial); }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException) { }
        }
        progress?.Report(new(total,total,"準備完了"));
    }

    private static bool PathExists(string path) => LocalAssetPaths.Attributes(path)!=null;

    private static FileStream OpenVerifiedPart(string root,AssetFile asset,CancellationToken token)
    {
        var handles=new List<FileStream>();
        try { return LocalAssets.Check(Path.Combine(root,asset.Name+".part"),asset.Sha256,asset.Bytes,handles,token); }
        catch { foreach(var handle in handles) handle.Dispose(); throw; }
    }

    private async Task Download(AssetFile asset,string path,long prior,long total,
        IProgress<AssetProgress>? progress,CancellationToken token)
    {
        _=LocalAssetPaths.FileExists(path);
        await using var file=new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,131072,FileOptions.Asynchronous);
        if(file.Length==asset.Bytes)
        {
            if(LocalAssets.Hash(file,token).Equals(asset.Sha256,StringComparison.OrdinalIgnoreCase)) return;
            file.SetLength(0);
        }
        else if(file.Length>asset.Bytes) file.SetLength(0);
        long start=file.Length;
        using var response=await Request(asset.Url,start,token).ConfigureAwait(false);
        var headers=response.Content.Headers;
        if(headers.ContentEncoding.Count!=0) throw new SetupException(SetupFailure.UnexpectedResponse);
        if(response.StatusCode==HttpStatusCode.OK)
        {
            if(headers.ContentRange!=null || (headers.ContentLength.HasValue && headers.ContentLength!=asset.Bytes))
                throw new SetupException(SetupFailure.UnexpectedResponse);
            // The host ignored Range. Only the managed partial can be reset.
            start=0;
            file.SetLength(0);
        }
        else if(response.StatusCode==HttpStatusCode.PartialContent && start>0)
        {
            var range=headers.ContentRange;
            if(range==null || range.Unit!="bytes" || range.From!=start || range.To!=asset.Bytes-1 ||
               range.Length!=asset.Bytes)
                throw new SetupException(SetupFailure.UnexpectedResponse);
        }
        else throw new SetupException(SetupFailure.HttpStatus,response.StatusCode);
        if(headers.ContentLength.HasValue && headers.ContentLength!=asset.Bytes-start)
            throw new SetupException(SetupFailure.UnexpectedResponse);

        file.Position=start;
        var clock=Stopwatch.StartNew();
        progress?.Report(new(prior+start,total,"ダウンロード中"));
        await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await CopyLength(input,file,asset.Bytes-start,done=>
        {
            if(clock.ElapsedMilliseconds<125) return;
            progress?.Report(new(prior+start+done,total,"ダウンロード中"));
            clock.Restart();
        },token).ConfigureAwait(false);
        await file.FlushAsync(token).ConfigureAwait(false);
        progress?.Report(new(prior+asset.Bytes,total,"SHA256 を照合中"));
        file.Position=0;
        if(!LocalAssets.Hash(file,token).Equals(asset.Sha256,StringComparison.OrdinalIgnoreCase))
        {
            file.SetLength(0);
            throw new SetupException(SetupFailure.Integrity);
        }
    }

    internal static bool AllowedHost(Uri origin,Uri target)
    {
        if(!target.IsAbsoluteUri || target.Scheme!=Uri.UriSchemeHttps || !target.IsDefaultPort ||
           target.UserInfo.Length!=0 || target.Fragment.Length!=0) return false;
        if(string.Equals(origin.IdnHost,target.IdnHost,StringComparison.OrdinalIgnoreCase)) return true;
        return origin.IdnHost switch
        {
            "github.com" => target.IdnHost is "release-assets.githubusercontent.com" or "objects.githubusercontent.com",
            "huggingface.co" => target.IdnHost is "cas-bridge.xethub.hf.co" or "cdn-lfs.huggingface.co"
                or "cdn-lfs-us-1.huggingface.co" or "cdn-lfs.hf.co" or "cdn-lfs-us-1.hf.co" or "us.aws.cdn.hf.co",
            _ => false
        };
    }

    private async Task<HttpResponseMessage> Request(Uri origin,long from,CancellationToken token)
    {
        var uri=origin;
        for(int i=0;i<=8;i++)
        {
            if(!AllowedHost(origin,uri)) throw new SetupException(SetupFailure.Redirect);
            using var request=new HttpRequestMessage(HttpMethod.Get,uri);
            if(from>0) request.Headers.Range=new RangeHeaderValue(from,null);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
            if((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            using(response)
            {
                if(response.Headers.Location is not Uri location)
                    throw new SetupException(SetupFailure.Redirect);
                uri=location.IsAbsoluteUri ? location : new Uri(uri,location);
            }
        }
        throw new SetupException(SetupFailure.Redirect);
    }

    private static async Task CopyLength(Stream input,Stream output,long length,Action<long>? progress,CancellationToken token)
    {
        var buffer=new byte[131072];
        long written=0;
        using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);
        while(true)
        {
            idle.CancelAfter(TimeSpan.FromSeconds(60));
            int count=await input.ReadAsync(buffer.AsMemory(),idle.Token).ConfigureAwait(false);
            if(count==0) break;
            if(count>length-written) throw new SetupException(SetupFailure.UnexpectedResponse);
            await output.WriteAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);
            written+=count;
            progress?.Invoke(written);
        }
        if(written!=length) throw new SetupException(SetupFailure.Interrupted);
    }

}
