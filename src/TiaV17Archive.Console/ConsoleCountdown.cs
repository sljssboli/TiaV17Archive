using System;
using System.Threading;
using TiaV17Archive.Core;

namespace TiaV17Archive.ConsoleApp
{
    /// <summary>控制台倒计时通知（需求文档 §3.2）：显示剩余秒数，按 C 取消，按 N 立即归档。</summary>
    internal sealed class ConsoleCountdown : IArchiveCountdown
    {
        private readonly Logger _log;

        public ConsoleCountdown(Logger log)
        {
            _log = log;
        }

        public CountdownOutcome Run(CountdownRequest request, CancellationToken cancellationToken)
        {
            var outcome = new CountdownOutcome
            {
                StartedAt = DateTime.Now,
                UserAction = "None"
            };

            Console.WriteLine();
            Console.WriteLine("================ 归档倒计时 ================");
            Console.WriteLine("工程名称：" + request.ProjectName);
            Console.WriteLine("工程路径：" + request.ProjectPath);
            Console.WriteLine("倒计时：" + request.Seconds + " 秒");
            Console.WriteLine("按 C 取消归档" + (request.AllowImmediate ? "，按 N 立即归档" : string.Empty));
            Console.WriteLine("============================================");

            for (int remaining = request.Seconds; remaining > 0; remaining--)
            {
                outcome.LastRemainingSeconds = remaining;
                Console.WriteLine(string.Format("[倒计时] 剩余 {0} 秒", remaining));

                for (int slice = 0; slice < 10; slice++)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        outcome.Status = CountdownStatus.CancelledByUser;
                        outcome.UserAction = "Cancel";
                        outcome.Message = "程序退出，倒计时中止";
                        return Finish(outcome);
                    }

                    ConsoleKey key;
                    if (TryReadKey(out key))
                    {
                        if (key == ConsoleKey.C)
                        {
                            outcome.Status = CountdownStatus.CancelledByUser;
                            outcome.UserAction = "Cancel";
                            outcome.Message = "工程师在控制台按 C 取消归档";
                            Console.WriteLine("[倒计时] 已取消");
                            return Finish(outcome);
                        }

                        if (key == ConsoleKey.N && request.AllowImmediate)
                        {
                            outcome.Status = CountdownStatus.Finished;
                            outcome.UserAction = "Immediate";
                            Console.WriteLine("[倒计时] 立即归档");
                            return Finish(outcome);
                        }
                    }

                    Thread.Sleep(100);
                }

                if (request.IsProjectModified != null && request.IsProjectModified())
                {
                    outcome.Status = CountdownStatus.AbortedProjectModified;
                    outcome.Message = "倒计时期间检测到工程重新进入未保存状态";
                    Console.WriteLine("[倒计时] " + outcome.Message);
                    return Finish(outcome);
                }
            }

            outcome.Status = CountdownStatus.Finished;
            return Finish(outcome);
        }

        private static CountdownOutcome Finish(CountdownOutcome outcome)
        {
            outcome.EndedAt = DateTime.Now;
            return outcome;
        }

        private static bool TryReadKey(out ConsoleKey key)
        {
            key = ConsoleKey.NoName;
            try
            {
                if (!Console.KeyAvailable)
                {
                    return false;
                }

                key = Console.ReadKey(true).Key;
                return true;
            }
            catch (InvalidOperationException)
            {
                // 输入被重定向（例如日志采集）时无法读取按键。
                return false;
            }
        }
    }
}
