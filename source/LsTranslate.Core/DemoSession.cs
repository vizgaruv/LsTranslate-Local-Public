namespace LsTranslate.Core;

public sealed class DemoSession : ITranslator, IDisposable
{
    private static readonly (string En, string Ja)[] Samples =
    [
        ("Good evening everyone!", "みんな、こんばんは！"),
        ("Is the group ready?", "みんな準備はできた？"),
        ("nerf incirsion", ""),
        ("Venture 53 sync 4/6", ""),
        ("BLU64/DNC32", ""),
        ("hornetneedle", ""),
        ("Thanks for waiting!", "待ってくれてありがとう！"),
        ("集合しました", ""),
        ("{Level Sync} {いりませんか？} 5/6", ""),
        ("(^_^)/", ""),
        ("{バフラウ段丘} Venture 53 sync 5/6 {戦闘中なんです。}", ""),
        ("あと少し need a DD {いりませんか？}", ""),
        ("Nova, shall we go together?", "ノヴァ、一緒に行こうか？")
    ];
    public string Root { get; } = Directory.CreateTempSubdirectory("LsTranslate-Local-Demo-").FullName;
    private string Log => Path.Combine(Root,"synthetic.log");
    public Settings Options { get; }
    private int index;

    public DemoSession()
    {
        Options = new Settings { LogFolder = Root, Names = "Nova", SelfName = "Echo" };
        File.WriteAllText(Log, "[12:00:00] [1]<Echo> Before startup\r\n", LogWatcher.ShiftJis);
    }

    public bool AppendNext()
    {
        if (index >= Samples.Length) return false;
        var extra = index == 0 ? "[12:00:00] Tell ignored\r\n" : "";
        var speaker = index switch { 10 => "Guide", 11 => "demo.name", _ => index % 2 == 0 ? "Echo" : "Luna" };
        var line = $"[12:00:{index+1:00}] [{index%2+1}]<{speaker}> {Samples[index].En}\r\n";
        File.AppendAllText(Log, extra + line + (index == 6 ? line : ""), LogWatcher.ShiftJis);
        index++;
        return true;
    }

    public async Task<Translation> TranslateAsync(string text, CancellationToken token)
    {
        await Task.Delay(240, token);
        foreach (var sample in Samples)
            if (sample.En == text && sample.Ja.Length > 0) return new(sample.Ja);
        // Echo protected tokens so that the real Restore path produces the visible terms.
        if (text.StartsWith("ZXQ", StringComparison.Ordinal)) return new(text.Replace("need a DD","アタッカーを募集中"));
        return new(null, "デモ対象外");
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
