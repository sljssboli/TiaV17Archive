using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace TiaV17Archive.Core
{
    [DataContract]
    public sealed class ArchiveInterruptionData
    {
        [DataMember(Name = "archiveFilePath")] public string ArchiveFilePath { get; set; }
        [DataMember(Name = "projectName")] public string ProjectName { get; set; }
        [DataMember(Name = "startedUtc")] public DateTime StartedUtc { get; set; }
    }

    /// <summary>
    /// 归档开始时写“正在归档”标记，正常结束后删除。
    /// 进程被强制退出/断电时标记会留下，下次启动即可发现并提示
    /// “上次归档可能留下了不完整包”。
    /// </summary>
    public sealed class ArchiveInterruptionMarker
    {
        private readonly object _gate = new object();
        private readonly string _filePath;
        private readonly Logger _log;

        public ArchiveInterruptionMarker(string filePath, Logger log)
        {
            _filePath = filePath;
            _log = log;
        }

        public void Begin(string archiveFilePath, string projectName, DateTime utcNow)
        {
            try
            {
                lock (_gate)
                {
                    string directory = Path.GetDirectoryName(_filePath);
                    if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }

                    var data = new ArchiveInterruptionData
                    {
                        ArchiveFilePath = archiveFilePath,
                        ProjectName = projectName,
                        StartedUtc = utcNow
                    };

                    string temp = _filePath + ".tmp";
                    using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        var serializer = new DataContractJsonSerializer(typeof(ArchiveInterruptionData));
                        serializer.WriteObject(stream, data);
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
            }
            catch (Exception ex)
            {
                if (_log != null)
                {
                    _log.Warn("写入归档进行中标记失败：" + ex.Message);
                }
            }
        }

        public void End()
        {
            try
            {
                lock (_gate)
                {
                    if (File.Exists(_filePath))
                    {
                        File.Delete(_filePath);
                    }
                }
            }
            catch (Exception ex)
            {
                if (_log != null)
                {
                    _log.Warn("清理归档进行中标记失败：" + ex.Message);
                }
            }
        }

        public bool TryRead(out ArchiveInterruptionData data)
        {
            data = null;
            try
            {
                lock (_gate)
                {
                    if (!File.Exists(_filePath))
                    {
                        return false;
                    }

                    using (var stream = File.OpenRead(_filePath))
                    {
                        var serializer = new DataContractJsonSerializer(typeof(ArchiveInterruptionData));
                        data = serializer.ReadObject(stream) as ArchiveInterruptionData;
                    }

                    return data != null;
                }
            }
            catch (Exception ex)
            {
                if (_log != null)
                {
                    _log.Warn("读取归档进行中标记失败：" + ex.Message);
                }

                return false;
            }
        }

        public void Clear()
        {
            End();
        }
    }
}
