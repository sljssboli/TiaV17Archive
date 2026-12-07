using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace TiaV17Archive.Core
{
    public sealed class TargetResolution
    {
        public string Target { get; set; }
        public string RuleName { get; set; }
        public bool Matched { get; set; }
    }

    /// <summary>
    /// 按工程完整路径解析归档目录（需求文档 §9 扩展）。
    /// 顺序：匹配规则 → 按工程名自动建子目录（可关闭）→ 默认目录。
    /// 配置可热重载。
    /// </summary>
    public sealed class ArchiveTargetResolver
    {
        private readonly string _filePath;
        private readonly string _fallbackDefault;
        private readonly Logger _log;
        private volatile ArchiveTargetsConfig _config;

        public ArchiveTargetResolver(string filePath, string fallbackDefault, Logger log)
        {
            _filePath = filePath;
            _fallbackDefault = fallbackDefault;
            _log = log;
            string error;
            Reload(out error);
        }

        public string FilePath
        {
            get { return _filePath; }
        }

        public ArchiveTargetsConfig Config
        {
            get { return _config; }
        }

        public void Reload()
        {
            string error;
            Reload(out error);
        }

        private void Reload(out string error)
        {
            ArchiveTargetsConfig loaded = ArchiveTargetsConfig.LoadOrCreate(_filePath, _fallbackDefault, out error);
            _config = loaded;

            if (!string.IsNullOrEmpty(error))
            {
                _log.Error(error);
            }
        }

        /// <summary>用指定配置替换当前配置并保存（界面保存后调用）。</summary>
        public void Replace(ArchiveTargetsConfig config)
        {
            config.Save(_filePath);
            _config = config;
        }

        public TargetResolution Resolve(string projectPath, string projectName)
        {
            return Resolve(_config, projectPath, projectName, _fallbackDefault, _log);
        }

        /// <summary>用指定配置解析（界面"测试匹配"可用未保存的草稿配置）。</summary>
        public static TargetResolution Resolve(ArchiveTargetsConfig config, string projectPath, string projectName,
            string fallbackDefault, Logger log)
        {
            if (config == null)
            {
                return new TargetResolution { Target = fallbackDefault, Matched = false };
            }

            if (config.Rules != null && !string.IsNullOrEmpty(projectPath))
            {
                foreach (ArchiveTargetRule rule in config.Rules)
                {
                    if (rule == null || !rule.Enabled)
                    {
                        continue;
                    }

                    bool isAlways = string.Equals(rule.MatchType, ArchiveTargetsConfig.MatchTypeAlways, StringComparison.OrdinalIgnoreCase);

                    if (!isAlways && string.IsNullOrWhiteSpace(rule.MatchValue))
                    {
                        continue;
                    }

                    bool matched;
                    if (isAlways)
                    {
                        matched = true;
                    }
                    else if (string.Equals(rule.MatchType, ArchiveTargetsConfig.MatchTypeNameStartsWith, StringComparison.OrdinalIgnoreCase))
                    {
                        matched = !string.IsNullOrEmpty(projectName)
                                  && projectName.StartsWith(rule.MatchValue, StringComparison.OrdinalIgnoreCase);
                    }
                    else if (string.Equals(rule.MatchType, ArchiveTargetsConfig.MatchTypeRegex, StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            matched = Regex.IsMatch(projectPath, rule.MatchValue, RegexOptions.IgnoreCase);
                        }
                        catch (Exception ex)
                        {
                            if (log != null)
                            {
                                log.Warn("规则「" + rule.Name + "」正则无效，已跳过：" + ex.Message);
                            }
                            continue;
                        }
                    }
                    else
                    {
                        matched = projectPath.IndexOf(rule.MatchValue, StringComparison.OrdinalIgnoreCase) >= 0;
                    }

                    if (matched)
                    {
                        string rawTarget = string.IsNullOrWhiteSpace(rule.Target) ? config.Default : rule.Target;
                        return new TargetResolution
                        {
                            Target = ExpandPlaceholders(rawTarget, projectName),
                            RuleName = rule.Name,
                            Matched = true
                        };
                    }
                }
            }

            // 未命中规则：按工程名在默认目录下自动建子目录（追加需求）。
            if (config.IsAutoFolderEnabled && !string.IsNullOrWhiteSpace(projectName))
            {
                return new TargetResolution
                {
                    Target = Path.Combine(config.Default, SafeFolderName(projectName)),
                    RuleName = "按工程名自动分目录",
                    Matched = true
                };
            }

            return new TargetResolution { Target = config.Default, Matched = false };
        }

        public static string SafeFolderName(string projectName)
        {
            if (string.IsNullOrWhiteSpace(projectName))
            {
                return "未命名工程";
            }

            string safe = string.Join("_", projectName.Split(Path.GetInvalidFileNameChars()));
            return safe.Trim().TrimEnd('.');
        }

        /// <summary>展开目标目录里的占位符：{ProjectName} → 安全化的工程名。</summary>
        public static string ExpandPlaceholders(string target, string projectName)
        {
            if (string.IsNullOrEmpty(target))
            {
                return target;
            }

            string placeholder = "{ProjectName}";
            if (target.IndexOf(placeholder, StringComparison.OrdinalIgnoreCase) < 0)
            {
                return target;
            }

            string safe = SafeFolderName(projectName);

            // 忽略大小写替换 {ProjectName}
            int index = target.IndexOf(placeholder, StringComparison.OrdinalIgnoreCase);
            while (index >= 0)
            {
                target = target.Substring(0, index) + safe + target.Substring(index + placeholder.Length);
                index = target.IndexOf(placeholder, StringComparison.OrdinalIgnoreCase);
            }

            return target;
        }

        /// <summary>
        /// 配置涉及的归档目录：默认目录、规则目录，以及规则里 {ProjectName}
        /// 实际展开后产生的子目录。清理必须拿到真实目录，不能把字面量
        /// “{ProjectName}”直接交给 Directory.Exists。
        /// </summary>
        public List<string> AllTargetDirectories()
        {
            var result = new List<string>();
            ArchiveTargetsConfig config = _config;

            if (config == null)
            {
                return result;
            }

            AddDirectoryTree(result, config.Default, 2);

            if (config.Rules != null)
            {
                foreach (ArchiveTargetRule rule in config.Rules)
                {
                    if (rule == null || !rule.Enabled || string.IsNullOrWhiteSpace(rule.Target))
                    {
                        continue;
                    }

                    int placeholderIndex = rule.Target.IndexOf("{ProjectName}", StringComparison.OrdinalIgnoreCase);
                    if (placeholderIndex >= 0)
                    {
                        // 只递归占位符之前的根目录，避免把整个盘符或无关目录扫一遍。
                        string root = rule.Target.Substring(0, placeholderIndex)
                            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                        AddDirectoryTree(result, root, 4);
                    }
                    else
                    {
                        AddDirectoryTree(result, rule.Target, 1);
                    }
                }
            }

            return result;
        }

        private static void AddDirectoryTree(List<string> list, string directory, int remainingDepth)
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                return;
            }

            AddDistinct(list, directory);

            if (remainingDepth <= 0 || IsDriveRoot(directory) || !Directory.Exists(directory))
            {
                return;
            }

            try
            {
                foreach (string subDirectory in Directory.GetDirectories(directory))
                {
                    AddDirectoryTree(list, subDirectory, remainingDepth - 1);
                }
            }
            catch
            {
            }
        }

        private static bool IsDriveRoot(string directory)
        {
            try
            {
                string root = Path.GetPathRoot(directory);
                return !string.IsNullOrEmpty(root)
                       && string.Equals(
                           root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                           directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                           StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static void AddDistinct(List<string> list, string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            foreach (string existing in list)
            {
                if (string.Equals(existing, path, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            list.Add(path);
        }
    }
}
