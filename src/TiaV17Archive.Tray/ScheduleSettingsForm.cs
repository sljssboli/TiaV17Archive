using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using TiaV17Archive.Core;

namespace TiaV17Archive.Tray
{
    /// <summary>定时备份设置：触发时刻、周期、未完成重试间隔、仅修改后备份开关。</summary>
    internal sealed class ScheduleSettingsForm : Form
    {
        private readonly AppSettings _settings;
        private readonly CheckBox _enabled = new CheckBox();
        private readonly DateTimePicker _time = new DateTimePicker();
        private readonly NumericUpDown _cycle = new NumericUpDown();
        private readonly NumericUpDown _retry = new NumericUpDown();
        private readonly CheckBox _onlyModified = new CheckBox();
        private readonly NumericUpDown _scanInterval = new NumericUpDown();
        private readonly CheckBox _unsavedWarn = new CheckBox();
        private readonly NumericUpDown _unsavedMinutes = new NumericUpDown();
        private readonly NumericUpDown _autoCountdown = new NumericUpDown();
        private readonly NumericUpDown _manualCountdown = new NumericUpDown();

        public ScheduleSettingsForm(AppSettings settings)
        {
            _settings = settings;

            Text = "定时备份设置";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(520, 545);
            Font = new Font("Microsoft YaHei UI", 9F);

            _enabled.Text = "启用定时自动备份";
            _enabled.Location = new Point(20, 20);
            _enabled.Size = new Size(300, 24);
            _enabled.Checked = settings.ScheduleEnabled;

            var timeLabel = new Label { Text = "触发时刻：", Location = new Point(20, 60), AutoSize = true };
            _time.Format = DateTimePickerFormat.Time;
            _time.ShowUpDown = true;
            _time.Location = new Point(130, 56);
            _time.Size = new Size(120, 25);
            TimeSpan tod;
            _time.Value = DateTime.Today.Add(settings.TryGetScheduleTimeOfDay(out tod) ? tod : TimeSpan.Zero);

            var cycleLabel = new Label { Text = "备份周期（小时）：", Location = new Point(20, 100), AutoSize = true };
            _cycle.Location = new Point(160, 96);
            _cycle.Size = new Size(90, 25);
            _cycle.Minimum = 1;
            _cycle.Maximum = 720;
            _cycle.Value = Math.Max(1, Math.Min(720, settings.ScheduleCycleHours));
            var cycleHint = new Label
            {
                Text = "24 = 每天一次；12 = 每天两次",
                Location = new Point(260, 100),
                Size = new Size(200, 22),
                ForeColor = Color.DimGray
            };

            var retryLabel = new Label { Text = "未完成重试间隔（分钟）：", Location = new Point(20, 140), AutoSize = true };
            _retry.Location = new Point(190, 136);
            _retry.Size = new Size(90, 25);
            _retry.Minimum = 5;
            _retry.Maximum = 1440;
            _retry.Value = Math.Max(5, Math.Min(1440, settings.PendingRetryMinutes));

            _onlyModified.Text = "仅在工程被修改后才备份（默认关闭，即每个周期都必须备份）";
            _onlyModified.Location = new Point(20, 180);
            _onlyModified.Size = new Size(470, 24);
            _onlyModified.Checked = settings.OnlyBackupWhenModified;

            var sectionLabel = new Label
            {
                Text = "扫描与未保存提醒",
                Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold),
                Location = new Point(20, 216),
                AutoSize = true
            };

            var scanLabel = new Label { Text = "扫描周期（分钟）：", Location = new Point(20, 250), AutoSize = true };
            _scanInterval.Location = new Point(200, 246);
            _scanInterval.Size = new Size(90, 25);
            _scanInterval.Minimum = 1;
            _scanInterval.Maximum = 1440;
            _scanInterval.Value = Math.Max(1, Math.Min(1440, settings.ScanIntervalMinute));
            var scanHint = new Label
            {
                Text = "默认 30 分钟；保存后立即生效",
                Location = new Point(300, 250),
                Size = new Size(200, 22),
                ForeColor = Color.DimGray
            };

            _unsavedWarn.Text = "工程持续未保存时弹气泡提醒（默认开启）";
            _unsavedWarn.Location = new Point(20, 284);
            _unsavedWarn.Size = new Size(470, 24);
            _unsavedWarn.Checked = settings.UnsavedWarnEnabled;

            var unsavedLabel = new Label { Text = "超时阈值（分钟）：", Location = new Point(20, 318), AutoSize = true };
            _unsavedMinutes.Location = new Point(200, 314);
            _unsavedMinutes.Size = new Size(90, 25);
            _unsavedMinutes.Minimum = 1;
            _unsavedMinutes.Maximum = 720;
            _unsavedMinutes.Value = Math.Max(1, Math.Min(720, settings.UnsavedWarnMinutes));
            _unsavedMinutes.Enabled = settings.UnsavedWarnEnabled;
            _unsavedWarn.CheckedChanged += (s, e) => _unsavedMinutes.Enabled = _unsavedWarn.Checked;

            var hint = new Label
            {
                Text = "说明：未保存提醒在工程有未保存修改持续超过阈值时弹出（TIA 编辑时容易崩溃）；保存后自动清除，仍在编辑则每满一个阈值再次提醒。\n定时任务未成功（工程未保存 / 被取消 / 出错）时也会弹出未完成提醒，并在检测到保存后自动补做备份。",
                Location = new Point(20, 348),
                Size = new Size(480, 50),
                ForeColor = Color.DimGray
            };

            var countdownSection = new Label
            {
                Text = "倒计时",
                Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold),
                Location = new Point(20, 404),
                AutoSize = true
            };

            var autoCountdownLabel = new Label { Text = "自动备份倒计时（秒）：", Location = new Point(20, 436), AutoSize = true };
            _autoCountdown.Location = new Point(200, 432);
            _autoCountdown.Size = new Size(90, 25);
            _autoCountdown.Minimum = 1;
            _autoCountdown.Maximum = 600;
            _autoCountdown.Value = Math.Max(1, Math.Min(600, settings.CountdownSeconds));
            var autoCountdownHint = new Label
            {
                Text = "自动 / 扫描轮次（默认 30）",
                Location = new Point(300, 436),
                Size = new Size(200, 22),
                ForeColor = Color.DimGray
            };

            var manualCountdownLabel = new Label { Text = "立即备份倒计时（秒）：", Location = new Point(20, 468), AutoSize = true };
            _manualCountdown.Location = new Point(200, 464);
            _manualCountdown.Size = new Size(90, 25);
            _manualCountdown.Minimum = 1;
            _manualCountdown.Maximum = 600;
            _manualCountdown.Value = Math.Max(1, Math.Min(600, settings.ManualCountdownSeconds));
            var manualCountdownHint = new Label
            {
                Text = "手动 / 补备轮次（默认 15）",
                Location = new Point(300, 468),
                Size = new Size(200, 22),
                ForeColor = Color.DimGray
            };

            var save = new Button { Text = "保存", Location = new Point(300, 505), Size = new Size(95, 30) };
            save.Click += (s, e) => Save();

            var cancel = new Button { Text = "取消", Location = new Point(405, 505), Size = new Size(95, 30) };
            cancel.Click += (s, e) => Close();

            Controls.Add(_enabled);
            Controls.Add(timeLabel);
            Controls.Add(_time);
            Controls.Add(cycleLabel);
            Controls.Add(_cycle);
            Controls.Add(cycleHint);
            Controls.Add(retryLabel);
            Controls.Add(_retry);
            Controls.Add(_onlyModified);
            Controls.Add(sectionLabel);
            Controls.Add(scanLabel);
            Controls.Add(_scanInterval);
            Controls.Add(scanHint);
            Controls.Add(_unsavedWarn);
            Controls.Add(unsavedLabel);
            Controls.Add(_unsavedMinutes);
            Controls.Add(hint);
            Controls.Add(countdownSection);
            Controls.Add(autoCountdownLabel);
            Controls.Add(_autoCountdown);
            Controls.Add(autoCountdownHint);
            Controls.Add(manualCountdownLabel);
            Controls.Add(_manualCountdown);
            Controls.Add(manualCountdownHint);
            Controls.Add(save);
            Controls.Add(cancel);
        }

        private void Save()
        {
            string time = _time.Value.ToString("HH:mm", CultureInfo.InvariantCulture);

            try
            {
                _settings.SaveSchedule(_enabled.Checked, time, (int)_cycle.Value, (int)_retry.Value, _onlyModified.Checked,
                    (int)_scanInterval.Value, _unsavedWarn.Checked, (int)_unsavedMinutes.Value,
                    (int)_autoCountdown.Value, (int)_manualCountdown.Value);
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "保存失败：" + ex.Message, "定时备份设置",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
