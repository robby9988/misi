using Xunit;

namespace Misi.Native.Tests;

/// <summary>
/// Runs a native-kernel interop test, except on a non-Windows host where the
/// Windows <c>dsh_kernel</c> library cannot be loaded and no candidate file exists.
/// Windows, and any host that has the library file, still execute the test.
/// </summary>
public sealed class NativeKernelFactAttribute : FactAttribute
{
    public NativeKernelFactAttribute()
    {
        if (!OperatingSystem.IsWindows() && !NativeKernelLibraryPresent())
        {
            Skip = "Skipped on non-Windows because the dsh_kernel native library is unavailable.";
        }
    }

    private static bool NativeKernelLibraryPresent()
    {
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "KernelNative", "dsh_kernel.dll")))
        {
            return true;
        }

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (dir.Name.Equals("desktop-winui", StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(dir.FullName, "lib", "native", "win32-x64", "dsh_kernel.dll")))
            {
                return true;
            }
        }

        return false;
    }
}
