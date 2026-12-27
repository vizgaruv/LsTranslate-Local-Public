using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace LsTranslate.Core;

public sealed record CardTexture(string Mode = "off", int Strength = 12, string? File = null)
{
    public const int MaxStrength = 100;
    public const int MaxBytes = 8 * 1024 * 1024;
    public double Opacity => Math.Clamp(Strength, 0, MaxStrength) / 100.0;

    public static string LocalPath(string path, bool createParents = false)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//") ||
            (OperatingSystem.IsWindows() && !Regex.IsMatch(path, @"\A[A-Za-z]:\\[^:]*\z")))
            throw new IOException("Local path required");
        string full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows() && new DriveInfo(Path.GetPathRoot(full)!).DriveType != DriveType.Fixed)
            throw new IOException("Local fixed drive required");
        var directories = new Stack<DirectoryInfo>();
        for (var parent = new FileInfo(full).Directory; parent != null; parent = parent.Parent)
            directories.Push(parent);
        foreach (var directory in directories)
        {
            LocalExport.Guard(directory.FullName);
            if (createParents) Directory.CreateDirectory(directory.FullName);
            LocalExport.Guard(directory.FullName);
        }
        LocalExport.Guard(full);
        return full;
    }

    public static string ManagedPath(string root, string? name, bool create = false)
    {
        if (name == null || !Regex.IsMatch(name, @"\A[a-f0-9]{64}\.(png|jpg)\z"))
            throw new IOException("Invalid stored image name");
        return LocalPath(Path.Combine(root, "card-backgrounds", name), create);
    }

    public static byte[] Read(string path)
    {
        using var file = new FileStream(LocalPath(path), FileMode.Open, FileAccess.Read, FileShare.Read);
        return Read(file);
    }

    public static byte[] Read(Stream file)
    {
        if (file.Length is <= 0 or > MaxBytes) throw new InvalidDataException("Image size");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    public static (string Extension, int Width, int Height) Inspect(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxBytes) throw new InvalidDataException("Image size");
        if (data.Length >= 33 && data[..8].SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}) &&
            BinaryPrimitives.ReadUInt32BigEndian(data[8..]) == 13 && data[12..16].SequenceEqual("IHDR"u8))
            return Check("png", BinaryPrimitives.ReadInt32BigEndian(data[16..]), BinaryPrimitives.ReadInt32BigEndian(data[20..]));
        if (data.Length > 4 && data[0] == 255 && data[1] == 216)
        {
            int pos = 2;
            while (pos + 3 < data.Length && data[pos++] == 255)
            {
                while (pos < data.Length && data[pos] == 255) pos++;
                if (pos + 2 >= data.Length) break;
                int marker = data[pos++];
                if (marker is 0 or 216 or 217 or 218) break;
                int size = BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
                if (size < 2 || size > data.Length - pos) break;
                if (marker is 192 or 193 or 194 && size >= 8)
                    return Check("jpg", BinaryPrimitives.ReadUInt16BigEndian(data[(pos+5)..]),
                        BinaryPrimitives.ReadUInt16BigEndian(data[(pos+3)..]));
                pos += size;
            }
        }
        throw new InvalidDataException("PNG or JPEG required");
    }

    private static (string, int, int) Check(string extension, int width, int height)
    {
        if (width is < 1 or > 4096 || height is < 1 or > 4096 || (long)width * height > 8_000_000)
            throw new InvalidDataException("Image dimensions");
        return (extension, width, height);
    }
}
