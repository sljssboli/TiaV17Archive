using System;
using System.Collections.Generic;

namespace TiaV17Archive.Core
{
    public sealed class OpenProjectInfo
    {
        public int ProcessId { get; set; }
        public int PortalMajorVersion { get; set; }
        public string ProjectFilePath { get; set; }
    }

    /// <summary>
    /// 只读探测：跨所有已安装版本列出"已打开工程"的 TIA 实例。
    /// 只调用各版本的 GetProcesses，不 Attach、不修改工程。
    /// </summary>
    public static class TiaInstanceProbe
    {
        public static List<OpenProjectInfo> GetOpenProjects(out List<string> warnings)
        {
            var result = new List<OpenProjectInfo>();
            warnings = new List<string>();

            HashSet<int> runningMajors = TiaProcessScanner.GetRunningPortalMajorVersions();

            foreach (OpennessVersion version in OpennessVersionCatalog.Discover())
            {
                if (runningMajors.Count > 0 && !runningMajors.Contains(version.Major))
                {
                    continue;
                }

                IOpennessHost host = null;
                try
                {
                    host = OpennessHostLoader.Create(version);
                    foreach (TiaProcessInfo process in host.GetProcesses())
                    {
                        if (string.IsNullOrEmpty(process.ProjectFilePath))
                        {
                            continue;
                        }

                        result.Add(new OpenProjectInfo
                        {
                            ProcessId = process.Id,
                            PortalMajorVersion = process.PortalMajorVersion,
                            ProjectFilePath = process.ProjectFilePath
                        });
                    }
                }
                catch (Exception ex)
                {
                    warnings.Add("V" + version.Major + " 枚举失败：" + ex.Message);
                }
                finally
                {
                    if (host != null)
                    {
                        try { host.Dispose(); } catch { }
                    }
                }
            }

            return result;
        }
    }
}
