using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.Text;

namespace TiaV17Archive.Core
{
    /// <summary>
    /// Openness 环境自检：组件是否安装、安全组是否生效、白名单是否登记、TIA 是否在运行。
    /// 用于现场/远程快速定位 "Attach 失败（DENIED）" 与"每次弹授权窗"两类问题。
    /// </summary>
    public sealed class OpennessSelfCheck
    {
        public const string OpennessGroupName = "Siemens TIA Openness";

        public sealed class WhitelistStatus
        {
            public int Major { get; set; }
            public bool Registered { get; set; }
            public string Detail { get; set; }
        }

        public DateTime CheckedAt { get; private set; }
        public string UserName { get; private set; }
        public bool IsElevated { get; private set; }
        public string ExecutablePath { get; private set; }
        public bool AutoStartEnabled { get; private set; }
        public List<OpennessVersion> InstalledVersions { get; private set; }
        public List<int> RunningMajors { get; private set; }
        public bool GroupExists { get; private set; }
        public bool GroupInCurrentToken { get; private set; }
        public List<WhitelistStatus> Whitelist { get; private set; }

        /// <summary>自检是否发现会导致 Attach 失败/弹授权窗的问题。</summary>
        public bool HasProblems
        {
            get { return BuildProblems().Count > 0; }
        }

        public static OpennessSelfCheck Run(string executablePath = null)
        {
            var result = new OpennessSelfCheck
            {
                CheckedAt = DateTime.Now,
                UserName = WindowsIdentity.GetCurrent().Name,
                IsElevated = OpennessWhitelistRegistrar.IsAdministrator(),
                ExecutablePath = executablePath,
                InstalledVersions = OpennessVersionCatalog.Discover(),
                RunningMajors = TiaProcessScanner.GetRunningPortalMajorVersions().OrderBy(m => m).ToList(),
                Whitelist = new List<WhitelistStatus>()
            };

            if (string.IsNullOrEmpty(result.ExecutablePath))
            {
                Assembly entry = Assembly.GetEntryAssembly();
                result.ExecutablePath = entry == null ? null : entry.Location;
            }

            result.AutoStartEnabled = StartupRegistration.IsEnabled();

            bool groupExists;
            SecurityIdentifier groupSid = TryTranslateGroup(out groupExists);
            result.GroupExists = groupExists;
            if (groupSid != null)
            {
                try
                {
                    using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                    {
                        result.GroupInCurrentToken = identity.Groups != null && identity.Groups.Contains(groupSid);
                    }
                }
                catch
                {
                    result.GroupInCurrentToken = false;
                }
            }

            if (!string.IsNullOrEmpty(result.ExecutablePath))
            {
                foreach (OpennessVersion version in result.InstalledVersions)
                {
                    var status = new WhitelistStatus { Major = version.Major };
                    try
                    {
                        OpennessWhitelistRegistrar.WhitelistEntry entry =
                            OpennessWhitelistRegistrar.BuildEntry(result.ExecutablePath, version.Major);

                        string message;
                        status.Registered = OpennessWhitelistRegistrar.Verify(entry, out message);
                        status.Detail = message;
                    }
                    catch (Exception ex)
                    {
                        status.Detail = "检查失败：" + ex.Message;
                    }

                    result.Whitelist.Add(status);
                }
            }

            return result;
        }

        public string SummaryLine()
        {
            string versions = InstalledVersions.Count == 0
                ? "无"
                : string.Join("/", InstalledVersions.Select(v => "V" + v.Major));

            return string.Format("Openness 版本 {0}；安全组生效={1}；运行中的 TIA {2}",
                versions,
                GroupInCurrentToken ? "是" : "否",
                RunningMajors.Count == 0 ? "无" : string.Join("/", RunningMajors.Select(m => "V" + m)));
        }

        public string BuildReport()
        {
            var sb = new StringBuilder();
            sb.AppendLine("TIA Openness 环境自检");
            sb.AppendLine("检查时间：" + CheckedAt.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("运行账户：" + UserName + (IsElevated ? "（管理员）" : "（非管理员）"));
            sb.AppendLine("程序路径：" + (ExecutablePath ?? "未知"));
            sb.AppendLine("开机自启动：" + (AutoStartEnabled ? "已启用" : "未启用"));
            sb.AppendLine();

            sb.AppendLine("[1] Openness 组件");
            if (InstalledVersions.Count == 0)
            {
                sb.AppendLine("  未发现 Siemens.Engineering.dll —— Openness 未安装，或安装在非标准目录。");
            }
            else
            {
                foreach (OpennessVersion version in InstalledVersions)
                {
                    sb.AppendLine("  V" + version.Major + "  " + version.AssemblyVersion);
                    sb.AppendLine("      " + version.EngineeringDllPath);
                }
            }
            sb.AppendLine();

            sb.AppendLine("[2] Windows 安全组 " + OpennessGroupName);
            sb.AppendLine("  组是否存在：" + (GroupExists ? "是" : "否"));
            sb.AppendLine("  当前登录令牌是否包含该组：" + (GroupInCurrentToken ? "是" : "否"));
            if (!GroupExists)
            {
                sb.AppendLine("  → 组不存在：TIA Portal 的 Openness 组件可能未正确安装，请修复安装。");
            }
            else if (!GroupInCurrentToken)
            {
                sb.AppendLine("  → Attach 会被 DENIED：账户不在该组，或加入后尚未重新登录。");
                sb.AppendLine("     处理：把账户加入该组 → 注销并重新登录（或重新生成登录会话）→ 重启 TIA 与托盘程序。");
            }
            else
            {
                sb.AppendLine("  → 组已生效。TIA 进程也必须由同一账户启动。");
            }
            sb.AppendLine();

            sb.AppendLine("[3] Openness 白名单（只影响是否弹授权窗）");
            if (Whitelist.Count == 0)
            {
                sb.AppendLine("  未检查（没有可用的 Openness 版本或程序路径）。");
            }
            else
            {
                foreach (WhitelistStatus status in Whitelist)
                {
                    sb.AppendLine(string.Format("  V{0}：{1}（{2}）",
                        status.Major, status.Registered ? "已登记" : "未登记", status.Detail));
                }

                if (Whitelist.Any(w => !w.Registered))
                {
                    sb.AppendLine("  处理（可选）：以管理员运行 TiaV17Archive.Console.exe --register-openness，输入 YES。");
                }
            }
            sb.AppendLine();

            sb.AppendLine("[4] 正在运行的 TIA Portal");
            sb.AppendLine(RunningMajors.Count == 0
                ? "  未发现运行中的 TIA Portal（Siemens.Automation.Portal 进程）。"
                : "  " + string.Join("、", RunningMajors.Select(m => "V" + m)));
            sb.AppendLine();

            List<string> problems = BuildProblems();
            sb.AppendLine("[结论]");
            if (problems.Count == 0)
            {
                sb.AppendLine("  环境就绪：Attach 所需条件均满足。");
            }
            else
            {
                foreach (string problem in problems)
                {
                    sb.AppendLine("  - " + problem);
                }
            }

            return sb.ToString();
        }

        private List<string> BuildProblems()
        {
            var problems = new List<string>();

            if (InstalledVersions.Count == 0)
            {
                problems.Add("未发现 Openness 组件，无法归档。");
            }

            if (!GroupExists)
            {
                problems.Add("本地组 " + OpennessGroupName + " 不存在（TIA Openness 组件安装不完整）。");
            }
            else if (!GroupInCurrentToken)
            {
                problems.Add("当前登录令牌不含 " + OpennessGroupName + " 组，Attach 会被 DENIED。");
            }

            List<int> notWhitelisted = Whitelist.Where(w => !w.Registered).Select(w => w.Major).ToList();
            if (notWhitelisted.Count > 0)
            {
                problems.Add("白名单未登记：" + string.Join("、", notWhitelisted.Select(m => "V" + m)) + "，首次 Attach 会弹授权窗。");
            }

            return problems;
        }

        private static SecurityIdentifier TryTranslateGroup(out bool groupExists)
        {
            groupExists = false;
            try
            {
                var sid = (SecurityIdentifier)new NTAccount(OpennessGroupName).Translate(typeof(SecurityIdentifier));
                groupExists = true;
                return sid;
            }
            catch
            {
                return null;
            }
        }
    }
}
