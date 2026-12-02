using System;
using System.Collections.Generic;

namespace TiaV17Archive.Core
{
    /// <summary>
    /// 按主版本缓存 Openness 宿主（AppDomain + 反射程序集）。
    /// 每轮都新建 AppDomain 会导致数秒延迟（加载 2MB 的 Siemens.Engineering 并 JIT），
    /// 缓存后首次之后基本无感。轮次本身是串行的，复用宿主安全。
    /// </summary>
    public sealed class OpennessHostPool : IDisposable
    {
        private readonly object _gate = new object();
        private readonly Dictionary<int, IOpennessHost> _hosts = new Dictionary<int, IOpennessHost>();
        private readonly Logger _log;

        public OpennessHostPool(Logger log)
        {
            _log = log;
        }

        public IOpennessHost Get(OpennessVersion version)
        {
            lock (_gate)
            {
                IOpennessHost host;
                if (_hosts.TryGetValue(version.Major, out host))
                {
                    return host;
                }

                host = OpennessHostLoader.Create(version);
                _hosts[version.Major] = host;
                return host;
            }
        }

        /// <summary>宿主不可用时移除并释放，下一轮重新创建。</summary>
        public void Reset(OpennessVersion version)
        {
            lock (_gate)
            {
                IOpennessHost host;
                if (_hosts.TryGetValue(version.Major, out host))
                {
                    _hosts.Remove(version.Major);
                    try { host.Dispose(); } catch { }
                }
            }
        }

        /// <summary>后台预热：提前创建宿主，避免第一次点击时等待。</summary>
        public void WarmUp(IEnumerable<OpennessVersion> versions)
        {
            foreach (OpennessVersion version in versions)
            {
                try
                {
                    Get(version);
                }
                catch (Exception ex)
                {
                    if (_log != null)
                    {
                        _log.Warn("预热 Openness V" + version.Major + " 失败：" + ex.Message);
                    }
                }
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                foreach (IOpennessHost host in _hosts.Values)
                {
                    try { host.Dispose(); } catch { }
                }

                _hosts.Clear();
            }
        }
    }
}
