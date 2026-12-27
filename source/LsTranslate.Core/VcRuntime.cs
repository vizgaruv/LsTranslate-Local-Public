using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Win32;

namespace LsTranslate.Core;

public enum InstallerCheck { Verified, WrongFile, SignatureUnverified, Unreadable }

public static class VcRuntime
{
    public static Version Minimum { get; }=new(14,44,35211);
    internal static readonly string[] Imports=["msvcp140.dll","vcruntime140.dll","vcruntime140_1.dll"];
    private static readonly AssetFile Installer=ReadInstallerPin();
    public static Uri InstallerUrl => Installer.Url;

    public static bool IsReady()
    {
        if(!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture!=Architecture.X64) return false;
        try
        {
            using var hive=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
            using var runtime=hive.OpenSubKey(@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64");
            return Accepts(runtime?.GetValue("Installed") is 1,runtime?.GetValue("Version") as string,ReadSystemDll);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or BadImageFormatException or ArgumentException) { return false; }
    }

    internal static bool Accepts(bool installed,string? productVersion,Func<string,Version?> dll)
    {
        return installed && Version.TryParse(productVersion?.TrimStart('v','V'),out var version) &&
            version.Major==14 && version>=Minimum && Imports.All(name=>
                dll(name) is { Major:14, Minor:>=44 });
    }

    private static Version? ReadSystemDll(string name)
    {
        string path=Path.Combine(Environment.SystemDirectory,name);
        if(!LocalAssetPaths.FileExists(path)) return null;
        using var stream=File.OpenRead(path);
        using var pe=new PEReader(stream);
        if(pe.PEHeaders.CoffHeader.Machine!=Machine.Amd64) return null;
        var version=FileVersionInfo.GetVersionInfo(path);
        return new(version.FileMajorPart,version.FileMinorPart);
    }

    public static Task<InstallerCheck> VerifyInstallerAsync(string path,CancellationToken token) =>
        Task.Run(()=>VerifyInstaller(path,Installer,VerifyMicrosoftSignature,token),token);

    internal static InstallerCheck VerifyInstaller(string path,AssetFile expected,Func<string,bool> signature,CancellationToken token)
    {
        try
        {
            LocalAssetPaths.DirectoryPath(Path.GetDirectoryName(path)!);
            if(!LocalAssetPaths.FileExists(path)) return InstallerCheck.Unreadable;
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(file.Length!=expected.Bytes || !LocalAssets.Hash(file,token).Equals(expected.Sha256,StringComparison.OrdinalIgnoreCase))
                return InstallerCheck.WrongFile;
            token.ThrowIfCancellationRequested();
            return signature(path)?InstallerCheck.Verified:InstallerCheck.SignatureUnverified;
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return InstallerCheck.Unreadable;
        }
    }

    private static AssetFile ReadInstallerPin()
    {
        using var stream=typeof(VcRuntime).Assembly.GetManifestResourceStream("LsTranslate.Core.local-dependencies.json")!;
        using var json=JsonDocument.Parse(stream);
        var e=json.RootElement.GetProperty("vc_installer");
        return new(e.GetProperty("name").GetString()!,new Uri(e.GetProperty("url").GetString()!),
            e.GetProperty("bytes").GetInt64(),e.GetProperty("sha256").GetString()!);
    }

    private static bool VerifyMicrosoftSignature(string path)
    {
        if(!OperatingSystem.IsWindows()) return false;
        var file=new TrustFile { Size=(uint)Marshal.SizeOf<TrustFile>(), FilePath=path };
        IntPtr filePointer=Marshal.AllocHGlobal(Marshal.SizeOf<TrustFile>());
        try
        {
            Marshal.StructureToPtr(file,filePointer,false);
            var action=new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
            var data=new TrustData
            {
                Size=(uint)Marshal.SizeOf<TrustData>(), UiChoice=2, UnionChoice=1, File=filePointer,
                ProviderFlags=0x1000
            };
            if(WinVerifyTrust(new IntPtr(-1),ref action,ref data)!=0) return false;
            using var certificate=X509Certificate.CreateFromSignedFile(path);
#pragma warning disable SYSLIB0057
            using var signer=new X509Certificate2(certificate);
#pragma warning restore SYSLIB0057
            return signer.GetNameInfo(X509NameType.SimpleName,false).Equals("Microsoft Corporation",StringComparison.Ordinal);
        }
        catch(System.Security.Cryptography.CryptographicException) { return false; }
        finally
        {
            Marshal.DestroyStructure<TrustFile>(filePointer);
            Marshal.FreeHGlobal(filePointer);
        }
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct TrustFile
    {
        public uint Size;
        [MarshalAs(UnmanagedType.LPWStr)] public string FilePath;
        public IntPtr Handle, KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public IntPtr PolicyCallback, SipData;
        public uint UiChoice, RevocationChecks, UnionChoice;
        public IntPtr File;
        public uint StateAction;
        public IntPtr StateData, UrlReference;
        public uint ProviderFlags, UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WinVerifyTrust(IntPtr window,ref Guid action,ref TrustData data);
}
