using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaV17Archive.Core
{
    public sealed class ProjectStateResult
    {
        public bool? IsModified { get; set; }
        public DateTime? LastModifiedUtc { get; set; }
        public string LastModifiedBy { get; set; }
        public string Error { get; set; }

        /// <summary>工程当前未在任何前台 TIA 实例中打开（已关闭）。</summary>
        public bool ProjectClosed { get; set; }

        public bool Found
        {
            get { return string.IsNullOrEmpty(Error) || IsModified.HasValue; }
        }
    }

    /// <summary>一次遍历得到的某个已打开工程的保存状态（用于未保存超时提醒）。</summary>
    public sealed class OpenProjectState
    {
        public string ProjectPath { get; set; }
        public string ProjectName { get; set; }
        public bool? IsModified { get; set; }
        public DateTime? LastModifiedUtc { get; set; }
        public string LastModifiedBy { get; set; }
        public string Error { get; set; }
    }

    /// <summary>
    /// 按工程路径只读读取保存状态与最后修改信息，用于"未完成提醒"的后台轮询。
    /// 会短暂 Attach 对应版本实例，读取后立即 Detach，不归档、不保存。
    /// </summary>
    public static class ProjectStateProbe
    {
        public static ProjectStateResult TryRead(string projectPath)
        {
            var result = new ProjectStateResult();
            if (string.IsNullOrEmpty(projectPath))
            {
                result.Error = "工程路径为空";
                return result;
            }

            string wanted = Normalize(projectPath);
            System.Collections.Generic.HashSet<int> runningMajors = TiaProcessScanner.GetRunningPortalMajorVersions();
            bool scanned = false;
            bool inconclusive = false;
            bool matchedClosed = false;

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
                    TiaProcessInfo[] processes = host.GetProcesses();
                    scanned = true;

                    foreach (TiaProcessInfo process in processes)
                    {
                        if (!process.HasUserInterface
                            || string.IsNullOrEmpty(process.ProjectFilePath)
                            || !string.Equals(Normalize(process.ProjectFilePath), wanted, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        string attachError = host.Attach(process.Id);
                        if (attachError != null)
                        {
                            result.Error = attachError;
                            inconclusive = true;
                            continue;
                        }

                        try
                        {
                            ProjectSnapshot snapshot = host.ReadProject();
                            if (snapshot != null && snapshot.NoOpenProject)
                            {
                                matchedClosed = true;
                                result.Error = snapshot.Error;
                                continue;
                            }

                            if (snapshot == null || string.IsNullOrEmpty(snapshot.Name))
                            {
                                result.Error = snapshot == null ? "读取工程失败" : snapshot.Error;
                                inconclusive = true;
                                continue;
                            }

                            result.IsModified = snapshot.IsModified;
                            result.LastModifiedUtc = snapshot.LastModifiedUtc;
                            result.LastModifiedBy = snapshot.LastModifiedBy;
                            result.Error = null;
                            result.ProjectClosed = false;
                            return result;
                        }
                        finally
                        {
                            host.Detach();
                        }
                    }
                }
                catch (Exception ex)
                {
                    result.Error = ex.Message;
                    inconclusive = true;
                }
                finally
                {
                    if (host != null)
                    {
                        try { host.Dispose(); } catch { }
                    }
                }
            }

            if (!inconclusive)
            {
                result.ProjectClosed = true;
                if (matchedClosed)
                {
                    result.Error = string.IsNullOrEmpty(result.Error) ? "工程已关闭" : result.Error;
                }
                else
                {
                    result.Error = scanned ? "工程已关闭或未在前台打开" : "未发现可探测的 TIA 安装";
                }
            }
            else if (string.IsNullOrEmpty(result.Error))
            {
                result.Error = "未找到该工程对应的运行实例";
            }

            return result;
        }

        /// <summary>
        /// 一次遍历所有运行中的前台 TIA 实例，读取每个已打开工程的保存状态。
        /// 供"长时间未保存气泡提醒"使用；没有 TIA 运行时直接返回空，避免无谓加载宿主。
        /// </summary>
        public static List<OpenProjectState> TryReadAll()
        {
            var results = new List<OpenProjectState>();
            HashSet<int> runningMajors = TiaProcessScanner.GetRunningPortalMajorVersions();
            if (runningMajors.Count == 0)
            {
                return results;
            }

            foreach (OpennessVersion version in OpennessVersionCatalog.Discover())
            {
                if (!runningMajors.Contains(version.Major))
                {
                    continue;
                }

                IOpennessHost host = null;
                try
                {
                    host = OpennessHostLoader.Create(version);

                    foreach (TiaProcessInfo process in host.GetProcesses())
                    {
                        if (!process.HasUserInterface || string.IsNullOrEmpty(process.ProjectFilePath))
                        {
                            continue;
                        }

                        var state = new OpenProjectState { ProjectPath = process.ProjectFilePath };

                        string attachError = host.Attach(process.Id);
                        if (attachError != null)
                        {
                            state.Error = attachError;
                            results.Add(state);
                            continue;
                        }

                        try
                        {
                            ProjectSnapshot snapshot = host.ReadProject();
                            if (snapshot == null || string.IsNullOrEmpty(snapshot.Name))
                            {
                                state.Error = snapshot == null ? "读取工程失败" : snapshot.Error;
                            }
                            else
                            {
                                state.ProjectName = snapshot.Name;
                                state.IsModified = snapshot.IsModified;
                                state.LastModifiedUtc = snapshot.LastModifiedUtc;
                                state.LastModifiedBy = snapshot.LastModifiedBy;
                            }
                        }
                        finally
                        {
                            host.Detach();
                        }

                        results.Add(state);
                    }
                }
                catch (Exception ex)
                {
                    results.Add(new OpenProjectState { Error = ex.Message });
                }
                finally
                {
                    if (host != null)
                    {
                        try { host.Dispose(); } catch { }
                    }
                }
            }

            return results;
        }

        private static string Normalize(string path)
        {
            try
            {
                return System.IO.Path.GetFullPath(path).TrimEnd(System.IO.Path.DirectorySeparatorChar);
            }
            catch
            {
                return path;
            }
        }
    }
}
