using System;
using System.IO;

namespace TiaV17Archive.Core
{
    public sealed class ArchiveProgressSnapshot
    {
        public double Percent { get; set; }
        public TimeSpan Elapsed { get; set; }
        public TimeSpan? Remaining { get; set; }
        public bool OverEstimate { get; set; }
        public long WrittenBytes { get; set; }
        public long ExpectedBytes { get; set; }
        public string Basis { get; set; }
    }

    /// <summary>
    /// 归档进度计算。Openness 不提供进度回调，因此用两种依据：
    /// 1) 产物文件已写入大小 / 历史产物大小（最接近真实进度）；
    /// 2) 已用时间 / 历史中位耗时（文件尚未可见时兜底）。
    /// 两种都把上限压在 99%，只有归档调用返回后才置 100%。
    /// </summary>
    public sealed class ArchiveProgressTracker
    {
        private const double MaxRunningPercent = 0.99;

        private readonly string _outputFilePath;
        private readonly DateTime _startedAt;
        private readonly double _estimateSeconds;
        private readonly long _expectedBytes;
        private string _lastBasis = "未采样";

        public ArchiveProgressTracker(string outputFilePath, DateTime startedAt, ArchiveStats stats)
        {
            _outputFilePath = outputFilePath;
            _startedAt = startedAt;
            _estimateSeconds = stats != null && stats.MedianSeconds > 0 ? stats.MedianSeconds : ArchiveStats.DefaultSeconds;
            _expectedBytes = stats != null ? stats.MedianBytes : 0;
        }

        /// <summary>归档期间最后一次使用的进度依据，供结束日志记录，便于现场确认哪种依据生效。</summary>
        public string LastBasis
        {
            get { return _lastBasis; }
        }

        public double EstimateSeconds
        {
            get { return _estimateSeconds; }
        }

        public ArchiveProgressSnapshot Snapshot()
        {
            TimeSpan elapsed = DateTime.Now - _startedAt;
            if (elapsed < TimeSpan.Zero)
            {
                elapsed = TimeSpan.Zero;
            }

            var snapshot = new ArchiveProgressSnapshot
            {
                Elapsed = elapsed,
                ExpectedBytes = _expectedBytes,
                WrittenBytes = 0
            };

            long written = TryGetLength(_outputFilePath);
            snapshot.WrittenBytes = written;

            if (written > 0 && _expectedBytes > 0)
            {
                double bySize = (double)written / _expectedBytes;
                snapshot.Basis = "按已写入大小";
                _lastBasis = snapshot.Basis;
                snapshot.Percent = Clamp(bySize);
                snapshot.Remaining = BySizeRemaining(elapsed, bySize);
                snapshot.OverEstimate = bySize >= 1.0;
                return snapshot;
            }

            double byTime = elapsed.TotalSeconds / _estimateSeconds;
            snapshot.Basis = "按历史耗时";
            _lastBasis = snapshot.Basis;
            snapshot.Percent = Clamp(byTime);
            snapshot.OverEstimate = byTime >= 1.0;
            snapshot.Remaining = byTime >= 1.0
                ? (TimeSpan?)null
                : TimeSpan.FromSeconds(Math.Max(0, _estimateSeconds - elapsed.TotalSeconds));
            return snapshot;
        }

        public ArchiveProgressSnapshot Completed()
        {
            return new ArchiveProgressSnapshot
            {
                Percent = 1.0,
                Elapsed = DateTime.Now - _startedAt,
                Remaining = TimeSpan.Zero,
                WrittenBytes = TryGetLength(_outputFilePath),
                ExpectedBytes = _expectedBytes,
                Basis = "已完成"
            };
        }

        /// <summary>按已写入比例倒推剩余时间；比例过小时不做线性外推，避免离谱数字。</summary>
        private TimeSpan? BySizeRemaining(TimeSpan elapsed, double ratio)
        {
            if (ratio <= 0.001 || ratio >= 1.0)
            {
                return null;
            }

            double totalSeconds = elapsed.TotalSeconds / ratio;
            double remainingSeconds = totalSeconds - elapsed.TotalSeconds;
            if (remainingSeconds < 0 || remainingSeconds > 36000)
            {
                return null;
            }

            return TimeSpan.FromSeconds(remainingSeconds);
        }

        private static double Clamp(double value)
        {
            if (value < 0)
            {
                return 0;
            }

            return value > MaxRunningPercent ? MaxRunningPercent : value;
        }

        private static long TryGetLength(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return 0;
            }

            try
            {
                var file = new FileInfo(path);
                return file.Exists ? file.Length : 0;
            }
            catch
            {
                return 0;
            }
        }
    }
}
