using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LsTranslate.Core;

public enum RawLogState { NoFiles, Empty, Stale, Current }

public sealed class LogWatcher(string folder)
{
    public static Encoding ShiftJis { get; } = GetEncoding();
    private static Encoding GetEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, new DecoderReplacementFallback("\uFFFD"));
    }

    private record Cursor(long Offset, bool SkipPartial, byte[]? Marker=null,long Birth=0);
    private static byte[] Marker(FileStream stream,long offset)
    {
        var bytes=new byte[(int)Math.Min(offset,96)];
        stream.Position=offset-bytes.Length;
        stream.ReadExactly(bytes);
        return bytes;
    }
    // Local fixed volume, BY_HANDLE_FILE_INFORMATION fields 11 and 12.
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file,[Out] uint[] fields);
    private static long Birth(FileStream stream)
    {
        if(!OperatingSystem.IsWindows()) return 0;
        uint[] fields=new uint[13];
        if(!GetFileInformationByHandle(stream.SafeFileHandle,fields)) throw new IOException();
        return ((long)fields[11]<<32)|fields[12];
    }
    private readonly Dictionary<long,Cursor> recent=new();
    private void Remember(Cursor cursor)
    {
        if(cursor.Birth==0) return;
        recent.Remove(cursor.Birth);
        if(recent.Count>=128) recent.Remove(recent.Keys.First());
        recent[cursor.Birth]=cursor;
    }
    public int Oversize {get;private set;}
    private readonly Dictionary<string,Cursor> positions = new(StringComparer.OrdinalIgnoreCase);
    private bool started;
    public int FileCount { get; private set; }
    private long latestLength;
    private DateTime latestWriteUtc;

    public RawLogState State(DateTime utcNow)
    {
        if(FileCount==0) return RawLogState.NoFiles;
        if(latestLength==0) return RawLogState.Empty;
        return utcNow-latestWriteUtc>=TimeSpan.FromMinutes(30) ? RawLogState.Stale : RawLogState.Current;
    }

    private static FileStream Open(string file) =>
        new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public IReadOnlyList<string> Poll()
    {
        var files = new DirectoryInfo(LocalAssetPaths.DirectoryPath(folder)).GetFiles("*.log")
            .Where(f=>(f.Attributes&FileAttributes.ReparsePoint)==0)
            .OrderBy(f=>f.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        var live=files.Select(f=>f.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var stale in positions.Keys.Where(k=>!live.Contains(k)).ToArray()) { Remember(positions[stale]); positions.Remove(stale); }
        FileCount = files.Length;
        var latest = files.MaxBy(f => f.LastWriteTimeUtc);
        if(latest!=null)
        {
            latestLength=latest.Length;
            latestWriteUtc=latest.LastWriteTimeUtc;
        }
        if (!started)
        {
            // Set a cutoff for every existing character, including inactive ones.
            foreach (var file in files)
            {
                using var stream = Open(file.FullName);
                long length = stream.Length;
                stream.Position = Math.Max(0, length - 1);
                positions[file.FullName] = new(length, length > 0 && stream.ReadByte() != '\n',Marker(stream,length),Birth(stream));
            }
            started = true;
            return [];
        }

        if (latest == null) return [];
        string path = latest.FullName;
        using var input = Open(path);
        long end = input.Length;
        var identity=Birth(input);
        if (!positions.TryGetValue(path, out var cursor) || cursor.Birth!=identity)
        {
            if(cursor!=null) Remember(cursor);
            recent.Remove(identity,out cursor);
        }
        if(cursor==null || cursor.Offset > end || cursor.Marker==null || !Marker(input,cursor.Offset).SequenceEqual(cursor.Marker))
            cursor = new(0, false);
        long inputStart=input.Position = cursor.Offset;
        var lines = new List<string>();
        using var bytes = new MemoryStream();
        // Commit only through LF. A split CP932 character is re-read on the next poll.
        for (long i = cursor.Offset; i < Math.Min(end,inputStart+65536) && lines.Count<64; i++)
        {
            int b = input.ReadByte();
            if (b < 0) break;
            if (b != '\n')
            {
                if(!cursor.SkipPartial && bytes.Length<16384) bytes.WriteByte((byte)b);
                else
                {
                    if(!cursor.SkipPartial) Oversize++;
                    cursor=new(i+1,true);
                }
                continue;
            }
            if (!cursor.SkipPartial)
                lines.Add(ShiftJis.GetString(bytes.GetBuffer(), 0, (int)bytes.Length).TrimEnd('\r'));
            bytes.SetLength(0);
            cursor = new(i + 1, false);
        }
        positions[path] = cursor with {Marker=Marker(input,cursor.Offset),Birth=identity};
        return lines;
    }
}
