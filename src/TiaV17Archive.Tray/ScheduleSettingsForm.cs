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

        public ScheduleSettingsForm(AppSettings settings)
        {
            _settings = settings;

            Text = "定时备份设置";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(470, 300);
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
            _onlyModified.Size = new Size(430, 24);
            _onlyModified.Checked = settings.OnlyBackupWhenModified;

            var hint = new Label
            {
                Text = "说明：定时任务未成功（工程未保存 / 被取消 / 出错）时会弹出提醒，\n并在后台检测到工程被保存后自动补做备份。",
                Location = new Point(20, 210),
                Size = new Size(430, 44),
                ForeColor = Color.DimGray
            };

            var save = new Button { Text = "保存", Location = new Point(250, 258), Size = new Size(95, 30) };
            save.Click += (s, e) => Save();

            var cancel = new Button { Text = "取消", Location = new Point(355, 258), Size = new Size(95, 30) };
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
            Controls.Add(hint);
            Controls.Add(save);
            Controls.Add(cancel);
        }

        private void Save()
        {
            string time = _time.Value.ToString("HH:mm", CultureInfo.InvariantCulture);

            try
            {
                _settings.SaveSchedule(_enabled.Checked, time, (int)_cycle.Value, (int)_retry.Value, _onlyModified.Checked);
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
