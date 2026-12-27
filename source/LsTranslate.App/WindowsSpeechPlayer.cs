using System.Runtime.InteropServices;
using LsTranslate.Core;

namespace LsTranslate.App;

internal sealed class WindowsSpeechPlayer : ISpeechPlayer
{
    // PlaySound keeps the SND_MEMORY buffer until playback stops.
    [DllImport("winmm.dll",EntryPoint="PlaySoundW",ExactSpelling=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySound(IntPtr sound,IntPtr module,uint flags);

    public async Task PlayAsync(SpeechWave wave,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var pin=GCHandle.Alloc(wave.Bytes,GCHandleType.Pinned);
        try
        {
            const uint Async=0x1, NoDefault=0x2, Memory=0x4;
            if(!PlaySound(pin.AddrOfPinnedObject(),IntPtr.Zero,Async|NoDefault|Memory))
                throw new InvalidOperationException();
            await Task.Delay(wave.Duration,token).ConfigureAwait(false);
        }
        finally
        {
            PlaySound(IntPtr.Zero,IntPtr.Zero,0);
            pin.Free();
        }
    }
}
