using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace TiaV17Archive.Core
{
    public sealed class ArchiveRoundSummary
    {
        public int InstanceCount { get; set; }
        public int ArchivedCount { get; set; }
        public int SkippedCount { get; set; }
        public int FailedCount { get; set; }
        public int CancelledCount { get; set; }

        /// <summary>本轮未成功备份的工程（用于"未完成提醒"）。</summary>
        public List<PendingProjectInfo> Pending { get; private set; }

        public ArchiveRoundSummary()
        {
            Pending = new List<PendingProjectInfo>();
        }
    }

    /// <summary>本轮未完成备份的工程。</summary>
    public sealed class PendingProjectInfo
    {
        public string ProjectName { get; set; }
        public string ProjectPath { get; set; }
        public int PortalMajorVersion { get; set; }
        public string Reason { get; set; }

        /// <summary>是否已经真正执行过归档尝试（用于设置补备重试间隔）。</summary>
        public bool Attempted { get; set; }
    }

    /// <summary>一轮归档的可选策略（定时/手动/重试）。</summary>
    public sealed class ArchiveRoundOptions
    {
        public string Trigger { get; set; }

        /// <summary>周期起点（UTC）。配合 SkipAlreadyBackedUpInCycle 使用。</summary>
        public DateTime? CycleStartUtc { get; set; }

        /// <summary>本周期内已成功备份的工程直接跳过。</summary>
        public bool SkipAlreadyBackedUpInCycle { get; set; }

        /// <summary>仅当工程自上次备份后被修改过才备份。</summary>
        public bool OnlyBackupWhenModified { get; set; }

        /// <summary>仅处理这些工程（规范化路径）；为空表示不限制。用于"未完成补备"。</summary>
        public List<string> OnlyProjectPaths { get; set; }

        /// <summary>本轮倒计时秒数；为空使用全局 CountdownSeconds。</summary>
        public int? CountdownSeconds { get; set; }

        /// <summary>手动/补备轮次强制归档：忽略“仅修改后备份”和去重窗口。</summary>
        public bool Force { get; set; }

        public ArchiveRoundOptions()
        {
            Trigger = "手动";
            OnlyProjectPaths = null;
        }
    }

    /// <summary>
    /// 一轮归档流程（需求文档 §4 判定树）。
    /// 逐版本、逐实例串行处理：一个 TIA 程序归档完成后再处理下一个，
    /// 每个版本使用独立 AppDomain 加载对应 Openness DLL。
    /// </summary>
    public sealed class TiaArchiveService
    {
        private const int MaxNameConflictSuffix = 20;

        private readonly AppSettings _settings;
        private readonly ArchiveTargetResolver _targets;
        private readonly Logger _log;
        private readonly AlertSink _alert;
        private readonly IArchiveCountdown _countdown;
        private readonly IArchiveProgress _progress;
        private readonly ArchiveStateStore _state;
        private readonly ProjectHistoryStore _history;
        private readonly OpennessHostPool _hostPool;
        private readonly PendingBackupStore _pendingStore;
        private readonly ArchiveInterruptionMarker _interruptionMarker;
        private readonly object _dedupGate = new object();
        private readonly object _cleanupGate = new object();
        private readonly HashSet<string> _roundTargetDirectories =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _lastSuccess =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private int _roundRunning;

        public TiaArchiveService(AppSettings settings, ArchiveTargetResolver targets, Logger log, AlertSink alert,
            IArchiveCountdown countdown, IArchiveProgress progress,
            ArchiveStateStore state, ProjectHistoryStore history,
            OpennessHostPool hostPool = null,
            PendingBackupStore pendingStore = null,
            ArchiveInterruptionMarker interruptionMarker = null)
        {
            _settings = settings;
            _targets = targets;
            _log = log;
            _alert = alert;
            _countdown = countdown;
            _progress = progress;
            _state = state;
            _history = history;
            _hostPool = hostPool ?? new OpennessHostPool(log);
            _pendingStore = pendingStore;
            _interruptionMarker = interruptionMarker;
        }

        /// <summary>预热运行中版本的宿主，降低首次点击的响应延迟。</summary>
        public void WarmUpHosts()
        {
            try
            {
                HashSet<int> running = TiaProcessScanner.GetRunningPortalMajorVersions();
                if (running.Count == 0)
                {
                    return;
                }

                List<OpennessVersion> versions = OpennessVersionCatalog.Discover()
                    .Where(v => running.Contains(v.Major))
                    .ToList();

                _hostPool.WarmUp(versions);
            }
            catch (Exception ex)
            {
                _log.Warn("预热 Openness 宿主失败：" + ex.Message);
            }
        }

        public void Dispose()
        {
            try { _hostPool.Dispose(); } catch { }
        }

        public bool IsRoundRunning
        {
            get { return Volatile.Read(ref _roundRunning) == 1; }
        }

        /// <summary>返回 null 表示上一轮未结束，本次触发被忽略（需求文档 §8）。</summary>
        public ArchiveRoundSummary RunRound(string trigger, CancellationToken cancellationToken)
        {
            return RunRound(new ArchiveRoundOptions { Trigger = trigger }, cancellationToken);
        }

        public ArchiveRoundSummary RunRound(ArchiveRoundOptions options, CancellationToken cancellationToken)
        {
            if (Interlocked.CompareExchange(ref _roundRunning, 1, 0) != 0)
            {
                _log.Warn("上一轮归档尚未结束，本次触发被忽略");
                return null;
            }

            try
            {
                return RunRoundCore(options ?? new ArchiveRoundOptions(), cancellationToken);
            }
            finally
            {
                Interlocked.Exchange(ref _roundRunning, 0);
            }
        }

        private ArchiveRoundSummary RunRoundCore(ArchiveRoundOptions options, CancellationToken cancellationToken)
        {
            var summary = new ArchiveRoundSummary();
            _log.Info("===== 本轮归档开始（触发方式=" + options.Trigger + "）=====");

            lock (_cleanupGate)
            {
                _roundTargetDirectories.Clear();
            }

            try
            {
                List<OpennessVersion> versions = OpennessVersionCatalog.Discover();
                if (versions.Count == 0)
                {
                    LogNoBackupTarget(options, "本机未发现任何 Openness 安装，本轮未备份任何工程");
                    return summary;
                }

                // 只处理正在运行的主版本，避免无谓加载其他版本的 Openness DLL。
                HashSet<int> runningMajors = TiaProcessScanner.GetRunningPortalMajorVersions();
                if (runningMajors.Count > 0)
                {
                    versions = versions.Where(v => runningMajors.Contains(v.Major)).ToList();
                }

                if (versions.Count == 0)
                {
                    LogNoBackupTarget(options, "没有正在运行的 TIA Portal 实例，本轮未备份任何工程");
                    return summary;
                }

                _log.Info("本轮处理版本：" + string.Join("、", versions.Select(v => "V" + v.Major).ToArray()));

                foreach (OpennessVersion version in versions)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        summary.CancelledCount++;
                        _log.Warn("收到取消信号，停止本轮归档");
                        break;
                    }

                    ProcessVersion(version, options, summary, cancellationToken);
                }
            }
            catch (Exception ex)
            {
                summary.FailedCount++;
                _log.Error("主流程致命异常", ex);
            }
            finally
            {
                // 即使没有运行中的 TIA，也要执行清理；否则保留策略永远不生效。
                try
                {
                    CleanupOldArchives();
                }
                catch (Exception ex)
                {
                    _log.Error("清理旧归档异常", ex);
                }
            }

            _log.Info(string.Format(
                "===== 本轮归档结束：归档 {0}，跳过 {1}，失败 {2}，取消 {3} =====",
                summary.ArchivedCount, summary.SkippedCount, summary.FailedCount, summary.CancelledCount));

            return summary;
        }

        private void LogNoBackupTarget(ArchiveRoundOptions options, string message)
        {
            // 扫描轮次默认 30 分钟一次，没开 TIA 是常态，不应用 WARN 刷屏。
            bool scanning = options.Trigger != null
                            && options.Trigger.IndexOf("扫描", StringComparison.Ordinal) >= 0;
            if (scanning)
            {
                _log.Info(message);
            }
            else
            {
                _log.Warn(message);
            }
        }

        /// <summary>定时维护入口：清理旧归档。归档进行中时跳过，避免和正在写入的包冲突。</summary>
        public void RunCleanup()
        {
            if (IsRoundRunning)
            {
                _log.Info("归档进行中，跳过本次定时清理");
                return;
            }

            try
            {
                CleanupOldArchives();
            }
            catch (Exception ex)
            {
                _log.Error("定时清理异常", ex);
            }
        }

        private void ProcessVersion(OpennessVersion version, ArchiveRoundOptions options,
            ArchiveRoundSummary summary, CancellationToken cancellationToken)
        {
            IOpennessHost host;

            try
            {
                host = _hostPool.Get(version);
            }
            catch (Exception ex)
            {
                summary.FailedCount++;
                _log.Error("加载 Openness V" + version.Major + " 失败（" + version.Directory + "）", ex);
                _alert.Raise("VersionLoadFailed", "V" + version.Major + " 加载失败：" + ex.Message);
                _hostPool.Reset(version);
                return;
            }

            try
            {
                List<TiaProcessInfo> processes = host.GetProcesses()
                    .Where(p => p.HasUserInterface && !string.IsNullOrEmpty(p.ProjectFilePath))
                    .ToList();

                summary.InstanceCount += processes.Count;

                if (processes.Count == 0)
                {
                    _log.Info("V" + version.Major + "：没有已打开工程的前台 TIA 实例，跳过该版本");
                    return;
                }

                _log.Info("V" + version.Major + "：发现 " + processes.Count + " 个已打开工程的前台实例");

                foreach (TiaProcessInfo process in processes)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        summary.CancelledCount++;
                        _log.Warn("收到取消信号，停止后续实例");
                        break;
                    }

                    ProcessInstance(host, version, process, options, summary, cancellationToken);
                }
            }
            catch (Exception ex)
            {
                summary.FailedCount++;
                _log.Error("V" + version.Major + " 处理异常", ex);
                _hostPool.Reset(version);
            }
        }

        private void ProcessInstance(IOpennessHost host, OpennessVersion version, TiaProcessInfo process,
            ArchiveRoundOptions options, ArchiveRoundSummary summary, CancellationToken cancellationToken)
        {
            string tag = "V" + version.Major + " PID:" + process.Id;
            string archiveExtension = ".zap" + version.Major;

            _log.Info("------ 开始处理 " + tag + " ------");
            _log.Info(tag + " 进程已打开工程：" + process.ProjectFilePath);

            bool attached = false;

            try
            {
                bool processClosed;
                if (!AttachWithRetry(host, process.Id, tag, out processClosed))
                {
                    if (processClosed)
                    {
                        summary.SkippedCount++;
                        _log.Info(tag + " TIA 实例已退出（前台工程已关闭），跳过自动归档");
                        _pendingStore?.RecordSuccess(process.ProjectFilePath);
                        return;
                    }

                    summary.FailedCount++;
                    AddPending(summary, null, process.ProjectFilePath, version.Major, "Attach 失败", options.Trigger, false);
                    return;
                }

                attached = true;

                ProjectSnapshot snapshot = host.ReadProject();
                if (snapshot != null && snapshot.NoOpenProject)
                {
                    // 工程已在前台关闭，不属于自动归档范围；清掉历史遗留的未完成记录。
                    summary.SkippedCount++;
                    _log.Info(tag + " 实例当前未打开任何工程（前台工程已关闭），跳过自动归档");
                    _pendingStore?.RecordSuccess(process.ProjectFilePath);
                    return;
                }

                if (snapshot == null || string.IsNullOrEmpty(snapshot.Name))
                {
                    if (!TiaProcessScanner.IsProcessAlive(process.Id))
                    {
                        summary.SkippedCount++;
                        _log.Info(tag + " TIA 实例已退出（前台工程已关闭），跳过自动归档");
                        _pendingStore?.RecordSuccess(process.ProjectFilePath);
                        return;
                    }

                    summary.FailedCount++;
                    string error = snapshot == null ? "读取工程信息失败" : snapshot.Error;
                    _log.Error(tag + " 无法读取工程信息：" + error);
                    _alert.Raise("ProjectReadFailed", tag + " 无法读取工程信息：" + error);
                    AddPending(summary, snapshot, process.ProjectFilePath, version.Major, "无法读取工程信息：" + error,
                        options.Trigger, false);
                    return;
                }

                string projectPath = string.IsNullOrEmpty(snapshot.FilePath) ? process.ProjectFilePath : snapshot.FilePath;
                _log.Info(string.Format("{0} 目标工程：{1} | {2} | 工程属性 Version={3}，最后修改 {4}（{5}）",
                    tag, snapshot.Name, projectPath, snapshot.Version,
                    snapshot.LastModifiedUtc.HasValue
                        ? snapshot.LastModifiedUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
                        : "未知",
                    string.IsNullOrWhiteSpace(snapshot.LastModifiedBy) ? "未知" : snapshot.LastModifiedBy));

                TargetResolution resolution = _targets.Resolve(projectPath, snapshot.Name);
                string targetDirectory = resolution.Target;
                _log.Info(string.Format("{0} 归档目录规则：{1}，目标目录 {2}",
                    tag,
                    resolution.Matched ? "「" + resolution.RuleName + "」" : "未命中任何规则，使用默认目录",
                    targetDirectory));

                lock (_cleanupGate)
                {
                    _roundTargetDirectories.Add(targetDirectory);
                }

                // 追加需求：本周期内已成功备份、且未再修改的工程直接跳过。
                if (options.SkipAlreadyBackedUpInCycle && options.CycleStartUtc.HasValue
                    && _state != null && _state.WasBackedUpSince(projectPath, options.CycleStartUtc.Value))
                {
                    ProjectBackupState previousInCycle = _state.GetProject(projectPath);
                    bool modifiedInCycle = previousInCycle != null
                        && previousInCycle.LastModifiedUtc.HasValue
                        && snapshot.LastModifiedUtc.HasValue
                        && snapshot.LastModifiedUtc.Value > previousInCycle.LastModifiedUtc.Value;

                    if (!modifiedInCycle)
                    {
                        summary.SkippedCount++;
                        _log.Info(tag + " 本周期内已成功备份且未修改，跳过");
                        _history.Append(snapshot.Name, projectPath, "本周期已备份跳过",
                            snapshot.LastModifiedUtc, snapshot.LastModifiedBy, null, DateTime.Now);
                        _pendingStore?.RecordSuccess(projectPath);
                        return;
                    }

                    _log.Info(tag + " 本周期内虽已备份，但工程有修改，继续归档");
                }

                // 补备轮次只处理指定的工程，避免把已备份的其他工程再跑一遍。
                if (options.OnlyProjectPaths != null && options.OnlyProjectPaths.Count > 0)
                {
                    bool inScope = options.OnlyProjectPaths.Any(p =>
                        string.Equals(NormalizePath(p), NormalizePath(projectPath), StringComparison.OrdinalIgnoreCase));

                    if (!inScope)
                    {
                        summary.SkippedCount++;
                        _log.Info(tag + " 不在本次补备范围内，跳过");
                        return;
                    }
                }

                // 追加需求：仅当工程自上次备份后被修改过才备份；手动/补备 Force 时忽略。
                if (options.OnlyBackupWhenModified && !options.Force && _state != null)
                {
                    ProjectBackupState previous = _state.GetProject(projectPath);
                    if (previous != null && previous.LastModifiedUtc.HasValue && snapshot.LastModifiedUtc.HasValue
                        && snapshot.LastModifiedUtc.Value <= previous.LastModifiedUtc.Value)
                    {
                        summary.SkippedCount++;
                        _log.Info(string.Format("{0} 工程自上次备份后未修改（最后修改 {1:yyyy-MM-dd HH:mm:ss}），按开关跳过",
                            tag, snapshot.LastModifiedUtc.Value.ToLocalTime()));
                        _history.Append(snapshot.Name, projectPath, "未修改跳过",
                            snapshot.LastModifiedUtc, snapshot.LastModifiedBy, null, DateTime.Now);
                        _pendingStore?.RecordSuccess(projectPath);
                        return;
                    }

                    if (snapshot.LastModifiedUtc.HasValue)
                    {
                        _state.RecordObservedModification(projectPath, snapshot.Name,
                            snapshot.LastModifiedUtc, snapshot.LastModifiedBy);
                    }
                }

                bool? modified = snapshot.IsModified;
                _log.Info(tag + " 工程保存状态：" + DescribeState(modified));

                if (modified == null)
                {
                    summary.FailedCount++;
                    _alert.Raise("ProjectStateUnknown", tag + " 无法读取工程保存状态，按未保存处理，跳过归档");
                    AddPending(summary, snapshot, projectPath, version.Major, "无法读取工程保存状态",
                        options.Trigger, false);
                    return;
                }

                if (modified.Value)
                {
                    summary.SkippedCount++;
                    _alert.Raise("ProjectUnsaved", tag + " 工程存在未保存修改，跳过归档；请工程师保存后重试");
                    AddPending(summary, snapshot, projectPath, version.Major, "工程存在未保存修改",
                        options.Trigger, false);
                    return;
                }

                if (!options.Force && IsDuplicate(projectPath))
                {
                    // 工程在去重窗口内被修改过时，必须重新归档（否则"改完再备份"会被跳过）。
                    bool modifiedSinceLastBackup = false;
                    if (_state != null)
                    {
                        ProjectBackupState previous = _state.GetProject(projectPath);
                        if (previous != null && previous.LastModifiedUtc.HasValue && snapshot.LastModifiedUtc.HasValue
                            && snapshot.LastModifiedUtc.Value > previous.LastModifiedUtc.Value)
                        {
                            modifiedSinceLastBackup = true;
                        }
                    }

                    if (!modifiedSinceLastBackup)
                    {
                        summary.SkippedCount++;
                        _log.Info(tag + " " + _settings.DeduplicationMinute + " 分钟内已成功归档相同工程，跳过");
                        _pendingStore?.RecordSuccess(projectPath);
                        return;
                    }

                    _log.Info(tag + " 工程上次备份后有修改，忽略去重窗口，继续归档");
                }

                if (!EnsureBackupDirectory(targetDirectory))
                {
                    summary.FailedCount++;
                    AddPending(summary, snapshot, projectPath, version.Major,
                        "备份目录不可用：" + targetDirectory, options.Trigger, true);
                    return;
                }

                if (!EnsureFreeSpace(targetDirectory))
                {
                    summary.FailedCount++;
                    AddPending(summary, snapshot, projectPath, version.Major,
                        "备份盘空间不足或无法检查：" + targetDirectory, options.Trigger, true);
                    return;
                }

                cancellationToken.ThrowIfCancellationRequested();

                var countdownRequest = new CountdownRequest
                {
                    ProjectName = snapshot.Name,
                    ProjectPath = projectPath,
                    Seconds = options.CountdownSeconds.HasValue
                        ? options.CountdownSeconds.Value
                        : _settings.CountdownSeconds,
                    AllowImmediate = _settings.AllowImmediateArchive,
                    IsProjectModified = () =>
                    {
                        bool? state = host.ReadModified();
                        // 读不到状态时按已变脏处理，不猜测。
                        return state == null || state.Value;
                    }
                };

                CountdownOutcome countdown = _countdown.Run(countdownRequest, cancellationToken);

                _log.Info(string.Format(
                    "{0} 倒计时记录：开始 {1:yyyy-MM-dd HH:mm:ss}，结束 {2:yyyy-MM-dd HH:mm:ss}，最后剩余 {3} 秒，用户操作 {4}，结果 {5}{6}",
                    tag, countdown.StartedAt, countdown.EndedAt, countdown.LastRemainingSeconds,
                    countdown.UserAction, countdown.Status,
                    string.IsNullOrEmpty(countdown.Message) ? string.Empty : "，说明：" + countdown.Message));

                if (countdown.Status == CountdownStatus.CancelledByUser)
                {
                    summary.CancelledCount++;
                    _log.Warn(tag + " 工程师取消归档，本轮该实例终止");
                    return;
                }

                if (countdown.Status == CountdownStatus.AbortedProjectModified)
                {
                    summary.CancelledCount++;
                    _alert.Raise("ProjectBecameModified", tag + " 倒计时期间工程重新进入未保存状态，已中止归档");
                    AddPending(summary, snapshot, projectPath, version.Major, "倒计时期间工程被修改",
                        options.Trigger, false);
                    return;
                }

                modified = host.ReadModified();
                _log.Info(tag + " 倒计时结束二次保存状态检查：" + DescribeState(modified));

                if (modified == null)
                {
                    summary.FailedCount++;
                    _alert.Raise("ProjectStateUnknown", tag + " 倒计时结束后无法读取工程保存状态，中止归档");
                    AddPending(summary, snapshot, projectPath, version.Major, "倒计时结束后无法读取保存状态",
                        options.Trigger, false);
                    return;
                }

                if (modified.Value)
                {
                    summary.CancelledCount++;
                    _alert.Raise("ProjectBecameModified", tag + " 倒计时结束后检测到工程未保存修改，中止归档");
                    AddPending(summary, snapshot, projectPath, version.Major, "倒计时结束后工程未保存",
                        options.Trigger, false);
                    return;
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    summary.CancelledCount++;
                    _log.Warn(tag + " 收到取消信号，归档中止");
                    AddPending(summary, snapshot, projectPath, version.Major, "收到取消信号",
                        options.Trigger, false);
                    return;
                }

                ArchiveProject(host, tag, snapshot, projectPath, process.Id, archiveExtension,
                    targetDirectory, version, summary, options.Trigger);
            }
            catch (OperationCanceledException)
            {
                summary.CancelledCount++;
                _log.Warn(tag + " 归档过程被取消");
            }
            catch (Exception ex)
            {
                summary.FailedCount++;
                _log.Error(tag + " 归档过程异常", ex);
                AddPending(summary, null, process.ProjectFilePath, version.Major,
                    "归档过程异常：" + ex.Message, options.Trigger, true);
            }
            finally
            {
                if (attached)
                {
                    try
                    {
                        host.Detach();
                        _log.Info(tag + " 释放 Attach 会话（未关闭工程、未关闭 TIA）");
                    }
                    catch (Exception ex)
                    {
                        _log.Error(tag + " 释放 Attach 会话失败", ex);
                    }
                }
            }
        }

        private bool AttachWithRetry(IOpennessHost host, int processId, string tag, out bool processClosed)
        {
            processClosed = false;
            int attempts = Math.Max(1, _settings.RetryCount);

            for (int i = 1; i <= attempts; i++)
            {
                if (!TiaProcessScanner.IsProcessAlive(processId))
                {
                    processClosed = true;
                    _log.Info(tag + " TIA 实例已退出，不再是归档对象");
                    return false;
                }

                string error = host.Attach(processId);

                if (error == null)
                {
                    _log.Info(tag + " Attach 成功（第 " + i + " 次尝试）");
                    return true;
                }

                if (!TiaProcessScanner.IsProcessAlive(processId))
                {
                    processClosed = true;
                    _log.Info(tag + " TIA 实例已退出，不再是归档对象");
                    return false;
                }

                if (error.StartsWith("DENIED", StringComparison.Ordinal))
                {
                    _log.Error(tag + " Attach 被 Openness 安全策略拒绝，不再重试：" + error);
                    _alert.Raise("AttachDenied", tag + " Attach 被拒绝：" + error);
                    return false;
                }

                if (error.StartsWith("ABORT", StringComparison.Ordinal))
                {
                    _log.Error(tag + " Attach 被用户在确认对话框中取消，不再重试：" + error);
                    _alert.Raise("AttachDenied", tag + " Attach 被用户取消：" + error);
                    return false;
                }

                _log.Warn(tag + " Attach 失败（第 " + i + "/" + attempts + " 次）：" + error);

                if (i < attempts)
                {
                    Thread.Sleep(_settings.RetryDelayMs);
                }
            }

            _alert.Raise("AttachFailed", tag + " 多次 Attach 失败，跳过该实例");
            return false;
        }

        private void ArchiveProject(IOpennessHost host, string tag, ProjectSnapshot snapshot, string projectPath,
            int processId, string archiveExtension, string targetDirectory, OpennessVersion version,
            ArchiveRoundSummary summary, string trigger)
        {
            string projectName = snapshot.Name;

            string archiveBaseName;
            if (!TryResolveArchiveBaseName(projectName, processId, tag, targetDirectory, archiveExtension, out archiveBaseName))
            {
                summary.FailedCount++;
                AddPending(summary, snapshot, projectPath, version.Major,
                    "归档文件名冲突且后缀已用尽", trigger, true);
                return;
            }

            string modeName = _settings.ArchiveMode;

            _log.Info(string.Format(
                "{0} 开始归档：输出目录 {1}，文件名 {2}，模式 {3}",
                tag, targetDirectory, archiveBaseName + archiveExtension, modeName));

            DateTime startedAt = DateTime.Now;
            bool stateChangedDuringArchive = false;

            string outputFilePath = Path.Combine(targetDirectory, archiveBaseName + archiveExtension);

            ArchiveStats stats = ArchiveStats.Load(
                Path.GetDirectoryName(_log.CurrentLogFilePath),
                projectName);

            var tracker = new ArchiveProgressTracker(outputFilePath, startedAt, stats);

            _log.Info(string.Format(
                "{0} 归档预估：{1:F0} 秒、{2:N0} 字节（依据 {3} 次历史归档）；产物 {4}",
                tag, stats.MedianSeconds, stats.MedianBytes, stats.SampleCount, outputFilePath));

            ArchiveCallInfo result = null;
            IArchiveProgressSession progressSession = null;

            using (var monitorCancellation = new CancellationTokenSource())
            {
                Task monitor = Task.Factory.StartNew(
                    () => MonitorProjectStateDuringArchive(host, monitorCancellation.Token, () => stateChangedDuringArchive = true),
                    TaskCreationOptions.LongRunning);

                progressSession = _progress.Begin(new ArchiveProgressRequest
                {
                    ProjectName = projectName,
                    ProjectPath = projectPath,
                    EstimatedSeconds = stats.MedianSeconds,
                    SampleCount = stats.SampleCount,
                    GetSnapshot = tracker.Snapshot
                });

                _interruptionMarker?.Begin(outputFilePath, projectName, DateTime.UtcNow);

                try
                {
                    result = host.Archive(targetDirectory, archiveBaseName + archiveExtension, modeName);
                }
                catch (Exception ex)
                {
                    result = new ArchiveCallInfo
                    {
                        Status = ArchiveCallStatus.Failed,
                        ErrorType = ex.GetType().Name,
                        ErrorMessage = ex.Message
                    };
                }
                finally
                {
                    if (progressSession != null)
                    {
                        try { progressSession.Complete(result != null && result.Status == ArchiveCallStatus.Succeeded); } catch { }
                        try { progressSession.Dispose(); } catch { }
                    }

                    monitorCancellation.Cancel();
                    try { monitor.Wait(3000); } catch { }
                    _interruptionMarker?.End();
                }
            }

            DateTime finishedAt = DateTime.Now;
            double elapsedSeconds = (finishedAt - startedAt).TotalSeconds;

            _log.Info(string.Format("{0} 归档调用结束（耗时 {1:F1} 秒），归档期间进度依据：{2}",
                tag, elapsedSeconds, tracker.LastBasis));

            if (result == null)
            {
                result = new ArchiveCallInfo
                {
                    Status = ArchiveCallStatus.Failed,
                    ErrorType = "NoResult",
                    ErrorMessage = "归档调用未返回结果"
                };
            }

            if (result.Status != ArchiveCallStatus.Succeeded)
            {
                _log.Error(string.Format("{0} 归档调用失败：{1}: {2}", tag, result.ErrorType, result.ErrorMessage));
                _alert.Raise("ArchiveCallException", tag + " 归档调用失败：" + result.ErrorMessage);
                AddPending(summary, snapshot, projectPath, version.Major, "归档调用失败：" + result.ErrorMessage,
                    trigger, true);
                summary.FailedCount++;
                return;
            }

            string locateMethod;
            string archivePath = LocateArchiveOutput(targetDirectory, archiveBaseName, archiveExtension, out locateMethod);

            if (archivePath == null)
            {
                _log.Error(string.Format("{0} 归档调用结束，但未找到归档文件（预期 {1}{2}）",
                    tag, archiveBaseName, archiveExtension));
                _alert.Raise("OutputMissing", tag + " 归档文件缺失");
                AddPending(summary, snapshot, projectPath, version.Major, "归档文件缺失", trigger, true);
                summary.FailedCount++;
                return;
            }

            var archiveFile = new FileInfo(archivePath);
            long size = archiveFile.Exists ? archiveFile.Length : -1;

            if (!archiveFile.Exists || size <= 0)
            {
                _log.Error(string.Format("{0} 归档文件无效：{1}（存在={2}，大小={3} 字节）",
                    tag, archivePath, archiveFile.Exists, size));
                _alert.Raise("OutputEmpty", tag + " 归档文件为空或不存在");
                AddPending(summary, snapshot, projectPath, version.Major, "归档文件为空或不存在", trigger, true);
                summary.FailedCount++;
                return;
            }

            // 初步校验：文件未被部分写入（需求文档 §11）
            Thread.Sleep(300);
            archiveFile.Refresh();
            long sizeAfterWait = archiveFile.Length;
            if (size != sizeAfterWait)
            {
                _log.Error(string.Format("{0} 归档文件大小仍在变化（{1} -> {2} 字节），疑似部分写入：{3}",
                    tag, size, sizeAfterWait, archivePath));
                _alert.Raise("OutputUnstable", tag + " 归档文件疑似部分写入");
                AddPending(summary, snapshot, projectPath, version.Major, "归档文件疑似部分写入", trigger, true);
                summary.FailedCount++;
                return;
            }

            if (stateChangedDuringArchive)
            {
                _log.Error(string.Format(
                    "{0} 归档期间检测到工程保存状态变化；归档文件保留：{1}（{2:N0} 字节）",
                    tag, archivePath, sizeAfterWait));
                _alert.Raise("ArchiveInterrupted", tag + " 归档期间工程保存状态变化，归档结果不可信");
                AddPending(summary, snapshot, projectPath, version.Major, "归档期间工程保存状态变化", trigger, true);
                summary.FailedCount++;
                return;
            }

            _log.Info(string.Format(
                "{0} 归档成功：{1}（{2:N0} 字节，归档开始 {3:HH:mm:ss}，结束 {4:HH:mm:ss}，耗时 {5:F1} 秒，定位方式={6}）",
                tag, archivePath, sizeAfterWait, startedAt, finishedAt, elapsedSeconds, locateMethod));

            summary.ArchivedCount++;

            if (_state != null)
            {
                _state.RecordSuccess(projectPath, projectName, DateTime.UtcNow,
                    snapshot.LastModifiedUtc, snapshot.LastModifiedBy, archivePath);
            }

            if (_history != null)
            {
                _history.Append(projectName, projectPath, "备份成功",
                    snapshot.LastModifiedUtc, snapshot.LastModifiedBy, archivePath, DateTime.Now);
            }

            RecordSuccess(projectPath);
            _pendingStore?.RecordSuccess(projectPath);
        }

        private void AddPending(ArchiveRoundSummary summary, ProjectSnapshot snapshot,
            string projectPath, int portalMajor, string reason, string trigger, bool attempted)
        {
            if (summary == null)
            {
                return;
            }

            string path = snapshot != null && !string.IsNullOrEmpty(snapshot.FilePath) ? snapshot.FilePath : projectPath;

            foreach (PendingProjectInfo existing in summary.Pending)
            {
                if (string.Equals(existing.ProjectPath, path, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            var info = new PendingProjectInfo
            {
                ProjectName = snapshot == null ? null : snapshot.Name,
                ProjectPath = path,
                PortalMajorVersion = portalMajor,
                Reason = reason,
                Attempted = attempted
            };

            summary.Pending.Add(info);
            _pendingStore?.RecordFailure(info, trigger, _settings.PendingRetryMinutes, attempted, DateTime.UtcNow);
        }

        private void MonitorProjectStateDuringArchive(IOpennessHost host, CancellationToken token, Action onChanged)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    bool? state = host.ReadModified();
                    if (state == true)
                    {
                        onChanged();
                        return;
                    }
                }
                catch
                {
                    // 归档期间读取状态失败不改变主流程结论。
                }

                if (token.WaitHandle.WaitOne(1000))
                {
                    return;
                }
            }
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

        private static string DescribeState(bool? modified)        {
            if (modified == null) return "无法确定";
            return modified.Value ? "存在未保存修改" : "已保存";
        }

        private bool IsDuplicate(string projectPath)
        {
            if (_settings.DeduplicationMinute <= 0)
            {
                return false;
            }

            lock (_dedupGate)
            {
                DateTime last;
                if (_lastSuccess.TryGetValue(projectPath, out last))
                {
                    return (DateTime.Now - last).TotalMinutes < _settings.DeduplicationMinute;
                }
            }

            return false;
        }

        private void RecordSuccess(string projectPath)
        {
            lock (_dedupGate)
            {
                _lastSuccess[projectPath] = DateTime.Now;
            }
        }

        private bool EnsureBackupDirectory(string targetDirectory)
        {
            try
            {
                if (!Directory.Exists(targetDirectory))
                {
                    Directory.CreateDirectory(targetDirectory);
                }

                string probePath = Path.Combine(targetDirectory, ".write_probe_" + Guid.NewGuid().ToString("N"));
                using (var stream = new FileStream(probePath, FileMode.CreateNew, FileAccess.Write))
                {
                    stream.WriteByte(0);
                }
                File.Delete(probePath);

                return true;
            }
            catch (UnauthorizedAccessException ex)
            {
                _log.Error("备份目录无写入权限：" + targetDirectory, ex);
                _alert.Raise("DirectoryNoPermission", "备份目录无写入权限：" + targetDirectory);
                return false;
            }
            catch (Exception ex)
            {
                _log.Error("备份目录不可用：" + targetDirectory, ex);
                _alert.Raise("DirectoryUnavailable", "备份目录不可用：" + targetDirectory + "，" + ex.Message);
                return false;
            }
        }

        private bool EnsureFreeSpace(string targetDirectory)
        {
            long? freeBytes = DiskSpaceHelper.GetAvailableBytes(targetDirectory);

            if (!freeBytes.HasValue)
            {
                string message = "无法读取备份盘剩余空间（UNC 共享盘离线、权限不足或路径不可用）：" + targetDirectory;
                _log.Warn(message);

                if (!_settings.DiskSpaceCheckFailOpen)
                {
                    _alert.Raise("DiskCheckFailed", message);
                    return false;
                }

                _log.Warn("DiskSpaceCheckFailOpen=true，继续归档；若共享盘实际不可写，归档调用会失败并进入补备队列。");
                return true;
            }

            long freeMegabytes = freeBytes.Value / (1024L * 1024L);

            if (freeMegabytes < _settings.MinFreeDiskMegabytes)
            {
                _log.Error(string.Format("备份盘剩余空间不足：{0} MB，阈值 {1} MB", freeMegabytes, _settings.MinFreeDiskMegabytes));
                _alert.Raise("DiskSpaceInsufficient", string.Format("备份盘剩余空间不足：{0} MB（阈值 {1} MB）", freeMegabytes, _settings.MinFreeDiskMegabytes));
                return false;
            }

            _log.Info(string.Format("备份盘剩余空间：{0} MB（阈值 {1} MB）", freeMegabytes, _settings.MinFreeDiskMegabytes));
            return true;
        }

        private string LocateArchiveOutput(string targetDirectory, string archiveBaseName, string archiveExtension, out string locateMethod)
        {
            string expected = Path.Combine(targetDirectory, archiveBaseName + archiveExtension);
            if (File.Exists(expected))
            {
                locateMethod = "预期路径";
                return expected;
            }

            try
            {
                var candidates = Directory.GetFiles(targetDirectory, archiveBaseName + "*", SearchOption.TopDirectoryOnly)
                    .Select(path => new FileInfo(path))
                    .OrderByDescending(file => file.LastWriteTime)
                    .ToList();

                var typed = candidates.FirstOrDefault(file => string.Equals(file.Extension, archiveExtension, StringComparison.OrdinalIgnoreCase));
                if (typed != null)
                {
                    locateMethod = "目录遍历";
                    return typed.FullName;
                }

                if (candidates.Count > 0)
                {
                    locateMethod = "目录遍历（扩展名异常：" + candidates[0].Extension + "）";
                    return candidates[0].FullName;
                }
            }
            catch (Exception ex)
            {
                _log.Warn("定位归档文件失败：" + ex.Message);
            }

            locateMethod = "未找到";
            return null;
        }

        private void CleanupOldArchives()
        {
            if (_settings.RetentionDay <= 0)
            {
                return;
            }

            lock (_cleanupGate)
            {
                var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (string directory in _targets.AllTargetDirectories())
                {
                    AddDirectory(directories, directory);
                }

                // 本轮实际解析出的目录：覆盖 {ProjectName} 等规则展开后的真实路径。
                foreach (string directory in _roundTargetDirectories)
                {
                    AddDirectory(directories, directory);
                }

                // 规则改过之后，旧目录仍然要清理。
                if (_state != null)
                {
                    foreach (string directory in _state.GetKnownArchiveDirectories())
                    {
                        AddDirectory(directories, directory);
                    }
                }

                HashSet<string> protectedPaths = _state == null
                    ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    : _state.GetLastArchivePaths();

                foreach (string directory in directories)
                {
                    CleanupDirectory(directory, protectedPaths);
                }
            }
        }

        private static void AddDirectory(HashSet<string> directories, string directory)
        {
            if (!string.IsNullOrWhiteSpace(directory))
            {
                directories.Add(directory);
            }
        }

        private void CleanupDirectory(string directory, HashSet<string> protectedPaths)
        {
            if (!Directory.Exists(directory))
            {
                return;
            }

            try
            {
                List<FileInfo> files = Directory.GetFiles(directory, "*.zap*", SearchOption.TopDirectoryOnly)
                    .Select(path => new FileInfo(path))
                    .ToList();

                if (files.Count == 0)
                {
                    return;
                }

                List<FileInfo> expired = ArchiveRetention.SelectExpired(
                    files, _settings.RetentionDay, protectedPaths, DateTime.Now);

                if (expired.Count == 0)
                {
                    return;
                }

                if (_settings.CleanupDryRun)
                {
                    foreach (FileInfo file in expired)
                    {
                        _log.Info("清理预演：将删除旧归档 " + file.FullName);
                    }
                    return;
                }

                int deleted = 0;
                foreach (FileInfo file in expired)
                {
                    try
                    {
                        file.Delete();
                        deleted++;
                        _log.Info("已清理旧归档：" + file.FullName);
                    }
                    catch (Exception ex)
                    {
                        _log.Error("清理旧归档失败：" + file.FullName, ex);
                        _alert.Raise("CleanupFailed", "清理旧归档失败：" + file.FullName + "，" + ex.Message);
                    }
                }

                _log.Info(string.Format("目录清理完成：{0}，保留 {1}，删除 {2}",
                    directory, files.Count - deleted, deleted));
            }
            catch (Exception ex)
            {
                _log.Error("旧归档清理流程失败：" + directory, ex);
                _alert.Raise("CleanupFailed", "旧归档清理流程失败：" + directory + "，" + ex.Message);
            }
        }

        private static string BuildArchiveBaseName(string projectName, int processId)
        {
            string safeName = string.Join("_", projectName.Split(Path.GetInvalidFileNameChars()));
            return string.Format("{0}_{1:yyyyMMdd_HHmmss_fff}_{2}", safeName, DateTime.Now, processId);
        }

        /// <summary>需求文档 §12：输出文件不得存在冲突，冲突时使用明确的文件名策略。</summary>
        private bool TryResolveArchiveBaseName(string projectName, int processId, string tag,
            string targetDirectory, string archiveExtension, out string archiveBaseName)
        {
            string baseName = BuildArchiveBaseName(projectName, processId);

            for (int index = 0; index <= MaxNameConflictSuffix; index++)
            {
                string candidate = index == 0 ? baseName : baseName + "_" + index;
                if (!File.Exists(Path.Combine(targetDirectory, candidate + archiveExtension)))
                {
                    archiveBaseName = candidate;
                    if (index > 0)
                    {
                        _log.Warn(tag + " 归档文件名冲突，改用：" + candidate + archiveExtension);
                    }
                    return true;
                }
            }

            archiveBaseName = null;
            _log.Error(string.Format("{0} 归档文件名冲突且后缀已用尽（最多尝试 {1} 次），放弃本次归档",
                tag, MaxNameConflictSuffix + 1));
            _alert.Raise("OutputNameConflict", tag + " 归档文件名冲突且后缀已用尽");
            return false;
        }
    }
}
