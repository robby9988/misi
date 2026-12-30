using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Misi.Native.Core.Kernel;

internal static unsafe partial class DshKernelNative
{
    private const string Library = "dsh_kernel";
    private static readonly object Gate = new();
    private static string? loadedPath;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct DshKernelBuffer
    {
        public IntPtr Ptr;
        public nuint Len;
        public nuint Cap;

        public readonly ReadOnlySpan<byte> Bytes => new((void*)Ptr, checked((int)Len));
    }

    private static bool hasTail;
    private static bool hasTypes;
    internal static bool SupportsNativeChat { get; private set; }

    [LibraryImport(Library, EntryPoint = "dsh_kernel_chat_start")]
    private static partial int ChatStart(byte* json, nuint length, out ulong handle, out DshKernelBuffer error);

    [LibraryImport(Library, EntryPoint = "dsh_kernel_chat_poll")]
    private static partial int ChatPoll(ulong handle, uint maxFrames, uint timeoutMs,
        out DshKernelBuffer output, out DshKernelBuffer error);

    [LibraryImport(Library, EntryPoint = "dsh_kernel_chat_cancel")]
    internal static partial int ChatCancel(ulong handle);

    [LibraryImport(Library, EntryPoint = "dsh_kernel_chat_close")]
    internal static partial int ChatClose(ulong handle);

    [LibraryImport(Library, EntryPoint = "dsh_kernel_read_session_tail_indexed")]
    private static partial int Tail(byte* path, nuint length, byte* cache, nuint cacheLength,
        uint limit, out DshKernelBuffer output, out DshKernelBuffer error);

    [LibraryImport(Library, EntryPoint = "dsh_kernel_read_session_events_by_type")]
    private static partial int ByType(byte* path, nuint length, byte* cache, nuint cacheLength,
        byte* types, nuint typesLength, uint limit, out DshKernelBuffer output, out DshKernelBuffer error);

    [LibraryImport(Library, EntryPoint = "dsh_kernel_free_buffer")]
    private static partial void Free(DshKernelBuffer buffer);

    [LibraryImport(Library, EntryPoint = "dsh_kernel_list_sessions")]
    private static partial int List(byte* path, nuint length, uint mode, out DshKernelBuffer output, out DshKernelBuffer error);

    [LibraryImport(Library, EntryPoint = "dsh_kernel_read_session_snapshot")]
    private static partial int Snapshot(byte* path, nuint length, uint limit, out DshKernelBuffer output, out DshKernelBuffer error);

    [LibraryImport(Library, EntryPoint = "dsh_kernel_can_evict_terminal_prefix")]
    private static partial int Evict(byte* bytes, nuint length);

    // LibraryImport caches entry points. Pin a single validated module for the process lifetime.
    internal static bool TryLoad(string path)
    {
        lock (Gate)
        {
            if (loadedPath != null) return string.Equals(path, loadedPath, StringComparison.OrdinalIgnoreCase);
            if (!NativeLibrary.TryLoad(path, out var handle)) return false;
            try
            {
                if (!NativeLibrary.TryGetExport(handle, "dsh_kernel_abi_version", out var version)) return false;
                var abi = ((delegate* unmanaged<uint>)version)();
                if (abi < 1 ||
                    !NativeLibrary.TryGetExport(handle, "dsh_kernel_free_buffer", out _) ||
                    !NativeLibrary.TryGetExport(handle, "dsh_kernel_list_sessions", out _) ||
                    !NativeLibrary.TryGetExport(handle, "dsh_kernel_read_session_snapshot", out _) ||
                    !NativeLibrary.TryGetExport(handle, "dsh_kernel_can_evict_terminal_prefix", out _)) return false;
                NativeLibrary.SetDllImportResolver(typeof(DshKernelNative).Assembly,
                    (name, _, _) => name == Library ? handle : IntPtr.Zero);
                hasTail = NativeLibrary.TryGetExport(handle, "dsh_kernel_read_session_tail_indexed", out _);
                hasTypes = NativeLibrary.TryGetExport(handle, "dsh_kernel_read_session_events_by_type", out _);
                SupportsNativeChat = abi >= 3 &&
                    NativeLibrary.TryGetExport(handle, "dsh_kernel_chat_start", out _) &&
                    NativeLibrary.TryGetExport(handle, "dsh_kernel_chat_poll", out _) &&
                    NativeLibrary.TryGetExport(handle, "dsh_kernel_chat_cancel", out _) &&
                    NativeLibrary.TryGetExport(handle, "dsh_kernel_chat_close", out _);
                loadedPath = path;
                return true;
            }
            finally
            {
                if (loadedPath == null) NativeLibrary.Free(handle);
            }
        }
    }

    internal static DshKernelChatHandle StartChat(NativeChatRequest request)
    {
        if (!SupportsNativeChat) throw new NotSupportedException("Native chat requires kernel ABI 3.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(request, Json);
        DshKernelBuffer error = default;
        try
        {
            fixed (byte* ptr = bytes)
            {
                var code = ChatStart(ptr, (nuint)bytes.Length, out var raw, out error);
                if (code != 0) throw new InvalidDataException($"Kernel chat start failed ({code}).");
                return new DshKernelChatHandle(raw);
            }
        }
        finally
        {
            Array.Clear(bytes);
            Free(error);
        }
    }

    internal static NativeChatPollBatch PollChat(ulong handle, uint maxFrames, uint timeoutMs)
    {
        DshKernelBuffer output = default, error = default;
        try
        {
            var code = ChatPoll(handle, maxFrames, timeoutMs, out output, out error);
            if (code != 0) throw new InvalidDataException($"Kernel chat poll failed ({code}).");
            return JsonSerializer.Deserialize<NativeChatPollBatch>(output.Bytes, Json)
                ?? throw new InvalidDataException("Empty chat response");
        }
        finally
        {
            Free(output);
            Free(error);
        }
    }

    internal static LocalSessionSnapshot ReadTailIndexed(string path, string? cacheDir, uint tailEvents)
    {
        if (hasTail) return Request<LocalSessionSnapshot>(path, tailEvents, Operation.Tail, cacheDir);
        var full = Read<LocalSessionSnapshot>(path, 0, list: false);
        var count = (int)Math.Min(tailEvents, (uint)full.Events.Length);
        return full with { Events = full.Events[^count..] };
    }

    internal static LocalSessionSnapshot ReadEventsByType(string path, string[] eventTypes, string? cacheDir, uint maxEvents)
    {
        if (hasTypes && eventTypes.All(name => !string.IsNullOrEmpty(name) && !name.Contains(',') && !name.Contains('\0')))
            return Request<LocalSessionSnapshot>(path, maxEvents, Operation.ByType, cacheDir, string.Join(',', eventTypes));

        var full = Read<LocalSessionSnapshot>(path, 0, list: false);
        var matches = full.Events.Where(e => eventTypes.Contains(e.Type, StringComparer.Ordinal));
        if (maxEvents > 0) matches = matches.Take((int)Math.Min(maxEvents, int.MaxValue));
        return full with { Events = matches.ToArray() };
    }

    internal static T Read<T>(string path, uint option, bool list) =>
        Request<T>(path, option, list ? Operation.List : Operation.Snapshot);

    private enum Operation { List, Snapshot, Tail, ByType }

    private static T Request<T>(string path, uint option, Operation operation, string? cacheDir = null, string? csv = null)
    {
        var cache = cacheDir == null ? [] : Encoding.UTF8.GetBytes(cacheDir);
        var types = csv == null ? [] : Encoding.UTF8.GetBytes(csv);
        var bytes = Encoding.UTF8.GetBytes(path);
        DshKernelBuffer output = default, error = default;
        try
        {
            fixed (byte* ptr = bytes, cachePtr = cache, typesPtr = types)
            {
                var length = (nuint)bytes.Length;
                var code = operation switch
                {
                    Operation.List => List(ptr, length, option, out output, out error),
                    Operation.Snapshot => Snapshot(ptr, length, option, out output, out error),
                    Operation.Tail => Tail(ptr, length, cachePtr, (nuint)cache.Length, option, out output, out error),
                    Operation.ByType => ByType(ptr, length, cachePtr, (nuint)cache.Length,
                        typesPtr, (nuint)types.Length, option, out output, out error),
                    _ => throw new ArgumentOutOfRangeException(nameof(operation))
                };
                if (code != 0) throw new InvalidDataException($"Kernel {code}: {Encoding.UTF8.GetString(error.Bytes)}");
            }
            return JsonSerializer.Deserialize<T>(output.Bytes, Json) ?? throw new InvalidDataException("Empty kernel response");
        }
        finally
        {
            Free(output);
            Free(error);
        }
    }

    internal static bool CanEvict(ReadOnlySpan<byte> bytes)
    {
        fixed (byte* ptr = bytes)
        {
            return Evict(ptr, (nuint)bytes.Length) switch
            {
                1 => true,
                0 => false,
                var code => throw new InvalidDataException($"Kernel {code}")
            };
        }
    }
}
