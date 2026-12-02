using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32;

namespace TiaV17Archive.Core
{
    /// <summary>
    /// Openness 白名单登记（需求文档 §13 的"受控归档环境"手段）。
    /// TIA 按 exe 的路径 + 最后写入时间(UTC) + SHA256 校验授权，重新编译后必然失效。
    /// 每个 TIA 主版本有独立的白名单键，需要对已安装的每个版本各写一份。
    /// </summary>
    public sealed class OpennessWhitelistRegistrar
    {
        private const string WhitelistRoot = @"SOFTWARE\Siemens\Automation\Openness";
        private const string EntryKeyName = "Entry";

        public sealed class WhitelistEntry
        {
            public string ExecutablePath { get; set; }
            public string DateModifiedUtc { get; set; }
            public string FileHash { get; set; }
            public int PortalMajorVersion { get; set; }
            public string RegistryKeyPath { get; set; }

            public override string ToString()
            {
                return "TIA V" + PortalMajorVersion + " → HKLM\\" + RegistryKeyPath + Environment.NewLine
                       + "  Path     : " + ExecutablePath + Environment.NewLine
                       + "  DateMod  : " + DateModifiedUtc + " (UTC)" + Environment.NewLine
                       + "  FileHash : " + FileHash;
            }
        }

        public static bool IsAdministrator()
        {
            using (var identity = WindowsIdentity.GetCurrent())
            {
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        public static WhitelistEntry BuildEntry(string executablePath, int portalMajorVersion)
        {
            var file = new FileInfo(executablePath);
            if (!file.Exists)
            {
                throw new FileNotFoundException("找不到要登记的可执行文件", executablePath);
            }

            string hash;
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(file.FullName))
            {
                hash = Convert.ToBase64String(sha.ComputeHash(stream));
            }

            return new WhitelistEntry
            {
                ExecutablePath = file.FullName,
                DateModifiedUtc = file.LastWriteTimeUtc.ToString("yyyy/MM/dd HH:mm:ss.fff"),
                FileHash = hash,
                PortalMajorVersion = portalMajorVersion,
                RegistryKeyPath = WhitelistRoot + "\\" + portalMajorVersion + ".0\\Whitelist\\" + file.Name
            };
        }

        /// <summary>写入白名单并清理同一 exe 的过期条目。返回被删除的过期条目数。</summary>
        public static int Register(WhitelistEntry entry)
        {
            using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (RegistryKey exeKey = baseKey.CreateSubKey(entry.RegistryKeyPath, RegistryKeyPermissionCheck.ReadWriteSubTree))
            {
                if (exeKey == null)
                {
                    throw new InvalidOperationException("无法创建注册表键：HKLM\\" + entry.RegistryKeyPath);
                }

                int removed = 0;
                var staleNames = new List<string>();

                foreach (string subName in exeKey.GetSubKeyNames())
                {
                    using (RegistryKey sub = exeKey.OpenSubKey(subName))
                    {
                        string existingPath = sub == null ? null : sub.GetValue("Path") as string;
                        string existingHash = sub == null ? null : sub.GetValue("FileHash") as string;

                        if (string.Equals(existingPath, entry.ExecutablePath, StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(existingHash, entry.FileHash, StringComparison.Ordinal))
                        {
                            staleNames.Add(subName);
                        }
                    }
                }

                foreach (string subName in staleNames)
                {
                    exeKey.DeleteSubKeyTree(subName, false);
                    removed++;
                }

                using (RegistryKey entryKey = exeKey.CreateSubKey(EntryKeyName, RegistryKeyPermissionCheck.ReadWriteSubTree))
                {
                    if (entryKey == null)
                    {
                        throw new InvalidOperationException("无法创建注册表子键：" + EntryKeyName);
                    }

                    entryKey.SetValue("Path", entry.ExecutablePath, RegistryValueKind.String);
                    entryKey.SetValue("DateModified", entry.DateModifiedUtc, RegistryValueKind.String);
                    entryKey.SetValue("FileHash", entry.FileHash, RegistryValueKind.String);
                }

                return removed;
            }
        }

        public static bool Verify(WhitelistEntry entry, out string message)
        {
            using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (RegistryKey entryKey = baseKey.OpenSubKey(entry.RegistryKeyPath + "\\" + EntryKeyName))
            {
                if (entryKey == null)
                {
                    message = "TIA V" + entry.PortalMajorVersion + "：回读失败，注册表键不存在。";
                    return false;
                }

                string path = entryKey.GetValue("Path") as string;
                string dateModified = entryKey.GetValue("DateModified") as string;
                string hash = entryKey.GetValue("FileHash") as string;

                if (!string.Equals(path, entry.ExecutablePath, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(dateModified, entry.DateModifiedUtc, StringComparison.Ordinal)
                    || !string.Equals(hash, entry.FileHash, StringComparison.Ordinal))
                {
                    message = "TIA V" + entry.PortalMajorVersion + "：回读不一致。";
                    return false;
                }

                message = "TIA V" + entry.PortalMajorVersion + "：回读一致。";
                return true;
            }
        }
    }
}
