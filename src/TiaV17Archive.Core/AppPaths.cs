using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace TiaV17Archive.Core
{
    /// <summary>
    /// 运行期数据目录：优先 %ProgramData%\TiaV17Archive，失败时回退到程序目录。
    /// 现场多用户/多班次共用一台线边机时，ProgramData 才能让所有账户看到同一份状态。
    /// </summary>
    public static class AppPaths
    {
        private static readonly object Gate = new object();
        private static string _dataDirectory;

        public static string DataDirectory
        {
            get
            {
                lock (Gate)
                {
                    if (_dataDirectory != null)
                    {
                        return _dataDirectory;
                    }

                    _dataDirectory = ResolveDataDirectory();
                    return _dataDirectory;
                }
            }
        }

        public static string PendingFilePath
        {
            get { return Path.Combine(DataDirectory, "pending-backups.json"); }
        }

        public static string InterruptionFilePath
        {
            get { return Path.Combine(DataDirectory, "archive-inprogress.json"); }
        }

        private static string ResolveDataDirectory()
        {
            string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (!string.IsNullOrWhiteSpace(programData))
            {
                string candidate = Path.Combine(programData, "TiaV17Archive");
                if (IsWritableDirectory(candidate))
                {
                    return candidate;
                }
            }

            return AppDomain.CurrentDomain.BaseDirectory;
        }

        private static bool IsWritableDirectory(string directory)
        {
            try
            {
                Directory.CreateDirectory(directory);
                TryGrantUsersModify(directory);

                string probe = Path.Combine(directory, ".write_probe_" + Guid.NewGuid().ToString("N"));
                using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write))
                {
                    stream.WriteByte(0);
                }
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 线边机多班次共用账户时，ProgramData 下的队列要让所有本地用户都能读写；
        /// 设置 ACL 失败不阻断，后面还有写探针和程序目录回退。
        /// </summary>
        private static void TryGrantUsersModify(string directory)
        {
            try
            {
                var info = new DirectoryInfo(directory);
                DirectorySecurity security = info.GetAccessControl();
                var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

                foreach (AuthorizationRule current in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                {
                    var fileRule = current as FileSystemAccessRule;
                    if (fileRule != null
                        && fileRule.AccessControlType == AccessControlType.Allow
                        && fileRule.IdentityReference.Equals(users)
                        && (fileRule.FileSystemRights & FileSystemRights.Modify) == FileSystemRights.Modify
                        && (fileRule.InheritanceFlags & (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit))
                           == (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit))
                    {
                        return;
                    }
                }

                security.AddAccessRule(new FileSystemAccessRule(
                    users,
                    FileSystemRights.Modify | FileSystemRights.Synchronize,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow));
                info.SetAccessControl(security);
            }
            catch
            {
            }
        }
    }
}
