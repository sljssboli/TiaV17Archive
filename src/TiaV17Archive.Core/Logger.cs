using System;
using System.IO;
using System.Text;

namespace TiaV17Archive.Core
{
    /// <summary>控制台 + 文件双写日志（需求文档 §10）。日志写入失败不得覆盖原始失败原因。</summary>
    public sealed class Logger
    {
        private readonly object _gate = new object();
        private readonly string _logDirectory;
        private bool _writeFailureReported;

        public Logger(string backupRoot)
        {
            _logDirectory = Path.Combine(backupRoot, "logs");
            try
            {
                Directory.CreateDirectory(_logDirectory);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[日志] 无法创建日志目录 " + _logDirectory + "：" + ex.Message);
            }
        }

        public event Action<string> WriteFailed;

        public string CurrentLogFilePath
        {
            get { return Path.Combine(_logDirectory, "ArchiverLog_" + DateTime.Now.ToString("yyyyMMdd") + ".log"); }
        }

        public void Info(string message)
        {
            Write("INFO", message);
        }

        public void Warn(string message)
        {
            Write("WARN", message);
        }

        public void Error(string message, Exception exception = null)
        {
            string text = message;
            if (exception != null)
            {
                text += Environment.NewLine
                        + "    " + exception.GetType().FullName + ": " + exception.Message;
                if (!string.IsNullOrEmpty(exception.StackTrace))
                    text += Environment.NewLine + "    " + exception.StackTrace.Replace("\r\n", "\r\n    ").Replace("\n", "\n    ");
            }
            Write("ERROR", text);
        }

        private void Write(string level, string message)
        {
            string line = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] [{1}] {2}", DateTime.Now, level, message);

            try
            {
                Console.WriteLine(line);
            }
            catch
            {
                // 无控制台时忽略。
            }

            lock (_gate)
            {
                try
                {
                    using (var stream = new FileStream(CurrentLogFilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                    {
                        writer.WriteLine(line);
                    }
                    _writeFailureReported = false;
                }
                catch (Exception ex)
                {
                    try
                    {
                        Console.Error.WriteLine("[日志] 写入失败：" + ex.Message + "；原始消息：" + line);
                    }
                    catch
                    {
                    }

                    if (!_writeFailureReported)
                    {
                        _writeFailureReported = true;
                        Action<string> handler = WriteFailed;
                        if (handler != null)
                        {
                            try { handler(ex.Message); } catch { }
                        }
                    }
                }
            }
        }
    }
}
