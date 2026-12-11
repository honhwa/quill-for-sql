using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace Quill.LanguageServer.JsonRpc
{
    /// <summary>
    /// LSP base protocol framing: a header block ("Content-Length: N", optional "Content-Type", each
    /// line ending in \r\n, then an empty line) followed by N bytes of UTF-8 JSON.
    /// Reads happen on the dispatcher thread only; writes are serialized with a lock so notifications
    /// can be sent from any thread (the settings watcher, for example).
    /// </summary>
    internal sealed class MessageTransport
    {
        private const int MaxHeaderLineLength = 8 * 1024;
        private const int MaxContentLength = 256 * 1024 * 1024;

        private readonly Stream _input;
        private readonly Stream _output;
        private readonly Logger _log;
        private readonly object _writeGate = new object();
        private readonly byte[] _buffer = new byte[64 * 1024];
        private int _bufferPos;
        private int _bufferLen;

        public MessageTransport(Stream input, Stream output, Logger log)
        {
            _input = input ?? throw new ArgumentNullException(nameof(input));
            _output = output ?? throw new ArgumentNullException(nameof(output));
            _log = log;
        }

        /// <summary>Reads the next message body, or returns null at end of input.</summary>
        public byte[] Read()
        {
            int contentLength = -1;
            while (true)
            {
                var line = ReadHeaderLine();
                if (line == null) return null;
                if (line.Length == 0)
                {
                    if (contentLength >= 0) break;
                    continue; // stray blank line between messages
                }

                int colon = line.IndexOf(':');
                if (colon <= 0)
                {
                    _log.Warn($"Ignoring malformed header line: {line}");
                    continue;
                }

                var name = line.Substring(0, colon).Trim();
                var value = line.Substring(colon + 1).Trim();
                if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out contentLength) || contentLength > MaxContentLength)
                    {
                        _log.Warn($"Ignoring invalid Content-Length: {value}");
                        contentLength = -1;
                    }
                }
                // Content-Type and unknown headers are ignored: the body is always UTF-8 JSON.
            }

            var body = new byte[contentLength];
            return ReadExactly(body) ? body : null;
        }

        public void Write(ReadOnlySpan<byte> body)
        {
            var header = Encoding.ASCII.GetBytes("Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n");
            lock (_writeGate)
            {
                _output.Write(header, 0, header.Length);
                _output.Write(body);
                _output.Flush();
            }
        }

        private string ReadHeaderLine()
        {
            var sb = new StringBuilder();
            while (true)
            {
                int b = ReadByte();
                if (b < 0) return null; // end of input, possibly mid-line: nothing usable follows
                if (b == '\n')
                {
                    if (sb.Length > 0 && sb[sb.Length - 1] == '\r') sb.Length--;
                    return sb.ToString();
                }
                if (sb.Length < MaxHeaderLineLength) sb.Append((char)b);
            }
        }

        private int ReadByte()
        {
            if (_bufferPos == _bufferLen && !Fill()) return -1;
            return _buffer[_bufferPos++];
        }

        private bool Fill()
        {
            _bufferPos = 0;
            _bufferLen = _input.Read(_buffer, 0, _buffer.Length);
            if (_bufferLen > 0) return true;
            _bufferLen = 0;
            return false;
        }

        private bool ReadExactly(byte[] target)
        {
            int filled = 0;
            int buffered = Math.Min(_bufferLen - _bufferPos, target.Length);
            if (buffered > 0)
            {
                Buffer.BlockCopy(_buffer, _bufferPos, target, 0, buffered);
                _bufferPos += buffered;
                filled = buffered;
            }
            while (filled < target.Length)
            {
                int n = _input.Read(target, filled, target.Length - filled);
                if (n <= 0) return false;
                filled += n;
            }
            return true;
        }
    }
}
