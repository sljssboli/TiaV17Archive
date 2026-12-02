using System;
using System.Threading;
using System.Windows.Forms;
using TiaV17Archive.Core;

namespace TiaV17Archive.Tray
{
    /// <summary>
    /// 托盘版归档进行中提示：窗口在界面线程创建和关闭，归档线程只调用 Complete/Dispose。
    /// </summary>
    internal sealed class WinFormsArchiveProgress : IArchiveProgress
    {
        private readonly Control _ui;

        public WinFormsArchiveProgress(Control ui)
        {
            _ui = ui;
        }

        public IArchiveProgressSession Begin(ArchiveProgressRequest request)
        {
            ArchiveProgressForm form = null;

            try
            {
                _ui.Invoke((Action)(() =>
                {
                    form = new ArchiveProgressForm(request);
                    form.Show();
                    form.Activate();
                    form.BringToFront();
                }));
            }
            catch
            {
                return new NullSession();
            }

            return new Session(_ui, form);
        }

        private sealed class Session : IArchiveProgressSession
        {
            private readonly Control _ui;
            private readonly ArchiveProgressForm _form;
            private int _disposed;

            public Session(Control ui, ArchiveProgressForm form)
            {
                _ui = ui;
                _form = form;
            }

            public void Complete(bool succeeded)
            {
                if (_form == null)
                {
                    return;
                }

                try
                {
                    _ui.BeginInvoke((Action)(() =>
                    {
                        if (!_form.IsDisposed)
                        {
                            _form.MarkCompleted(succeeded);
                        }
                    }));
                }
                catch
                {
                }
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                {
                    return;
                }

                if (_form == null)
                {
                    return;
                }

                // 未调用 Complete 时直接关闭（异常路径兜底），避免窗口残留。
                try
                {
                    _ui.BeginInvoke((Action)(() =>
                    {
                        if (!_form.IsDisposed)
                        {
                            _form.Close();
                        }
                    }));
                }
                catch
                {
                }
            }
        }

        private sealed class NullSession : IArchiveProgressSession
        {
            public void Complete(bool succeeded)
            {
            }

            public void Dispose()
            {
            }
        }
    }
}
