# TIA Portal V17 Archive

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

TIA Portal（博途）工程自动归档工具，基于 **Openness SDK + C#** 实现。

> 免安装发行版见 [Releases](https://github.com/sljssboli/TiaV17Archive/releases)：下载 `TiaV17Archive-<版本>-win-x64.zip`，解压后双击 `TiaV17Archive.Tray.exe` 即可运行。

一套可在现场运行的串行归档工具：**多版本（V14–V19）逐程序串行归档、按规则分目录、定时自动备份、未完成前台提醒并可自动补备、生成工程修改记录**，全程不保存、不关闭用户的工程与 TIA。

## 项目结构

| 目录 | 类型 | 作用 |
|---|---|---|
| [`src/TiaV17Archive.Core`](src/TiaV17Archive.Core) | 类库 | 全部业务逻辑，**不引用任何西门子程序集** |
| [`src/TiaV17Archive.Host`](src/TiaV17Archive.Host) | 类库 | 子 AppDomain 内用反射调用 Openness（多版本隔离） |
| [`src/TiaV17Archive.Console`](src/TiaV17Archive.Console) | 控制台 | 命令行归档与诊断（`--versions` / `--probe-attach` / `--register-openness` / `--self-check`） |
| [`src/TiaV17Archive.Tray`](src/TiaV17Archive.Tray) | 托盘 | 常驻、菜单、定时、提醒、设置界面 |
| [`tests/TiaV17Archive.Core.Tests`](tests/TiaV17Archive.Core.Tests) | 控制台测试 | 不依赖 TIA/Openness 的保留、目录规则、pending、状态与中断标记验证 |
| [`docs`](docs) | 文档 | 需求、设计、计划、变更记录、成果汇总 |

## 能力概览

- **安全归档**：不保存、不关闭工程与 TIA；存在未保存修改时拒绝归档；归零后二次确认
- **倒计时确认**：自动/扫描轮次默认 30 秒、立即备份默认 15 秒（托盘「倒计时设置…」可按需修改）；可取消或立即归档；倒计时中工程变脏自动中止
- **版本隔离**：每个 TIA 主版本独立 AppDomain + 反射，V14–V19 通用
- **串行归档**：按版本升序、实例逐个执行
- **目录规则**：`pathContains` / `nameStartsWith` / `regex` / `always`，支持 `{ProjectName}` 占位符并可界面编辑；支持在「归档目录设置」中导入/导出 `archive-targets.json`
- **定时备份**：默认每天 00:00，可配置时刻与周期
- **扫描与未保存提醒**：扫描周期默认 30 分钟（可在设置中修改，立即生效）；工程持续未保存超过阈值（默认 5 分钟）时气泡提醒，可开关
- **Openness 环境自检**：托盘菜单「Openness 状态自检…」显示组件版本、组成员与登录令牌是否生效（区分"未加组"与"加组后未重新登录"，可直接点按钮提权加入组；已加组但令牌未刷新时可用「免注销刷新权限」以新登录会话重启 TIA 与托盘）、白名单与运行中的 TIA；启动时若安全组未生效会立即气泡告警，命令行可跑 `--self-check`
- **开机自动启动**：托盘菜单勾选即写入当前用户 Run 键，可随时取消
- **未完成提醒 + 自动补备**：只跟踪前台 TIA 中仍打开的工程；工程已关闭（含 Attach 后发现实例未打开任何工程、TIA 进程已退出）直接跳过并移出 pending，不再报错弹窗。前台窗口提醒保存，后台轮询检测到保存后立即补备未完成工程；pending 队列持久化到 `%ProgramData%\TiaV17Archive\pending-backups.json`
- **失败统一兜底**：目录无权限、磁盘不足、Attach 失败、归档调用失败、产物校验失败都会进入 pending，并按工程独立重试，一个未保存工程不阻塞其他已保存工程；前台已关闭的工程不属于失败
- **手动强制备份**：立即备份/补备轮次忽略“仅修改后备份”和去重窗口，便于变更前留基线
- **清理安全**：每个工程至少保留最近一次成功归档；支持 `{ProjectName}` 规则目录的实际展开清理；清理独立于归档轮次，启动后和每 6 小时运行一次；可用 `CleanupDryRun` 先预演
- **网络共享盘**：UNC 路径（`\\server\share`）用 `GetDiskFreeSpaceEx` 检查空间，不再被 `DriveInfo` 误判为磁盘失败
- **退出保护**：归档进行中退出会提示“等待完成 / 强制退出 / 取消”；强制退出或断电会留下中断标记，下次启动提示检查不完整包
- **修改记录**：`logs\ProjectHistory\<工程名>.csv` 记录时间、事件、修改者、归档文件等

## 构建

环境：.NET Framework 4.8 目标框架、x64；推荐 .NET SDK 8。

```powershell
dotnet build .\TiaV17Archive.sln
```

产物目录：`src\TiaV17Archive.Tray\bin\Debug\net48\`（其中 `TiaV17Archive.Host.dll` 必须一并部署）。

不依赖 TIA 的核心逻辑测试：

```powershell
dotnet run --project .\tests\TiaV17Archive.Core.Tests\TiaV17Archive.Core.Tests.csproj
```

## 打包发行版

```powershell
powershell -ExecutionPolicy Bypass -File .\packaging\package.ps1
```

脚本会做 Release 构建、收集运行时文件并压缩，输出：

- `dist\TiaV17Archive-<版本>-win-x64\` — 免安装文件夹，双击 `TiaV17Archive.Tray.exe` 即运行
- `dist\TiaV17Archive-<版本>-win-x64.zip` — 直接分发用

版本号取自 [Directory.Build.props](Directory.Build.props) 的 `<Version>`。发行包不包含二进制外的东西：`bin/obj`、运行时生成的 `archive-state.json` / `archive-targets.json` 都不入库。

> .NET Framework 4.8 不支持单文件发布，且 `TiaV17Archive.Host.dll` 由子 AppDomain 按程序集名加载（多版本隔离），因此发行物是"文件夹 + ZIP"，不是单个 exe。

## 部署与使用

1. 解压 `TiaV17Archive-<版本>-win-x64.zip`，整个文件夹拷到现场机器（缺 `TiaV17Archive.Host.dll` / `Core.dll` 会无法归档）。
2. **把运行账户加入本地组 `Siemens TIA Openness`**（TIA 安装 Openness 组件时创建）。加入后必须注销并重新登录，`Attach` 才不会再被 `DENIED`；TIA Portal 与托盘程序须由同一账户、同一权限级别启动。可用 `TiaV17Archive.Console.exe --self-check` 或托盘「Openness 状态自检…」确认是否生效。
3. 首次部署建议以管理员执行一次 `TiaV17Archive.Console.exe --register-openness`，输入 `YES` 完成 Openness 白名单登记（只影响是否弹授权窗，不能替代第 2 步）。
4. 启动 `TiaV17Archive.Tray.exe`，通过托盘右键菜单操作：立即备份、定时备份设置、归档目录设置、Openness 状态自检、开机自动启动等。
5. 包内 `使用说明.txt` 含同样的现场操作说明。

## 文档

| 编号 | 文档 |
|---|---|
| 00 | [文档索引](docs/00-文档索引.md) |
| 01 | [需求追溯矩阵](docs/01-需求追溯矩阵.md) |
| 02 | [详细设计（现状版）](docs/02-详细设计-现状版.md) |
| 03 | [待开发需求与方案](docs/03-待开发需求与方案.md) |
| 04 | [开发计划](docs/04-开发计划.md) |
| 05 | [变更记录](docs/05-变更记录.md) |
| 06 | [成果汇总](docs/06-成果汇总.md) |

需求基线见仓库根目录 `TIA Portal V17 项目自动归档工具（Openness C# 实现）-修订版.md`（只读）。

## 环境依赖

- 已安装 TIA Portal（V14–V19 任一版本）及其 Openness 组件
- .NET Framework 4.8 运行时（Windows）
- 首次使用需完成 Openness 白名单登记与授权

## 许可

本项目基于 [MIT License](LICENSE) 开源，Copyright (c) 2026 sljssboli。

> 注意：本工具通过 Siemens Openness API 操作 TIA Portal，使用与分发需遵守西门子相应的许可协议；本仓库不包含任何西门子程序集。
