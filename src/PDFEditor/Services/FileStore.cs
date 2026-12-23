using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PDFEditor.Services;

/// <summary>원본을 망가뜨리지 않는 저장과 같은 파일 확인.</summary>
internal static partial class FileStore
{
    /// <summary>임시 파일에 모두 쓴 뒤 바꿔치기한다. 도중에 실패해도 원래 파일은 그대로 남는다.</summary>
    public static async Task WriteAtomicAsync(string path, byte[] data)
    {
        string full = Path.GetFullPath(path);
        string folder = Path.GetDirectoryName(full) ?? throw new IOException("저장할 폴더를 찾을 수 없습니다.");
        string temporary = Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temporary, data).ConfigureAwait(false);
            // Replace는 원래 파일의 권한과 특성을 유지한다.
            if (File.Exists(full)) File.Replace(temporary, full, null, true);
            else File.Move(temporary, full);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>경로 표기가 달라도(대소문자, 심볼릭 링크, 하드 링크) 같은 파일인지 확인한다.</summary>
    public static bool IsSameFile(string first, string second)
    {
        if (string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase)) return true;
        return Identify(first) is { } a && Identify(second) is { } b && a == b;
    }

    private static (uint Volume, ulong Index)? Identify(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!GetFileInformationByHandle(handle, out var info)) return null;
            return (info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 없거나 읽을 수 없는 파일은 열려 있는 문서와 같은 파일로 볼 수 없다.
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
}
