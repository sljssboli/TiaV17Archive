using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using TiaV17Archive.Core;

namespace TiaV17Archive.Tray
{
    /// <summary>
    /// 托盘常驻（需求文档 §6/§7/§8 + 追加需求）：
    /// 手动 / 定时 / 未完成补备共用同一归档任务状态；未完成时弹提醒并后台检测保存。
    /// </summary>
    internal sealed class TrayApplicationContext : ApplicationContext
    {
        private readonly AppSettings _settings;
        private readonly Logger _log;
        private readonly AlertSink _alerts;
        private readonly ArchiveTargetResolver _targets;
        private readonly ArchiveStateStore _state;
        private readonly ProjectHistoryStore _history;
        private readonly PendingBackupStore _pendingStore;
        private readonly ArchiveInterruptionMarker _interruptionMarker;
        private readonly TiaArchiveService _service;
        private PreparingForm _preparingForm;
        private readonly Form _uiControl;
        private readonly NotifyIcon _notifyIcon;
        private readonly System.Timers.Timer _scanTimer;
        private readonly System.Timers.Timer _scheduleTimer;
        private readonly System.Windows.Forms.Timer _pendingTimer;
        private readonly System.Timers.Timer _unsavedTimer;
        private readonly System.Timers.Timer _maintenanceTimer;
        private readonly Dictionary<string, DateTime> _dirtySince =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _dirtyWarnedAt =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private int _unsavedBusy;
        private DateTime _unsavedCooldownUntil = DateTime.MinValue;
        private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();
        private readonly object _taskGate = new object();
        private Task _runningTask;

        private PendingBackupForm _pendingForm;
        private int _pendingBusy;
        private bool _exitWhenRoundCompletes;
        private bool _exitAfterRound;
        private bool _forceExit;

        public TrayApplicationContext(AppSettings settings, Logger log, AlertSink alerts)
        {
            _settings = settings;
            _log = log;
            _alerts = alerts;

            // 隐藏窗体，仅用于给后台线程提供 Invoke 句柄。
            _uiControl = new Form
            {
                ShowInTaskbar = false,
                WindowState = FormWindowState.Minimized,
                Visible = false,
                Text = "TIA 自动归档"
            };
            IntPtr handle = _uiControl.Handle;
            GC.KeepAlive(handle);

            string targetsPath = ArchiveTargetsConfig.ResolveFilePath(AppDomain.CurrentDomain.BaseDirectory);
            _targets = new ArchiveTargetResolver(targetsPath, settings.BackupRoot, log);
            _state = new ArchiveStateStore(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "archive-state.json"));
            _history = new ProjectHistoryStore(Path.GetDirectoryName(log.CurrentLogFilePath), log);
            _pendingStore = new PendingBackupStore(AppPaths.PendingFilePath, log);
            _interruptionMarker = new ArchiveInterruptionMarker(AppPaths.InterruptionFilePath, log);

            _log.Info("运行期数据目录：" + AppPaths.DataDirectory
                      + "；未完成备份队列：" + _pendingStore.FilePath);

            _log.Info(string.Format("归档目录配置：{0}，默认目录 {1}，规则 {2} 条，按工程名分目录={3}",
                targetsPath, _targets.Config.Default,
                _targets.Config.Rules == null ? 0 : _targets.Config.Rules.Count,
                _targets.Config.IsAutoFolderEnabled));

            _service = new TiaArchiveService(settings, _targets, log, alerts,
                new WinFormsCountdown(_uiControl, log, ClosePreparing),
                new WinFormsArchiveProgress(_uiControl),
                _state, _history,
                pendingStore: _pendingStore,
                interruptionMarker: _interruptionMarker);

            // 后台预热 Openness 宿主，避免第一次点击时等待数秒。
            Task.Run(() => _service.WarmUpHosts());

            // 启动即自检：安全组未生效时 Attach 会被 DENIED，提前告警避免整轮静默失败。
            Task.Run(() => CheckOpennessEnvironment());

            var autoStartItem = new ToolStripMenuItem("开机自动启动");
            autoStartItem.Click += (s, e) => ToggleAutoStart();

            var menu = new ContextMenuStrip();
            menu.Items.Add("立即备份", null, (s, e) => StartRound("手动", false));
            menu.Items.Add("定时备份设置…", null, (s, e) => OpenScheduleSettings());
            menu.Items.Add("倒计时设置…", null, (s, e) => OpenCountdownSettings());
            menu.Items.Add("归档目录设置…", null, (s, e) => OpenTargetsSettings());
            menu.Items.Add("查看修改记录", null, (s, e) => OpenHistoryFolder());
            menu.Items.Add("打开备份目录", null, (s, e) => OpenPath(_targets.Config.Default, false));
            menu.Items.Add("查看日志", null, (s, e) => OpenPath(_log.CurrentLogFilePath, true));
            menu.Items.Add("Openness 状态自检…", null, (s, e) => OpenOpennessStatus());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(autoStartItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, (s, e) => RequestExit());
            menu.Opening += (s, e) => autoStartItem.Checked = StartupRegistration.IsEnabled();

            _notifyIcon = new NotifyIcon
            {
                Icon = SystemIcons.Application,
                Text = "TIA 工程自动归档",
                Visible = true,
                ContextMenuStrip = menu
            };
            _notifyIcon.DoubleClick += (s, e) => StartRound("手动", false);

            _alerts.Alert += message => ShowBalloon(message);
            _log.WriteFailed += message => ShowBalloon("日志写入失败：" + message);

            _scanTimer = new System.Timers.Timer(Math.Max(1, settings.ScanIntervalMinute) * 60000.0) { AutoReset = true };
            _scanTimer.Elapsed += (s, e) => StartRound("定时扫描", true);
            _scanTimer.Start();

            _scheduleTimer = new System.Timers.Timer(30000) { AutoReset = true };
            _scheduleTimer.Elapsed += (s, e) => CheckSchedule();
            _scheduleTimer.Start();

            _pendingTimer = new System.Windows.Forms.Timer
            {
                Interval = Math.Max(5, settings.PendingPollSeconds) * 1000
            };
            _pendingTimer.Tick += (s, e) => PollPending();

            // 未保存超时提醒：每分钟检查一次所有已打开工程的 IsModified，超过阈值弹气泡。
            _unsavedTimer = new System.Timers.Timer(60000) { AutoReset = true };
            _unsavedTimer.Elapsed += (s, e) => CheckUnsavedProjects();
            _unsavedTimer.Start();

            // 保留清理不能只依赖“有 TIA 打开的归档轮次”，否则长期不打开 TIA 时旧包会撑满磁盘。
            _maintenanceTimer = new System.Timers.Timer(6 * 60 * 60 * 1000.0) { AutoReset = true };
            _maintenanceTimer.Elapsed += (s, e) => _service.RunCleanup();
            _maintenanceTimer.Start();

            _log.Info(string.Format(
                "托盘程序已启动：扫描周期 {0} 分钟，自动倒计时 {1} 秒，立即备份倒计时 {2} 秒，备份目录 {3}",
                settings.ScanIntervalMinute, settings.CountdownSeconds, settings.ManualCountdownSeconds, settings.BackupRoot));

            TimeSpan tod;
            if (settings.ScheduleEnabled && settings.TryGetScheduleTimeOfDay(out tod))
            {
                DateTime next = SchedulePlanner.NextAnchor(DateTime.Now, tod, settings.ScheduleCycleHours);
                _log.Info(string.Format("定时备份已启用：{0:yyyy-MM-dd HH:mm} 触发，周期 {1} 小时，仅修改后备份={2}",
                    next, settings.ScheduleCycleHours, settings.OnlyBackupWhenModified));
            }
            else
            {
                _log.Info("定时备份未启用");
            }

            ShowBalloon("TIA 自动归档已启动");

            CheckInterruptedArchive();
            HandlePending(null);

            // 启动后先做一次旧包清理，不依赖“有 TIA 打开的归档轮次”。
            Task.Run(() => _service.RunCleanup());
        }

        private void CheckInterruptedArchive()
        {
            ArchiveInterruptionData interrupted;
            if (!_interruptionMarker.TryRead(out interrupted))
            {
                return;
            }

            string message = string.Format(
                "上次归档可能被中断，包可能不完整：{0}（工程 {1}，开始于 {2:yyyy-MM-dd HH:mm:ss}）。请检查后再使用该包。",
                interrupted.ArchiveFilePath,
                string.IsNullOrEmpty(interrupted.ProjectName) ? "未知" : interrupted.ProjectName,
                interrupted.StartedUtc.ToLocalTime());

            _log.Warn(message);
            ShowBalloon(message, ToolTipIcon.Warning);
            _interruptionMarker.Clear();
        }

        private void CheckSchedule()
        {
            try
            {
                if (_shutdown.IsCancellationRequested || !_settings.ScheduleEnabled)
                {
                    return;
                }

                TimeSpan tod;
                if (!_settings.TryGetScheduleTimeOfDay(out tod))
                {
                    return;
                }

                DateTime now = DateTime.Now;
                DateTime? lastRoundLocal = _state.LastScheduledRoundUtc.HasValue
                    ? _state.LastScheduledRoundUtc.Value.ToLocalTime()
                    : (DateTime?)null;

                if (!SchedulePlanner.IsDue(now, tod, _settings.ScheduleCycleHours, lastRoundLocal))
                {
                    return;
                }

                if (IsRoundBusy())
                {
                    return;
                }

                DateTime anchor = SchedulePlanner.LatestAnchor(now, tod, _settings.ScheduleCycleHours);
                _log.Info("定时备份触发：周期锚点 " + anchor.ToString("yyyy-MM-dd HH:mm"));

                DateTime cycleStartUtc = anchor.ToUniversalTime();
                StartRound("定时", true, cycleStartUtc, summary =>
                {
                    _state.MarkScheduledRound(DateTime.UtcNow);
                    HandlePending(summary == null ? null : summary.Pending);
                });
            }
            catch (Exception ex)
            {
                _log.Error("定时检查异常", ex);
            }
        }

        private bool IsRoundBusy()
        {
            lock (_taskGate)
            {
                return _runningTask != null && !_runningTask.IsCompleted;
            }
        }

        private bool StartRound(string trigger, bool scheduled)
        {
            // 定时/扫描轮次按周期跳过已备份工程；手动轮次不受周期限制。
            DateTime? cycleStart = scheduled ? CurrentCycleStartUtc() : null;
            return StartRound(trigger, scheduled, cycleStart,
                summary => HandlePending(summary == null ? null : summary.Pending), null);
        }

        private DateTime? CurrentCycleStartUtc()
        {
            TimeSpan tod;
            if (!_settings.ScheduleEnabled || !_settings.TryGetScheduleTimeOfDay(out tod))
            {
                return null;
            }

            return SchedulePlanner.LatestAnchor(DateTime.Now, tod, _settings.ScheduleCycleHours).ToUniversalTime();
        }

        private bool StartRound(string trigger, bool scheduled, DateTime? cycleStartUtc,
            Action<ArchiveRoundSummary> onFinished, List<PendingProjectInfo> onlyProjects = null)
        {
            lock (_taskGate)
            {
                if (_shutdown.IsCancellationRequested || _exitWhenRoundCompletes || _exitAfterRound)
                {
                    return false;
                }

                if (_runningTask != null && !_runningTask.IsCompleted)
                {
                    _log.Warn("收到" + trigger + "归档触发，但上一轮归档尚未结束，本次忽略");
                    ShowBalloon("上一轮归档尚未结束，本次触发已忽略");
                    return false;
                }

                _log.Info("收到" + trigger + "归档触发");

                ShowPreparing();

                bool manual = IsManualTrigger(trigger);
                bool pending = IsPendingTrigger(trigger);
                bool force = manual || pending;
                bool manualCountdown = manual || pending;

                var options = new ArchiveRoundOptions
                {
                    Trigger = trigger,
                    CycleStartUtc = cycleStartUtc,
                    SkipAlreadyBackedUpInCycle = !force && cycleStartUtc.HasValue,
                    OnlyBackupWhenModified = _settings.OnlyBackupWhenModified,
                    Force = force,
                    CountdownSeconds = manualCountdown ? _settings.ManualCountdownSeconds : (int?)null,
                    OnlyProjectPaths = onlyProjects == null
                        ? null
                        : onlyProjects.Where(p => p != null && !string.IsNullOrEmpty(p.ProjectPath))
                                      .Select(p => p.ProjectPath)
                                      .ToList()
                };

                _runningTask = Task.Run(() => ExecuteRound(options, onFinished));
                return true;
            }
        }

        private void ExecuteRound(ArchiveRoundOptions options, Action<ArchiveRoundSummary> onFinished)
        {
            try
            {
                ArchiveRoundSummary summary = _service.RunRound(options, _shutdown.Token);

                if (summary == null)
                {
                    ShowBalloon("归档被忽略：上一轮尚未结束");
                    HandlePending(null);
                    return;
                }

                string text = string.Format("归档 {0}，跳过 {1}，失败 {2}，取消 {3}",
                    summary.ArchivedCount, summary.SkippedCount, summary.FailedCount, summary.CancelledCount);

                _log.Info("本轮结果：" + text);
                ShowBalloon("本轮归档结束：" + text);

                if (onFinished != null)
                {
                    try { onFinished(summary); } catch (Exception ex) { _log.Error("收尾处理异常", ex); }
                }
                else
                {
                    HandlePending(summary.Pending);
                }
            }
            catch (OperationCanceledException)
            {
                _log.Warn("归档任务已取消");
            }
            catch (Exception ex)
            {
                _log.Error("归档任务异常", ex);
                ShowBalloon("归档任务异常：" + ex.Message);
                HandlePending(null);
            }
            finally
            {
                ClosePreparing();

                if (_exitWhenRoundCompletes)
                {
                    _exitWhenRoundCompletes = false;
                    _exitAfterRound = true;
                    try { _uiControl.BeginInvoke((Action)ExitThread); } catch { }
                }
            }
        }

        private void ShowPreparing()
        {
            try
            {
                _uiControl.BeginInvoke((Action)(() =>
                {
                    if (_shutdown.IsCancellationRequested)
                    {
                        return;
                    }

                    if (_preparingForm == null || _preparingForm.IsDisposed)
                    {
                        _preparingForm = new PreparingForm("正在准备归档");
                    }

                    _preparingForm.BringToForeground();
                }));
            }
            catch
            {
            }
        }

        private void ClosePreparing()
        {
            try
            {
                _uiControl.BeginInvoke((Action)(() =>
                {
                    if (_preparingForm != null && !_preparingForm.IsDisposed)
                    {
                        _preparingForm.Close();
                        _preparingForm.Dispose();
                        _preparingForm = null;
                    }
                }));
            }
            catch
            {
            }
        }

        private void HandlePending(List<PendingProjectInfo> pending)
        {
            // 服务层通常已写入存储；这里对旧调用路径做一次兜底合并，避免漏记。
            if (pending != null)
            {
                foreach (PendingProjectInfo item in pending)
                {
                    if (item == null || string.IsNullOrEmpty(item.ProjectPath))
                    {
                        continue;
                    }

                    if (_pendingStore.Get(item.ProjectPath) == null)
                    {
                        _pendingStore.RecordFailure(item, "本轮", _settings.PendingRetryMinutes,
                            item.Attempted, DateTime.UtcNow);
                    }
                }
            }

            List<PendingProjectInfo> filtered = _pendingStore.Snapshot()
                .Select(item => item.ToProjectInfo())
                .Where(item => item != null && !string.IsNullOrEmpty(item.ProjectPath))
                .ToList();

            // 必须在界面线程创建/显示窗口，否则窗口不会正常出现。
            try
            {
                _uiControl.BeginInvoke((Action)(() => ApplyPendingOnUiThread(filtered)));
            }
            catch (Exception ex)
            {
                _log.Error("派发未完成提醒失败", ex);
            }
        }

        private void ApplyPendingOnUiThread(List<PendingProjectInfo> filtered)
        {
            try
            {
                if (filtered.Count == 0)
                {
                    StopPendingMonitor();
                    if (_pendingForm != null && !_pendingForm.IsDisposed)
                    {
                        _pendingForm.Hide();
                    }
                    return;
                }

                _log.Warn("存在 " + filtered.Count + " 个未成功备份的工程，弹出提醒");

                EnsurePendingForm();
                _pendingForm.SetRows(BuildRows(filtered, "检测中…"));
                _pendingForm.SetStatus("后台正在检测工程是否已保存；检测到保存后将自动执行备份。");
                _pendingForm.Show();
                _pendingForm.WindowState = FormWindowState.Normal;
                _pendingForm.BringToForeground();

                // 新建 pending 的 NextRetryUtc 为空；首次检测到“已保存”时会立即补备。
                _pendingTimer.Start();
                PollPending();
            }
            catch (Exception ex)
            {
                _log.Error("显示未完成提醒失败", ex);
                ShowBalloon("显示未完成提醒失败：" + ex.Message);
            }
        }

        private void EnsurePendingForm()
        {
            if (_pendingForm != null && !_pendingForm.IsDisposed)
            {
                return;
            }

            _pendingForm = new PendingBackupForm();
            _pendingForm.BackupRequested += () =>
            {
                List<PendingProjectInfo> current = _pendingStore.Snapshot()
                    .Select(item => item.ToProjectInfo())
                    .Where(item => item != null && !string.IsNullOrEmpty(item.ProjectPath))
                    .ToList();

                if (current.Count == 0)
                {
                    StopPendingMonitor();
                    _pendingForm.Hide();
                    return;
                }

                StopPendingMonitor();
                _pendingForm.SetStatus("正在执行备份…");
                _pendingStore.MarkAttempt(current.Select(item => item.ProjectPath),
                    _settings.PendingRetryMinutes, DateTime.UtcNow);

                bool started = StartRound("补备-手动", false, CurrentCycleStartUtc(),
                    summary => HandlePending(summary == null ? null : summary.Pending), current);
                if (!started)
                {
                    _pendingTimer.Start();
                }
            };
        }

        private void StopPendingMonitor()
        {
            try { _pendingTimer.Stop(); } catch { }
        }

        private void PollPending()
        {
            if (Interlocked.CompareExchange(ref _pendingBusy, 1, 0) != 0)
            {
                return;
            }

            List<PendingBackupItem> snapshot = _pendingStore.Snapshot();

            Task.Run(() =>
            {
                var rows = new List<PendingRow>();
                var dueProjects = new List<PendingProjectInfo>();
                DateTime nowUtc = DateTime.UtcNow;

                foreach (PendingBackupItem item in snapshot)
                {
                    ProjectStateResult probe = ProjectStateProbe.TryRead(item.ProjectPath);

                    if (probe.ProjectClosed)
                    {
                        // 前台已关闭的工程不再需要自动补备，从队列移除后不再弹出提醒。
                        _pendingStore.RecordSuccess(item.ProjectPath);
                        _log.Info("工程已在前台关闭，从补备队列移除：" + item.ProjectPath);
                        continue;
                    }

                    string state;

                    if (probe.IsModified.HasValue)
                    {
                        state = probe.IsModified.Value ? "未保存" : "已保存";

                        // 每个工程独立重试时间：一个未保存工程不阻塞其他已保存工程。
                        bool due = !probe.IsModified.Value
                                   && (!item.NextRetryUtc.HasValue || item.NextRetryUtc.Value <= nowUtc);
                        if (due)
                        {
                            dueProjects.Add(item.ToProjectInfo());
                        }
                    }
                    else
                    {
                        state = "未找到";
                    }

                    rows.Add(new PendingRow
                    {
                        ProjectName = item.ProjectName,
                        ProjectPath = item.ProjectPath,
                        Reason = item.Reason,
                        State = state
                    });
                }

                bool shouldBackup = dueProjects.Count > 0;

                try
                {
                    _uiControl.BeginInvoke((Action)(() =>
                    {
                        if (rows.Count == 0)
                        {
                            StopPendingMonitor();
                            if (_pendingForm != null && !_pendingForm.IsDisposed)
                            {
                                _pendingForm.Hide();
                            }
                        }
                        else if (_pendingForm != null && !_pendingForm.IsDisposed)
                        {
                            _pendingForm.SetRows(rows);
                            _pendingForm.SetStatus(shouldBackup
                                ? "检测到工程已保存，正在自动执行备份…"
                                : "后台正在检测工程是否已保存；检测到保存后将自动执行备份。");
                        }

                        Interlocked.Exchange(ref _pendingBusy, 0);

                        if (shouldBackup && !IsRoundBusy())
                        {
                            _pendingStore.MarkAttempt(dueProjects.Select(item => item.ProjectPath),
                                _settings.PendingRetryMinutes, nowUtc);
                            StopPendingMonitor();
                            bool started = StartRound("补备-自动", false, CurrentCycleStartUtc(),
                                summary => HandlePending(summary == null ? null : summary.Pending), dueProjects);
                            if (!started)
                            {
                                _pendingTimer.Start();
                            }
                        }
                    }));
                }
                catch
                {
                    Interlocked.Exchange(ref _pendingBusy, 0);
                }
            });
        }

        private static List<PendingRow> BuildRows(List<PendingProjectInfo> projects, string state)
        {
            var rows = new List<PendingRow>();
            foreach (PendingProjectInfo item in projects)
            {
                rows.Add(new PendingRow
                {
                    ProjectName = item.ProjectName,
                    ProjectPath = item.ProjectPath,
                    Reason = item.Reason,
                    State = state
                });
            }
            return rows;
        }

        private void ApplyScanInterval()
        {
            double interval = Math.Max(1, _settings.ScanIntervalMinute) * 60000.0;
            if (Math.Abs(_scanTimer.Interval - interval) > 0.5)
            {
                _scanTimer.Interval = interval;
                _log.Info("扫描周期已更新：" + _settings.ScanIntervalMinute + " 分钟");
            }
        }

        private void OpenOpennessStatus()
        {
            try
            {
                using (var form = new OpennessStatusForm())
                {
                    form.ShowDialog();
                    if (form.RestartRequested)
                    {
                        ExitThread();
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Error("打开 Openness 状态自检失败", ex);
                ShowBalloon("打开 Openness 状态自检失败：" + ex.Message);
            }
        }

        private void ToggleAutoStart()
        {
            bool enable = !StartupRegistration.IsEnabled();
            string error = StartupRegistration.SetEnabled(enable, Application.ExecutablePath);
            if (error != null)
            {
                _log.Error("设置开机自启动失败：" + error);
                ShowBalloon("设置开机自启动失败：" + error);
                return;
            }

            _log.Info("开机自动启动已" + (enable ? "启用" : "禁用"));
            ShowBalloon(enable ? "已设置为开机自动启动" : "已取消开机自动启动");
        }

        private void CheckOpennessEnvironment()
        {
            try
            {
                OpennessSelfCheck check = OpennessSelfCheck.Run(Application.ExecutablePath);
                _log.Info("Openness 自检：" + check.SummaryLine());

                if (!check.GroupExists)
                {
                    _log.Warn("Openness 自检：未发现本地组 '" + OpennessSelfCheck.OpennessGroupName
                              + "'，Openness 组件可能未正确安装。");
                    return;
                }

                if (!check.GroupInCurrentToken)
                {
                    bool alreadyMember = check.CurrentUserInGroup == true;
                    string hint = alreadyMember
                        ? "账户已在 '" + OpennessSelfCheck.OpennessGroupName + "' 组内，但登录令牌未刷新。"
                          + "请保存工程后注销并重新登录（远程桌面可直接重连），再重启 TIA 与托盘程序。"
                        : "当前账户不在 '" + OpennessSelfCheck.OpennessGroupName + "' 组内。"
                          + "请先加组（或由管理员执行 net localgroup），再注销重新登录并重启 TIA 与托盘程序。";

                    _log.Warn("Openness 自检：" + hint);
                    ShowBalloon("Openness 安全组未生效：" + (alreadyMember ? "已在组内，需注销重新登录" : "需加入 '"
                                + OpennessSelfCheck.OpennessGroupName + "' 组") + "（详见右键菜单「Openness 状态自检」）");
                }
            }
            catch (Exception ex)
            {
                _log.Warn("Openness 自检失败：" + ex.Message);
            }
        }

        private void CheckUnsavedProjects()
        {
            if (_shutdown.IsCancellationRequested || !_settings.UnsavedWarnEnabled || IsRoundBusy())
            {
                return;
            }

            if (DateTime.Now < _unsavedCooldownUntil)
            {
                return;
            }

            if (Interlocked.Exchange(ref _unsavedBusy, 1) != 0)
            {
                return;
            }

            Task<List<OpenProjectState>> probe = Task.Run(() => ProjectStateProbe.TryReadAll());
            try
            {
                if (!probe.Wait(TimeSpan.FromSeconds(60)))
                {
                    _log.Warn("未保存提醒检查超时（可能有 Openness 授权弹窗未处理），暂停 10 分钟后再试。");
                    _unsavedCooldownUntil = DateTime.Now.AddMinutes(10);
                    probe.ContinueWith(t => Interlocked.Exchange(ref _unsavedBusy, 0));
                    return;
                }

                ProcessUnsavedStates(probe.Result);
            }
            catch (Exception ex)
            {
                _log.Warn("未保存提醒检查失败：" + ex.Message);
            }
            finally
            {
                if (probe.IsCompleted)
                {
                    Interlocked.Exchange(ref _unsavedBusy, 0);
                }
            }
        }

        private void ProcessUnsavedStates(List<OpenProjectState> states)
        {
            var overdue = new List<string>();
            DateTime now = DateTime.Now;
            int threshold = Math.Max(1, _settings.UnsavedWarnMinutes);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (OpenProjectState state in states)
            {
                if (string.IsNullOrEmpty(state.ProjectPath) || !state.IsModified.HasValue)
                {
                    continue;
                }

                string path = state.ProjectPath;
                seen.Add(path);

                if (!state.IsModified.Value)
                {
                    _dirtySince.Remove(path);
                    _dirtyWarnedAt.Remove(path);
                    continue;
                }

                DateTime since;
                if (!_dirtySince.TryGetValue(path, out since))
                {
                    _dirtySince[path] = now;
                    continue;
                }

                if ((now - since).TotalMinutes < threshold)
                {
                    continue;
                }

                DateTime warned;
                if (_dirtyWarnedAt.TryGetValue(path, out warned) && (now - warned).TotalMinutes < threshold)
                {
                    continue;
                }

                _dirtyWarnedAt[path] = now;
                string name = string.IsNullOrEmpty(state.ProjectName)
                    ? Path.GetFileNameWithoutExtension(path)
                    : state.ProjectName;

                overdue.Add(name);
                _log.Warn(string.Format("工程 {0} 已持续未保存 {1:N0} 分钟（阈值 {2} 分钟）",
                    name, (now - since).TotalMinutes, threshold));
            }

            foreach (string stale in _dirtySince.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                _dirtySince.Remove(stale);
                _dirtyWarnedAt.Remove(stale);
            }

            if (overdue.Count > 0)
            {
                string names = string.Join("、", overdue.Take(3));
                if (overdue.Count > 3)
                {
                    names += " 等 " + overdue.Count + " 个工程";
                }

                ShowBalloon(string.Format(
                    "以下工程已超过 {0} 分钟未保存：{1}\r\nTIA 编辑时容易崩溃，请及时保存。",
                    threshold, names), ToolTipIcon.Warning);
            }
        }

        private void OpenCountdownSettings()
        {
            try
            {
                using (var form = new CountdownSettingsForm(_settings))
                {
                    if (form.ShowDialog() == DialogResult.OK)
                    {
                        _log.Info("倒计时设置已更新：自动/扫描 " + _settings.CountdownSeconds
                                  + " 秒，立即备份/补备 " + _settings.ManualCountdownSeconds + " 秒");
                        ShowBalloon("倒计时已更新：自动 " + _settings.CountdownSeconds
                                    + " 秒，立即备份 " + _settings.ManualCountdownSeconds + " 秒");
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Error("打开倒计时设置失败", ex);
                ShowBalloon("打开倒计时设置失败：" + ex.Message);
            }
        }

        private void OpenScheduleSettings()
        {
            try
            {
                using (var form = new ScheduleSettingsForm(_settings))
                {
                    if (form.ShowDialog() == DialogResult.OK)
                    {
                        ApplyScanInterval();
                        TimeSpan tod;
                        if (_settings.ScheduleEnabled && _settings.TryGetScheduleTimeOfDay(out tod))
                        {
                            DateTime next = SchedulePlanner.NextAnchor(DateTime.Now, tod, _settings.ScheduleCycleHours);
                            _log.Info(string.Format("定时设置已更新：下次 {0:yyyy-MM-dd HH:mm}，周期 {1} 小时，仅修改后备份={2}",
                                next, _settings.ScheduleCycleHours, _settings.OnlyBackupWhenModified));
                            ShowBalloon("定时设置已保存，下次 " + next.ToString("MM-dd HH:mm"));
                        }
                        else
                        {
                            _log.Info("定时设置已更新：已停用定时备份");
                            ShowBalloon("定时备份已停用");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Error("打开定时设置失败", ex);
                ShowBalloon("打开定时设置失败：" + ex.Message);
            }
        }

        private void OpenTargetsSettings()
        {
            try
            {
                using (var form = new ArchiveTargetsForm(_targets, _log))
                {
                    form.ShowDialog();
                }
            }
            catch (Exception ex)
            {
                _log.Error("打开归档目录设置失败", ex);
                ShowBalloon("打开归档目录设置失败：" + ex.Message);
            }
        }

        private void OpenHistoryFolder()
        {
            try
            {
                string directory = Path.Combine(Path.GetDirectoryName(_log.CurrentLogFilePath), "ProjectHistory");
                Directory.CreateDirectory(directory);
                OpenPath(directory, false);
            }
            catch (Exception ex)
            {
                ShowBalloon("打开修改记录失败：" + ex.Message);
            }
        }

        private static bool IsManualTrigger(string trigger)
        {
            return trigger != null && trigger.IndexOf("手动", StringComparison.Ordinal) >= 0;
        }

        private static bool IsPendingTrigger(string trigger)
        {
            return trigger != null && trigger.IndexOf("补备", StringComparison.Ordinal) >= 0;
        }

        private void RequestExit()
        {
            if (!IsRoundBusy())
            {
                ExitThread();
                return;
            }

            DialogResult result = MessageBox.Show(
                "归档正在进行。\r\n\r\n" +
                "是：等待当前归档完成后退出\r\n" +
                "否：立即强制退出（可能留下不完整归档包）\r\n" +
                "取消：不退出",
                "TIA 自动归档",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Warning);

            if (result == DialogResult.Yes)
            {
                _exitWhenRoundCompletes = true;
                _log.Info("用户选择等待当前归档完成后退出");
                ShowBalloon("将在当前归档完成后退出");
                return;
            }

            if (result == DialogResult.No)
            {
                _forceExit = true;
                _log.Warn("用户选择在归档进行中强制退出，归档包可能不完整");
                ExitThread();
            }
        }

        private void ShowBalloon(string message, ToolTipIcon icon = ToolTipIcon.Info)
        {
            // 未保存/变脏类告警改用前台提醒窗口，不再用会自动折叠的气泡。
            if (IsPendingRelatedAlert(message))
            {
                return;
            }

            try
            {
                if (_uiControl.IsDisposed)
                {
                    return;
                }

                _uiControl.BeginInvoke((Action)(() =>
                {
                    try
                    {
                        _notifyIcon.ShowBalloonTip(5000, "TIA 自动归档", message, icon);
                    }
                    catch
                    {
                    }
                }));
            }
            catch
            {
            }
        }

        private static bool IsPendingRelatedAlert(string message)
        {
            if (string.IsNullOrEmpty(message))
            {
                return false;
            }

            return message.StartsWith("[ProjectUnsaved]", StringComparison.Ordinal)
                   || message.StartsWith("[ProjectBecameModified]", StringComparison.Ordinal)
                   || message.StartsWith("[ProjectStateUnknown]", StringComparison.Ordinal);
        }

        private static void OpenPath(string path, bool selectFile)
        {
            try
            {
                string arguments = selectFile ? "/select,\"" + path + "\"" : "\"" + path + "\"";
                System.Diagnostics.Process.Start("explorer.exe", arguments);
            }
            catch (Exception ex)
            {
                MessageBox.Show("打开失败：" + ex.Message, "TIA 自动归档",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        protected override void ExitThreadCore()
        {
            _log.Info("托盘程序准备退出");

            try { _scanTimer.Stop(); _scanTimer.Dispose(); } catch { }
            try { _scheduleTimer.Stop(); _scheduleTimer.Dispose(); } catch { }
            try { _pendingTimer.Stop(); _pendingTimer.Dispose(); } catch { }
            try { _unsavedTimer.Stop(); _unsavedTimer.Dispose(); } catch { }
            try { _maintenanceTimer.Stop(); _maintenanceTimer.Dispose(); } catch { }
            try { _shutdown.Cancel(); } catch { }

            Task running;
            lock (_taskGate)
            {
                running = _runningTask;
            }

            if (IsRoundBusy())
            {
                if (_forceExit)
                {
                    _log.Warn("强制退出：当前归档未完成，归档包可能不完整；下次启动会检查中断标记");
                }
                else if (_exitAfterRound)
                {
                    _log.Info("当前归档已结束，退出托盘");
                }
                else if (running != null)
                {
                    _log.Warn("退出时归档仍在进行，等待最多 10 秒；若超时将留下中断标记");
                    try { running.Wait(10000); } catch { }
                }
            }

            try
            {
                if (_pendingForm != null && !_pendingForm.IsDisposed)
                {
                    _pendingForm.Dispose();
                }
            }
            catch { }

            try { _notifyIcon.Visible = false; _notifyIcon.Dispose(); } catch { }
            try { if (!_uiControl.IsDisposed) _uiControl.Dispose(); } catch { }
            try { _service.Dispose(); } catch { }
            try { _shutdown.Dispose(); } catch { }

            _log.Info("托盘程序已退出");
            base.ExitThreadCore();
        }
    }
}
