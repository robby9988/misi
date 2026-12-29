using System.Security.Cryptography;
using System.Text.Json;
using Misi.Native.Core.Host;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Misi.Native.Core.OfficeNative;
using Xunit;
using Xunit.Abstractions;

namespace Misi.Native.Tests;

public partial class TextureReaderTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(0u, 0u, "0:0")]
    [InlineData(0x80000001u, 0x123u, "80000001:123")]
    [InlineData(0xabu, uint.MaxValue, "ab:ffffffff")]
    public void AdapterMatchesDesktopHost(uint high, uint low, string expected)
    {
        var value = TextureReader.FormatAdapterLuid(high, low);
        Assert.Equal(expected, value);
        Assert.Matches("^[0-9a-f]{1,8}:[0-9a-f]{1,8}$", value);
    }

    [Fact]
    public void ReleaseFailureOnlySurfacesAfterASuccessfulCopy()
    {
        const int failure = unchecked((int)0x80004005);
        TextureReader.CheckRelease(failure, copied: false);
        TextureReader.CheckRelease(0, copied: true);
        var error = Assert.Throws<COMException>(() => TextureReader.CheckRelease(failure, copied: true));
        Assert.Equal(failure, error.HResult);
    }

    [Fact]
    public void OfficeTransportRequiresBothMatchingRecords()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var name in new[] { "frame-forwarding", "shared-texture-hop" })
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(name);
                File.WriteAllBytes(Path.Combine(root.FullName, name + ".node"), bytes);
                File.WriteAllText(Path.Combine(root.FullName, name + ".json"), JsonSerializer.Serialize(new
                {
                    platform = "win32-x64",
                    sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()
                }));
            }
            HostProcessManager.ValidateOfficeTransport(root.FullName);
            var hop = Path.Combine(root.FullName, "shared-texture-hop.node");
            File.AppendAllText(hop, "changed");
            Assert.Throws<InvalidDataException>(() => HostProcessManager.ValidateOfficeTransport(root.FullName));
            File.Delete(hop);
            Assert.Throws<FileNotFoundException>(() => HostProcessManager.ValidateOfficeTransport(root.FullName));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private sealed class GpuFactAttribute : FactAttribute
    {
        public GpuFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("MISI_TEST_NATIVE_D3D") != "1")
                Skip = "Set MISI_TEST_NATIVE_D3D=1 on a Windows machine with hardware D3D11.1.";
        }
    }

    // Three pixels per row exercise padded GPU rows. Alpha and both color endpoints vary independently.
    private static readonly byte[] Bgra =
    [
        1, 2, 3, 4,  5, 6, 7, 8,  9, 10, 11, 12,
        13, 14, 15, 16,  17, 18, 19, 20,  21, 22, 23, 255
    ];

    [GpuFact]
    public void ReadsDuplicatedBgraHandleAndReturnsKeyZeroToProducer()
    {
        using var reader = new TextureReader();
        using var frame = new Frame(87, Bgra);
        output.WriteLine($"DXGI shared resource LUID = {frame.AdapterLuid}, reader = {reader.AdapterLuid}");
        Assert.Equal(frame.AdapterLuid, reader.AdapterLuid);
        Assert.Equal(Bgra, reader.Read(frame.Handle, 3, 2, false));

        byte[] next = Bgra.Reverse().ToArray();
        frame.Write(next);
        Assert.Equal(next, reader.Read(frame.Handle, 3, 2, false));
    }

    [GpuFact]
    public void SwapsRedAndBlueInRgbaAndPreservesAlpha()
    {
        using var reader = new TextureReader();
        using var frame = new Frame(28,
        [
            3, 2, 1, 4,  7, 6, 5, 8,  11, 10, 9, 12,
            15, 14, 13, 16,  19, 18, 17, 20,  23, 22, 21, 255
        ]);
        Assert.Equal(Bgra, reader.Read(frame.Handle, 3, 2, true));
    }

    [GpuFact]
    public void RejectsInvalidFramesAndReleasesTheTextureAfterMetadataMismatch()
    {
        using var reader = new TextureReader();
        using var frame = new Frame(87, Bgra);
        Assert.Throws<ArgumentException>(() => reader.Read(0, 3, 2, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.Read(frame.Handle, 0, 2, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.Read(frame.Handle, 3, 8193, false));
        Assert.Throws<InvalidDataException>(() => reader.Read(frame.Handle, 2, 2, false));
        Assert.Throws<InvalidDataException>(() => reader.Read(frame.Handle, 3, 1, false));
        Assert.Throws<InvalidDataException>(() => reader.Read(frame.Handle, 3, 2, true));
        Assert.Equal(Bgra, reader.Read(frame.Handle, 3, 2, false));
        reader.Dispose();
        Assert.Throws<ObjectDisposedException>(() => reader.Read(frame.Handle, 3, 2, false));
        frame.Write(Bgra);
    }

    [GpuFact]
    public void RejectsNonTextureNtHandleWithoutClosingIt()
    {
        using var reader = new TextureReader();
        using var signal = new ManualResetEvent(false);
        var handle = signal.SafeWaitHandle.DangerousGetHandle();
        var error = Assert.Throws<COMException>(() => reader.Read(handle, 3, 2, false));
        Assert.Contains("OpenSharedResource1", error.Message);
        Assert.True(signal.Set());
        Assert.True(signal.WaitOne(0));
    }

    [GpuFact]
    public void FailsWhenProducerHoldsKeyAndRecoversAfterRelease()
    {
        using var reader = new TextureReader();
        using var frame = new Frame(87, Bgra);
        frame.Acquire();
        try
        {
            Assert.Throws<TimeoutException>(() => reader.Read(frame.Handle, 3, 2, false));
        }
        finally
        {
            frame.Release();
        }
        Assert.Equal(Bgra, reader.Read(frame.Handle, 3, 2, false));
    }

    /// <summary>Independent hardware producer using the Desktop fixture's key-zero write and NT sharing protocol.</summary>
    private sealed class Frame : IDisposable
    {
        private readonly nint device, context, texture, mutex;
        private readonly SafeFileHandle duplicate;
        public nint Handle => duplicate.DangerousGetHandle();
        public string AdapterLuid { get; }

        public Frame(uint format, byte[] pixels)
        {
            try
            {
                // D3D_DRIVER_TYPE_HARDWARE, D3D11_CREATE_DEVICE_BGRA_SUPPORT, D3D11_SDK_VERSION.
                Assert.Equal(0, D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out device, 0, out context));
                var desc = new TextureDesc
                {
                    Width = 3, Height = 2, MipLevels = 1, ArraySize = 1, Format = format, SampleCount = 1,
                    BindFlags = 0x28, MiscFlags = 0x800 | 0x100
                };
                Assert.Equal(0, Method<CreateTexture2D>(device, 5)(device, desc, 0, out texture));
                var mutexId = new Guid("9d8e1289-d7b3-465f-8126-250e349af85d");
                Assert.Equal(0, Marshal.QueryInterface(texture, ref mutexId, out mutex));
                Write(pixels);
                using var shared = CreateHandle(texture);
                AdapterLuid = ResourceAdapter(shared);
                nint process = GetCurrentProcess();
                if (!DuplicateHandle(process, shared, process, out duplicate, 0, false, 2))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Acquire() => Assert.Equal(0, Method<AcquireSync>(mutex, 8)(mutex, 0, 1000));
        public void Release() => Assert.Equal(0, Method<ReleaseSync>(mutex, 9)(mutex, 0));

        public void Write(byte[] pixels)
        {
            Assert.Equal(24, pixels.Length);
            Acquire();
            try
            {
                Method<UpdateSubresource>(context, 48)(context, texture, 0, 0, pixels, 12, 0);
            }
            finally
            {
                Release();
                Method<Flush>(context, 111)(context);
            }
        }

        private static SafeFileHandle CreateHandle(nint texture)
        {
            var resourceId = new Guid("30961379-4609-4a41-998e-54fe567ee0c1");
            Assert.Equal(0, Marshal.QueryInterface(texture, ref resourceId, out var resource));
            try
            {
                Assert.Equal(0, Method<CreateSharedHandle>(resource, 13)(resource, 0, 0x80000001, 0, out var handle));
                return new SafeFileHandle(handle, true);
            }
            finally
            {
                Marshal.Release(resource);
            }
        }

        private static string ResourceAdapter(SafeFileHandle shared)
        {
            var factoryId = new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
            Assert.Equal(0, CreateDXGIFactory1(factoryId, out var factory));
            try
            {
                Assert.Equal(0, Method<GetSharedResourceAdapterLuid>(factory, 17)(factory, shared, out var luid));
                return $"{luid >> 32:x}:{(uint)luid:x}";
            }
            finally
            {
                Marshal.Release(factory);
            }
        }

        public void Dispose()
        {
            duplicate?.Dispose();
            if (mutex != 0) Marshal.Release(mutex);
            if (texture != 0) Marshal.Release(texture);
            if (context != 0) Marshal.Release(context);
            if (device != 0) Marshal.Release(device);
        }

        private static T Method<T>(nint instance, int slot) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));

        [StructLayout(LayoutKind.Sequential)]
        private struct TextureDesc
        {
            public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality;
            public uint Usage, BindFlags, CpuAccessFlags, MiscFlags;
        }

        [DllImport("d3d11.dll", ExactSpelling = true)]
        private static extern int D3D11CreateDevice(nint adapter, uint driverType, nint software, uint flags,
            nint levels, uint levelCount, uint sdkVersion, out nint device, nint level, out nint context);

        [DllImport("dxgi.dll", ExactSpelling = true)]
        private static extern int CreateDXGIFactory1(in Guid iid, out nint factory);

        [DllImport("kernel32.dll")]
        private static extern nint GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DuplicateHandle(nint source, SafeFileHandle handle, nint target,
            out SafeFileHandle copy, uint access, bool inherit, uint options);

        private delegate int CreateTexture2D(nint device, in TextureDesc desc, nint data, out nint texture);
        private delegate int CreateSharedHandle(nint resource, nint attributes, uint access, nint name, out nint handle);
        private delegate int GetSharedResourceAdapterLuid(nint factory, SafeFileHandle handle, out ulong luid);
        private delegate int AcquireSync(nint mutex, ulong key, uint timeoutMs);
        private delegate int ReleaseSync(nint mutex, ulong key);
        private delegate void UpdateSubresource(nint context, nint resource, uint index, nint box, byte[] data, uint pitch, uint depth);
        private delegate void Flush(nint context);
    }
}
