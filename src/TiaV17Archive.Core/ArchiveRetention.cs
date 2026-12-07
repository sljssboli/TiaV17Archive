using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaV17Archive.Core
{
    /// <summary>
    /// 归档保留策略：按工程分组，每个工程至少保留最近一次成功归档；
    /// 其余文件超过保留天数才删除。避免“一条线体共用一个目录”时
    /// 把其他工位唯一可用的归档包删掉。
    /// </summary>
    public static class ArchiveRetention
    {
        // 归档名：<工程名>_yyyyMMdd_HHmmss_fff_<pid>[_冲突序号].zap<版本>
        private static readonly Regex ArchiveNamePattern = new Regex(
            @"^(?<project>.+)_(?<stamp>\d{8}_\d{6}_\d{3})_(?<pid>\d+)(?:_(?<suffix>\d+))?$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>返回超过保留期、且不是该工程最新包的过期文件。</summary>
        public static List<FileInfo> SelectExpired(
            IEnumerable<FileInfo> files,
            int retentionDays,
            ISet<string> protectedPaths,
            DateTime now)
        {
            var expired = new List<FileInfo>();
            if (files == null || retentionDays <= 0)
            {
                return expired;
            }

            DateTime cutoff = now.AddDays(-retentionDays);

            foreach (IGrouping<string, FileInfo> group in files
                .Where(file => file != null)
                .GroupBy(file => GetProjectKey(Path.GetFileNameWithoutExtension(file.Name))
                                 + "|" + file.Extension.ToLowerInvariant(),
                    StringComparer.OrdinalIgnoreCase))
            {
                List<FileInfo> ordered = group
                    .OrderByDescending(file => file.LastWriteTimeUtc)
                    .ToList();

                // 每个工程至少保留最新一份，不管它有多旧。
                for (int i = 1; i < ordered.Count; i++)
                {
                    FileInfo file = ordered[i];
                    if (file.LastWriteTime >= cutoff
                        || IsProtected(file, protectedPaths))
                    {
                        continue;
                    }

                    expired.Add(file);
                }
            }

            return expired;
        }

        public static string GetProjectKey(string archiveBaseName)
        {
            if (string.IsNullOrEmpty(archiveBaseName))
            {
                return string.Empty;
            }

            Match match = ArchiveNamePattern.Match(archiveBaseName);
            if (match.Success)
            {
                return match.Groups["project"].Value;
            }

            // 不符合命名规则的文件各自成组，只保留最新一份，避免误删无关文件。
            return archiveBaseName;
        }

        private static bool IsProtected(FileInfo file, ISet<string> protectedPaths)
        {
            if (protectedPaths == null || protectedPaths.Count == 0)
            {
                return false;
            }

            return protectedPaths.Contains(file.FullName);
        }
    }
}
