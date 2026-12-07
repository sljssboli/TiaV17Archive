using System;
using System.Collections.Generic;
using System.Configuration;
using System.Globalization;

namespace TiaV17Archive.Core
{
    /// <summary>app.config 集中配置（需求文档 §9）。</summary>
    public sealed class AppSettings
    {
        public string BackupRoot { get; private set; }
        public int ScanIntervalMinute { get; private set; }
        public int CountdownSeconds { get; private set; }

        /// <summary>手动（立即备份 / 未完成补备）轮次的倒计时秒数，默认 15。</summary>
        public int ManualCountdownSeconds { get; private set; }
        public int RetryCount { get; private set; }
        public int RetryDelayMs { get; private set; }
        public int DeduplicationMinute { get; private set; }
        public int RetentionDay { get; private set; }
        public bool AllowImmediateArchive { get; private set; }
        public int MinFreeDiskMegabytes { get; private set; }
        public string ArchiveMode { get; private set; }

        /// <summary>是否启用定时自动备份。</summary>
        public bool ScheduleEnabled { get; private set; }

        /// <summary>定时备份的每日触发时刻，格式 HH:mm。</summary>
        public string ScheduleTime { get; private set; }

        /// <summary>备份周期（小时）。24 = 每天一次。</summary>
        public int ScheduleCycleHours { get; private set; }

        /// <summary>未完成提醒中，检测到人为保存后再次执行备份的间隔（分钟）。</summary>
        public int PendingRetryMinutes { get; private set; }

        /// <summary>未完成提醒的轮询间隔（秒），用于实时检测工程是否已被保存。</summary>
        public int PendingPollSeconds { get; private set; }

        /// <summary>仅在工程自上次备份后被修改过才备份（默认关闭）。</summary>
        public bool OnlyBackupWhenModified { get; private set; }

        /// <summary>工程持续未保存超过阈值时气泡提醒（默认开启）。</summary>
        public bool UnsavedWarnEnabled { get; private set; }

        /// <summary>未保存提醒的超时阈值（分钟）。</summary>
        public int UnsavedWarnMinutes { get; private set; }

        /// <summary>无法读取磁盘剩余空间时是否继续归档（UNC 共享盘检测失败时避免误阻断）。</summary>
        public bool DiskSpaceCheckFailOpen { get; private set; }

        /// <summary>清理预演：只记录将要删除的文件，不真正删除。</summary>
        public bool CleanupDryRun { get; private set; }

        public static AppSettings Load()
        {
            return new AppSettings
            {
                BackupRoot = GetString("BackupRoot", @"D:\TIA_AutoBackup"),
                ScanIntervalMinute = GetInt("ScanIntervalMinute", 30),
                CountdownSeconds = GetInt("CountdownSeconds", 30),
                ManualCountdownSeconds = GetInt("ManualCountdownSeconds", 15),
                RetryCount = GetInt("RetryCount", 2),
                RetryDelayMs = GetInt("RetryDelayMs", 1500),
                DeduplicationMinute = GetInt("DeduplicationMinute", 10),
                RetentionDay = GetInt("RetentionDay", 30),
                AllowImmediateArchive = GetBool("AllowImmediateArchive", true),
                MinFreeDiskMegabytes = GetInt("MinFreeDiskMegabytes", 1024),
                ArchiveMode = GetString("ArchiveMode", "Compressed"),
                ScheduleEnabled = GetBool("ScheduleEnabled", true),
                ScheduleTime = GetString("ScheduleTime", "00:00"),
                ScheduleCycleHours = GetInt("ScheduleCycleHours", 24),
                PendingRetryMinutes = GetInt("PendingRetryMinutes", 60),
                PendingPollSeconds = GetInt("PendingPollSeconds", 15),
                OnlyBackupWhenModified = GetBool("OnlyBackupWhenModified", false),
                UnsavedWarnEnabled = GetBool("UnsavedWarnEnabled", true),
                UnsavedWarnMinutes = GetInt("UnsavedWarnMinutes", 5),
                DiskSpaceCheckFailOpen = GetBool("DiskSpaceCheckFailOpen", true),
                CleanupDryRun = GetBool("CleanupDryRun", false)
            };
        }

        public bool TryGetScheduleTimeOfDay(out TimeSpan timeOfDay)
        {
            timeOfDay = TimeSpan.Zero;
            if (string.IsNullOrWhiteSpace(ScheduleTime))
            {
                return false;
            }

            TimeSpan parsed;
            if (!TimeSpan.TryParseExact(ScheduleTime.Trim(), @"hh\:mm", CultureInfo.InvariantCulture, out parsed)
                && !TimeSpan.TryParseExact(ScheduleTime.Trim(), @"h\:mm", CultureInfo.InvariantCulture, out parsed))
            {
                return false;
            }

            if (parsed < TimeSpan.Zero || parsed >= TimeSpan.FromDays(1))
            {
                return false;
            }

            timeOfDay = parsed;
            return true;
        }

        public List<string> Validate()
        {
            var errors = new List<string>();

            if (string.IsNullOrWhiteSpace(BackupRoot))
                errors.Add("BackupRoot 未配置。");

            // 需求文档 §9：倒计时配置不得允许为零秒。
            if (CountdownSeconds <= 0)
                errors.Add("CountdownSeconds 必须大于 0，不允许零秒倒计时。");
            else if (CountdownSeconds > 600)
                errors.Add("CountdownSeconds 不能超过 600 秒。");

            if (ManualCountdownSeconds <= 0)
                errors.Add("ManualCountdownSeconds 必须大于 0，不允许零秒倒计时。");
            else if (ManualCountdownSeconds > 600)
                errors.Add("ManualCountdownSeconds 不能超过 600 秒。");

            if (ScanIntervalMinute <= 0)
                errors.Add("ScanIntervalMinute 必须大于 0。");
            else if (ScanIntervalMinute > 1440)
                errors.Add("ScanIntervalMinute 不能超过 1440（24 小时）。");

            if (RetryCount < 0)
                errors.Add("RetryCount 不能为负数。");

            if (RetryDelayMs < 0)
                errors.Add("RetryDelayMs 不能为负数。");

            if (DeduplicationMinute < 0)
                errors.Add("DeduplicationMinute 不能为负数。");

            if (RetentionDay < 0)
                errors.Add("RetentionDay 不能为负数。");

            if (MinFreeDiskMegabytes < 0)
                errors.Add("MinFreeDiskMegabytes 不能为负数。");

            if (!string.Equals(ArchiveMode, "Compressed", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(ArchiveMode, "DiscardRestorableData", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(ArchiveMode, "DiscardRestorableDataAndCompressed", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("ArchiveMode 只能是 Compressed / DiscardRestorableData / DiscardRestorableDataAndCompressed。");
            }

            if (ScheduleEnabled)
            {
                TimeSpan timeOfDay;
                if (!TryGetScheduleTimeOfDay(out timeOfDay))
                {
                    errors.Add("ScheduleTime 必须是 HH:mm 格式（例如 00:00）。");
                }
            }

            if (ScheduleCycleHours < 1 || ScheduleCycleHours > 720)
                errors.Add("ScheduleCycleHours 必须在 1–720 之间。");

            if (PendingRetryMinutes < 5 || PendingRetryMinutes > 1440)
                errors.Add("PendingRetryMinutes 必须在 5–1440 之间。");

            if (PendingPollSeconds < 5 || PendingPollSeconds > 3600)
                errors.Add("PendingPollSeconds 必须在 5–3600 之间。");

            if (UnsavedWarnMinutes < 1 || UnsavedWarnMinutes > 720)
                errors.Add("UnsavedWarnMinutes 必须在 1–720 之间。");

            return errors;
        }

        /// <summary>写入 app.config 并同步到当前实例（界面保存用）。</summary>
        public void SaveSchedule(bool enabled, string time, int cycleHours, int retryMinutes, bool onlyWhenModified,
            int scanIntervalMinutes, bool unsavedWarnEnabled, int unsavedWarnMinutes)
        {
            SetConfigValue("ScheduleEnabled", enabled ? "true" : "false");
            SetConfigValue("ScheduleTime", time);
            SetConfigValue("ScheduleCycleHours", cycleHours.ToString(CultureInfo.InvariantCulture));
            SetConfigValue("PendingRetryMinutes", retryMinutes.ToString(CultureInfo.InvariantCulture));
            SetConfigValue("OnlyBackupWhenModified", onlyWhenModified ? "true" : "false");
            SetConfigValue("ScanIntervalMinute", scanIntervalMinutes.ToString(CultureInfo.InvariantCulture));
            SetConfigValue("UnsavedWarnEnabled", unsavedWarnEnabled ? "true" : "false");
            SetConfigValue("UnsavedWarnMinutes", unsavedWarnMinutes.ToString(CultureInfo.InvariantCulture));

            ScheduleEnabled = enabled;
            ScheduleTime = time;
            ScheduleCycleHours = cycleHours;
            PendingRetryMinutes = retryMinutes;
            OnlyBackupWhenModified = onlyWhenModified;
            ScanIntervalMinute = scanIntervalMinutes;
            UnsavedWarnEnabled = unsavedWarnEnabled;
            UnsavedWarnMinutes = unsavedWarnMinutes;
        }

        /// <summary>单独保存倒计时设置（界面保存用）。</summary>
        public void SaveCountdown(int countdownSeconds, int manualCountdownSeconds)
        {
            SetConfigValue("CountdownSeconds", countdownSeconds.ToString(CultureInfo.InvariantCulture));
            SetConfigValue("ManualCountdownSeconds", manualCountdownSeconds.ToString(CultureInfo.InvariantCulture));

            CountdownSeconds = countdownSeconds;
            ManualCountdownSeconds = manualCountdownSeconds;
        }

        private static void SetConfigValue(string key, string value)
        {
            Configuration config = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.None);
            KeyValueConfigurationElement element = config.AppSettings.Settings[key];

            if (element == null)
            {
                config.AppSettings.Settings.Add(key, value);
            }
            else
            {
                element.Value = value;
            }

            config.Save(ConfigurationSaveMode.Modified);
            ConfigurationManager.RefreshSection("appSettings");
        }

        private static string GetString(string key, string defaultValue)
        {
            string value = ConfigurationManager.AppSettings[key];
            return string.IsNullOrWhiteSpace(value) ? defaultValue : value.Trim();
        }

        private static int GetInt(string key, int defaultValue)
        {
            int parsed;
            return int.TryParse(ConfigurationManager.AppSettings[key], out parsed) ? parsed : defaultValue;
        }

        private static bool GetBool(string key, bool defaultValue)
        {
            bool parsed;
            return bool.TryParse(ConfigurationManager.AppSettings[key], out parsed) ? parsed : defaultValue;
        }
    }
}
