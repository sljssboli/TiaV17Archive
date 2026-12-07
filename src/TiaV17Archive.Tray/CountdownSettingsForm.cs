using System;
using System.Drawing;
using System.Windows.Forms;
using TiaV17Archive.Core;

namespace TiaV17Archive.Tray
{
    /// <summary>
    /// 倒计时设置：自动/扫描轮次与立即备份/补备轮次分别设置，保存后下一轮即生效。
    /// </summary>
    internal sealed class CountdownSettingsForm : Form
    {
        private readonly AppSettings _settings;
        private readonly NumericUpDown _auto = new NumericUpDown();
        private readonly NumericUpDown _manual = new NumericUpDown();

        public CountdownSettingsForm(AppSettings settings)
        {
            _settings = settings;

            Text = "倒计时设置";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(470, 235);
            Font = new Font("Microsoft YaHei UI", 9F);

            var info = new Label
            {
                Text = "倒计时结束才开始归档；期间可取消或点「立即归档」。",
                Location = new Point(20, 16),
                Size = new Size(420, 22),
                ForeColor = Color.FromArgb(0, 90, 158)
            };

            var autoLabel = new Label { Text = "自动备份倒计时（秒）：", Location = new Point(20, 56), AutoSize = true };
            _auto.Location = new Point(200, 52);
            _auto.Size = new Size(90, 25);
            _auto.Minimum = 1;
            _auto.Maximum = 600;
            _auto.Value = Math.Max(1, Math.Min(600, settings.CountdownSeconds));
            var autoHint = new Label
            {
                Text = "定时 / 扫描轮次，默认 30",
                Location = new Point(300, 56),
                Size = new Size(160, 22),
                ForeColor = Color.DimGray
            };

            var manualLabel = new Label { Text = "立即备份倒计时（秒）：", Location = new Point(20, 96), AutoSize = true };
            _manual.Location = new Point(200, 92);
            _manual.Size = new Size(90, 25);
            _manual.Minimum = 1;
            _manual.Maximum = 600;
            _manual.Value = Math.Max(1, Math.Min(600, settings.ManualCountdownSeconds));
            var manualHint = new Label
            {
                Text = "手动「立即备份」/ 补备，默认 15",
                Location = new Point(300, 96),
                Size = new Size(160, 22),
                ForeColor = Color.DimGray
            };

            var hint = new Label
            {
                Text = "说明：倒计时窗口里如果工程被修改，本次归档会自动中止。",
                Location = new Point(20, 136),
                Size = new Size(430, 22),
                ForeColor = Color.DimGray
            };

            var save = new Button { Text = "保存", Location = new Point(260, 176), Size = new Size(90, 30) };
            save.Click += (s, e) => Save();

            var cancel = new Button { Text = "取消", Location = new Point(360, 176), Size = new Size(90, 30) };
            cancel.Click += (s, e) => Close();

            Controls.Add(info);
            Controls.Add(autoLabel);
            Controls.Add(_auto);
            Controls.Add(autoHint);
            Controls.Add(manualLabel);
            Controls.Add(_manual);
            Controls.Add(manualHint);
            Controls.Add(hint);
            Controls.Add(save);
            Controls.Add(cancel);

            AcceptButton = save;
            CancelButton = cancel;
        }

        private void Save()
        {
            try
            {
                _settings.SaveCountdown((int)_auto.Value, (int)_manual.Value);
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "保存失败：" + ex.Message, "倒计时设置",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
