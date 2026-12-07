using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;

namespace TiaV17Archive.Core
{
    /// <summary>
    /// 免注销刷新登录令牌：用 runas 以同一账户新建登录会话，再由该会话启动 TIA 与托盘。
    /// Windows 组成员只在登录时写入令牌；重启 TIA/托盘不会刷新，只有新登录会话才会带上后加入的组。
    /// </summary>
    public static class FreshSessionLauncher
    {
        public sealed class PortalInstall
        {
            public int Major { get; set; }
            public string ExecutablePath { get; set; }

            public override string ToString()
            {
                return "TIA Portal V" + Major;
            }
        }

        /// <summary>扫描默认安装目录下的 Portal V*\Bin\Siemens.Automation.Portal.exe。</summary>
        public static List<PortalInstall> FindPortalExecutables()
        {
            string[] roots =
            {
                @"C:\Program Files\Siemens\Automation",
                @"C:\Program Files (x86)\Siemens\Automation"
            };

            var result = new List<PortalInstall>();

            foreach (string root in roots)
            {
                if (!Directory.Exists(root))
                {
                    continue;
                }

                foreach (string directory in Directory.GetDirectories(root, "Portal V*"))
                {
                    string name = Path.GetFileName(directory);
                    int major;
                    if (!int.TryParse(name.Substring("Portal V".Length), out major))
                    {
                        continue;
                    }

                    string exe = Path.Combine(directory, "Bin", "Siemens.Automation.Portal.exe");
                    if (!File.Exists(exe))
                    {
                        exe = Path.Combine(directory, "bin", "Siemens.Automation.Portal.exe");
                    }

                    if (File.Exists(exe))
                    {
                        result.Add(new PortalInstall { Major = major, ExecutablePath = exe });
                    }
                }
            }

            return result
                .GroupBy(p => p.Major)
                .Select(g => g.First())
                .OrderBy(p => p.Major)
                .ToList();
        }

        public static string BuildScript(string portalExecutablePath, string trayExecutablePath)
        {
            string trayDirectory = Path.GetDirectoryName(trayExecutablePath) ?? ".";
            string trayFileName = Path.GetFileName(trayExecutablePath);

            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("rem Started by runas in a new logon session: child processes inherit refreshed group token.");
            sb.AppendLine("start \"\" \"" + portalExecutablePath + "\"");
            sb.AppendLine("set /a n=0");
            sb.AppendLine(":wait_tray");
            sb.AppendLine("tasklist /fi \"imagename eq " + trayFileName + "\" 2>nul | find /i \"" + trayFileName + "\" >nul");
            sb.AppendLine("if errorlevel 1 goto start_tray");
            sb.AppendLine("set /a n+=1");
            sb.AppendLine("if %n% GEQ 20 goto start_tray");
            sb.AppendLine("timeout /t 1 /nobreak >nul");
            sb.AppendLine("goto wait_tray");
            sb.AppendLine(":start_tray");
            sb.AppendLine("cd /d \"" + trayDirectory + "\"");
            sb.AppendLine("start \"\" \"" + trayFileName + "\"");
            sb.AppendLine("exit");
            return sb.ToString();
        }

        /// <summary>
        /// 打开一个 cmd 窗口执行 runas，由用户在该窗口输入 Windows 密码（本程序不接触密码）。
        /// 返回 runas 窗口的进程；失败时返回 null 并给出 error。
        /// </summary>
        public static Process Launch(string portalExecutablePath, string trayExecutablePath, out string error)
        {
            error = null;
            try
            {
                string user = WindowsIdentity.GetCurrent().Name;
                string scriptPath = Path.Combine(Path.GetTempPath(), "tia-fresh-session.cmd");
                File.WriteAllText(scriptPath, BuildScript(portalExecutablePath, trayExecutablePath), Encoding.Default);

                var startInfo = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    // /k 让窗口在密码错误等情况下保留，便于重试。
                    Arguments = "/k runas /user:\"" + user + "\" \"" + scriptPath + "\"",
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(trayExecutablePath) ?? Path.GetTempPath(),
                    WindowStyle = ProcessWindowStyle.Normal
                };

                return Process.Start(startInfo);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }
    }
}
