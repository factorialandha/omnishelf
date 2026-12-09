using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Omnishelf.Platform.Windows;

/// <summary>The path an open handle really points at, after links, junctions and mount points.</summary>
internal static class FinalPath
{
    private const int FileNameNormalized = 0x0;
    private const int VolumeNameDos = 0x0;

    /// <summary>A plain drive path (C:\...), or null when the file is on a network share or cannot be resolved.</summary>
    public static string? Of(SafeFileHandle handle)
    {
        var buffer = new char[1024];
        var length = GetFinalPathNameByHandleW(handle, buffer, buffer.Length, FileNameNormalized | VolumeNameDos);
        if (length >= buffer.Length)
        {
            buffer = new char[length + 1];
            length = GetFinalPathNameByHandleW(handle, buffer, buffer.Length, FileNameNormalized | VolumeNameDos);
        }

        if (length <= 0 || length >= buffer.Length)
        {
            return null;
        }

        var path = new string(buffer, 0, length);
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return null; // Links that lead off the machine are never followed.
        }

        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

#pragma warning disable SYSLIB1054 // DllImport with char[] keeps the project free of unsafe code.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, int length, int flags);
#pragma warning restore SYSLIB1054
}
