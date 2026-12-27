using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace LsTranslate.Core;

public sealed class TermProtector
{
    private readonly Dictionary<string, string> terms;
    private readonly Regex matches;
    private readonly TermProtector? priorUserTerms;
    private static readonly Dictionary<string,string> Jobs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["WAR"]="戦士", ["MNK"]="モンク", ["WHM"]="白魔道士", ["BLM"]="黒魔道士",
        ["RDM"]="赤魔道士", ["THF"]="シーフ", ["PLD"]="ナイト", ["DRK"]="暗黒騎士",
        ["BST"]="獣使い", ["BRD"]="吟遊詩人", ["RNG"]="狩人", ["SAM"]="侍",
        ["NIN"]="忍者", ["DRG"]="竜騎士", ["SMN"]="召喚士", ["BLU"]="青魔道士",
        ["COR"]="コルセア", ["PUP"]="からくり士", ["DNC"]="踊り子", ["SCH"]="学者",
        ["GEO"]="風水士", ["RUN"]="魔導剣士"
    };

    private static Dictionary<string,string> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
        var result = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            if (p.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.Name) ||
                string.IsNullOrWhiteSpace(p.Value.GetString()) || !result.TryAdd(p.Name, p.Value.GetString()!))
                throw new JsonException();
        }
        return result;
    }

    private static string Resource(string name)
    {
        using var reader = new StreamReader(typeof(TermProtector).Assembly
            .GetManifestResourceStream("LsTranslate.Core." + name)!);
        return reader.ReadToEnd();
    }

    // Freeze the v3 behavior for legacy-cache comparison. Never scan old messages.
    private static readonly Lazy<TermProtector> Legacy = new(() => new(Parse(Resource("jobs-base.json")), false));

    public static TermProtector Load(string? file = null)
    {
        var defaults = Resource("jobs-base.json");
        if (file != null && !File.Exists(file))
        {
            using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new StreamWriter(stream);
            writer.Write(defaults);
        }
        // Preserve intentional v3 deletions. Add only the v4 layer in memory.
        var entries = Parse(file == null ? defaults : File.ReadAllText(file));
        var prior = file == null ? null : new TermProtector(entries, false);
        foreach (var term in Parse(Resource("party.json"))) entries.TryAdd(term.Key, term.Value);
        return new(entries, true, prior);
    }

    private static string PublicDefaults() => JsonSerializer.Serialize(Load().Snapshot());

    private static void Backup(string path)
    {
        if(File.Exists(path))
            File.Copy(path,path+"."+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"."+Guid.NewGuid().ToString("N")+".bak",false);
    }

    public static TermProtector LoadLocal(string? file = null)
    {
        string defaults = PublicDefaults();
        if (file == null) return new TermProtector(Parse(defaults));
        file = CardTexture.LocalPath(file);
        if (!File.Exists(file))
        {
            using var stream = new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            using var writer = new StreamWriter(stream);
            writer.Write(defaults);
        }
        return Load(file);
    }

    public static int MergeLocalDefaults(string destination)
    {
        destination = CardTexture.LocalPath(destination);
        var current=File.Exists(destination) ? Parse(File.ReadAllText(destination)) :
            new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        int before=current.Count;
        foreach(var term in Parse(PublicDefaults())) current.TryAdd(term.Key,term.Value);
        _=new TermProtector(current);
        if (current.Count!=before) { Backup(destination); Storage.Write(destination,current); }
        return current.Count-before;
    }

    public static void Import(string input,string destination)
    {
        input=CardTexture.LocalPath(input);
        destination=CardTexture.LocalPath(destination);
        using var file=new FileStream(input,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(file.Length>65536) throw new IOException();
        using var reader=new StreamReader(file,new System.Text.UTF8Encoding(false,true),false);
        var entries=Parse(reader.ReadToEnd().TrimStart('\uFEFF'));
        if(entries.Count>1000 || entries.Any(x=>x.Key.Length>128 || x.Value.Length>256 || x.Key.Any(char.IsControl) || x.Value.Any(char.IsControl))) throw new IOException();
        var current=File.Exists(destination)?Parse(File.ReadAllText(destination)):Parse(PublicDefaults());
        foreach(var pair in entries) current.TryAdd(pair.Key,pair.Value);
        if(current.Count>1500 || JsonSerializer.SerializeToUtf8Bytes(current).Length>262144) throw new IOException();
        _=new TermProtector(current);
        Backup(destination);
        Storage.Write(destination,current);
    }

    public TermProtector(Dictionary<string,string> entries) : this(entries, true) {}

    private TermProtector(Dictionary<string,string> entries, bool levels, TermProtector? prior = null)
    {
        priorUserTerms = prior;
        terms = new(entries, StringComparer.OrdinalIgnoreCase);
        if (terms.Any(p => string.IsNullOrWhiteSpace(p.Key) || string.IsNullOrWhiteSpace(p.Value)))
            throw new JsonException();
        var pattern = Preprocessor.Template;
        if (terms.Count > 0)
            pattern += @"|(?<![a-z0-9_])(?:" + string.Join('|', terms.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape)) + @")(?![a-z0-9_])";
        if (levels)
        {
            // Keep both levels and the slash in one token. Explicit dictionary matches win.
            string job = "(?:" + string.Join('|', Jobs.Keys) + ")[1-9][0-9]?";
            pattern += $@"|(?<![a-z0-9_])(?<main>{job})(?:/(?<sub>{job}))?(?![a-z0-9_])";
        }
        // Only the live protector masks non-ASCII text. Legacy comparisons must
        // reproduce the old payload so mixed-language cache entries cannot leak through.
        if (levels) pattern += @"|(?<local>[^\x00-\x7F]+)";
        matches = new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private string ResolveLevel(string value)
    {
        if (terms.TryGetValue(value, out var custom)) return custom;
        var job = value[..3];
        return terms.GetValueOrDefault(job, Jobs[job]) + value[3..];
    }

    internal Dictionary<string,string> Snapshot() => new(terms, StringComparer.OrdinalIgnoreCase);

    public ProtectedText Protect(string body)
    {
        var replacements = new List<string>();
        var prefix = "ZXQ";
        while (body.Contains(prefix, StringComparison.OrdinalIgnoreCase)) prefix += "X";
        string payload = matches.Replace(body, m =>
        {
            if (m.Groups["local"].Success) replacements.Add(m.Value);
            else if (m.Groups["main"].Success)
            {
                string value = ResolveLevel(m.Groups["main"].Value);
                if (m.Groups["sub"].Success) value += "/" + ResolveLevel(m.Groups["sub"].Value);
                replacements.Add(value);
            }
            else replacements.Add(m.Value.StartsWith('{') ? m.Value : terms[m.Value]);
            return $"{prefix}{replacements.Count}QXZ";
        });
        return new(payload, prefix, replacements);
    }

    // v3 stored no signature. Accept a custom legacy hit only if its v3 protection
    // is identical and the saved result contains every current custom rendering.
    internal bool CanReuseCustom(string body, ProtectedText current, string hit)
    {
        if (priorUserTerms == null || current.Values.Count == 0) return false;
        var prior = priorUserTerms.Protect(body);
        return prior.Payload == current.Payload && prior.Values.SequenceEqual(current.Values)
            && current.Values.All(value => hit.Contains(value, StringComparison.Ordinal));
    }

    internal static string CacheKey(string body, ProtectedText current)
    {
        var normalized = SentenceCache.Normalize(body);
        var previous = Legacy.Value.Protect(body);
        if (previous.Payload == current.Payload && previous.Values.SequenceEqual(current.Values))
            return normalized;
        var signature = JsonSerializer.SerializeToUtf8Bytes(new { Body = normalized, current.Payload, current.Values });
        // A real single-line log body cannot contain a newline.
        return "v4\n" + Convert.ToHexString(SHA256.HashData(signature));
    }
}

public record ProtectedText(string Payload, string Prefix, IReadOnlyList<string> Values)
{
    // Never display or cache a translation that lost or duplicated a protected span.
    public string Restore(string translated)
    {
        var seen = new HashSet<int>();
        string result = Regex.Replace(translated, Prefix + @"([0-9]+)QXZ", m =>
        {
            if (!int.TryParse(m.Groups[1].Value, out int i) || i < 1 || i > Values.Count || !seen.Add(i))
                throw new InvalidDataException();
            return Values[i - 1];
        }, RegexOptions.IgnoreCase);
        return seen.Count == Values.Count ? result : throw new InvalidDataException();
    }
}
