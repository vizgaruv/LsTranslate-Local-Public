using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("SetupProbe")]

namespace LsTranslate.Core;

internal sealed record AssetFile(string Name,Uri Url,long Bytes,string Sha256);
internal sealed record AssetManifest(AssetFile Model,AssetFile Cpu)
{
    public static AssetManifest Official { get; }=Load();
    public IEnumerable<AssetFile> Files => [Model,Cpu];
    private static AssetManifest Load()
    {
        using var resource=typeof(LocalRuntime).Assembly.GetManifestResourceStream("LsTranslate.Core.local-dependencies.json")!;
        using var manifest=JsonDocument.Parse(resource);
        static AssetFile Read(JsonElement e) => new(e.GetProperty("name").GetString()!,
            new Uri(e.GetProperty("url").GetString()!),e.GetProperty("bytes").GetInt64(),e.GetProperty("sha256").GetString()!);
        return new(Read(manifest.RootElement.GetProperty("model")),Read(manifest.RootElement.GetProperty("cpu")[0]));
    }
}

internal static class LocalAssetPaths
{
    public static string DirectoryPath(string path,bool create=false)
    {
        if(string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
           path.StartsWith(@"\\",StringComparison.Ordinal) || path.StartsWith("//",StringComparison.Ordinal))
            throw new SetupException(SetupFailure.UnsafePath);
        string full=Path.GetFullPath(path);
        string drive=Path.GetPathRoot(full)!;
        if(OperatingSystem.IsWindows() &&
           (drive.Length!=3 || full[drive.Length..].Contains(':') || new DriveInfo(drive).DriveType!=DriveType.Fixed))
            throw new SetupException(SetupFailure.UnsafePath);
        var chain=new Stack<DirectoryInfo>();
        for(DirectoryInfo? part=new(full);part!=null;part=part.Parent) chain.Push(part);
        foreach(var part in chain)
        {
            var attr=Attributes(part.FullName);
            if(attr==null && create)
            {
                Directory.CreateDirectory(part.FullName);
                attr=File.GetAttributes(part.FullName);
            }
            if(attr==null) throw new DirectoryNotFoundException();
            if((attr&FileAttributes.Directory)==0 || (attr&FileAttributes.ReparsePoint)!=0)
                throw new SetupException(SetupFailure.UnsafePath);
        }
        return full;
    }

    public static FileAttributes? Attributes(string file)
    {
        try { return File.GetAttributes(file); }
        catch(FileNotFoundException) { return null; }
        catch(DirectoryNotFoundException) { return null; }
    }

    public static bool FileExists(string file)
    {
        var attr=Attributes(file);
        if(attr==null) return false;
        if((attr&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
            throw new SetupException(SetupFailure.UnsafePath);
        return true;
    }
}

internal sealed class VerifiedAssets(string model,FileStream archive,List<FileStream> files) : IDisposable
{
    private string? launchDirectory;
    public string Model { get; }=model;

    public string CreateLaunch(string parent,CancellationToken token)
    {
        if(launchDirectory!=null) throw new InvalidOperationException();
        parent=LocalAssetPaths.DirectoryPath(parent,create:true);
        string stage=Path.Combine(parent,Guid.NewGuid().ToString("N"));
        if(LocalAssetPaths.Attributes(stage)!=null) throw new IOException();
        LocalAssetPaths.DirectoryPath(stage,create:true);
        launchDirectory=stage;
        archive.Position=0;
        using var zip=new ZipArchive(archive,ZipArchiveMode.Read,leaveOpen:true);
        foreach(var entry in LocalAssets.Entries(zip))
        {
            token.ThrowIfCancellationRequested();
            string target=Path.Combine(stage,entry.Name);
            using(var input=entry.Open())
            using(var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                var buffer=new byte[131072];
                long remaining=entry.Length;
                int count;
                while((count=input.Read(buffer,0,buffer.Length))>0)
                {
                    token.ThrowIfCancellationRequested();
                    if(count>remaining) throw new SetupException(SetupFailure.Integrity);
                    output.Write(buffer,0,count);
                    remaining-=count;
                }
                if(remaining!=0) throw new SetupException(SetupFailure.Integrity);
            }
            using var expected=entry.Open();
            LocalAssets.Check(target,LocalAssets.Hash(expected,token),entry.Length,files,token);
        }
        return Path.Combine(stage,"llama-server.exe");
    }

    public void Dispose()
    {
        foreach(var file in files) file.Dispose();
        if(launchDirectory is not string stage) return;
        launchDirectory=null;
        try
        {
            LocalAssetPaths.DirectoryPath(stage);
            Directory.Delete(stage,true);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException) { }
    }
}

internal static class LocalAssets
{
    public static VerifiedAssets Open(string directory,AssetManifest manifest,CancellationToken token)
    {
        var files=new List<FileStream>();
        try
        {
            string root=LocalAssetPaths.DirectoryPath(directory);
            string model=Path.Combine(root,manifest.Model.Name);
            Check(model,manifest.Model.Sha256,manifest.Model.Bytes,files,token);
            var archive=Check(Path.Combine(root,manifest.Cpu.Name),manifest.Cpu.Sha256,
                manifest.Cpu.Bytes,files,token);
            using var zip=new ZipArchive(archive,ZipArchiveMode.Read,leaveOpen:true);
            var entries=Entries(zip).ToArray();
            if(!entries.Any(e=>e.Name.Equals("llama-server.exe",StringComparison.OrdinalIgnoreCase)))
                throw new SetupException(SetupFailure.Integrity);
            return new(model,archive,files);
        }
        catch
        {
            foreach(var file in files) file.Dispose();
            throw;
        }
    }

    public static IEnumerable<ZipArchiveEntry> Entries(ZipArchive archive)
    {
        if(archive.Entries.Count>256) throw new SetupException(SetupFailure.Integrity);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total=0;
        foreach(var entry in archive.Entries)
        {
            var name=entry.FullName;
            int unixType=(entry.ExternalAttributes>>16)&0xf000;
            if(name!=entry.Name || !Regex.IsMatch(name,@"\A[A-Za-z0-9][A-Za-z0-9_.+ -]{0,126}[A-Za-z0-9]\z") ||
               Regex.IsMatch(name,@"\A(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(?:\.|\z)",RegexOptions.IgnoreCase) ||
               IsAppLocalVc(name) || unixType is not (0 or 0x8000) || (entry.ExternalAttributes&0x410)!=0 || !names.Add(name))
                throw new SetupException(SetupFailure.Integrity);
            if(entry.Length>512*1024*1024 || (total+=entry.Length)>512*1024*1024)
                throw new SetupException(SetupFailure.Integrity);
            yield return entry;
        }
    }

    private static bool IsAppLocalVc(string name) =>
        Regex.IsMatch(name,@"\A(?:msvcp|vcruntime|concrt|vcomp|vcamp|vccorlib)140[^/]*\.dll\z",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    public static FileStream Check(string path,string expected,long? length,List<FileStream> files,CancellationToken token)
    {
        if(!LocalAssetPaths.FileExists(path)) throw new SetupException(SetupFailure.Integrity);
        var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        files.Add(file);
        if((length.HasValue && file.Length!=length) || !Hash(file,token).Equals(expected,StringComparison.OrdinalIgnoreCase))
            throw new SetupException(SetupFailure.Integrity);
        file.Position=0;
        return file;
    }

    public static string Hash(Stream stream,CancellationToken token)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[131072];
        int count;
        while((count=stream.Read(buffer))>0)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(buffer,0,count);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
