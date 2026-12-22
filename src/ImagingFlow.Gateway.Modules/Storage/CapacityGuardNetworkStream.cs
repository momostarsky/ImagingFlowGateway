using FellowOakDicom.Network;

namespace ImagingFlow.Gateway.Storage;

/// <summary>
/// Wraps the DICOM network stream and periodically checks live capacity while reading incoming data.
/// Throws <see cref="IOException"/> on breach so fo-dicom aborts the association instead of returning success.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Naming",
    "CA1711:Identifiers should not have incorrect suffix",
    Justification = "The type implements fo-dicom INetworkStream wrapper naming required by the M2-T4 plan.")]
public sealed class CapacityGuardNetworkStream : INetworkStream
{
    private readonly INetworkStream _inner;
    private readonly IReceiveCapacityGuard _guard;
    private readonly long _checkChunkBytes;
    private CapacityGuardStream? _guardedStream;

    public CapacityGuardNetworkStream(INetworkStream inner, IReceiveCapacityGuard guard, long checkChunkBytes)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _guard = guard ?? throw new ArgumentNullException(nameof(guard));
        if (checkChunkBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(checkChunkBytes), "Check chunk size must be positive.");
        }

        _checkChunkBytes = checkChunkBytes;
    }

    public string? AbortReasonCode { get; private set; }

    public string RemoteHost => _inner.RemoteHost;

    public string LocalHost => _inner.LocalHost;

    public int RemotePort => _inner.RemotePort;

    public int LocalPort => _inner.LocalPort;

    public Stream AsStream() => _guardedStream ??= new CapacityGuardStream(_inner.AsStream(), this, _guard, _checkChunkBytes);

    public void Dispose()
    {
        _guardedStream?.Dispose();
        _inner.Dispose();
    }

    private void MarkAborted(string? errorCode) => AbortReasonCode ??= errorCode;

    private sealed class CapacityGuardStream : Stream
    {
        private readonly Stream _inner;
        private readonly CapacityGuardNetworkStream _owner;
        private readonly IReceiveCapacityGuard _guard;
        private readonly long _checkChunkBytes;
        private long _bytesSinceCheck;

        public CapacityGuardStream(Stream inner, CapacityGuardNetworkStream owner, IReceiveCapacityGuard guard, long checkChunkBytes)
        {
            _inner = inner;
            _owner = owner;
            _guard = guard;
            _checkChunkBytes = checkChunkBytes;
        }

        public override bool CanRead => _inner.CanRead;

        public override bool CanSeek => false;

        public override bool CanWrite => _inner.CanWrite;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => _inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = _inner.Read(buffer, offset, count);
            if (read > 0)
            {
                CheckOrThrowAsync(read, CancellationToken.None).AsTask().GetAwaiter().GetResult();
            }

            return read;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            var read = await _inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
            if (read > 0)
            {
                await CheckOrThrowAsync(read, cancellationToken).ConfigureAwait(false);
            }

            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read > 0)
            {
                await CheckOrThrowAsync(read, cancellationToken).ConfigureAwait(false);
            }

            return read;
        }

        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => _inner.WriteAsync(buffer, offset, count, cancellationToken);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            => _inner.WriteAsync(buffer, cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }

        private async ValueTask CheckOrThrowAsync(int read, CancellationToken cancellationToken)
        {
            _bytesSinceCheck += read;
            if (_bytesSinceCheck < _checkChunkBytes)
            {
                return;
            }

            _bytesSinceCheck %= _checkChunkBytes;
            var check = _guard.Check();
            if (check.Allowed)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(check.ErrorCode))
            {
                _owner.MarkAborted(check.ErrorCode);
            }

            await _guard.ReportAbortAsync(check, cancellationToken).ConfigureAwait(false);
            throw new IOException(
                $"Storage receive capacity guard aborted the association ({check.ErrorCode}): {check.ErrorMessage}");
        }
    }
}
