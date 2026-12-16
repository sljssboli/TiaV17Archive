using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace TiaV17Archive.Core
{
    [DataContract]
    public sealed class ArchiveTargetRule
    {
        [DataMember(Name = "name", Order = 1)]
        public string Name { get; set; }

        [DataMember(Name = "matchType", Order = 2)]
        public string MatchType { get; set; }

        [DataMember(Name = "matchValue", Order = 3)]
        public string MatchValue { get; set; }

        [DataMember(Name = "target", Order = 4)]
        public string Target { get; set; }

        [DataMember(Name = "enabled", Order = 5)]
        public bool Enabled { get; set; }

        public ArchiveTargetRule()
        {
            MatchType = ArchiveTargetsConfig.MatchTypePathContains;
            Enabled = true;
        }

        public ArchiveTargetRule Clone()
        {
            return new ArchiveTargetRule
            {
                Name = Name,
                MatchType = MatchType,
                MatchValue = MatchValue,
                Target = Target,
                Enabled = Enabled
            };
        }
    }

    /// <summary>
    /// 归档目录规则表（需求文档 §9 的扩展：支持按线体区分目录）。
    /// 匹配对象是工程完整路径，按数组顺序首个命中生效，未命中用 default。
    /// </summary>
    [DataContract]
    public sealed class ArchiveTargetsConfig
    {
        public const string MatchTypePathContains = "pathContains";
        public const string MatchTypeRegex = "regex";

        /// <summary>匹配全部工程（常配合 target 里的 {ProjectName} 占位符使用）。</summary>
        public const string MatchTypeAlways = "always";

        /// <summary>按工程名前缀匹配（例如 RF* → 后地板）。</summary>
        public const string MatchTypeNameStartsWith = "nameStartsWith";

        [DataMember(Name = "version", Order = 1)]
        public int Version { get; set; }

        [DataMember(Name = "default", Order = 2)]
        public string Default { get; set; }

        [DataMember(Name = "rules", Order = 3)]
        public List<ArchiveTargetRule> Rules { get; set; }

        /// <summary>
        /// 旧版开关：未命中规则时是否按工程名自动建子目录。
        /// 现已改为"全部匹配 + {ProjectName} 占位符"的规则形式，本字段仅用于兼容旧配置。
        /// </summary>
        [DataMember(Name = "autoFolderByProjectName", Order = 4, EmitDefaultValue = false)]
        public bool? AutoFolderByProjectName { get; set; }

        public bool IsAutoFolderEnabled
        {
            get { return !AutoFolderByProjectName.HasValue || AutoFolderByProjectName.Value; }
        }

        public ArchiveTargetsConfig()
        {
            Version = 1;
            Rules = new List<ArchiveTargetRule>();
        }

        public static string ResolveFilePath(string baseDirectory)
        {
            return Path.Combine(baseDirectory, "archive-targets.json");
        }

        /// <summary>读取配置；文件不存在则按 fallbackDefault 生成。读取失败时 error 非空且返回一份最小可用配置。</summary>
        public static ArchiveTargetsConfig LoadOrCreate(string filePath, string fallbackDefault, out string error)
        {
            error = null;

            try
            {
                if (!File.Exists(filePath))
                {
                    var created = new ArchiveTargetsConfig { Default = fallbackDefault };
                    created.Save(filePath);
                    return created;
                }

                bool migrated;
                ArchiveTargetsConfig config = LoadCore(filePath, fallbackDefault, out migrated, out error);
                if (config == null)
                {
                    return Fallback(fallbackDefault);
                }

                if (migrated)
                {
                    config.Save(filePath);
                }

                return config;
            }
            catch (Exception ex)
            {
                error = "读取归档目录配置失败：" + ex.Message;
                return Fallback(fallbackDefault);
            }
        }

        /// <summary>只读读取配置文件；不创建、不改写源文件。失败时返回 null 并设置 error。</summary>
        public static ArchiveTargetsConfig Load(string filePath, out string error)
        {
            if (!File.Exists(filePath))
            {
                error = "找不到配置文件：" + filePath;
                return null;
            }

            bool migrated;
            return LoadCore(filePath, null, out migrated, out error);
        }

        private static ArchiveTargetsConfig LoadCore(string filePath, string fallbackDefault, out bool migrated,
            out string error)
        {
            migrated = false;
            error = null;

            try
            {
                // 用文本方式读取，兼容记事本保存的 UTF-8 BOM，避免用户手改后配置被静默忽略。
                string json = File.ReadAllText(filePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    error = "配置文件内容为空：" + filePath;
                    return null;
                }

                byte[] bytes = new UTF8Encoding(false).GetBytes(json);
                ArchiveTargetsConfig config;
                using (var stream = new MemoryStream(bytes))
                {
                    var serializer = new DataContractJsonSerializer(typeof(ArchiveTargetsConfig));
                    config = serializer.ReadObject(stream) as ArchiveTargetsConfig;
                }

                if (config == null)
                {
                    error = "配置文件内容无法解析：" + filePath;
                    return null;
                }

                if (config.Rules == null)
                {
                    config.Rules = new List<ArchiveTargetRule>();
                }
                else
                {
                    config.Rules.RemoveAll(rule => rule == null);
                }

                if (string.IsNullOrWhiteSpace(config.Default) && fallbackDefault != null)
                {
                    config.Default = fallbackDefault;
                }

                // 允许手写 JSON 时省略 enabled 字段，缺省视为启用。
                foreach (var rule in config.Rules)
                {
                    if (string.IsNullOrWhiteSpace(rule.MatchType))
                    {
                        rule.MatchType = MatchTypePathContains;
                    }
                }

                migrated = MigrateAutoFolderToRule(config);
                return config;
            }
            catch (Exception ex)
            {
                error = "读取归档目录配置失败：" + ex.Message;
                return null;
            }
        }

        private static ArchiveTargetsConfig Fallback(string fallbackDefault)
        {
            return new ArchiveTargetsConfig { Default = fallbackDefault };
        }

        /// <summary>
        /// 旧配置只有 autoFolderByProjectName 开关时，转换成一条可在界面上编辑的规则：
        /// always + {默认目录}\{ProjectName}
        /// </summary>
        private static bool MigrateAutoFolderToRule(ArchiveTargetsConfig config)
        {
            if (!config.IsAutoFolderEnabled || string.IsNullOrWhiteSpace(config.Default))
            {
                return false;
            }

            foreach (ArchiveTargetRule rule in config.Rules)
            {
                if (rule != null && string.Equals(rule.MatchType, MatchTypeAlways, StringComparison.OrdinalIgnoreCase))
                {
                    config.AutoFolderByProjectName = false;
                    return false;
                }
            }

            config.Rules.Add(new ArchiveTargetRule
            {
                Name = "按工程名分目录",
                MatchType = MatchTypeAlways,
                MatchValue = string.Empty,
                Target = Path.Combine(config.Default, "{ProjectName}"),
                Enabled = true
            });

            config.AutoFolderByProjectName = false;
            return true;
        }

        /// <summary>原子写入：先写临时文件再替换，避免半写损坏。</summary>
        public void Save(string filePath)
        {
            string directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string tempPath = filePath + ".tmp";

            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var serializer = new DataContractJsonSerializer(typeof(ArchiveTargetsConfig));
                serializer.WriteObject(stream, this);
            }

            if (File.Exists(filePath))
            {
                try
                {
                    File.Replace(tempPath, filePath, null);
                }
                catch (Exception)
                {
                    File.Delete(filePath);
                    File.Move(tempPath, filePath);
                }
            }
            else
            {
                File.Move(tempPath, filePath);
            }
        }

        /// <summary>校验配置与目录可用性。返回空列表表示通过。</summary>
        public List<string> Validate()
        {
            return Validate(true);
        }

        /// <summary>只校验配置结构（不检查目录是否存在/可写），用于导入与导出预检。</summary>
        public List<string> ValidateSyntax()
        {
            return Validate(false);
        }

        private List<string> Validate(bool checkDirectories)
        {
            var errors = new List<string>();

            if (string.IsNullOrWhiteSpace(Default))
            {
                errors.Add("默认归档目录不能为空。");
            }
            else if (checkDirectories && !IsDirectoryUsable(Default, out string defaultError))
            {
                errors.Add("默认归档目录不可用：" + defaultError);
            }

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < Rules.Count; i++)
            {
                var rule = Rules[i];
                string label = "第 " + (i + 1) + " 条规则";

                if (string.IsNullOrWhiteSpace(rule.Name))
                {
                    errors.Add(label + "：名称不能为空。");
                }
                else if (!names.Add(rule.Name))
                {
                    errors.Add(label + "：名称重复（" + rule.Name + "）。");
                }
                else
                {
                    label = label + "（" + rule.Name + "）";
                }

                if (string.IsNullOrWhiteSpace(rule.MatchValue)
                    && !string.Equals(rule.MatchType, MatchTypeAlways, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(label + "：匹配关键字不能为空（匹配方式为「总是匹配 always」时可留空）。");
                }

                if (string.Equals(rule.MatchType, MatchTypeRegex, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        System.Text.RegularExpressions.Regex.IsMatch(string.Empty, rule.MatchValue ?? string.Empty);
                    }
                    catch (Exception ex)
                    {
                        errors.Add(label + "：正则表达式无效（" + ex.Message + "）。");
                    }
                }
                else if (!string.Equals(rule.MatchType, MatchTypePathContains, StringComparison.OrdinalIgnoreCase)
                         && !string.Equals(rule.MatchType, MatchTypeAlways, StringComparison.OrdinalIgnoreCase)
                         && !string.Equals(rule.MatchType, MatchTypeNameStartsWith, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(label + "：匹配方式无效，只能是 路径包含(pathContains) / 名称前缀(nameStartsWith) / 正则(regex) / 总是匹配(always)。");
                }

                if (string.IsNullOrWhiteSpace(rule.Target))
                {
                    errors.Add(label + "：归档目录不能为空。");
                }
                else if (checkDirectories && rule.Enabled && !IsDirectoryUsable(rule.Target, out string targetError))
                {
                    errors.Add(label + "：归档目录不可用：" + targetError);
                }
            }

            return errors;
        }

        private static bool IsDirectoryUsable(string path, out string error)
        {
            error = null;
            try
            {
                if (!Directory.Exists(path))
                {
                    Directory.CreateDirectory(path);
                }

                string probe = Path.Combine(path, ".write_probe_" + Guid.NewGuid().ToString("N"));
                using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write))
                {
                    stream.WriteByte(0);
                }
                File.Delete(probe);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }
}
