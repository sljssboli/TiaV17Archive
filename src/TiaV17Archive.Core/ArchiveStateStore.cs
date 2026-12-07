using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace TiaV17Archive.Core
{
    [DataContract]
    public sealed class ProjectBackupState
    {
        [DataMember(Name = "path")] public string Path { get; set; }
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "lastSuccessUtc")] public DateTime LastSuccessUtc { get; set; }
        [DataMember(Name = "lastModifiedUtc", EmitDefaultValue = false)] public DateTime? LastModifiedUtc { get; set; }
        [DataMember(Name = "lastModifiedBy", EmitDefaultValue = false)] public string LastModifiedBy { get; set; }
        [DataMember(Name = "lastArchiveFile", EmitDefaultValue = false)] public string LastArchiveFile { get; set; }
    }

    [DataContract]
    public sealed class ArchiveStateData
    {
        [DataMember(Name = "lastScheduledRoundUtc", EmitDefaultValue = false)]
        public DateTime? LastScheduledRoundUtc { get; set; }

        [DataMember(Name = "projects")]
        public List<ProjectBackupState> Projects { get; set; }

        public ArchiveStateData()
        {
            Projects = new List<ProjectBackupState>();
        }
    }

    /// <summary>
    /// 跨进程重启的状态：上次定时轮次时间、每个工程上次成功备份时间与上次已知修改时间。
    /// 用于"本周期已备份则跳过"与"未修改则跳过"。
    /// </summary>
    public sealed class ArchiveStateStore
    {
        private readonly object _gate = new object();
        private readonly string _filePath;
        private ArchiveStateData _data;

        public ArchiveStateStore(string filePath)
        {
            _filePath = filePath;
            _data = Load();
        }

        public DateTime? LastScheduledRoundUtc
        {
            get
            {
                lock (_gate) { return _data.LastScheduledRoundUtc; }
            }
        }

        public void MarkScheduledRound(DateTime utcNow)
        {
            lock (_gate)
            {
                _data.LastScheduledRoundUtc = utcNow;
                Save();
            }
        }

        public ProjectBackupState GetProject(string projectPath)
        {
            if (string.IsNullOrEmpty(projectPath))
            {
                return null;
            }

            lock (_gate)
            {
                return _data.Projects.FirstOrDefault(p =>
                    string.Equals(p.Path, projectPath, StringComparison.OrdinalIgnoreCase));
            }
        }

        /// <summary>最近一次成功备份时间是否落在 [cycleStart, +∞)。</summary>
        public bool WasBackedUpSince(string projectPath, DateTime cycleStartUtc)
        {
            ProjectBackupState state = GetProject(projectPath);
            return state != null && state.LastSuccessUtc >= cycleStartUtc;
        }

        /// <summary>曾经成功归档过的目录，清理时不能因为规则改了就把旧目录漏掉。</summary>
        public List<string> GetKnownArchiveDirectories()
        {
            lock (_gate)
            {
                return _data.Projects
                    .Where(p => !string.IsNullOrEmpty(p.LastArchiveFile))
                    .Select(p =>
                    {
                        try { return Path.GetDirectoryName(p.LastArchiveFile); }
                        catch { return null; }
                    })
                    .Where(p => !string.IsNullOrEmpty(p))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }

        /// <summary>每个工程最近一次成功归档的完整路径，清理时永不删除。</summary>
        public HashSet<string> GetLastArchivePaths()
        {
            lock (_gate)
            {
                return new HashSet<string>(
                    _data.Projects
                        .Where(p => !string.IsNullOrEmpty(p.LastArchiveFile))
                        .Select(p => p.LastArchiveFile),
                    StringComparer.OrdinalIgnoreCase);
            }
        }

        public void RecordSuccess(string projectPath, string projectName, DateTime utcNow,
            DateTime? lastModifiedUtc, string lastModifiedBy, string archiveFile)
        {
            lock (_gate)
            {
                ProjectBackupState state = _data.Projects.FirstOrDefault(p =>
                    string.Equals(p.Path, projectPath, StringComparison.OrdinalIgnoreCase));

                if (state == null)
                {
                    state = new ProjectBackupState { Path = projectPath };
                    _data.Projects.Add(state);
                }

                state.Name = projectName;
                state.LastSuccessUtc = utcNow;
                state.LastArchiveFile = archiveFile;

                if (lastModifiedUtc.HasValue)
                {
                    state.LastModifiedUtc = lastModifiedUtc;
                    state.LastModifiedBy = lastModifiedBy;
                }

                Save();
            }
        }

        public void RecordObservedModification(string projectPath, string projectName,
            DateTime? lastModifiedUtc, string lastModifiedBy)
        {
            if (!lastModifiedUtc.HasValue)
            {
                return;
            }

            lock (_gate)
            {
                ProjectBackupState state = _data.Projects.FirstOrDefault(p =>
                    string.Equals(p.Path, projectPath, StringComparison.OrdinalIgnoreCase));

                if (state == null)
                {
                    state = new ProjectBackupState { Path = projectPath, Name = projectName };
                    _data.Projects.Add(state);
                }

                state.Name = projectName;
                state.LastModifiedUtc = lastModifiedUtc;
                state.LastModifiedBy = lastModifiedBy;
                Save();
            }
        }

        private ArchiveStateData Load()
        {
            try
            {
                if (File.Exists(_filePath))
                {
                    using (var stream = File.OpenRead(_filePath))
                    {
                        var serializer = new DataContractJsonSerializer(typeof(ArchiveStateData));
                        var data = serializer.ReadObject(stream) as ArchiveStateData;
                        if (data != null)
                        {
                            if (data.Projects == null)
                            {
                                data.Projects = new List<ProjectBackupState>();
                            }
                            return data;
                        }
                    }
                }
            }
            catch
            {
            }

            return new ArchiveStateData();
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
                    var serializer = new DataContractJsonSerializer(typeof(ArchiveStateData));
                    serializer.WriteObject(stream, _data);
                }

                if (File.Exists(_filePath))
                {
                    File.Replace(temp, _filePath, null);
                }
                else
                {
                    File.Move(temp, _filePath);
                }
            }
            catch
            {
            }
        }
    }
}
