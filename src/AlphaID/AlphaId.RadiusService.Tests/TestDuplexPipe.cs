namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 桥接流：读来自一个管道，写进入另一个管道。
/// </summary>
/// <remarks>
/// 供 <see cref="SslStream"/> 使用：把「读」接到一个 <see cref="DuplexPipe"/>、「写」接到另一个，
/// 使两个 SslStream 通过一对方向相反的管道双向对接。
/// </remarks>
internal sealed class BridgeStream(DuplexPipe read, DuplexPipe write) : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => read.ReadBlocking(buffer, offset, count);

    public override void Write(byte[] buffer, int offset, int count) => write.Write(buffer, offset, count);

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

/// <summary>
/// 线程安全的字节管道，支持阻塞读与非阻塞的可用量检查。
/// </summary>
/// <remarks>
/// 基于 <see cref="Queue{T}"/> 而非 <see cref="MemoryStream"/>：避免单一 Position 游标在
/// 「读未清空即继续写」时造成的读写游标错乱（大证书多 TLS 记录场景下会丢失/错位数据）。
/// </remarks>
internal sealed class DuplexPipe : IDisposable
{
    private readonly object _lock = new();
    private readonly Queue<byte> _buffer = new();
    private bool _closed;

    public int ReadAvailable(byte[] buffer)
    {
        lock (_lock)
        {
            if (_buffer.Count == 0)
                return 0;

            int toRead = Math.Min(buffer.Length, _buffer.Count);
            for (int i = 0; i < toRead; i++)
                buffer[i] = _buffer.Dequeue();
            return toRead;
        }
    }

    public int ReadBlocking(byte[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            while (_buffer.Count == 0)
            {
                if (_closed)
                    return 0;
                Monitor.Wait(_lock);
            }

            int toRead = Math.Min(count, _buffer.Count);
            for (int i = 0; i < toRead; i++)
                buffer[offset + i] = _buffer.Dequeue();
            return toRead;
        }
    }

    public void Write(byte[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            for (int i = 0; i < count; i++)
                _buffer.Enqueue(buffer[offset + i]);
            Monitor.PulseAll(_lock);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _closed = true;
            Monitor.PulseAll(_lock);
        }
    }
}
