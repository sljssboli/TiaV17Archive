# TIA Portal V17 项目自动归档工具（Openness C# 实现）

## 1. 开发目标

本工具以“生成一个完整、可恢复的 TIA Portal V17 `.zap17` 工程归档包”为唯一核心目标。

归档工具不是工程保存工具：

- 不自动保存工程。
- 不关闭用户正在编辑的工程。
- 不关闭用户正在使用的 TIA Portal 实例。
- 不在工程存在未保存修改时归档。
- 不在归档开始前通知工程师、或允许工程师取消的情况下，直接归档现场工程。
- 不以归档文件存在或文件大小大于零作为“归档成功”的最终依据，而应记录归档调用结果并持续验证归档包。

只有满足以下条件，才允许执行归档：

1. 目标工程确实属于一个确认为 V17 的运行中 TIA Portal 实例。
2. 工程已经处于保存状态。
3. 工程师得到至少 60 秒的归档倒计时通知。
4. 倒计时内工程师可以取消归档。
5. 倒计时期间不能检测到工程重新进入未保存状态。
6. 倒计时结束时再次确认工程处于保存状态。
7. 成功生成且可定位有效的 `.zap17` 文件。

## 2. 适用范围

- 目标环境：TIA Portal V17 + Openness V17。
- .NET Framework 4.8。
- 项目引用：
  - `Siemens.Engineering.dll`
  - `Siemens.Engineering.Contracts.dll`
- DLL 位置示例：
  - `C:\Program Files\Siemens\TIA Portal V17\PublicAPI\V17`
- 部署机 CPU 平台应与目标 TIA 工程的运行环境兼容，优先验证实际的 x64 配置。
- 最终行为以目标机器安装的 V17 Openness 文档、实际 DLL 和许可证为准。

多 TIA 实例、多工程实例以及路径无法唯一匹配的情况，必须跳过，不允许归档任意工程。

## 3. 现场安全约束

### 3.1 工程保存状态

归档前和归档时不得修改工程保存状态：

- 不调用 `project.Save()`。
- 不调用 `project.Close()`。
- 不提示工具替工程师保存。
- 工程存在未保存修改时记录为“跳过，工程存在未保存修改”，并通知工程师保存后重试。

使用目标 V17 API 验证项目脏状态。若能可靠获得 `project.Modified`，应使用该属性；若目标 API 未暴露该属性或语义无法确认，则不得猜测，必须先实施官方 API 验证后再上线。

### 3.2 倒计时通知

当工程处于保存状态时，归档工具应在 Windows 前台显示倒计时窗口：

- 默认倒计时 60 秒。
- 显示工程名称、工程路径和剩余秒数。
- 窗口始终置于前台，避免被托盘图标或后台任务隐藏。
- 提供醒目的“取消归档”按钮。
- 提供可选的“立即归档”按钮。
- 倒计时期间监控工程保存状态。
- 工程重新进入未保存状态时立即中止倒计时。
- 工程师取消时立即取消本轮归档。
- 倒计时到零后重新检查保存状态，再执行归档。

倒计时窗口应由归档界面线程创建和更新。后台归档线程不得直接操作 WinForms 控件。

### 3.3 编辑竞争

工具不能绝对阻止工程师在倒计时结束后继续编辑 TIA 工程。因此只能通过以下机制降低竞态：

1. 倒计时开始前确认工程已保存。
2. 倒计时过程中持续检查保存状态。
3. 倒计时结束后立即再次检查保存状态。
4. 归档调用期间若检测到保存状态变化，立即停止并记录状态变化。
5. 不因工程变脏而调用自动保存。

若现场要求归档期间绝对禁止编辑，还应要求工程师在倒计时窗口内停止编辑，并通过人工确认流程完成。纯软件不能保证工程师不操作 TIA 用户界面。

## 4. 建议的归档流程

```text
枚举运行中的 TIA Portal 实例
  |
  +-- 未打开工程 -> 跳过
  |
  +-- 版本不为目标 V17 -> 跳过
  |
  +-- 多工程且无法唯一匹配 -> 跳过
  |
  +-- 工程存在未保存修改 -> 跳过并通知工程师保存
  |
  +-- 工程处于保存状态 -> 显示 60 秒倒计时
                            |
                            +-- 工程师取消 -> 中止本轮归档
                            |
                            +-- 工程重新变脏 -> 中止本轮归档
                            |
                            +-- 倒计时结束或立即归档 -> 最终确认保存状态
                                                            |
                                                            +-- 已变脏 -> 中止
                                                            |
                                                            +-- 已保存 -> 调用 project.Archive()
                                                                            |
                                                                            +-- 定位归档文件并校验非空
                                                                            |
                                                                            +-- 归档成功
                                                                            |
                                                                            +-- 异常、文件缺失或文件为空 -> 归档失败
```

倒计时到零后应再次读取保存状态，而不能依赖倒计时开始时的第一次检查。

## 5. 控制台归档示例

控制台版本适合验证目标机 API、归档格式和日志机制。

新建控制台应用，目标框架选择 .NET Framework 4.8，并添加两份 DLL 引用。建议使用 x64 平台并关闭 `Prefer 32-bit`，实际兼容性仍需目标机验证。

```csharp
using System;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.Archivation;

namespace TiaV17AutoArchiver
{
    class Program
    {
        private static readonly string BackupRoot = @"D:\TIA_AutoBackup";
        private static readonly int RetryCount = 2;
        private static readonly int RetryDelayMs = 1500;
        private static readonly ProjectArchivationMode ArchiveMode =
            ProjectArchivationMode.Compressed;

        static int Main(string[] args)
        {
            var logFile = InitLog();
            int failureCount = 0;

            WriteLog("===== TIA V17 AutoArchiver 启动 =====", logFile);

            try
            {
                var runningTiaList = TiaPortal.GetProcesses();
                WriteLog(
                    $"检测到运行中 TIA 实例数量：{runningTiaList.Count}",
                    logFile);

                foreach (var tiaProc in runningTiaList)
                {
                    try
                    {
                        if (!ProcessSingleTiaInstance(tiaProc, logFile))
                            failureCount++;
                    }
                    catch (Exception ex)
                    {
                        failureCount++;
                        WriteLog(
                            $"【实例处理全局异常】PID:{tiaProc.Id} | " +
                            $"{ex.Message}\r\n{ex.StackTrace}",
                            logFile);
                    }
                }
            }
            catch (Exception ex)
            {
                failureCount++;
                WriteLog(
                    $"【主流程致命异常】{ex.Message}\r\n{ex.StackTrace}",
                    logFile);
            }

            string result = failureCount == 0
                ? "完成"
                : $"完成但有 {failureCount} 项失败或跳过";

            WriteLog($"本轮扫描归档{result}。", logFile);
            return failureCount == 0 ? 0 : 1;
        }

        static bool ProcessSingleTiaInstance(
            TiaPortalProcess tiaProc,
            FileInfo logFile)
        {
            int pid = tiaProc.Id;
            WriteLog($"------ 开始处理 TIA PID={pid} ------", logFile);

            if (tiaProc.ProjectPath == null)
            {
                WriteLog($"PID:{pid} 当前未打开任何项目，跳过", logFile);
                return true;
            }

            var sourceProjFile = tiaProc.ProjectPath;
            WriteLog(
                $"PID:{pid} 检测到项目路径：{sourceProjFile.FullName}",
                logFile);

            TiaPortal attachedPortal = null;
            bool attachOk = false;

            for (int i = 0; i < RetryCount; i++)
            {
                try
                {
                    attachedPortal = tiaProc.Attach();
                    attachOk = true;
                    WriteLog(
                        $"PID:{pid} Attach 成功，尝试次数{i + 1}",
                        logFile);
                    break;
                }
                catch (Exception ex)
                {
                    WriteLog(
                        $"PID:{pid} Attach 失败 第{i + 1}次: {ex.Message}",
                        logFile);

                    if (i + 1 < RetryCount)
                        System.Threading.Thread.Sleep(RetryDelayMs);
                }
            }

            if (!attachOk || attachedPortal == null)
            {
                WriteLog($"PID:{pid} 多次 Attach 失败，跳过该实例", logFile);
                return false;
            }

            try
            {
                // 生产代码必须按目标 V17 API 暴露的工程文件路径，
                // 与 Process 项目的 ProjectPath 做规范化匹配。
                // 只能归档唯一匹配的工程。
                if (attachedPortal.Projects.Count != 1)
                {
                    WriteLog(
                        $"PID:{pid} 当前打开工程数不是 1，无法安全确定目标工程，跳过",
                        logFile);
                    return false;
                }

                var project = attachedPortal.Projects.FirstOrDefault();
                if (project == null)
                {
                    WriteLog($"PID:{pid} 未能取得工程对象", logFile);
                    return false;
                }

                // 此属性必须在目标 V17 DLL 上验证。
                if (project.Modified)
                {
                    WriteLog(
                        $"PID:{pid} 工程存在未保存修改，跳过归档；" +
                        "请工程师保存后重试",
                        logFile);
                    return false;
                }

                if (!Directory.Exists(BackupRoot))
                    Directory.CreateDirectory(BackupRoot);

                string safeProjectName = string.Join(
                    "_",
                    project.Name.Split(Path.GetInvalidFileNameChars()));

                string timeTag =
                    DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");

                string archiveName =
                    $"{safeProjectName}_{timeTag}_{pid}";

                DirectoryInfo outDir = new DirectoryInfo(BackupRoot);

                project.Archive(outDir, archiveName, ArchiveMode);

                string archivePath =
                    Path.Combine(BackupRoot, archiveName + ".zap17");

                var archiveFile = new FileInfo(archivePath);
                if (!archiveFile.Exists || archiveFile.Length == 0)
                {
                    WriteLog(
                        $"PID:{pid} 归档调用结束，但未找到有效归档文件：" +
                        archivePath,
                        logFile);
                    return false;
                }

                WriteLog(
                    $"PID:{pid} 归档成功，输出文件：{archivePath}",
                    logFile);
                return true;
            }
            catch (Exception ex)
            {
                WriteLog(
                    $"PID:{pid} 归档过程异常: " +
                    $"{ex.Message}\r\n{ex.StackTrace}",
                    logFile);
                return false;
            }
            finally
            {
                // 只释放连接，不关闭工程或 TIA。
                attachedPortal?.Dispose();
                WriteLog($"PID:{pid} 释放 Attach 会话", logFile);
            }
        }

        private static FileInfo InitLog()
        {
            string logDir = Path.Combine(BackupRoot, "logs");
            if (!Directory.Exists(logDir))
                Directory.CreateDirectory(logDir);

            string logName =
                $"ArchiverLog_{DateTime.Now:yyyyMMdd}.log";

            return new FileInfo(
                Path.Combine(logDir, logName));
        }

        private static void WriteLog(
            string msg,
            FileInfo logFile)
        {
            string line =
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {msg}";

            Console.WriteLine(line);

            try
            {
                using (var fs = new FileStream(
                    logFile.FullName,
                    FileMode.Append,
                    FileAccess.Write,
                    FileShare.ReadWrite))
                using (var sw = new StreamWriter(
                    fs,
                    Encoding.UTF8))
                {
                    sw.WriteLine(line);
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(
                    $"日志写入失败：{ex.Message}；原消息：{line}");
            }
        }
    }
}
```

该示例未包含倒计时界面，生产实现必须在调用归档前和归档调用周围插入倒计时与取消逻辑。

## 6. 倒计时界面的实现要求

推荐使用托盘版 WinForms 隐藏主窗体，并在归档前打开独立的前台倒计时窗口。

窗口至少提供：

- 工程名称。
- 工程完整路径。
- 剩余秒数。
- “取消归档”按钮。
- 可选的“立即归档”按钮。
- 工程进入未保存状态时显示中止原因。
- 倒计时结束后关闭窗口并进入归档流程。

后台定时器监控工程状态时，不应直接操作 UI 控件。UI 更新应通过 WinForms 的 `Invoke` 或 `BeginInvoke` 回到界面线程。

倒计时取消信号应立即传播到归档工作线程：

- 用户取消后停止本轮归档。
- 倒计时定时器停止。
- 归档工作线程不得继续执行。
- 日志记录取消原因和取消时间。

## 7. 托盘常驻版本

托盘版本用于定时轮询场景，但轮询不能绕过保存状态检查和倒计时规则。

项目改动：

- 保持目标框架为 .NET Framework 4.8。
- 推荐项目平台为 x64。
- 添加 `System.Windows.Forms` 引用。
- 使用隐藏主窗体配合 `NotifyIcon`。
- 使用右键菜单：
  - 立即备份。
  - 打开备份目录。
  - 查看日志。
  - 退出。
- 使用 `System.Timers.Timer` 定时扫描。
- 不使用会阻塞主线程的 `Thread.Sleep`。
- 使用系统级互斥量避免重复启动。
- 使用前台倒计时窗口作为归档确认入口。

定时器只负责触发归档流程，不允许绕过倒计时直接调用归档。

```csharp
private static System.Timers.Timer _scanTimer;
private static readonly int ScanIntervalMs = 300000;
private static int _isWorking = 0;

static void InitTimer()
{
    _scanTimer = new System.Timers.Timer(ScanIntervalMs);
    _scanTimer.Elapsed += (s, e) =>
    {
        // 防止上一轮归档未结束时重入。
        if (Interlocked.CompareExchange(ref _isWorking, 1, 0) == 0)
        {
            try
            {
                RunArchiveTask();
            }
            catch (Exception ex)
            {
                LogArchiveFailure(ex);
            }
            finally
            {
                Interlocked.Exchange(ref _isWorking, 0);
            }
        }
    };

    _scanTimer.Start();
}
```

`Interlocked` 只能防止同一进程重入，还应使用系统级互斥量防止重复启动。

退出托盘程序时，应停止定时器并释放：

- Timer。
- NotifyIcon。
- 倒计时窗口。
- 后台归档任务句柄。
- 系统互斥量。

## 8. 防并发与重复归档

并发归档可能导致归档包不完整、输出重名或重复消耗磁盘。

要求：

- 同一进程内最多允许一个归档工作线程。
- 系统级最多允许一个归档程序实例。
- 手动归档和定时归档共享同一个归档任务状态。
- 倒计时已启动时，重复触发归档应复用已有倒计时窗口。
- 同一工程在短时间内不得重复生成相同归档任务。
- 同一轮中只归档唯一确认的目标工程。

可选的去重策略是：在配置的分钟数内已成功归档相同工程，则本轮跳过。但去重不得以损失现场归档可追踪性为代价。

## 9. 配置文件

在 `app.config` 中集中配置：

- 备份目录。
- 扫描周期。
- 倒计时秒数，默认 60 秒。
- Attach 重试次数。
- 重试间隔。
- 去重时间。
- 旧归档保留天数。
- 每次归档操作是否允许立即归档。

示例：

```xml
<appSettings>
  <add key="BackupRoot" value="D:\TIA_AutoBackup"/>
  <add key="ScanIntervalMinute" value="5"/>
  <add key="CountdownSeconds" value="60"/>
  <add key="RetryCount" value="2"/>
  <add key="DeduplicationMinute" value="10"/>
  <add key="RetentionDay" value="30"/>
</appSettings>
```

倒计时配置不得允许配置为零秒，除非由明确的现场审批流程批准，并保留相应审计记录。

## 10. 日志与告警

每轮归档至少记录：

- TIA 进程 PID。
- 工程名称。
- 工程完整路径。
- 工程保存状态。
- 倒计时开始时间。
- 倒计时剩余秒数。
- 用户取消或立即归档操作。
- 倒计时结束时的二次保存状态检查。
- Attach 结果。
- 归档开始和结束时间。
- 归档耗时。
- `.zap17` 完整路径。
- 文件大小。
- 成功、失败、跳过或取消原因。

对于以下情况必须可见告警：

- 工程存在未保存修改。
- 倒计时期间工程变脏。
- Attach 被拒绝。
- TIA 处于模态对话框状态。
- 目录无权限。
- 磁盘空间不足。
- 输出文件冲突。
- 归档中断。
-归档文件缺失或大小为零。
- 日志写入失败。

日志写入失败不能覆盖原始归档失败原因。

## 11. 归档文件校验与恢复测试

归档调用结束后至少执行初步校验：

- 文件存在。
- 文件大小大于零。
- 文件完整路径可记录。
- 文件没有被部分写入。

但初步校验不能代替恢复验证。应定期将归档包恢复到隔离目录，并确认工程能够打开。

恢复测试应记录：

- 测试时间。
- 测试机器。
- 工程名称。
- 源归档包。
- 目标恢复目录。
- TIA 版本。
- 打开工程是否成功。
- 发现的异常。

## 12. 磁盘与旧包策略

归档目录应满足：

- 当前 Windows 用户有必要的读写权限。
- 程序运行用户不能获得其他不必要权限。
- 磁盘剩余空间达到配置阈值才允许归档。
- 输出文件不存在冲突或使用明确的文件名策略。

清理旧归档包前需要确认：

- 保留数量。
- 最短保留时间。
- 最近一次成功归档。
- 恢复测试状态。

清理失败应告警，不得静默忽略。

## 13. 权限与博途安全设置

归档程序和 TIA Portal 应使用同一 Windows 用户身份运行。

博途 Openness 接入策略应按现场安全策略配置：

- 受控归档环境才考虑自动允许 Openness 接入。
- 未经风险评估不得默认关闭确认机制。
- 不应把“以管理员身份运行”作为通用解决方案。
- 部署前应验证目标机器的安全策略、用户身份和确认窗口行为。

Attach 被拒绝时应记录具体错误，不应无限重复 Attach。

## 14. 常见故障

| 现象 | 处理 |
|---|---|
| Attach 被拒绝 |检查 Openness 安全设置、用户身份、确认弹窗和 TIA 模态状态 |
| 找不到 Siemens.Engineering |检查 DLL 路径、程序集版本、目标框架和实际进程位数 |
| 工程存在未保存修改 |按默认策略跳过并提示工程师保存 |
| 倒计时期间工程变脏 |立即取消归档并记录未保存状态变化 |
| 工程师取消归档 |停止本轮归档并记录取消 |
| 找不到进程或 Attach 失败 |确认 TIA 主版本、Openness DLL 版本及目标进程匹配 |
| 未找到归档文件或文件为空 |记录失败、检查权限、磁盘空间、归档异常和输出冲突 |
| 日志写入失败 |保留控制台输出并告警，不得报告归档成功 |
| 工程恢复测试失败 | 归档仍应视为未验证成功，人工排查归档包和恢复流程 |

## 15. 上线验收清单

上线前必须完成并保存测试记录：

- 无 TIA 实例时程序安全退出并明确记录。
- TIA 无工程时程序安全跳过。
- 目标版本不符时程序安全跳过。
- 一个 TIA 实例打开一个工程时能够唯一匹配。
- 一个 TIA 实例打开多个工程时不会归档错误工程。
- 工程未保存修改时不会归档。
- 工程未保存时倒计时不会开始或立即中止。
- 倒计时窗口在归档前于 Windows 前台显示。
- 倒计时窗口有醒目的取消按钮。
- 倒计时期间取消会阻止归档。
- 倒计时期间工程变脏会阻止归档。
- 倒计时结束后会再次确认保存状态。
- 工程处于保存状态时能够生成有效 `.zap17` 文件。
- 日志中记录归档触发方式、工程状态、取消原因和归档结果。
- Attach 被拒绝时不会无限重试。
- 模态对话框、目录无权限、磁盘不足、归档中断和文件重名均能报告失败。
- 不存在工程被自动保存或自动关闭的情况。
- 托盘轮询和手动归档不会并发归档。
- 重复启动程序不会启动重复归档实例。
- 定时清理不会删除超出策略范围的归档包。
- 定期恢复测试能够成功打开归档工程。
