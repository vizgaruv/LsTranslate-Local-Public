using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LsTranslate.Core;

// Win64 JOBOBJECT_EXTENDED_LIMIT_INFORMATION. A non-inheritable handle
// makes Windows terminate the assigned server if the owner exits abruptly.
internal static class JobApi
{
    [DllImport("kernel32.dll", SetLastError=true)] internal static extern SafeFileHandle CreateJobObjectW(IntPtr security,IntPtr name);
    [DllImport("kernel32.dll", SetLastError=true)] internal static extern bool SetInformationJobObject(SafeFileHandle job,int type,byte[] data,int length);
    [DllImport("kernel32.dll", SetLastError=true)] internal static extern bool AssignProcessToJobObject(SafeFileHandle job,SafeProcessHandle process);
}
internal sealed class ChildJob : IDisposable
{
    private readonly SafeFileHandle handle=JobApi.CreateJobObjectW(0,0);
    public static ChildJob Attach(Process child)
    {
        var owner=new ChildJob();
        try
        {
            byte[] limits=new byte[144];
            BitConverter.GetBytes(0x2000).CopyTo(limits,16);
            if(!Environment.Is64BitProcess || owner.handle.IsInvalid ||
               !JobApi.SetInformationJobObject(owner.handle,9,limits,limits.Length) ||
               !JobApi.AssignProcessToJobObject(owner.handle,child.SafeHandle)) throw new IOException();
            return owner;
        }
        catch { owner.Dispose(); throw; }
    }
    public void Dispose()=>handle.Dispose();
}
