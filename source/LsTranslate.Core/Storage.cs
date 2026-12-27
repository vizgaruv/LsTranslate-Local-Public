using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LsTranslate.Core;

internal static class Storage
{
    public static T Read<T>(string path) where T : new()
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? throw new JsonException(); }
        catch (FileNotFoundException) { return new(); }
    }

    public static void Write<T>(string path, T data)
    {
        var temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var file=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                JsonSerializer.Serialize(file,data);
            File.Move(temporary,path,true);
        }
        finally { File.Delete(temporary); }
    }
}

public sealed record Settings
{
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LsTranslate-Local");
    private static string FileName => CardTexture.LocalPath(Path.Combine(Folder, "settings.json"));
    public string EncryptedKey { get; init; } = "";
    public string Region { get; init; } = "japaneast";
    public string LogFolder { get; init; } = "";
    public string Names { get; init; } = "";
    public bool Ls1 { get; init; } = true;
    public bool Ls2 { get; init; } = true;
    public bool Topmost { get; init; }
    public bool ShowOriginal { get; init; } = true;
    public bool SaveCache {get;init;} = true;
    public bool SaveDailyLogs { get; init; } = true;
    public double Opacity { get; init; } = 1;
    [System.Text.Json.Serialization.JsonConverter(typeof(LookConverter))]
    public Appearance? Look { get; init; }
    public CardTexture? Texture { get; init; }
    public bool UseAzure { get; init; }
    public string LocalAssets { get; init; } = "";
    private static readonly byte[] KeyPurpose = Encoding.UTF8.GetBytes("LsTranslate-Local/Azure/v1");
    public VoiceOptions Voice { get; init; } = new();
    public string SelfName { get; init; } = "";
    public bool IsSelf(ChatLine line) => !string.IsNullOrWhiteSpace(SelfName) &&
        !line.Speaker.Equals("Announcer",StringComparison.OrdinalIgnoreCase) && line.Speaker != "★ Announcer ★" &&
        string.Equals(SelfName.Trim(),line.Speaker,StringComparison.OrdinalIgnoreCase);
    public bool OnlyAppearance(Settings next) => (this with { Look = next.Look, Voice = next.Voice, Texture = next.Texture, SelfName = next.SelfName, FontSize = next.FontSize }) == next;
    public double FontSize { get; init; } = 21;
    public int DailyLimit { get; init; } = 20000;

    public Settings WithKey(string key) => this with
    {
        EncryptedKey = key.Length == 0 ? "" : Convert.ToBase64String(
            ProtectedData.Protect(Encoding.UTF8.GetBytes(key), KeyPurpose, DataProtectionScope.CurrentUser))
    };

    public string ReadKey() => EncryptedKey.Length == 0 ? "" : Encoding.UTF8.GetString(
        ProtectedData.Unprotect(Convert.FromBase64String(EncryptedKey), KeyPurpose, DataProtectionScope.CurrentUser));

    public static Settings Load()
    {
        var s=Storage.Read<Settings>(FileName);
        if(s.Region==null || s.Names==null || s.SelfName==null || s.LogFolder==null || s.LocalAssets==null ||
           s.EncryptedKey==null || s.Voice==null || s.DailyLimit<0) throw new JsonException();
        return s;
    }
    public static void RetireSettings()=>Retire(FileName);
    public static void Retire(string path)
    {
        path=CardTexture.LocalPath(path);
        if(File.Exists(path)) File.Move(path,path+"."+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"."+Guid.NewGuid().ToString("N")+".bak");
    }
    public void Save() => Storage.Write(FileName, this);
}

public sealed class SentenceCache(string path, string? legacyPath = null,bool persist=true)
{
    private const int MaxEntries=512, MaxBytes=2*1024*1024;
    private readonly Dictionary<string,string> entries = persist ? ReadBounded(path) : new();
    private Queue<string>? order;
    public bool Failed {get;private set;}
    private static Dictionary<string,string> ReadBounded(string source)
    {
        if(File.Exists(source) && new FileInfo(source).Length>MaxBytes) throw new InvalidDataException();
        var map=Storage.Read<Dictionary<string,string>>(source);
        if(map.Count>MaxEntries || map.Values.Any(x=>x==null)) throw new InvalidDataException();
        return map;
    }
    private readonly Dictionary<string,string>? legacy = !persist || legacyPath == null ? null : ReadBounded(legacyPath);
    public static string Normalize(string body) => body.Trim().Normalize();
    public string? Find(string body)
    {
        var key = Normalize(body);
        if (entries.TryGetValue(key, out var hit)) return hit;
        return key.Contains('\n') ? null : legacy?.GetValueOrDefault(key);
    }
    internal string? FindLegacy(string body) => legacy?.GetValueOrDefault(Normalize(body));
    public void Store(string body, string translation)
    {
        if(body.Length+translation.Length>8192) return;
        order ??= new(entries.Keys);
        string key=Normalize(body);
        if(!entries.ContainsKey(key)) order.Enqueue(key);
        entries[key]=translation;
        while(entries.Count>MaxEntries) entries.Remove(order.Dequeue());
        if(!persist || Failed) return;
        try
        {
            while(JsonSerializer.SerializeToUtf8Bytes(entries).Length>MaxBytes)
                for(int i=0;i<64 && order.Count>0;i++) entries.Remove(order.Dequeue());
            Storage.Write(path,entries);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { Failed=true; }
    }
}

public sealed class UsageLedger(string? path, Func<DateOnly>? clock = null)
{
    private DateOnly Today => clock?.Invoke() ?? DateOnly.FromDateTime(DateTime.Now);
    private readonly Dictionary<DateOnly,int> days = path==null ? new() : Storage.Read<Dictionary<DateOnly,int>>(path);
    public int Used { get { lock (days) return days.GetValueOrDefault(Today); } }

    // Commit before dispatch. A timeout cannot tell us whether Azure counted the request.
    public bool TryReserve(int count, int limit)
    {
        lock (days)
        {
            var day = Today;
            int used = days.GetValueOrDefault(day);
            if (path==null || count <= 0 || used < 0 || (long)used + count > limit) return false;
            days[day] = used + count;
            try { Storage.Write(path, days); }
            catch { days[day] = used; throw; }
            return true;
        }
    }
}
