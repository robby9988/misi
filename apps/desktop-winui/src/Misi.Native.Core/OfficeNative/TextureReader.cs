using Misi.Native.Core.Experience;
using System.Buffers;
using System.Runtime.InteropServices;

namespace Misi.Native.Core.OfficeNative;

/// <summary>Leased <see cref="ArrayPool{T}.Shared"/> pixel buffer returned to the pool on disposal.</summary>
public sealed class PooledFramePixels : IDisposable
{
    private byte[]? _rented;

    /// <summary>Exact valid BGRA payload length in bytes (<c>width * height * 4</c>).</summary>
    public int ByteLength { get; }

    /// <summary>Slice over the rented backing buffer sized to <see cref="ByteLength"/>.</summary>
    public ReadOnlyMemory<byte> Memory => _rented is { } buf ? buf.AsMemory(0, ByteLength) : ReadOnlyMemory<byte>.Empty;

    internal PooledFramePixels(byte[] rented, int byteLength)
    {
        _rented = rented;
        ByteLength = byteLength;
    }

    internal static PooledFramePixels Rent(int byteLength)
    {
        if (byteLength <= 0) throw new ArgumentOutOfRangeException(nameof(byteLength));
        return new PooledFramePixels(ArrayPool<byte>.Shared.Rent(byteLength), byteLength);
    }

    internal Span<byte> WritableSpan => _rented is { } buf
        ? buf.AsSpan(0, ByteLength)
        : throw new ObjectDisposedException(nameof(PooledFramePixels));

    public void Dispose()
    {
        var rented = Interlocked.Exchange(ref _rented, null);
        if (rented is not null)
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }
}

/// <summary>Reads DSTX frames on one hardware adapter. Serialize reads and disposal on the owning channel.</summary>
public sealed class TextureReader : IDisposable
{
    private const int AdapterNotFound = unchecked((int)0x887A0002);
    private const uint SoftwareAdapter = 2;
    private const uint BgraSupport = 0x20;
    private const uint SdkVersion = 7;
    private const uint SharedKeyedMutex = 0x100;
    private const uint SharedNtHandle = 0x800;
    private const uint Bgra8Unorm = 87;
    private const uint Rgba8Unorm = 28;
    private const uint Staging = 3;
    private const uint CpuRead = 0x20000;
    private const uint MapRead = 1;
    private const uint MutexTimeoutMs = 1000;
    private const int MaxDimension = 8192;

    private static readonly Guid Factory1Id = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid Device1Id = new("a04bfb29-08ef-43d6-a49c-a9bdbdcbe686");
    private static readonly Guid Texture2DId = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private static readonly Guid KeyedMutexId = new("9d8e1289-d7b3-465f-8126-250e349af85d");

    private readonly ComReference device;
    private readonly ComReference context;

    // Cached COM vtable delegates bound once per device/context lifetime.
    private readonly OpenSharedResource1 _openSharedResource1;
    private readonly CreateTexture2D _createTexture2D;
    private readonly CopyResource _copyResource;
    private readonly Map _map;
    private readonly Unmap _unmap;

    // Cached vtable delegates for per-frame ID3D11Texture2D / IDXGIKeyedMutex objects.
    private nint _cachedTextureVtable;
    private GetDesc? _cachedGetDesc;
    private nint _cachedMutexVtable;
    private AcquireSync? _cachedAcquireSync;
    private ReleaseSync? _cachedReleaseSync;

    // Reusable D3D11_USAGE_STAGING texture keyed by (width, height, format).
    private ComReference? _stagingTexture;
    private uint _stagingWidth;
    private uint _stagingHeight;
    private uint _stagingFormat;

    /// <summary>Host adapter identifier, formatted as unsigned lowercase hexadecimal high:low.</summary>
    public static string FormatAdapterLuid(uint highPart, uint lowPart) => $"{highPart:x}:{lowPart:x}";

    public string AdapterLuid { get; }

    /// <summary>Opens the first hardware adapter in DXGI order that supports ID3D11Device1.</summary>
    public TextureReader()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException(AppStrings.Current[AppStringKeys.NativeDDSharedTexturesRequireWindows]);

        Check(CreateDXGIFactory1(Factory1Id, out var factoryPtr), nameof(CreateDXGIFactory1));
        using var factory = new ComReference(factoryPtr);
        var enumerate = factory.Method<EnumAdapters1>(12);
        int lastFailure = AdapterNotFound;
        for (uint index = 0; ; index++)
        {
            int result = enumerate(factoryPtr, index, out var adapterPtr);
            if (result == AdapterNotFound)
                throw new COMException(AppStrings.Current.Format(AppStringKeys.NativeNoAvailableDDHardwareAdapterX, lastFailure), lastFailure);
            Check(result, nameof(EnumAdapters1));
            using var adapter = new ComReference(adapterPtr);
            result = adapter.Method<GetDesc1>(10)(adapterPtr, out var desc);
            if (result < 0)
            {
                lastFailure = result;
                continue;
            }
            if ((desc.Flags & SoftwareAdapter) != 0) continue;

            // D3D_DRIVER_TYPE_UNKNOWN selects the explicitly supplied adapter.
            lastFailure = D3D11CreateDevice(adapterPtr, 0, 0, BgraSupport, 0, 0, SdkVersion,
                out var devicePtr, 0, out var contextPtr);
            if (lastFailure < 0) continue;
            using var baseDevice = new ComReference(devicePtr);
            var iid = Device1Id;
            lastFailure = Marshal.QueryInterface(devicePtr, ref iid, out var device1Ptr);
            if (lastFailure < 0)
            {
                Marshal.Release(contextPtr);
                continue;
            }

            device = new ComReference(device1Ptr);
            context = new ComReference(contextPtr);
            _openSharedResource1 = device.Method<OpenSharedResource1>(48);
            _createTexture2D = device.Method<CreateTexture2D>(5);
            _copyResource = context.Method<CopyResource>(47);
            _map = context.Method<Map>(14);
            _unmap = context.Method<Unmap>(15);
            AdapterLuid = FormatAdapterLuid(desc.HighPart, desc.LowPart);
            return;
        }
    }

    /// <summary>Returns tightly packed BGRA8 with the source alpha. The caller owns the process-local NT handle.</summary>
    /// <param name="handle">Duplicated shared texture handle valid until this call returns.</param>
    /// <param name="width">DSTX width in pixels.</param>
    /// <param name="height">DSTX height in pixels.</param>
    /// <param name="rgba">True for RGBA8, false for BGRA8.</param>
    public byte[] Read(IntPtr handle, int width, int height, bool rgba)
    {
        ObjectDisposedException.ThrowIf(device.Pointer == 0, this);
        if (handle == 0 || handle == -1) throw new ArgumentException(AppStrings.Current[AppStringKeys.NativeInvalidTextureHandle], nameof(handle));
        if (width is < 1 or > MaxDimension) throw new ArgumentOutOfRangeException(nameof(width));
        if (height is < 1 or > MaxDimension) throw new ArgumentOutOfRangeException(nameof(height));
        var pixels = new byte[checked(width * height * 4)];
        ReadInto(handle, width, height, rgba, pixels);
        return pixels;
    }

    /// <summary>Reads tightly packed BGRA8 into an <see cref="ArrayPool{T}.Shared"/> lease to avoid per-frame LOH allocations.</summary>
    public PooledFramePixels ReadPooled(IntPtr handle, int width, int height, bool rgba)
    {
        ObjectDisposedException.ThrowIf(device.Pointer == 0, this);
        if (handle == 0 || handle == -1) throw new ArgumentException(AppStrings.Current[AppStringKeys.NativeInvalidTextureHandle], nameof(handle));
        if (width is < 1 or > MaxDimension) throw new ArgumentOutOfRangeException(nameof(width));
        if (height is < 1 or > MaxDimension) throw new ArgumentOutOfRangeException(nameof(height));

        var byteCount = checked(width * height * 4);
        var pooled = PooledFramePixels.Rent(byteCount);
        try
        {
            ReadInto(handle, width, height, rgba, pooled.WritableSpan);
            return pooled;
        }
        catch
        {
            pooled.Dispose();
            throw;
        }
    }

    /// <summary>Copies one shared texture directly into <paramref name="destination"/> as tightly packed BGRA8.</summary>
    public int ReadInto(IntPtr handle, int width, int height, bool rgba, Span<byte> destination)
    {
        ObjectDisposedException.ThrowIf(device.Pointer == 0, this);
        if (handle == 0 || handle == -1) throw new ArgumentException(AppStrings.Current[AppStringKeys.NativeInvalidTextureHandle], nameof(handle));
        if (width is < 1 or > MaxDimension) throw new ArgumentOutOfRangeException(nameof(width));
        if (height is < 1 or > MaxDimension) throw new ArgumentOutOfRangeException(nameof(height));
        var byteCount = checked(width * height * 4);
        if (destination.Length < byteCount)
            throw new ArgumentException("Destination buffer is smaller than the texture frame.", nameof(destination));

        Check(_openSharedResource1(device.Pointer, handle, Texture2DId, out var sourcePtr),
            nameof(OpenSharedResource1));
        using var source = new ComReference(sourcePtr);
        ResolveGetDesc(sourcePtr)(sourcePtr, out var desc);
        using var mutex = (desc.MiscFlags & SharedKeyedMutex) == 0 ? null : Acquire(sourcePtr);
        bool copied = false;
        try
        {
            if (desc.Width != width || desc.Height != height || desc.Format != (rgba ? Rgba8Unorm : Bgra8Unorm)
                || desc.ArraySize != 1 || desc.MipLevels != 1 || desc.SampleCount != 1
                || (desc.MiscFlags & SharedNtHandle) == 0)
                throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeDDDimensionsFormatOrFlagsDiffer]);
            CopyPixelsInto(sourcePtr, desc, rgba, destination[..byteCount]);
            copied = true;
        }
        finally
        {
            if (mutex != null)
            {
                var result = ResolveReleaseSync(mutex.Pointer)(mutex.Pointer, 0);
                CheckRelease(result, copied);
            }
        }

        return byteCount;
    }

    private GetDesc ResolveGetDesc(nint texturePtr)
    {
        var vtable = Marshal.ReadIntPtr(texturePtr);
        if (vtable == _cachedTextureVtable && _cachedGetDesc is not null) return _cachedGetDesc;
        var fn = Marshal.GetDelegateForFunctionPointer<GetDesc>(Marshal.ReadIntPtr(vtable, 10 * IntPtr.Size));
        _cachedTextureVtable = vtable;
        _cachedGetDesc = fn;
        return fn;
    }

    private AcquireSync ResolveAcquireSync(nint mutexPtr)
    {
        var vtable = Marshal.ReadIntPtr(mutexPtr);
        if (vtable == _cachedMutexVtable && _cachedAcquireSync is not null) return _cachedAcquireSync;
        CacheMutexDelegates(vtable);
        return _cachedAcquireSync!;
    }

    private ReleaseSync ResolveReleaseSync(nint mutexPtr)
    {
        var vtable = Marshal.ReadIntPtr(mutexPtr);
        if (vtable == _cachedMutexVtable && _cachedReleaseSync is not null) return _cachedReleaseSync;
        CacheMutexDelegates(vtable);
        return _cachedReleaseSync!;
    }

    private void CacheMutexDelegates(nint vtable)
    {
        _cachedMutexVtable = vtable;
        _cachedAcquireSync = Marshal.GetDelegateForFunctionPointer<AcquireSync>(Marshal.ReadIntPtr(vtable, 8 * IntPtr.Size));
        _cachedReleaseSync = Marshal.GetDelegateForFunctionPointer<ReleaseSync>(Marshal.ReadIntPtr(vtable, 9 * IntPtr.Size));
    }

    private ComReference Acquire(nint source)
    {
        var iid = KeyedMutexId;
        Check(Marshal.QueryInterface(source, ref iid, out var ptr), "IDXGIKeyedMutex");
        var mutex = new ComReference(ptr);
        int result = ResolveAcquireSync(ptr)(ptr, 0, MutexTimeoutMs);
        if (result == 0) return mutex;
        mutex.Dispose();
        // WAIT_TIMEOUT and WAIT_ABANDONED are positive values, but neither grants access.
        if (result == 258) throw new TimeoutException(AppStrings.Current[AppStringKeys.NativeDDTextureMutexTimedOut]);
        throw new COMException(AppStrings.Current.Format(AppStringKeys.NativeAcquiresyncFailedXX, result), result);
    }

    private nint GetOrCreateStagingTexture(TextureDesc desc)
    {
        if (_stagingTexture is not null
            && _stagingWidth == desc.Width
            && _stagingHeight == desc.Height
            && _stagingFormat == desc.Format)
        {
            return _stagingTexture.Pointer;
        }

        _stagingTexture?.Dispose();
        _stagingTexture = null;

        desc.Usage = Staging;
        desc.BindFlags = 0;
        desc.CpuAccessFlags = CpuRead;
        desc.MiscFlags = 0;
        Check(_createTexture2D(device.Pointer, desc, 0, out var targetPtr), nameof(CreateTexture2D));
        _stagingTexture = new ComReference(targetPtr);
        _stagingWidth = desc.Width;
        _stagingHeight = desc.Height;
        _stagingFormat = desc.Format;
        return targetPtr;
    }

    private void CopyPixelsInto(nint source, TextureDesc desc, bool rgba, Span<byte> destination)
    {
        var targetPtr = GetOrCreateStagingTexture(desc);
        _copyResource(context.Pointer, targetPtr, source);
        // Map(D3D11_MAP_READ) implicitly flushes and synchronizes CopyResource on the immediate context.
        Check(_map(context.Pointer, targetPtr, 0, MapRead, 0, out var mapped), nameof(Map));
        try
        {
            CopyMappedRows(mapped.Data, checked((int)mapped.RowPitch), checked((int)desc.Width), checked((int)desc.Height), rgba, destination);
        }
        finally
        {
            _unmap(context.Pointer, targetPtr, 0);
        }
    }

    internal static unsafe void CopyMappedRows(nint mappedData, int rowPitch, int width, int height, bool rgba, Span<byte> destination)
    {
        int rowBytes = checked(width * 4);
        if (mappedData == 0 || rowPitch < rowBytes)
            throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeInvalidDDMappedRowLength]);
        int mappedBytes = checked(rowPitch * (height - 1) + rowBytes);
        CopyRowsFromSpan(new ReadOnlySpan<byte>((void*)mappedData, mappedBytes), rowPitch, width, height, rgba, destination);
    }

    /// <summary>Copies padded or tightly packed GPU rows into tightly packed BGRA8, swapping RGBA→BGRA in one pass.</summary>
    internal static void CopyRowsFromSpan(ReadOnlySpan<byte> source, int rowPitch, int width, int height, bool rgba, Span<byte> destination)
    {
        int rowBytes = checked(width * 4);
        int totalBytes = checked(rowBytes * height);
        if (rowPitch < rowBytes || source.Length < checked(rowPitch * (height - 1) + rowBytes))
            throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeInvalidDDMappedRowLength]);
        if (destination.Length < totalBytes)
            throw new ArgumentException("Destination buffer is too small.", nameof(destination));

        if (rowPitch == rowBytes)
        {
            if (rgba) SwapRgbaToBgra(source[..totalBytes], destination[..totalBytes]);
            else source[..totalBytes].CopyTo(destination[..totalBytes]);
            return;
        }

        for (int row = 0; row < height; row++)
        {
            var srcRow = source.Slice(row * rowPitch, rowBytes);
            var dstRow = destination.Slice(row * rowBytes, rowBytes);
            if (rgba) SwapRgbaToBgra(srcRow, dstRow);
            else srcRow.CopyTo(dstRow);
        }
    }

    /// <summary>Converts RGBA8 pixels to BGRA8 using 32-bit word lane swaps.</summary>
    internal static void SwapRgbaToBgra(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var srcPixels = MemoryMarshal.Cast<byte, uint>(source);
        var dstPixels = MemoryMarshal.Cast<byte, uint>(destination);
        if (BitConverter.IsLittleEndian)
        {
            for (int i = 0; i < srcPixels.Length; i++)
            {
                uint px = srcPixels[i];
                dstPixels[i] = (px & 0xFF00FF00u) | ((px & 0x00FF0000u) >> 16) | ((px & 0x000000FFu) << 16);
            }
        }
        else
        {
            for (int i = 0; i < source.Length; i += 4)
            {
                byte r = source[i];
                destination[i] = source[i + 2];
                destination[i + 1] = source[i + 1];
                destination[i + 2] = r;
                destination[i + 3] = source[i + 3];
            }
        }
    }

    public void Dispose()
    {
        _stagingTexture?.Dispose();
        _stagingTexture = null;
        context.Dispose();
        device.Dispose();
    }

    internal static void CheckRelease(int result, bool copied)
    {
        if (copied) Check(result, nameof(ReleaseSync));
    }

    private static void Check(int result, string operation)
    {
        if (result != 0) throw new COMException(AppStrings.Current.Format(AppStringKeys.NativeFailedXX, operation, result), result);
    }

    // Slots include IUnknown and all inherited methods in dxgi.h, d3d11.h and d3d11_1.h.
    private sealed class ComReference(nint pointer) : IDisposable
    {
        public nint Pointer { get; private set; } = pointer;

        public T Method<T>(int slot) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(Pointer), slot * IntPtr.Size));

        public void Dispose()
        {
            if (Pointer == 0) return;
            Marshal.Release(Pointer);
            Pointer = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDesc
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubsystemId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LowPart, HighPart, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDesc
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality;
        public uint Usage, BindFlags, CpuAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MappedResource
    {
        public nint Data;
        public uint RowPitch, DepthPitch;
    }

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(in Guid iid, out nint factory);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(nint adapter, uint driverType, nint software, uint flags,
        nint levels, uint levelCount, uint sdkVersion, out nint device, nint level, out nint context);

    private delegate int EnumAdapters1(nint factory, uint index, out nint adapter);
    private delegate int GetDesc1(nint adapter, out AdapterDesc desc);
    private delegate int OpenSharedResource1(nint device, nint handle, in Guid iid, out nint texture);
    private delegate void GetDesc(nint texture, out TextureDesc desc);
    private delegate int AcquireSync(nint mutex, ulong key, uint timeoutMs);
    private delegate int ReleaseSync(nint mutex, ulong key);
    private delegate int CreateTexture2D(nint device, in TextureDesc desc, nint initialData, out nint texture);
    private delegate void CopyResource(nint context, nint target, nint source);
    private delegate int Map(nint context, nint resource, uint index, uint access, uint flags, out MappedResource mapped);
    private delegate void Unmap(nint context, nint resource, uint index);
}
