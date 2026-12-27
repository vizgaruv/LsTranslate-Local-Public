using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Text.Unicode;

namespace LsTranslate.Core;

// Only these five fields supply the chat content of archive events. Speaker and settings are never retained.
public sealed record DisplayRow(
    [property:JsonPropertyName("時刻")] string Time,
    [property:JsonPropertyName("LS")] int Channel,
    [property:JsonPropertyName("原文")] string Original,
    [property:JsonPropertyName("訳文")] string? Japanese,
    [property:JsonPropertyName("状態")] string Status);

public sealed class DisplayEntry
{
    internal Action<DisplayEntry>? OnComplete;
    private bool completed;
    internal DisplayRow Row { get; private set; }
    internal DisplayEntry(ChatLine line) =>
        Row = new(line.Time, line.Channel, line.Body, null, "翻訳待ち");

    public void Complete(Translation result)
    {
        if (completed) return;
        completed = true;
        string status = result.LocalNotice ? (result.Text == null ? "通知・原文" : "通知・定型訳") : result.OriginalOnly ? "翻訳不要" : result.Error switch
        {
            null => result.Text == null ? "未訳" : "翻訳済み",
            "翻訳待ち上限" or "設定変更・中止" or "キー未設定" or "中止" or "タイムアウト" or "翻訳準備エラー" or
            "本日の文字数上限" or "使用量の保存失敗・送信停止" or "用語の復元失敗" or
            "キャッシュ保存失敗" or "応答エラー" or "表示エラー" or "デモ対象外" => result.Error,
            string code when Regex.IsMatch(code, @"\AAzure HTTP [1-5][0-9]{2}\z") => code,
            _ => "翻訳エラー"
        };
        Row = Row with { Japanese = result.Text, Status = status };
        var callback = OnComplete;
        OnComplete = null;
        callback?.Invoke(this);
    }
}

// The UI dispatcher owns the queue. A snapshot contains immutable row values, never controls.
public sealed class DisplayHistory(DailyArchive? archive = null)
{
    public const int MaxRows = 10000;
    private readonly Queue<DisplayEntry> entries = new();
    public int Count => entries.Count;
    public long Dropped { get; private set; }
    public DisplayEntry Add(ChatLine line)
    {
        var entry = new DisplayEntry(line);
        if (Count == MaxRows) { entries.Dequeue(); Dropped++; }
        entries.Enqueue(entry);
        archive?.Receive(entry);
        return entry;
    }
    public DisplayRow[] Snapshot() => entries.Select(e => e.Row).ToArray();
}

public static class LocalExport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    // Validate existing components before creating descendants. Do not follow a
    // redirected export directory or a symbolic link placed at a destination.
    internal static void Guard(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Redirected archive path");
        }
        catch (FileNotFoundException)
        {
            if (new FileInfo(path).LinkTarget != null) throw new IOException();
        }
    }

    private static string Folder(string root, bool daily)
    {
        if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException();
        var dir = new DirectoryInfo(Path.Combine(root, "exports"));
        if (daily) dir = new DirectoryInfo(Path.Combine(dir.FullName, "logs"));
        var stack = new Stack<DirectoryInfo>();
        for (var d = dir; d != null; d = d.Parent) stack.Push(d);
        foreach (var d in stack)
        {
            Guard(d.FullName);
            if (!Directory.Exists(d.FullName)) Directory.CreateDirectory(d.FullName);
            Guard(d.FullName);
        }
        return dir.FullName;
    }

    public static string EnsureProfileRoot(string localAppData)
    {
        if (!Path.IsPathFullyQualified(localAppData)) throw new IOException();
        var guard = CardTexture.LocalPath(Path.Combine(localAppData,"LsTranslate-Local","archive.guard"),createParents:true);
        return Path.GetDirectoryName(guard)!;
    }

    public static string Logs(string root) => Folder(root, true);

    public static string Dictionary(string root, TermProtector? active)
    {
        if (active == null) throw new InvalidOperationException();
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(active.Snapshot(), Options);
        var folder = Folder(root, false);
        var target = Path.Combine(folder, "effective-terms.json");
        Guard(target);
        if (File.Exists(target) && new FileInfo(target).Length == data.Length &&
            File.ReadAllBytes(target).AsSpan().SequenceEqual(data)) return target;

        var part = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        bool created = false;
        try
        {
            using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                output.Write(data);
                output.Flush(true);
            }
            Guard(target);
            File.Move(part, target, overwrite: true);
            created = false;
            return target;
        }
        finally { if (created) File.Delete(part); }
    }

    public static ProcessStartInfo Explorer(string windows, string path, bool select = true)
    {
        if (!Path.IsPathFullyQualified(windows) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException();
        var info = new ProcessStartInfo(Path.Combine(windows, "explorer.exe")) { UseShellExecute = false };
        if (select) info.ArgumentList.Add("/select,");
        info.ArgumentList.Add(path);
        return info;
    }
}
