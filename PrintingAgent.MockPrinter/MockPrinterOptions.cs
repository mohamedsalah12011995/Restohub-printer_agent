using System;

namespace PrintingAgent.MockPrinter
{
    /// <summary>
    /// Options for the test-only TCP capture server. The server always binds to
    /// loopback; it never listens on a LAN or public interface.
    /// </summary>
    public sealed class MockPrinterOptions
    {
        /// <summary>
        /// TCP port to listen on. Use 0 to let the operating system choose an
        /// ephemeral port. The default matches the manual test instructions.
        /// </summary>
        public int Port { get; set; } = 19100;

        /// <summary>
        /// Directory where one raw .bin capture and one .metadata.json file are
        /// written for every accepted connection.
        /// </summary>
        public string OutputDirectory { get; set; }

        /// <summary>
        /// Simulates a slow application accept. TCP handshake completion is
        /// controlled by the operating system and may still be immediate; this
        /// delay therefore does not necessarily make the agent's TCP probe fail.
        /// </summary>
        public TimeSpan AcceptDelay { get; set; } = TimeSpan.Zero;

        /// <summary>
        /// Close the connection with a reset after this many bytes have been read.
        /// Null disables the failure simulation.
        /// </summary>
        public int? DropAfterBytes { get; set; }

        /// <summary>
        /// Close each accepted connection without reading. This simulates an
        /// immediate connection failure.
        /// </summary>
        public bool CloseImmediately { get; set; }

        /// <summary>
        /// Buffer used to read print bytes. The default is large enough for the
        /// raster documents produced by this agent.
        /// </summary>
        public int ReceiveBufferSize { get; set; } = 81920;

        internal void Validate()
        {
            if (Port < 0 || Port > 65535)
                throw new ArgumentOutOfRangeException(nameof(Port), "Port must be between 0 and 65535.");

            if (string.IsNullOrWhiteSpace(OutputDirectory))
                throw new ArgumentException("An output directory is required.", nameof(OutputDirectory));

            if (AcceptDelay < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(AcceptDelay), "AcceptDelay cannot be negative.");

            if (DropAfterBytes.HasValue && DropAfterBytes.Value <= 0)
                throw new ArgumentOutOfRangeException(nameof(DropAfterBytes), "DropAfterBytes must be greater than zero.");

            if (ReceiveBufferSize < 1024)
                throw new ArgumentOutOfRangeException(nameof(ReceiveBufferSize), "ReceiveBufferSize must be at least 1024 bytes.");
        }
    }
}
