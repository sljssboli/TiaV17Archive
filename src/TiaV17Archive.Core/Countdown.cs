using System;
using System.Threading;

namespace TiaV17Archive.Core
{
    public sealed class CountdownRequest
    {
        public string ProjectName { get; set; }
        public string ProjectPath { get; set; }
        public int Seconds { get; set; }
        public bool AllowImmediate { get; set; }

        /// <summary>返回 true 表示工程已重新进入未保存状态。</summary>
        public Func<bool> IsProjectModified { get; set; }
    }

    public enum CountdownStatus
    {
        Finished,
        CancelledByUser,
        AbortedProjectModified
    }

    public sealed class CountdownOutcome
    {
        public CountdownStatus Status { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime EndedAt { get; set; }
        public int LastRemainingSeconds { get; set; }
        public string UserAction { get; set; }
        public string Message { get; set; }
    }

    /// <summary>倒计时通知界面（需求文档 §3.2 / §6）。控制台版与托盘版各自实现。</summary>
    public interface IArchiveCountdown
    {
        CountdownOutcome Run(CountdownRequest request, CancellationToken cancellationToken);
    }
}
