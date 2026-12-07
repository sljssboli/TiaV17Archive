using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Security.Principal;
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
        private readonly Button _freshButton;
        private OpennessSelfCheck _lastCheck;

        public bool RestartRequested { get; private set; }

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

            _freshButton = new Button { Text = "免注销刷新权限…", Location = new Point(332, 522), Size = new Size(160, 30) };
            _freshButton.Click += (s, e) => RefreshWithFreshSession();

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
            Controls.Add(_freshButton);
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

            bool needsFreshSession = _lastCheck != null && !_lastCheck.GroupInCurrentToken;
            _freshButton.Enabled = needsFreshSession;
            _freshButton.Text = needsFreshSession ? "免注销刷新权限…" : "权限已生效";
        }

        private void RefreshWithFreshSession()
        {
            IList<int> runningMajors = TiaProcessScanner.GetRunningPortalMajorVersions().OrderBy(m => m).ToList();
            if (runningMajors.Count > 0)
            {
                MessageBox.Show(this,
                    "检测到 TIA Portal 正在运行（" + string.Join("、", runningMajors.Select(m => "V" + m))
                    + "）。\r\n\r\n请先保存并关闭所有 TIA 窗口，再重试。\r\n"
                    + "（本工具不会替你关闭 TIA，避免丢失未保存的工程。）",
                    "免注销刷新权限", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            List<FreshSessionLauncher.PortalInstall> portals = FreshSessionLauncher.FindPortalExecutables();
            if (portals.Count == 0)
            {
                MessageBox.Show(this,
                    "未在默认安装目录找到 TIA Portal。\r\n\r\n"
                    + "可手动执行：runas /user:\"" + WindowsIdentity.GetCurrent().Name + "\" \"<TIA 或托盘路径>\"\r\n"
                    + "或直接注销后重新登录。",
                    "免注销刷新权限", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            using (var form = new FreshSessionForm(portals))
            {
                if (form.ShowDialog(this) != DialogResult.OK || form.Selected == null)
                {
                    return;
                }

                string error;
                Process process = FreshSessionLauncher.Launch(
                    form.Selected.ExecutablePath, Application.ExecutablePath, out error);

                if (process == null)
                {
                    MessageBox.Show(this, "启动新登录会话失败：" + error, "免注销刷新权限",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                MessageBox.Show(this,
                    "已打开新会话窗口。\r\n\r\n"
                    + "请在弹出的黑窗口中输入 Windows 密码并回车；随后会自动启动 "
                    + form.Selected + " 与新的托盘程序，当前托盘将退出。\r\n\r\n"
                    + "若密码输入错误，可在该窗口重新执行命令。",
                    "免注销刷新权限", MessageBoxButtons.OK, MessageBoxIcon.Information);

                RestartRequested = true;
                Close();
            }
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
