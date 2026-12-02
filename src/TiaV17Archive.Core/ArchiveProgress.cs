using System;

namespace TiaV17Archive.Core
{
    public sealed class ArchiveProgressRequest
    {
        public string ProjectName { get; set; }
        public string ProjectPath { get; set; }
        public double EstimatedSeconds { get; set; }
        public int SampleCount { get; set; }

        /// <summary>进度计算委托（由 Core 提供，界面只负责渲染）。</summary>
        public Func<ArchiveProgressSnapshot> GetSnapshot { get; set; }
    }

    public interface IArchiveProgressSession : IDisposable
    {
        /// <summary>归档调用结束：succeeded 决定界面显示完成还是失败。</summary>
        void Complete(bool succeeded);
    }

    /// <summary>
    /// 归档进行中的前台提示（需求文档 §3.2 的补充）。
    /// project.Archive() 是同步 IO 调用，期间 TIA 主界面可能显示"无响应"，
    /// 需要用独立窗口明确告知现场人员这是正常归档过程，不是进程卡死。
    /// </summary>
    public interface IArchiveProgress
    {
        /// <summary>显示提示；不得阻塞归档线程。</summary>
        IArchiveProgressSession Begin(ArchiveProgressRequest request);
    }

    public sealed class NullArchiveProgress : IArchiveProgress
    {
        public IArchiveProgressSession Begin(ArchiveProgressRequest request)
        {
            return new NullSession();
        }

        private sealed class NullSession : IArchiveProgressSession
        {
            public void Complete(bool succeeded)
            {
            }

            public void Dispose()
            {
            }
        }
    }
}
