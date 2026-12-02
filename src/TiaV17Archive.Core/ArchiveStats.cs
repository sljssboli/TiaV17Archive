using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaV17Archive.Core
{
    /// <summary>从历史日志统计同一工程的归档耗时与产物大小，用于预估进度。</summary>
    public sealed class ArchiveStats
    {
        private static readonly Regex SuccessPattern = new Regex(
            @"归档成功：.*?（(?<bytes>[\d,]+) 字节.*?耗时 (?<seconds>[\d.]+) 秒",
            RegexOptions.Compiled);

        public const double DefaultSeconds = 240.0;
        public const int MaxSamples = 5;

        public int SampleCount { get; private set; }
        public double MedianSeconds { get; private set; }
        public long MedianBytes { get; private set; }

        public bool HasSamples
        {
            get { return SampleCount > 0; }
        }

        public static ArchiveStats Load(string logDirectory, string projectName)
        {
            var stats = new ArchiveStats
            {
                MedianSeconds = DefaultSeconds,
                MedianBytes = 0,
                SampleCount = 0
            };

            if (string.IsNullOrEmpty(logDirectory) || !Directory.Exists(logDirectory) || string.IsNullOrEmpty(projectName))
            {
                return stats;
            }

            string safeName = string.Join("_", projectName.Split(Path.GetInvalidFileNameChars()));
            var seconds = new List<double>();
            var bytes = new List<long>();

            try
            {
                foreach (string logPath in Directory.GetFiles(logDirectory, "ArchiverLog_*.log").OrderByDescending(File.GetLastWriteTime))
                {
                    foreach (string line in File.ReadLines(logPath, Encoding.UTF8))
                    {
                        if (line.IndexOf("归档成功：", StringComparison.Ordinal) < 0)
                        {
                            continue;
                        }

                        // 只统计本工程的归档（归档文件名以安全化工程名开头）。
                        if (line.IndexOf(safeName + "_", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            continue;
                        }

                        Match match = SuccessPattern.Match(line);
                        if (!match.Success)
                        {
                            continue;
                        }

                        double parsedSeconds;
                        if (!double.TryParse(match.Groups["seconds"].Value, out parsedSeconds))
                        {
                            continue;
                        }

                        long parsedBytes;
                        if (!long.TryParse(match.Groups["bytes"].Value.Replace(",", string.Empty), out parsedBytes))
                        {
                            parsedBytes = 0;
                        }

                        seconds.Add(parsedSeconds);
                        if (parsedBytes > 0)
                        {
                            bytes.Add(parsedBytes);
                        }

                        if (seconds.Count >= MaxSamples)
                        {
                            break;
                        }
                    }

                    if (seconds.Count >= MaxSamples)
                    {
                        break;
                    }
                }
            }
            catch
            {
                return stats;
            }

            if (seconds.Count == 0)
            {
                return stats;
            }

            seconds.Sort();
            stats.SampleCount = seconds.Count;
            stats.MedianSeconds = seconds[seconds.Count / 2];

            if (bytes.Count > 0)
            {
                bytes.Sort();
                stats.MedianBytes = bytes[bytes.Count / 2];
            }

            return stats;
        }
    }
}
