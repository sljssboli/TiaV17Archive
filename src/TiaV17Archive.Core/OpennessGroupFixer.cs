using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;

namespace TiaV17Archive.Core
{
    /// <summary>
    /// 一键修复 Openness 安全组：通过 UAC 提权运行临时脚本，把当前账户加入
    /// 本地组 "Siemens TIA Openness"（组不存在时先创建）。
    /// 只在需要时提权一次，托盘主程序本身保持普通权限运行。
    /// </summary>
    public static class OpennessGroupFixer
    {
        private const int ErrorCancelled = 1223;

        public static string BuildScript(string userName)
        {
            string group = OpennessSelfCheck.OpennessGroupName;

            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("net localgroup \"" + group + "\" >nul 2>&1");
            sb.AppendLine("if errorlevel 1 (");
            sb.AppendLine("  echo Local group does not exist, creating...");
            sb.AppendLine("  net localgroup \"" + group + "\" /add");
            sb.AppendLine("  if errorlevel 1 exit /b 2");
            sb.AppendLine(")");
            sb.AppendLine("net localgroup \"" + group + "\" \"" + userName + "\" /add");
            sb.AppendLine("exit /b %errorlevel%");
            return sb.ToString();
        }

        /// <summary>
        /// 请求管理员权限执行加组脚本。返回进程退出码（-1 表示未执行/取消），output 为脚本输出。
        /// </summary>
        public static int RunElevatedFix(out string output, out bool cancelled)
        {
            output = null;
            cancelled = false;

            string userName = WindowsIdentity.GetCurrent().Name;
            string scriptPath = Path.Combine(Path.GetTempPath(), "tia-openness-group-fix.cmd");
            string logPath = Path.Combine(Path.GetTempPath(), "tia-openness-group-fix.log");

            try
            {
                File.WriteAllText(scriptPath, BuildScript(userName), Encoding.Default);
                if (File.Exists(logPath))
                {
                    File.Delete(logPath);
                }

                var startInfo = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c \"\"" + scriptPath + "\" > \"" + logPath + "\" 2>&1\"",
                    Verb = "runas",
                    UseShellExecute = true,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                int exitCode;
                using (Process process = Process.Start(startInfo))
                {
                    if (process == null)
                    {
                        output = "无法启动提权进程。";
                        return -1;
                    }

                    if (!process.WaitForExit(120000))
                    {
                        output = "等待提权操作超时（120 秒）。";
                        return -1;
                    }

                    exitCode = process.ExitCode;
                }

                output = File.Exists(logPath) ? File.ReadAllText(logPath, Encoding.Default) : string.Empty;
                return exitCode;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
            {
                cancelled = true;
                output = "已取消管理员授权。";
                return -1;
            }
            catch (Exception ex)
            {
                output = ex.Message;
                return -1;
            }
            finally
            {
                try { File.Delete(scriptPath); } catch { }
                try { File.Delete(logPath); } catch { }
            }
        }
    }
}
