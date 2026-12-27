using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace LsTranslate.Core;

// Single UI-dispatcher writer. Only pending entries are retained here.
// The in-memory viewer limit never controls how many records survive on disk.
public sealed class DailyArchive(Func<string> root, Func<DateTimeOffset>? clock = null)
{
    private readonly HashSet<DisplayEntry> pending = [];
    private static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public bool Enabled { get; set; } = true;
    public long Saved { get; private set; }
    public long Finished { get; private set; }
    public long Failures { get; private set; }
    public int Pending => pending.Count;

    internal void Receive(DisplayEntry entry)
    {
        if (!Enabled) return;
        var received = clock?.Invoke() ?? DateTimeOffset.Now;
        string id = Guid.NewGuid().ToString("N");
        bool saved = Append(id, received, entry.Row, "受付", true);
        if (saved) Saved++;
        pending.Add(entry);
        entry.OnComplete = done =>
        {
            pending.Remove(done);
            // A failed receipt may have left a torn line. Include the original
            // again only for a recovery event, with the same id.
            if (Append(id, received, done.Row, saved ? "結果" : "復旧", !saved))
            {
                if (!saved) Saved++;
                Finished++;
            }
        };
    }

    public void CancelPending(bool changingSettings = false)
    {
        foreach (var entry in pending.ToArray())
            entry.Complete(new(null, changingSettings ? "設定変更・中止" : "中止"));
    }

    private bool Append(string id, DateTimeOffset received, DisplayRow row, string kind, bool includeOriginal)
    {
        try
        {
            var path = Path.Combine(LocalExport.Logs(root()),
                "ls-" + received.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".jsonl");
            var data = JsonSerializer.SerializeToUtf8Bytes(new
            {
                ID = id, イベント = kind, 受信日時 = received,
                時刻 = row.Time, LS = row.Channel, 原文 = includeOriginal ? row.Original : null,
                訳文 = row.Japanese, 状態 = row.Status
            }, Options);
            LocalExport.Guard(path);
            // Examine one byte only. Preserve a damaged tail and start a fresh
            // physical line; never load, rewrite or replay old events.
            using var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            if (file.Length > 0)
            {
                file.Seek(-1, SeekOrigin.End);
                if (file.ReadByte() != '\n') file.WriteByte((byte)'\n');
            }
            file.Write(data);
            file.WriteByte((byte)'\n');
            file.Flush(true);
            return true;
        }
        catch (Exception)
        {
            // Do not persist a path, exception message, or any extra user input.
            Failures++;
            return false;
        }
    }
}
