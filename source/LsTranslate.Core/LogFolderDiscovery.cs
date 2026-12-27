using System.Diagnostics;

namespace LsTranslate.Core;

public static class SetupDecision
{
    public const string SampleText="Let's meet at the gate.";
    public static Task<Translation> SampleAsync(ILocalModel model,TermProtector dictionary,CancellationToken token) =>
        new LocalReceive(model,dictionary).TranslateAsync(SampleText,token);

    public static bool NeedsWizard(Settings settings,bool assetsPresent,bool logsPresent) =>
        !settings.UseAzure && (!assetsPresent || !logsPresent);
}

public static class LogFolderDiscovery
{
    public static bool IsUsable(string path)
    {
        try
        {
            string folder=LocalAssetPaths.DirectoryPath(path);
            using var files=Directory.EnumerateFiles(folder,"*.log",SearchOption.TopDirectoryOnly).GetEnumerator();
            _=files.MoveNext();
            return true;
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public static IReadOnlyList<string> Candidates(string existing,IEnumerable<string> guesses) =>
        guesses.Prepend(existing).Where(IsUsable).Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static IReadOnlyList<string> Discover(string existing)
    {
        var guesses=new List<string>();
        foreach(var process in Process.GetProcessesByName("VanaCore"))
        {
            using(process)
            {
                try
                {
                    string? executable=process.MainModule?.FileName;
                    if(executable==null) continue;
                    var directory=new DirectoryInfo(Path.GetDirectoryName(executable)!);
                    guesses.Add(Path.Combine(directory.FullName,"chatlogs"));
                    if(directory.Parent!=null) guesses.Add(Path.Combine(directory.Parent.FullName,"chatlogs"));
                }
                catch(Exception error) when(error is InvalidOperationException or System.ComponentModel.Win32Exception
                    or UnauthorizedAccessException or NotSupportedException) { }
            }
        }
        foreach(var root in new[]{Environment.SpecialFolder.LocalApplicationData,Environment.SpecialFolder.MyDocuments})
        {
            string path=Environment.GetFolderPath(root);
            if(Path.IsPathFullyQualified(path))
            {
                guesses.Add(Path.Combine(path,"VanaCore","chatlogs"));
                guesses.Add(Path.Combine(path,"CatsEyeXI","VanaCore","chatlogs"));
            }
        }
        return Candidates(existing,guesses);
    }
}
