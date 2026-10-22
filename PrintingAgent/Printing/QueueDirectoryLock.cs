using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace PrintingAgent.Printing
{
    /// <summary>
    /// Holds an exclusive lock on a queue directory for the lifetime of one agent
    /// process. The lock is a normal file opened with FileShare.None, so it works
    /// across Windows sessions without requiring a Global named mutex privilege.
    /// The file is deliberately not deleted on dispose to avoid an acquire/delete
    /// race with a second process.
    /// </summary>
    public sealed class QueueDirectoryLock : IDisposable
    {
        public const string LockFileName = ".printing-agent.lock";

        private FileStream _stream;

        private QueueDirectoryLock(FileStream stream, string path)
        {
            _stream = stream;
            LockPath = path;
        }

        public string LockPath { get; }

        public static bool TryAcquire(
            string directory,
            out QueueDirectoryLock queueLock,
            out string error)
        {
            queueLock = null;
            error = null;

            if (string.IsNullOrWhiteSpace(directory))
            {
                error = "A queue directory is required.";
                return false;
            }

            FileStream stream = null;
            var path = Path.Combine(Path.GetFullPath(directory), LockFileName);

            try
            {
                Directory.CreateDirectory(Path.GetFullPath(directory));

                stream = new FileStream(
                    path,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None);

                var payload = Encoding.UTF8.GetBytes(
                    $"pid={Process.GetCurrentProcess().Id}; machine={Environment.MachineName}; startedUtc={DateTime.UtcNow:o}\n");
                stream.SetLength(0);
                stream.Write(payload, 0, payload.Length);
                stream.Flush(true);

                queueLock = new QueueDirectoryLock(stream, path);
                return true;
            }
            catch (IOException ex)
            {
                stream?.Dispose();
                error =
                    $"Another PrintingAgent instance is using the queue directory '{Path.GetFullPath(directory)}'. " +
                    "Run exactly one agent instance per queue/branch. " + ex.Message;
                return false;
            }
            catch (UnauthorizedAccessException ex)
            {
                stream?.Dispose();
                error =
                    $"The queue directory '{Path.GetFullPath(directory)}' is not writable by this account. " +
                    "Grant modify permission to the account that runs PrintingAgent. " + ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                stream?.Dispose();
                error =
                    $"The queue directory '{Path.GetFullPath(directory)}' could not be locked. " + ex.Message;
                return false;
            }
        }

        public void Dispose()
        {
            var stream = _stream;
            _stream = null;
            stream?.Dispose();
        }
    }
}
