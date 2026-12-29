using Misi.Native.Core.Experience;
using System.Runtime.InteropServices;

namespace Misi.Native.Core.OfficeNative;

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

        Check(device.Method<OpenSharedResource1>(48)(device.Pointer, handle, Texture2DId, out var sourcePtr),
            nameof(OpenSharedResource1));
        byte[] pixels;
        try
        {
            using var source = new ComReference(sourcePtr);
            source.Method<GetDesc>(10)(sourcePtr, out var desc);
            using var mutex = (desc.MiscFlags & SharedKeyedMutex) == 0 ? null : Acquire(sourcePtr);
            bool copied = false;
            try
            {
                if (desc.Width != width || desc.Height != height || desc.Format != (rgba ? Rgba8Unorm : Bgra8Unorm)
                    || desc.ArraySize != 1 || desc.MipLevels != 1 || desc.SampleCount != 1
                    || (desc.MiscFlags & SharedNtHandle) == 0)
                    throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeDDDimensionsFormatOrFlagsDiffer]);
                pixels = CopyPixels(sourcePtr, desc);
                copied = true;
            }
            finally
            {
                if (mutex != null)
                {
                    var result = mutex.Method<ReleaseSync>(9)(mutex.Pointer, 0);
                    CheckRelease(result, copied);
                }
            }
        }
        finally
        {
            // Retire released shared textures even if the stream goes idle after this frame.
            context.Method<Flush>(111)(context.Pointer);
        }

        if (rgba)
            for (int i = 0; i < pixels.Length; i += 4)
                (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        return pixels;
    }

    private static ComReference Acquire(nint source)
    {
        var iid = KeyedMutexId;
        Check(Marshal.QueryInterface(source, ref iid, out var ptr), "IDXGIKeyedMutex");
        var mutex = new ComReference(ptr);
        int result = mutex.Method<AcquireSync>(8)(ptr, 0, MutexTimeoutMs);
        if (result == 0) return mutex;
        mutex.Dispose();
        // WAIT_TIMEOUT and WAIT_ABANDONED are positive values, but neither grants access.
        if (result == 258) throw new TimeoutException(AppStrings.Current[AppStringKeys.NativeDDTextureMutexTimedOut]);
        throw new COMException(AppStrings.Current.Format(AppStringKeys.NativeAcquiresyncFailedXX, result), result);
    }

    private byte[] CopyPixels(nint source, TextureDesc desc)
    {
        desc.Usage = Staging;
        desc.BindFlags = 0;
        desc.CpuAccessFlags = CpuRead;
        desc.MiscFlags = 0;
        Check(device.Method<CreateTexture2D>(5)(device.Pointer, desc, 0, out var targetPtr), nameof(CreateTexture2D));
        using var target = new ComReference(targetPtr);
        context.Method<CopyResource>(47)(context.Pointer, targetPtr, source);
        Check(context.Method<Map>(14)(context.Pointer, targetPtr, 0, MapRead, 0, out var mapped), nameof(Map));
        try
        {
            int rowBytes = checked((int)desc.Width * 4);
            if (mapped.Data == 0 || mapped.RowPitch < rowBytes)
                throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeInvalidDDMappedRowLength]);
            var pixels = new byte[checked(rowBytes * (int)desc.Height)];
            for (int row = 0; row < desc.Height; row++)
            {
                int offset = checked(row * (int)mapped.RowPitch);
                Marshal.Copy(mapped.Data + offset, pixels, row * rowBytes, rowBytes);
            }
            return pixels;
        }
        finally
        {
            context.Method<Unmap>(15)(context.Pointer, targetPtr, 0);
        }
    }

    public void Dispose()
    {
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
    private delegate void Flush(nint context);
}
