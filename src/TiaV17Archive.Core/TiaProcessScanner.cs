using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace TiaV17Archive.Core
{
    /// <summary>
    /// 用操作系统进程信息快速判断"哪些 TIA 主版本正在运行"，
    /// 避免为未运行的版本创建 AppDomain、加载 Openness DLL。
    /// </summary>
    public static class TiaProcessScanner
    {
        private const string PortalProcessName = "Siemens.Automation.Portal";

        public static bool IsProcessAlive(int processId)
        {
            try
            {
                using (Process process = Process.GetProcessById(processId))
                {
                    return !process.HasExited;
                }
            }
            catch
            {
                return false;
            }
        }

        public static HashSet<int> GetRunningPortalMajorVersions()
        {
            var result = new HashSet<int>();

            try
            {
                foreach (Process process in Process.GetProcessesByName(PortalProcessName))
                {
                    try
                    {
                        string path = process.MainModule == null ? null : process.MainModule.FileName;
                        if (string.IsNullOrEmpty(path))
                        {
                            continue;
                        }

                        // 例如 1700.8.401.1 → 17，1900.0.6801.3 → 19
                        int fileMajor = FileVersionInfo.GetVersionInfo(path).FileMajorPart;
                        if (fileMajor >= 100)
                        {
                            result.Add(fileMajor / 100);
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        try { process.Dispose(); } catch { }
                    }
                }
            }
            catch
            {
            }

            return result;
        }
    }
}
