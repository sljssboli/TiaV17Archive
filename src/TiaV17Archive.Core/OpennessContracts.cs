using System;

namespace TiaV17Archive.Core
{
    /// <summary>跨 AppDomain 传递的 TIA 进程信息（对应 Siemens TiaPortalProcess）。</summary>
    [Serializable]
    public sealed class TiaProcessInfo
    {
        public int Id { get; set; }
        public int PortalMajorVersion { get; set; }
        public bool HasUserInterface { get; set; }
        public string ProjectFilePath { get; set; }
        public string ExecutablePath { get; set; }

        public override string ToString()
        {
            return "V" + PortalMajorVersion + " PID:" + Id;
        }
    }

    /// <summary>跨 AppDomain 传递的工程快照。</summary>
    [Serializable]
    public sealed class ProjectSnapshot
    {
        public string Name { get; set; }
        public string FilePath { get; set; }
        public string Version { get; set; }
        public bool? IsModified { get; set; }

        /// <summary>工程最后修改时间（TIA 记录的 UTC 时间）。</summary>
        public DateTime? LastModifiedUtc { get; set; }

        /// <summary>工程最后修改者。</summary>
        public string LastModifiedBy { get; set; }

        /// <summary>Attach 后实例中没有任何已打开工程（前台工程已关闭）。</summary>
        public bool NoOpenProject { get; set; }

        public string Error { get; set; }
    }

    public enum ArchiveCallStatus
    {
        Succeeded,
        Denied,
        UserAborted,
        Failed
    }

    /// <summary>跨 AppDomain 传递的归档调用结果。</summary>
    [Serializable]
    public sealed class ArchiveCallInfo
    {
        public ArchiveCallStatus Status { get; set; }
        public string ErrorType { get; set; }
        public string ErrorMessage { get; set; }
        public double DurationSeconds { get; set; }
    }

    /// <summary>
    /// 版本隔离的 Openness 宿主：每个 TIA 主版本在独立 AppDomain 中加载对应的
    /// Siemens.Engineering.dll，避免同进程内多版本程序集冲突。
    /// 实现类位于 TiaV17Archive.Host 程序集。
    /// </summary>
    public interface IOpennessHost : IDisposable
    {
        /// <summary>在使用任何西门子类型前调用，指定该版本 Openness DLL 所在目录。</summary>
        void Initialize(string siemensDirectory);

        TiaProcessInfo[] GetProcesses();

        /// <summary>成功返回 null；失败返回 "分类|消息"（DENIED / ABORT / OTHER）。</summary>
        string Attach(int processId);

        ProjectSnapshot ReadProject();

        /// <summary>读工程脏状态；读不到返回 null。</summary>
        bool? ReadModified();

        ArchiveCallInfo Archive(string targetDirectory, string targetName, string archiveMode);

        /// <summary>释放 Attach 会话（不关闭工程、不关闭 TIA）。</summary>
        void Detach();
    }
}
