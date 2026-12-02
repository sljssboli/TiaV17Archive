using System;

namespace TiaV17Archive.Core
{
    /// <summary>需求文档 §10 要求的可见告警统一出口。</summary>
    public sealed class AlertSink
    {
        private readonly Logger _log;

        public AlertSink(Logger log)
        {
            _log = log;
        }

        public event Action<string> Alert;

        public void Raise(string code, string message)
        {
            _log.Warn("[告警:" + code + "] " + message);

            Action<string> handler = Alert;
            if (handler != null)
            {
                try { handler("[" + code + "] " + message); } catch { }
            }
        }
    }
}
