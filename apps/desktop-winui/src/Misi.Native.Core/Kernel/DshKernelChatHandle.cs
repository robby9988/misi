using System.Runtime.InteropServices;

namespace Misi.Native.Core.Kernel;

/// <summary>Owns one ABI 3 worker slot until the last in-flight native call returns.</summary>
internal sealed class DshKernelChatHandle : SafeHandle
{
    internal DshKernelChatHandle(ulong rawHandle) : base(IntPtr.Zero, ownsHandle: true)
    {
        SetHandle(unchecked((IntPtr)rawHandle));
    }

    public override bool IsInvalid => handle == IntPtr.Zero;

    protected override bool ReleaseHandle() => DshKernelNative.ChatClose(unchecked((ulong)handle)) == 0;

    internal NativeChatPollBatch Poll(uint maxFrames, uint timeoutMs)
    {
        var added = false;
        try
        {
            DangerousAddRef(ref added);
            var raw = unchecked((ulong)DangerousGetHandle());
            return DshKernelNative.PollChat(raw, maxFrames, timeoutMs);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    internal void Cancel()
    {
        var added = false;
        try
        {
            DangerousAddRef(ref added);
            var raw = unchecked((ulong)DangerousGetHandle());
            var code = DshKernelNative.ChatCancel(raw);
            if (code != 0) throw new InvalidDataException($"Kernel chat cancel failed ({code})");
        }
        catch (ObjectDisposedException) when (!added)
        {
            // A concurrent close already cancels the worker.
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }
}
