using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LsTranslate.Core;

public record Face(string? Family = null, double? Size = null);
public record Appearance(string Theme = "hud", Face? Title = null, Face? Controls = null,
    Face? Speaker = null, Face? Time = null, Face? Original = null, Face? Translation = null)
{
    public Face?[] Rows() => [Title, Controls, Speaker, Time, Original, Translation];
    public static readonly (string Label,int Min,int Max)[] Blocks =
        [("タイトル",12,32),("操作・状態",10,20),("発言者",10,30),("時刻",10,24),("原文",10,36),("訳文",14,36)];
    public static bool Valid(int i,double size) => size >= Blocks[i].Min && size <= Blocks[i].Max;
    public static bool Parse(int i, string text, out double? size)
    {
        size = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!double.TryParse(text.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
            || !Valid(i,n)) return false;
        size = n;
        return true;
    }
    public static bool SafeName(string name) => Regex.IsMatch(name, @"\A[\p{L}\p{M}\p{N} ._()+-]{1,100}\z");
    public static string? Resolve(string? name, ISet<string> installed) =>
        name != null && SafeName(name) && installed.Contains(name) ? name : null;
    public static double Size(int i, Face? face, double fallback) =>
        face?.Size is double n && Valid(i,n) ? n : fallback;
    public static double Legacy(double size) => Valid(5,size) ? size : 21;
}

public record Palette(string Id, string Name, Dictionary<string,string> Colors);
public sealed class Themes
{
    public static readonly string[] Keys = ["Ground","PanelFill","Neon","Heading","ButtonFill","Ink","Usage","SpeakerInk","Muted","Token","Yellow","Signal"];
    static Palette Make(string id,string name,string colors) =>
        new(id,name,Keys.Zip(colors.Split(' ')).ToDictionary(p=>p.First,p=>"#"+p.Second));
    public static readonly Palette[] Builtins = [
        Make("street","A  ELECTRIC STREET  ｜ 黒緑・シアン・黄","020F12 082126 00DED9 53FFF2 E4FF36 101B19 FFC456 5CF8FF B0CCCD 88FF70 FFBE42 FFC553"),
        Make("night","B  NIGHT DISTRICT  ｜ ガンメタ・金","0B0D0F 1B2024 F4AA32 FFD06B 382708 FFD572 FFC14A 59EDFF C6C8BA C1FC59 FF9368 FFAB71"),
        Make("hud","C  HUD SPECTRUM  ｜ 濃紺・氷青・朱橙","040F20 11212F 5BD8FF A1F3FF FFDB39 13190F FF8951 55F3DF B3CCDE 68FC88 FF955F 81E9FF"),
        Make("green","従来  NEON GREEN  ｜ 黒・緑","040A07 0A1510 2BFF88 2BFF88 0A2014 2BFF88 56FF98 22D3EE A1B8A9 54FF8A FFD21F 71FFA9")
    ];
    public List<Palette> Items { get; } = [..Builtins];
    public string Warning { get; private set; } = "";
    public Palette Choose(string? id) => Items.FirstOrDefault(p=>p.Id==id) ?? Builtins[2];
    public static string Folder(string root,bool create)
    {
        if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\") || root.StartsWith("//")) throw new IOException();
        var folder = new DirectoryInfo(Path.Combine(root,"themes"));
        var chain = new Stack<DirectoryInfo>();
        for (var d=folder; d!=null; d=d.Parent) chain.Push(d);
        foreach(var dir in chain)
        {
            LocalExport.Guard(dir.FullName);
            if(create) Directory.CreateDirectory(dir.FullName);
            LocalExport.Guard(dir.FullName);
        }
        return folder.FullName;
    }
    public static double Ratio(string a,string b)
    {
        static double L(string hex)
        {
            double C(int i)
            {
                double v=Convert.ToByte(hex.Substring(i,2),16)/255d;
                return v<=.04045?v/12.92:Math.Pow((v+.055)/1.055,2.4);
            }
            return .2126*C(1)+.7152*C(3)+.0722*C(5);
        }
        double x=L(a), y=L(b);
        return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
    }
    public static bool Readable(Dictionary<string,string> c) =>
        Ratio(c["Ink"],c["ButtonFill"])>=4.5 && Ratio(c["Yellow"],"#111111")>=4.5 &&
        new[]{c["Ground"],c["PanelFill"],"#171204"}.All(bg=>Ratio("#FFFFFF",bg)>=7 &&
            new[]{"Heading","Neon","Usage","SpeakerInk","Muted","Token","Yellow","Signal"}.All(k=>Ratio(c[k],bg)>=4.5));
    static Palette Read(string path)
    {
        LocalExport.Guard(path);
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length is 0 or >16384) throw new InvalidDataException();
        var bytes=new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=2});
        var all=doc.RootElement.EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value.GetString() ?? "");
        if (!all.Remove("id",out var id) || !Regex.IsMatch(id,@"\A[a-z][a-z0-9-]{0,31}\z") ||
            !all.Remove("name",out var name) || !Regex.IsMatch(name,@"\A[\p{L}\p{N} _-]{1,30}\z") || name.Trim()=="" ||
            all.Count!=Keys.Length || !Keys.All(k=>all.TryGetValue(k,out var v) && Regex.IsMatch(v,@"\A#[0-9a-fA-F]{6}\z")))
            throw new JsonException();
        if(!Readable(all)) throw new FormatException();
        return new(id,"追加  "+name+"  / "+id,all);
    }
    public Themes(string root)
    {
        var errors=new HashSet<string>();
        try
        {
            var folder=Folder(root,false);
            if(!Directory.Exists(folder)) return;
            var files=Directory.EnumerateFiles(folder,"*.json").Take(65).ToList();
            if(files.Count>64) { Warning="テーマは64ファイルまで。追加分を無効化しました。"; return; }
            var candidates=new List<Palette>();
            foreach(var path in files.Order(StringComparer.Ordinal))
            {
                try { candidates.Add(Read(path)); }
                catch(InvalidDataException){ errors.Add("空または16KB超過"); }
                catch(FormatException){ errors.Add("コントラスト不足"); }
                catch(IOException){ errors.Add("リンクまたは読取失敗"); }
                catch(Exception){ errors.Add("JSON形式・項目・色指定"); }
            }
            foreach(var group in candidates.GroupBy(p=>p.Id))
                if(group.Count()!=1 || Items.Any(p=>p.Id==group.Key)) errors.Add("ID重複");
                else Items.Add(group.Single());
        }
        catch(Exception){ errors.Add("テーマフォルダーの権限・リンク"); }
        if(errors.Count>0) Warning="一部テーマを除外 ・ "+string.Join("、",errors);
    }
}

// Isolate bad appearance field types from the user's other settings.
public sealed class LookConverter : System.Text.Json.Serialization.JsonConverter<Appearance>
{
    public override Appearance Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
    {
        using var doc=JsonDocument.ParseValue(ref reader);
        try { return doc.RootElement.Deserialize<Appearance>() ?? new(""); }
        catch(JsonException) { return new(""); }
    }
    public override void Write(Utf8JsonWriter writer,Appearance value,JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer,value);
}
