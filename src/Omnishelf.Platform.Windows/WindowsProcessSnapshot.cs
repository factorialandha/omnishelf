using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Omnishelf.Core.Tracking;

namespace Omnishelf.Platform.Windows;

/// <summary>
/// Lists processes with PROCESS_QUERY_LIMITED_INFORMATION only: image path and package family,
/// never memory, threads or handles. Processes we cannot open (elevated, protected) are listed without a path.
/// </summary>
internal sealed class WindowsProcessSnapshot : IProcessSnapshot
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int ErrorInsufficientBuffer = 122;
    private const int MaxPath = 32768;

    public IReadOnlyList<RunningProcess> Capture()
    {
        var result = new List<RunningProcess>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                using var handle = OpenProcess(ProcessQueryLimitedInformation, false, p.Id);
                if (handle.IsInvalid)
                {
                    result.Add(new RunningProcess(p.Id, null, null));
                    continue;
                }

                result.Add(new RunningProcess(p.Id, ImagePath(handle), PackageFamily(handle)));
            }
        }

        return result;
    }

    private static string? ImagePath(SafeProcessHandle handle)
    {
        var buffer = new char[1024];
        var size = buffer.Length;
        if (!QueryFullProcessImageNameW(handle, 0, buffer, ref size))
        {
            if (Marshal.GetLastPInvokeError() != ErrorInsufficientBuffer)
            {
                return null;
            }

            buffer = new char[MaxPath];
            size = buffer.Length;
            if (!QueryFullProcessImageNameW(handle, 0, buffer, ref size))
            {
                return null;
            }
        }

        return new string(buffer, 0, size);
    }

    private static string? PackageFamily(SafeProcessHandle handle)
    {
        var length = 0;
        if (GetPackageFamilyName(handle, ref length, null) != ErrorInsufficientBuffer || length <= 0 || length > 1024)
        {
            return null; // Not packaged (APPMODEL_ERROR_NO_PACKAGE) or unreadable.
        }

        var buffer = new char[length];
        return GetPackageFamilyName(handle, ref length, buffer) == 0 && length > 0
            ? new string(buffer, 0, length - 1)
            : null;
    }

#pragma warning disable SYSLIB1054 // DllImport with char[] keeps the project free of unsafe code.
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, int flags, [Out] char[] exeName, ref int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetPackageFamilyName(SafeProcessHandle process, ref int length, [Out] char[]? name);
#pragma warning restore SYSLIB1054
}
