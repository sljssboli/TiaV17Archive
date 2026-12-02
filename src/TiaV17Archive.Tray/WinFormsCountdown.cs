using System;
using System.Threading;
using System.Windows.Forms;
using TiaV17Archive.Core;

namespace TiaV17Archive.Tray
{
    /// <summary>
    /// WinForms 倒计时实现（需求文档 §6）：
    /// 窗口由界面线程创建和更新；工程状态轮询与倒计时节奏在归档工作线程中执行，
    /// 后台线程不直接操作控件，全部通过 Invoke/BeginInvoke 回投。
    /// </summary>
    internal sealed class WinFormsCountdown : IArchiveCountdown
    {
        private readonly Control _ui;
        private readonly Logger _log;
        private readonly Action _onAboutToShow;

        public WinFormsCountdown(Control ui, Logger log, Action onAboutToShow = null)
        {
            _ui = ui;
            _log = log;
            _onAboutToShow = onAboutToShow;
        }

        public CountdownOutcome Run(CountdownRequest request, CancellationToken cancellationToken)
        {
            var outcome = new CountdownOutcome
            {
                StartedAt = DateTime.Now,
                UserAction = "None"
            };

            CountdownForm form = null;
            try
            {
                if (_onAboutToShow != null)
                {
                    try { _ui.Invoke(_onAboutToShow); } catch { }
                }

                _ui.Invoke((Action)(() =>
                {
                    form = new CountdownForm(request);
                    form.Show();
                    form.Activate();
                }));
            }
            catch (Exception ex)
            {
                _log.Error("创建倒计时窗口失败", ex);
                outcome.Status = CountdownStatus.CancelledByUser;
                outcome.Message = "倒计时窗口创建失败：" + ex.Message;
                return Finish(outcome);
            }

            try
            {
                for (int remaining = request.Seconds; remaining > 0; remaining--)
                {
                    outcome.LastRemainingSeconds = remaining;

                    CountdownForm current = form;
                    int display = remaining;
                    _ui.BeginInvoke((Action)(() => current.SetRemaining(display)));

                    for (int slice = 0; slice < 10; slice++)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            outcome.Status = CountdownStatus.CancelledByUser;
                            outcome.UserAction = "Cancel";
                            outcome.Message = "程序退出，倒计时中止";
                            return Finish(outcome);
                        }

                        if (form.CancelRequested)
                        {
                            outcome.Status = CountdownStatus.CancelledByUser;
                            outcome.UserAction = "Cancel";
                            outcome.Message = "工程师点击取消归档";
                            return Finish(outcome);
                        }

                        if (request.AllowImmediate && form.ImmediateRequested)
                        {
                            outcome.Status = CountdownStatus.Finished;
                            outcome.UserAction = "Immediate";
                            return Finish(outcome);
                        }

                        try { cancellationToken.WaitHandle.WaitOne(100); } catch { }
                    }

                    if (request.IsProjectModified != null && request.IsProjectModified())
                    {
                        CountdownForm aborted = form;
                        _ui.BeginInvoke((Action)(() => aborted.ShowAbort("工程已重新进入未保存状态，归档中止")));

                        outcome.Status = CountdownStatus.AbortedProjectModified;
                        outcome.Message = "倒计时期间检测到工程重新进入未保存状态";
                        Thread.Sleep(1500);
                        return Finish(outcome);
                    }
                }

                outcome.Status = CountdownStatus.Finished;
                return Finish(outcome);
            }
            finally
            {
                CountdownForm closing = form;
                if (closing != null)
                {
                    try
                    {
                        _ui.BeginInvoke((Action)(() =>
                        {
                            if (!closing.IsDisposed)
                            {
                                closing.Close();
                            }
                        }));
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static CountdownOutcome Finish(CountdownOutcome outcome)
        {
            outcome.EndedAt = DateTime.Now;
            return outcome;
        }
    }
}
