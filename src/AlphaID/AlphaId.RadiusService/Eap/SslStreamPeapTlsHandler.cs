using AlphaId.Radius.Authentication;
using AlphaId.Radius.Eap;
using AlphaId.RadiusService.Security;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace AlphaId.RadiusService.Eap;

/// <summary>
/// 基于 <see cref="SslStream"/> 的 PEAP TLS 隧道处理器。
/// </summary>
/// <remarks>
/// PEAP 的 TLS 握手数据在 RADIUS 的 EAP 消息中传递（UDP 无连接），
/// 因此使用内存流桥接 <see cref="SslStream"/> 的读写：
/// <list type="bullet">
///   <item>服务器发送的握手数据（TLS ServerHello 等）写入内存流，再取出作为 EAP 响应。</item>
///   <item>客户端发来的握手数据（TLS ClientHello 等）写入内存流，由 <see cref="SslStream"/> 读取。</item>
/// </list>
/// </remarks>
public sealed class SslStreamPeapTlsHandler : IPeapTlsHandler
{
    private readonly ICertificateProvider _certificateProvider;
    private readonly MemoryStream _serverToClient = new();
    private readonly MemoryStream _clientToServer = new();
    private SslStream? _sslStream;
    private bool _handshakeComplete;
    private bool _innerSuccess;

    public SslStreamPeapTlsHandler(ICertificateProvider certificateProvider)
    {
        _certificateProvider = certificateProvider;
    }

    public bool IsHandshakeComplete => _handshakeComplete;

    public bool IsInnerAuthenticationSuccessful => _innerSuccess;

    public byte[] StartHandshake()
    {
        X509Certificate2 certificate = _certificateProvider.GetServerCertificateAsync().GetAwaiter().GetResult();
        _sslStream = new SslStream(
            new DuplexReadWriteStream(_clientToServer, _serverToClient),
            leaveInnerStreamOpen: false);

        // 启动 TLS 握手（作为服务器），后续握手数据通过 ProcessHandshake 逐步推进。
        _sslStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = certificate,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            ClientCertificateRequired = false,
        }).GetAwaiter().GetResult();

        _handshakeComplete = true;
        return DrainServerOutput();
    }

    public byte[] ProcessHandshake(ReadOnlySpan<byte> data)
    {
        // 将客户端握手数据写入，触发 SslStream 读取。
        _clientToServer.Write(data);
        _clientToServer.Flush();

        // 读取服务器产生的握手响应。
        return DrainServerOutput();
    }

    public byte[] StartInnerAuthentication()
    {
        // 隧道建立后，发起内层 MS-CHAPv2 挑战（这里简化为返回一个内层 EAP 请求）。
        // 实际内层认证的完整挑战-响应由上层（PeapStateMachine 与 MsChapV2Authenticator）协同完成。
        byte[] innerRequest = EapMessage.Build(EapMessage.CodeRequest, 2, [EapMessage.TypeMsChapV2]);
        WriteInner(innerRequest);
        return DrainServerOutput();
    }

    public byte[] FinishInnerAuthentication()
    {
        byte[] innerResult = EapMessage.Build(
            _innerSuccess ? EapMessage.CodeSuccess : EapMessage.CodeFailure,
            3);
        WriteInner(innerResult);
        return DrainServerOutput();
    }

    /// <summary>
    /// 设置内层认证结果（由上层在验证 MS-CHAPv2 响应后调用）。
    /// </summary>
    public void SetInnerAuthenticationResult(bool success)
    {
        _innerSuccess = success;
    }

    private void WriteInner(byte[] data)
    {
        _sslStream?.Write(data);
        _sslStream?.Flush();
    }

    /// <summary>
    /// 取出服务器侧产生的、尚未发送给客户端的 TLS/隧道数据。
    /// </summary>
    private byte[] DrainServerOutput()
    {
        if (_sslStream == null)
            return [];

        byte[] buffer = new byte[_serverToClient.Length];
        _serverToClient.Position = 0;
        _ = _serverToClient.Read(buffer);
        _serverToClient.SetLength(0);
        return buffer;
    }

    /// <summary>
    /// 把两个独立的内存流组合成一个双向流，供 <see cref="SslStream"/> 使用。
    /// </summary>
    private sealed class DuplexReadWriteStream(Stream readStream, Stream writeStream) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() => writeStream.Flush();

        public override int Read(byte[] buffer, int offset, int count) => readStream.Read(buffer, offset, count);

        public override int ReadByte() => readStream.ReadByte();

        public override void Write(byte[] buffer, int offset, int count) => writeStream.Write(buffer, offset, count);

        public override void WriteByte(byte value) => writeStream.WriteByte(value);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => readStream.ReadAsync(buffer, offset, count, cancellationToken);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => readStream.ReadAsync(buffer, cancellationToken);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => writeStream.WriteAsync(buffer, offset, count, cancellationToken);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            => writeStream.WriteAsync(buffer, cancellationToken);

        public override Task FlushAsync(CancellationToken cancellationToken) => writeStream.FlushAsync(cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
