using System;
using System.Drawing;
using System.Windows.Forms;
using TiaV17Archive.Core;

namespace TiaV17Archive.Tray
{
    /// <summary>
    /// Openness 状态自检窗口：显示组件、安全组、白名单与运行中 TIA 的实际状态，
    /// 便于现场/远程定位 "Attach 失败（DENIED）" 与"每次弹授权窗"。
    /// </summary>
    internal sealed class OpennessStatusForm : Form
    {
        private readonly TextBox _text;
        private readonly Button _fixButton;
        private OpennessSelfCheck _lastCheck;

        public OpennessStatusForm()
        {
            Text = "Openness 状态自检";
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            MinimizeBox = false;
            ClientSize = new Size(780, 560);
            Font = new Font("Microsoft YaHei UI", 9F);

            _text = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Font = new Font("Consolas", 9F),
                BackColor = Color.White,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Location = new Point(12, 12),
                Size = new Size(756, 500)
            };

            var copy = new Button { Text = "复制诊断信息", Location = new Point(12, 522), Size = new Size(110, 30) };
            copy.Click += (s, e) => CopyReport(copy);

            _fixButton = new Button { Text = "加入 Openness 组（需管理员）", Location = new Point(132, 522), Size = new Size(190, 30) };
            _fixButton.Click += (s, e) => FixGroup();

            var refresh = new Button { Text = "重新检查", Location = new Point(566, 522), Size = new Size(90, 30) };
            refresh.Click += (s, e) => RefreshReport();

            var close = new Button
            {
                Text = "关闭",
                Location = new Point(666, 522),
                Size = new Size(90, 30),
                DialogResult = DialogResult.OK
            };

            Controls.Add(_text);
            Controls.Add(copy);
            Controls.Add(_fixButton);
            Controls.Add(refresh);
            Controls.Add(close);
            AcceptButton = close;
            CancelButton = close;

            RefreshReport();
        }

        private void RefreshReport()
        {
            Cursor previous = Cursor;
            Cursor = Cursors.WaitCursor;
            try
            {
                _lastCheck = OpennessSelfCheck.Run(Application.ExecutablePath);
                _text.Text = _lastCheck.BuildReport();
            }
            catch (Exception ex)
            {
                _lastCheck = null;
                _text.Text = "自检失败：" + ex.Message;
            }
            finally
            {
                Cursor = previous;
                UpdateFixButton();
            }
        }

        private void UpdateFixButton()
        {
            bool needsJoin = _lastCheck != null
                             && !_lastCheck.GroupInCurrentToken
                             && _lastCheck.CurrentUserInGroup != true;
            bool needsRelogin = _lastCheck != null
                                && !_lastCheck.GroupInCurrentToken
                                && _lastCheck.CurrentUserInGroup == true;

            _fixButton.Enabled = needsJoin;
            _fixButton.Text = needsJoin
                ? "加入 Openness 组（需管理员）"
                : (needsRelogin ? "已在组内，请注销重登" : "安全组已配置");
        }

        private void FixGroup()
        {
            if (_lastCheck == null)
            {
                return;
            }

            string account = _lastCheck.UserName;
            DialogResult confirm = MessageBox.Show(this,
                "将请求管理员权限，把当前账户：\r\n" + account + "\r\n加入本地组 '" +
                OpennessSelfCheck.OpennessGroupName + "'。\r\n\r\n继续？",
                "Openness 状态自检", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (confirm != DialogResult.OK)
            {
                return;
            }

            Cursor previous = Cursor;
            Cursor = Cursors.WaitCursor;
            string output;
            bool cancelled;
            int exitCode = -1;
            try
            {
                exitCode = OpennessGroupFixer.RunElevatedFix(out output, out cancelled);
            }
            finally
            {
                Cursor = previous;
            }

            RefreshReport();

            if (cancelled)
            {
                MessageBox.Show(this, "已取消管理员授权，未做任何修改。", "Openness 状态自检",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            bool joined = _lastCheck != null && _lastCheck.CurrentUserInGroup == true;
            if (joined)
            {
                MessageBox.Show(this,
                    "账户已加入 '" + OpennessSelfCheck.OpennessGroupName + "' 组。\r\n\r\n"
                    + "还需完成一步：保存所有 TIA 工程 → 注销并重新登录（远程桌面可直接重连）"
                    + "→ 重启 TIA Portal 与托盘程序，然后再点「立即备份」。\r\n\r\n"
                    + "（登录令牌只在登录时生成，加入组后不重新登录不会生效。）",
                    "Openness 状态自检", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            MessageBox.Show(this,
                "加入组未成功（退出码 " + exitCode + "）。\r\n\r\n"
                + "可改用管理员命令提示符手动执行：\r\n"
                + "net localgroup \"" + OpennessSelfCheck.OpennessGroupName + "\" \"" + account + "\" /add\r\n\r\n"
                + "输出：\r\n" + (string.IsNullOrEmpty(output) ? "（无）" : output),
                "Openness 状态自检", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void CopyReport(Button button)
        {
            try
            {
                Clipboard.SetText(_text.Text);
                button.Text = "已复制";
                var timer = new Timer { Interval = 1500 };
                timer.Tick += (s, e) =>
                {
                    timer.Stop();
                    timer.Dispose();
                    if (!button.IsDisposed)
                    {
                        button.Text = "复制诊断信息";
                    }
                };
                timer.Start();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "复制失败：" + ex.Message, "Openness 状态自检",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
