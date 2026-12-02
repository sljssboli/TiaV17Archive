using System;
using System.Threading;
using TiaV17Archive.Core;

namespace TiaV17Archive.ConsoleApp
{
    /// <summary>控制台版归档进行中提示：按 Core 提供的进度快照输出百分比。</summary>
    internal sealed class ConsoleArchiveProgress : IArchiveProgress
    {
        public IArchiveProgressSession Begin(ArchiveProgressRequest request)
        {
            DateTime startedAt = DateTime.Now;

            Console.WriteLine();
            Console.WriteLine("[归档中] 正在归档工程：" + request.ProjectName);
            Console.WriteLine("[归档中] 工程路径：" + request.ProjectPath);
            Console.WriteLine(string.Format("[归档中] 预估耗时 {0:F0} 秒（依据 {1} 次历史记录）",
                request.EstimatedSeconds, request.SampleCount));
            Console.WriteLine("[归档中] 归档期间 TIA 界面可能显示『无响应』，属正常，请勿关闭 TIA。");

            Timer timer = new Timer(
                _ =>
                {
                    if (request.GetSnapshot == null)
                    {
                        return;
                    }

                    ArchiveProgressSnapshot snapshot = request.GetSnapshot();
                    Console.WriteLine(string.Format(
                        "[归档中] {0,3:F0}%  已用 {1:F0} 秒{2}  {3}",
                        snapshot.Percent * 100,
                        snapshot.Elapsed.TotalSeconds,
                        snapshot.Remaining.HasValue ? string.Format("，剩余约 {0:F0} 秒", snapshot.Remaining.Value.TotalSeconds) : string.Empty,
                        snapshot.Basis));
                },
                null,
                5000,
                5000);

            return new Session(timer, startedAt);
        }

        private sealed class Session : IArchiveProgressSession
        {
            private readonly Timer _timer;
            private readonly DateTime _startedAt;
            private int _disposed;

            public Session(Timer timer, DateTime startedAt)
            {
                _timer = timer;
                _startedAt = startedAt;
            }

            public void Complete(bool succeeded)
            {
                try { _timer.Dispose(); } catch { }

                Console.WriteLine(string.Format("[归档中] {0}，用时 {1:F1} 秒。",
                    succeeded ? "归档完成 100%" : "归档失败",
                    (DateTime.Now - _startedAt).TotalSeconds));
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                {
                    return;
                }

                try { _timer.Dispose(); } catch { }
            }
        }
    }
}
