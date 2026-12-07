using System;
using Microsoft.Win32;

namespace TiaV17Archive.Core
{
    /// <summary>
    /// 开机自动启动：写 HKCU 的 Run 键，不需要管理员权限，也不影响其他用户。
    /// </summary>
    public static class StartupRegistration
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "TiaV17Archive.Tray";

        public static bool IsEnabled()
        {
            return !string.IsNullOrWhiteSpace(GetRegisteredCommand());
        }

        public static string GetRegisteredCommand()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath))
            {
                return key == null ? null : key.GetValue(ValueName) as string;
            }
        }

        /// <summary>设置开机自启。成功返回 null，失败返回错误描述。</summary>
        public static string SetEnabled(bool enabled, string executablePath)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath, RegistryKeyPermissionCheck.ReadWriteSubTree))
                {
                    if (key == null)
                    {
                        return "无法打开注册表键 HKCU\\" + RunKeyPath;
                    }

                    if (enabled)
                    {
                        if (string.IsNullOrWhiteSpace(executablePath))
                        {
                            return "无法确定程序路径";
                        }

                        key.SetValue(ValueName, "\"" + executablePath + "\"", RegistryValueKind.String);
                    }
                    else
                    {
                        key.DeleteValue(ValueName, false);
                    }

                    return null;
                }
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }
    }
}
