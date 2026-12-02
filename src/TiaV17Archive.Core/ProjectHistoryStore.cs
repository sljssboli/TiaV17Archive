using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace TiaV17Archive.Core
{
    /// <summary>
    /// 工程修改记录（追加需求第 5 条）：每次归档/检查时把工程的 LastModified、
    /// LastModifiedBy 追加到 per-project CSV，供工程师回溯修改时间点。
    /// </summary>
    public sealed class ProjectHistoryStore
    {
        private const string Header = "记录时间,事件,工程最后修改时间,修改者,归档文件,工程路径";

        private readonly string _directory;
        private readonly Logger _log;

        public ProjectHistoryStore(string logDirectory, Logger log)
        {
            _directory = Path.Combine(logDirectory, "ProjectHistory");
            _log = log;

            try
            {
                Directory.CreateDirectory(_directory);
            }
            catch
            {
            }
        }

        public string GetHistoryFilePath(string projectName)
        {
            string safe = ArchiveTargetResolver.SafeFolderName(projectName);
            return Path.Combine(_directory, safe + ".csv");
        }

        public void Append(string projectName, string projectPath, string eventName,
            DateTime? lastModifiedUtc, string lastModifiedBy, string archiveFile, DateTime nowLocal)
        {
            try
            {
                string filePath = GetHistoryFilePath(projectName);
                bool needHeader = !File.Exists(filePath);

                var builder = new StringBuilder();
                if (needHeader)
                {
                    builder.AppendLine(Header);
                }

                builder.Append(Csv(nowLocal.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
                builder.Append(',');
                builder.Append(Csv(eventName));
                builder.Append(',');
                builder.Append(Csv(lastModifiedUtc.HasValue
                    ? lastModifiedUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                    : "未知"));
                builder.Append(',');
                builder.Append(Csv(lastModifiedBy ?? "未知"));
                builder.Append(',');
                builder.Append(Csv(archiveFile ?? string.Empty));
                builder.Append(',');
                builder.Append(Csv(projectPath ?? string.Empty));
                builder.AppendLine();

                File.AppendAllText(filePath, builder.ToString(), new UTF8Encoding(true));
            }
            catch (Exception ex)
            {
                if (_log != null)
                {
                    _log.Warn("写入工程修改记录失败：" + ex.Message);
                }
            }
        }

        private static string Csv(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            bool needQuote = value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0;
            string escaped = value.Replace("\"", "\"\"");
            return needQuote ? "\"" + escaped + "\"" : escaped;
        }
    }
}
