using System;
using System.IO;
using System.Runtime.InteropServices;

namespace TiaV17Archive.Core
{
    /// <summary>
    /// 备份盘可用空间查询。DriveInfo 只接受盘符，UNC 共享盘（\\server\share）
    /// 必须走 GetDiskFreeSpaceEx，否则网络共享备份会被误判为“磁盘检查失败”。
    /// </summary>
    public static class DiskSpaceHelper
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern bool GetDiskFreeSpaceEx(
            string lpDirectoryName,
            out ulong lpFreeBytesAvailable,
            out ulong lpTotalNumberOfBytes,
            out ulong lpTotalNumberOfFreeBytes);

        /// <summary>返回可用字节数；无法判断时返回 null。</summary>
        public static long? GetAvailableBytes(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(path));
                if (string.IsNullOrWhiteSpace(root))
                {
                    return null;
                }

                if (IsUncPath(root))
                {
                    ulong free;
                    ulong total;
                    ulong totalFree;
                    if (!GetDiskFreeSpaceEx(root, out free, out total, out totalFree))
                    {
                        return null;
                    }

                    return free > long.MaxValue ? long.MaxValue : (long)free;
                }

                var drive = new DriveInfo(root);
                return drive.AvailableFreeSpace;
            }
            catch
            {
                return null;
            }
        }

        public static bool IsUncPath(string path)
        {
            return !string.IsNullOrEmpty(path)
                   && path.StartsWith(@"\\", StringComparison.Ordinal);
        }
    }
}
