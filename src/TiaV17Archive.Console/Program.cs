using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using TiaV17Archive.Core;

namespace TiaV17Archive.ConsoleApp
{
    /// <summary>控制台版（需求文档 §5）：验证目标机 API、归档格式和日志机制。支持多版本。</summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (args != null && args.Length > 0)
            {
                switch (args[0].Trim().ToLowerInvariant())
                {
                    case "--register-openness":
                        return RegisterOpenness();
                    case "--probe-attach":
                        return ProbeAttach();
                    case "--versions":
                        return ListVersions();
                    case "--self-check":
                        return SelfCheck(args.Length > 1 ? args[1] : null);
                    default:
                        Console.Error.WriteLine("未知参数：" + args[0]);
                        PrintUsage();
                        return 2;
                }
            }

            AppSettings settings = AppSettings.Load();
            var errors = settings.Validate();
            if (errors.Count > 0)
            {
                foreach (string error in errors)
                {
                    Console.Error.WriteLine("配置错误：" + error);
                }
                return 2;
            }

            var log = new Logger(settings.BackupRoot);
            var alert = new AlertSink(log);
            log.WriteFailed += message => alert.Raise("LogWriteFailed", "日志写入失败：" + message);

            log.Info("===== TIA AutoArchiver 控制台版启动 =====");
            log.Info(string.Format(
                "配置：备份目录={0}，倒计时={1} 秒，重试={2} 次，去重={3} 分钟，保留={4} 天，模式={5}，允许立即归档={6}",
                settings.BackupRoot, settings.CountdownSeconds, settings.RetryCount,
                settings.DeduplicationMinute, settings.RetentionDay, settings.ArchiveMode, settings.AllowImmediateArchive));

            string targetsPath = ArchiveTargetsConfig.ResolveFilePath(AppDomain.CurrentDomain.BaseDirectory);
            var resolver = new ArchiveTargetResolver(targetsPath, settings.BackupRoot, log);
            log.Info(string.Format("归档目录配置：{0}，默认目录 {1}，规则 {2} 条，按工程名分目录={3}",
                targetsPath, resolver.Config.Default,
                resolver.Config.Rules == null ? 0 : resolver.Config.Rules.Count,
                resolver.Config.IsAutoFolderEnabled));

            var pendingStore = new PendingBackupStore(AppPaths.PendingFilePath, log);
            var interruptionMarker = new ArchiveInterruptionMarker(AppPaths.InterruptionFilePath, log);

            ArchiveInterruptionData interrupted;
            if (interruptionMarker.TryRead(out interrupted))
            {
                log.Warn(string.Format(
                    "上次归档可能被中断，包可能不完整：{0}（工程 {1}，开始于 {2:yyyy-MM-dd HH:mm:ss}）",
                    interrupted.ArchiveFilePath,
                    string.IsNullOrEmpty(interrupted.ProjectName) ? "未知" : interrupted.ProjectName,
                    interrupted.StartedUtc.ToLocalTime()));
                interruptionMarker.Clear();
            }

            var service = new TiaArchiveService(settings, resolver, log, alert, new ConsoleCountdown(log), new ConsoleArchiveProgress(),
                new ArchiveStateStore(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "archive-state.json")),
                new ProjectHistoryStore(System.IO.Path.GetDirectoryName(log.CurrentLogFilePath), log),
                pendingStore: pendingStore,
                interruptionMarker: interruptionMarker);

            ArchiveRoundSummary summary = service.RunRound(new ArchiveRoundOptions
            {
                Trigger = "命令行",
                OnlyBackupWhenModified = settings.OnlyBackupWhenModified
            }, CancellationToken.None);

            if (summary == null)
            {
                log.Warn("本轮归档被忽略。");
                return 1;
            }

            string result = summary.FailedCount == 0
                ? "完成"
                : string.Format("完成但有 {0} 项失败", summary.FailedCount);

            log.Info("本轮扫描归档" + result + "。");
            return summary.FailedCount == 0 ? 0 : 1;
        }

        private static void PrintUsage()
        {
            Console.WriteLine("用法：");
            Console.WriteLine("  TiaV17Archive.Console.exe                     执行一轮归档（覆盖所有已安装版本）");
            Console.WriteLine("  TiaV17Archive.Console.exe --register-openness 把当前 exe 写入所有版本的白名单（需管理员）");
            Console.WriteLine("  TiaV17Archive.Console.exe --probe-attach      只连接并读取工程状态，不归档不保存");
            Console.WriteLine("  TiaV17Archive.Console.exe --versions          列出本机已安装的 Openness 版本");
            Console.WriteLine("  TiaV17Archive.Console.exe --self-check [exe] 检查 Openness 组件 / 安全组 / 白名单（默认检查同目录的托盘 exe）");
        }

        private static int SelfCheck(string executablePath)
        {
            string exe = executablePath;
            if (string.IsNullOrWhiteSpace(exe))
            {
                // 托盘 exe 才是真正执行归档的那个；缺省检查它，便于远程诊断。
                string tray = System.IO.Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory, "TiaV17Archive.Tray.exe");
                exe = System.IO.File.Exists(tray)
                    ? tray
                    : (Assembly.GetEntryAssembly() == null ? null : Assembly.GetEntryAssembly().Location);
            }

            OpennessSelfCheck check = OpennessSelfCheck.Run(exe);
            Console.WriteLine(check.BuildReport());
            return check.HasProblems ? 1 : 0;
        }

        private static int ListVersions()
        {
            List<OpennessVersion> versions = OpennessVersionCatalog.Discover();
            if (versions.Count == 0)
            {
                Console.WriteLine("未发现 Openness 安装。");
                return 1;
            }

            foreach (OpennessVersion version in versions)
            {
                Console.WriteLine(string.Format("V{0}  程序集 {1}  目录 {2}",
                    version.Major, version.AssemblyVersion, version.Directory));
            }

            return 0;
        }

        /// <summary>把当前 exe 的指纹写入所有已安装版本的白名单。</summary>
        private static int RegisterOpenness()
        {
            if (!OpennessWhitelistRegistrar.IsAdministrator())
            {
                Console.Error.WriteLine("需要管理员权限。请右键以管理员身份运行本程序。");
                return 3;
            }

            List<OpennessVersion> versions = OpennessVersionCatalog.Discover();
            if (versions.Count == 0)
            {
                Console.Error.WriteLine("未发现 Openness 安装，无法登记。");
                return 1;
            }

            string exePath = Assembly.GetEntryAssembly().Location;
            var entries = new List<OpennessWhitelistRegistrar.WhitelistEntry>();
            foreach (OpennessVersion version in versions)
            {
                entries.Add(OpennessWhitelistRegistrar.BuildEntry(exePath, version.Major));
            }

            Console.WriteLine("即将把以下指纹写入 Openness 白名单（仅本机）：");
            foreach (var entry in entries)
            {
                Console.WriteLine(entry);
                Console.WriteLine();
            }

            Console.WriteLine("这等价于预先授权该程序访问 TIA Portal。仅限受控归档环境使用。");
            Console.Write("确认写入请输入 YES：");

            string answer = Console.ReadLine();
            if (!string.Equals((answer ?? string.Empty).Trim(), "YES", StringComparison.Ordinal))
            {
                Console.WriteLine("已取消，未做任何修改。");
                return 1;
            }

            int failures = 0;
            foreach (var entry in entries)
            {
                try
                {
                    int removed = OpennessWhitelistRegistrar.Register(entry);
                    string verifyMessage;
                    bool ok = OpennessWhitelistRegistrar.Verify(entry, out verifyMessage);
                    Console.WriteLine("V" + entry.PortalMajorVersion + " 写入完成，清理过期条目 " + removed + " 个。" + verifyMessage);
                    if (!ok)
                    {
                        failures++;
                    }
                }
                catch (Exception ex)
                {
                    failures++;
                    Console.Error.WriteLine("V" + entry.PortalMajorVersion + " 写入失败：" + ex.Message);
                }
            }

            if (failures == 0)
            {
                Console.WriteLine("全部版本已登记。若 TIA 正在运行，请重启 TIA 后再运行 --probe-attach 观察。");
            }

            return failures == 0 ? 0 : 1;
        }

        /// <summary>逐版本只 Attach 并读取工程状态，用于验证白名单。不归档、不保存、不关闭工程。</summary>
        private static int ProbeAttach()
        {
            int exitCode = 0;

            foreach (OpennessVersion version in OpennessVersionCatalog.Discover())
            {
                IOpennessHost host = null;
                try
                {
                    host = OpennessHostLoader.Create(version);
                    TiaProcessInfo[] processes = host.GetProcesses();
                    Console.WriteLine("V" + version.Major + "：检测到实例 " + processes.Length + " 个");

                    foreach (TiaProcessInfo process in processes)
                    {
                        if (!process.HasUserInterface || string.IsNullOrEmpty(process.ProjectFilePath))
                        {
                            continue;
                        }

                        Console.WriteLine("  PID " + process.Id + " 正在 Attach ...");
                        string error = host.Attach(process.Id);
                        if (error != null)
                        {
                            exitCode = 1;
                            Console.Error.WriteLine("  PID " + process.Id + " Attach 失败：" + error);
                            continue;
                        }

                        try
                        {
                            ProjectSnapshot snapshot = host.ReadProject();
                            Console.WriteLine(string.Format("  工程：{0} | {1} | IsModified={2}",
                                snapshot == null ? "?" : snapshot.Name,
                                snapshot == null ? "?" : snapshot.FilePath,
                                snapshot == null || !snapshot.IsModified.HasValue ? "未知" : snapshot.IsModified.Value.ToString()));
                        }
                        finally
                        {
                            host.Detach();
                            Console.WriteLine("  PID " + process.Id + " 已释放连接（工程未保存、未关闭）");
                        }
                    }
                }
                catch (Exception ex)
                {
                    exitCode = 1;
                    Console.Error.WriteLine("V" + version.Major + " 探测失败：" + ex.GetType().Name + ": " + ex.Message);
                }
                finally
                {
                    if (host != null)
                    {
                        try { host.Dispose(); } catch { }
                    }
                }
            }

            return exitCode;
        }
    }
}
