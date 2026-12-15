using System.Runtime.InteropServices;

namespace QQDataOptimizer.Services;

/// <summary>目录枚举得到的一个文件条目（无需再为每个文件创建 FileInfo）。</summary>
internal readonly struct FastFileItem
{
    public string Name { get; }
    public string FullPath { get; }
    public long Length { get; }
    public DateTime LastWriteUtc { get; }

    public FastFileItem(string name, string fullPath, long length, DateTime lastWriteUtc)
    {
        Name = name;
        FullPath = fullPath;
        Length = length;
        LastWriteUtc = lastWriteUtc;
    }
}

/// <summary>基于 Win32 FindFirstFileExW 的快速文件枚举（兼容 .NET Framework 4.8）。</summary>
internal static class FastFileEnumerator
{
    private static readonly IntPtr InvalidHandle = new(-1);
    private const int FindExInfoBasic = 1;
    private const int FindExSearchNameMatch = 0;
    private const int FindFirstExLargeFetch = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Win32FindData
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint Reserved0;
        public uint Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string FileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string AlternateFileName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFileExW(
        string fileName, int infoLevelId, out Win32FindData findFileData,
        int searchOp, IntPtr searchFilter, int additionalFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindNextFileW(IntPtr findHandle, out Win32FindData findFileData);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr findHandle);

    /// <summary>枚举目录中的文件（非目录）；recursive=true 时递归子目录，跳过重解析点。</summary>
    public static IEnumerable<FastFileItem> EnumerateFiles(string directory, bool recursive, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            yield break;

        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = pending.Pop();
            var searchPath = Path.Combine(current, "*");
            var handle = FindFirstFileExW(searchPath, FindExInfoBasic, out var data,
                FindExSearchNameMatch, IntPtr.Zero, FindFirstExLargeFetch);
            if (handle == InvalidHandle)
                continue;

            try
            {
                do
                {
                    ct.ThrowIfCancellationRequested();
                    var name = data.FileName;
                    if (name == "." || name == "..")
                        continue;

                    var attrs = (FileAttributes)data.FileAttributes;
                    if ((attrs & FileAttributes.Directory) != 0)
                    {
                        if (recursive && (attrs & FileAttributes.ReparsePoint) == 0)
                            pending.Push(Path.Combine(current, name));
                        continue;
                    }

                    var size = ((long)data.FileSizeHigh << 32) | data.FileSizeLow;
                    var ft = data.LastWriteTime;
                    var fileTime = ((long)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;
                    var lastWriteUtc = DateTime.FromFileTimeUtc(fileTime);
                    yield return new FastFileItem(name, Path.Combine(current, name), size, lastWriteUtc);
                } while (FindNextFileW(handle, out data));
            }
            finally
            {
                FindClose(handle);
            }
        }
    }
}
