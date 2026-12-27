using System.IO;
namespace LsTranslate.App;

internal static class DiagnosticLog
{
    public static string? Root { get; set; }
    private static readonly object Gate = new();

    public static void Write(string stage, Exception error)
    {
        try
        {
            if (Root is not string root) return;
            lock (Gate)
                File.AppendAllText(Path.Combine(root, "error.log"),
                    $"{DateTimeOffset.Now:O} [{stage}] {error.GetType().Name}{Environment.NewLine}");
        }
        catch (Exception) { /* Recovery must not depend on the diagnostic sink. */ }
    }
}
