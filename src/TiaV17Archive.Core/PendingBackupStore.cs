using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace TiaV17Archive.Core
{
    [DataContract]
    public sealed class PendingBackupItem
    {
        [DataMember(Name = "projectPath")] public string ProjectPath { get; set; }
        [DataMember(Name = "projectName", EmitDefaultValue = false)] public string ProjectName { get; set; }
        [DataMember(Name = "portalMajorVersion")] public int PortalMajorVersion { get; set; }
        [DataMember(Name = "reason", EmitDefaultValue = false)] public string Reason { get; set; }
        [DataMember(Name = "sourceTrigger", EmitDefaultValue = false)] public string SourceTrigger { get; set; }
        [DataMember(Name = "firstFailedUtc")] public DateTime FirstFailedUtc { get; set; }
        [DataMember(Name = "lastAttemptUtc", EmitDefaultValue = false)] public DateTime? LastAttemptUtc { get; set; }
        [DataMember(Name = "retryCount")] public int RetryCount { get; set; }
        [DataMember(Name = "nextRetryUtc", EmitDefaultValue = false)] public DateTime? NextRetryUtc { get; set; }

        public PendingProjectInfo ToProjectInfo()
        {
            return new PendingProjectInfo
            {
                ProjectName = ProjectName,
                ProjectPath = ProjectPath,
                PortalMajorVersion = PortalMajorVersion,
                Reason = Reason
            };
        }
    }

    [DataContract]
    internal sealed class PendingBackupData
    {
        [DataMember(Name = "items")]
        public List<PendingBackupItem> Items { get; set; }

        public PendingBackupData()
        {
            Items = new List<PendingBackupItem>();
        }
    }

    /// <summary>
    /// 未完成备份队列的持久化存储。托盘重启、换班、远程会话断开后，
    /// 仍然知道哪些工程没有备份成功，以及下一次允许重试的时间。
    /// </summary>
    public sealed class PendingBackupStore
    {
        private readonly object _gate = new object();
        private readonly string _filePath;
        private readonly Logger _log;
        private PendingBackupData _data;

        public PendingBackupStore(string filePath, Logger log)
        {
            _filePath = filePath;
            _log = log;
            _data = Load();
        }

        public string FilePath
        {
            get { return _filePath; }
        }

        public List<PendingBackupItem> Snapshot()
        {
            lock (_gate)
            {
                return _data.Items.Select(Clone).ToList();
            }
        }

        public PendingBackupItem Get(string projectPath)
        {
            if (string.IsNullOrEmpty(projectPath))
            {
                return null;
            }

            lock (_gate)
            {
                PendingBackupItem item = Find(projectPath);
                return item == null ? null : Clone(item);
            }
        }

        public void RecordFailure(PendingProjectInfo info, string trigger, int retryMinutes,
            bool attempted, DateTime utcNow)
        {
            if (info == null || string.IsNullOrEmpty(info.ProjectPath))
            {
                return;
            }

            lock (_gate)
            {
                string projectPath = NormalizePath(info.ProjectPath);
                PendingBackupItem item = Find(projectPath);
                if (item == null)
                {
                    item = new PendingBackupItem
                    {
                        ProjectPath = projectPath,
                        FirstFailedUtc = utcNow
                    };
                    _data.Items.Add(item);
                }

                item.ProjectName = info.ProjectName;
                item.PortalMajorVersion = info.PortalMajorVersion;
                item.Reason = info.Reason;
                item.SourceTrigger = trigger;

                if (attempted)
                {
                    item.LastAttemptUtc = utcNow;
                    item.RetryCount = item.RetryCount + 1;
                    item.NextRetryUtc = utcNow.AddMinutes(NormalizeRetryMinutes(retryMinutes));
                }

                Save();
            }
        }

        /// <summary>自动/手动补备真正开始前调用，确保失败后不会每 15 秒反复重试。</summary>
        public void MarkAttempt(IEnumerable<string> projectPaths, int retryMinutes, DateTime utcNow)
        {
            if (projectPaths == null)
            {
                return;
            }

            lock (_gate)
            {
                bool changed = false;
                foreach (string path in projectPaths.Where(p => !string.IsNullOrEmpty(p)))
                {
                    PendingBackupItem item = Find(path);
                    if (item == null)
                    {
                        continue;
                    }

                    item.LastAttemptUtc = utcNow;
                    item.RetryCount = item.RetryCount + 1;
                    item.NextRetryUtc = utcNow.AddMinutes(NormalizeRetryMinutes(retryMinutes));
                    changed = true;
                }

                if (changed)
                {
                    Save();
                }
            }
        }

        public void RecordSuccess(string projectPath)
        {
            if (string.IsNullOrEmpty(projectPath))
            {
                return;
            }

            lock (_gate)
            {
                PendingBackupItem item = Find(projectPath);
                if (item == null)
                {
                    return;
                }

                _data.Items.Remove(item);
                Save();
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                if (_data.Items.Count == 0)
                {
                    return;
                }

                _data.Items.Clear();
                Save();
            }
        }

        private PendingBackupItem Find(string projectPath)
        {
            string normalized = NormalizePath(projectPath);
            return _data.Items.FirstOrDefault(item =>
                string.Equals(item.ProjectPath, normalized, StringComparison.OrdinalIgnoreCase));
        }

        private static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return path;
            }

            try
            {
                return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
            }
            catch
            {
                return path;
            }
        }

        private static int NormalizeRetryMinutes(int retryMinutes)
        {
            return retryMinutes <= 0 ? 60 : retryMinutes;
        }

        private static PendingBackupItem Clone(PendingBackupItem item)
        {
            return new PendingBackupItem
            {
                ProjectPath = item.ProjectPath,
                ProjectName = item.ProjectName,
                PortalMajorVersion = item.PortalMajorVersion,
                Reason = item.Reason,
                SourceTrigger = item.SourceTrigger,
                FirstFailedUtc = item.FirstFailedUtc,
                LastAttemptUtc = item.LastAttemptUtc,
                RetryCount = item.RetryCount,
                NextRetryUtc = item.NextRetryUtc
            };
        }

        private PendingBackupData Load()
        {
            try
            {
                if (!File.Exists(_filePath))
                {
                    return new PendingBackupData();
                }

                using (var stream = File.OpenRead(_filePath))
                {
                    var serializer = new DataContractJsonSerializer(typeof(PendingBackupData));
                    var data = serializer.ReadObject(stream) as PendingBackupData;
                    if (data != null)
                    {
                        if (data.Items == null)
                        {
                            data.Items = new List<PendingBackupItem>();
                        }

                        data.Items.RemoveAll(item => item == null || string.IsNullOrEmpty(item.ProjectPath));
                        return data;
                    }
                }
            }
            catch (Exception ex)
            {
                if (_log != null)
                {
                    _log.Warn("读取未完成备份队列失败，按空队列处理：" + ex.Message);
                }
            }

            return new PendingBackupData();
        }

        private void Save()
        {
            try
            {
                string directory = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                string temp = _filePath + ".tmp";
                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var serializer = new DataContractJsonSerializer(typeof(PendingBackupData));
                    serializer.WriteObject(stream, _data);
                }

                if (File.Exists(_filePath))
                {
                    try
                    {
                        File.Replace(temp, _filePath, null);
                    }
                    catch (Exception)
                    {
                        File.Delete(_filePath);
                        File.Move(temp, _filePath);
                    }
                }
                else
                {
                    File.Move(temp, _filePath);
                }
            }
            catch (Exception ex)
            {
                if (_log != null)
                {
                    _log.Warn("保存未完成备份队列失败：" + ex.Message);
                }
            }
        }
    }
}
