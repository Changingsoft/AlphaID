using AlphaId.Radius.Authentication;
using AlphaId.Radius.Eap;
using Xunit;

namespace AlphaId.Radius.Tests;

public class PeapStateMachineTest
{
    private sealed class StubTlsHandler : IPeapTlsHandler
    {
        public byte[] StartHandshake() => [0x16, 0x03, 0x03]; // 简化 TLS ServerHello。

        public byte[] ProcessHandshake(ReadOnlySpan<byte> data)
        {
            HandshakeRounds++;
            // 模拟：第二轮即完成握手。
            if (HandshakeRounds >= 1)
                IsHandshakeComplete = true;
            return [0x16, 0x03, 0x03, 0x01];
        }

        public int HandshakeRounds { get; private set; }

        public bool IsHandshakeComplete { get; private set; }

        public byte[]? LastInnerWrite { get; private set; }

        public void WriteInner(byte[] plaintext)
        {
            LastInnerWrite = plaintext;
        }

        public byte[] ReadInner(ReadOnlySpan<byte> ciphertext)
        {
            // 模拟：返回隧道内 EAP-Identity 响应。MS-PEAP §3.1.5.6 规定内层报文被「压缩」——
            // 移除 Code/Identifier/Length，直接以 Type 开头（wpa_supplicant 即如此）。
            // 状态机负责解压还原，故此处只回 Type + 用户名。
            return [EapMessage.TypeIdentity, (byte)'u'];
        }

        public byte[] DrainServerOutput() => [0x17, 0x03, 0x03]; // 模拟 TLS 记录。

        public void SetInnerAuthenticationResult(bool success)
        {
        }

        public byte[]? GetMsk() => null;
    }

    [Fact]
    public void Start_ReturnsIdentityRequest()
    {
        var machine = new PeapStateMachine(new StubTlsHandler());

        byte[] first = machine.Start();

        Assert.Equal(PeapState.Identity, machine.State);
        EapMessage.Header header = EapMessage.ParseHeader(first);
        Assert.Equal(EapMessage.CodeRequest, header.Code);
        Assert.Equal(EapMessage.TypeIdentity, first[4]);
    }

    [Fact]
    public async Task ProcessIdentityResponse_AdvancesToPeapVersion()
    {
        var machine = new PeapStateMachine(new StubTlsHandler());
        machine.Start();

        // 客户端回 EAP-Response/Identity（用户名 "alice"）。
        byte[] response = EapMessage.Build(EapMessage.CodeResponse, 0,
            [EapMessage.TypeIdentity, (byte)'a', (byte)'l', (byte)'i', (byte)'c', (byte)'e']);

        byte[] next = (await machine.ProcessResponseAsync(response))!;

        Assert.Equal(PeapState.PeapVersion, machine.State);
        Assert.Equal("alice", machine.UserName);
        // 下一个应是 EAP-Request/PEAP（版本协商）。
        Assert.Equal(EapMessage.TypePeap, next[4]);
    }

    [Fact]
    public async Task ProcessPeapVersion_AdvancesToTlsHandshake()
    {
        var machine = new PeapStateMachine(new StubTlsHandler());
        machine.Start();
        await machine.ProcessResponseAsync(EapMessage.Build(EapMessage.CodeResponse, 0,
            [EapMessage.TypeIdentity, (byte)'u']));

        // 客户端回 EAP-Response/PEAP（版本）。
        byte[] versionResponse = EapMessage.Build(EapMessage.CodeResponse, 1,
            [EapMessage.TypePeap, 0x00]);

        byte[] next = (await machine.ProcessResponseAsync(versionResponse))!;

        Assert.Equal(PeapState.TlsHandshake, machine.State);
        // 下一个应是 EAP-Request/PEAP（TLS 握手数据）。
        Assert.Equal(EapMessage.TypePeap, next[4]);
    }

    [Fact]
    public async Task ProcessPeapVersion_WithV1_ReturnsFailureAndTerminates()
    {
        var machine = new PeapStateMachine(new StubTlsHandler());
        machine.Start();
        await machine.ProcessResponseAsync(EapMessage.Build(EapMessage.CodeResponse, 0, [EapMessage.TypeIdentity, (byte)'u']));

        // 客户端提出 PEAP v1（flags 低 2 位 = 0b01）。
        byte[] versionResponse = EapMessage.Build(EapMessage.CodeResponse, 1,
            [EapMessage.TypePeap, 0x01]);

        byte[] next = (await machine.ProcessResponseAsync(versionResponse))!;

        Assert.Equal(EapMessage.CodeFailure, next[0]);
        Assert.Equal(PeapState.Failure, machine.State);
    }

    [Fact]
    public async Task ProcessPeapVersion_WithHigherVersion_ReturnsFailure()
    {
        var machine = new PeapStateMachine(new StubTlsHandler());
        machine.Start();
        await machine.ProcessResponseAsync(EapMessage.Build(EapMessage.CodeResponse, 0, [EapMessage.TypeIdentity, (byte)'u']));

        // 客户端提出未知更高版本（flags 低 2 位 = 0b10）。
        byte[] versionResponse = EapMessage.Build(EapMessage.CodeResponse, 1,
            [EapMessage.TypePeap, 0x02]);

        byte[] next = (await machine.ProcessResponseAsync(versionResponse))!;

        Assert.Equal(EapMessage.CodeFailure, next[0]);
        Assert.Equal(PeapState.Failure, machine.State);
    }

    [Fact]
    public async Task ProcessPeapVersion_WithEmptyData_ReturnsFailure()
    {
        var machine = new PeapStateMachine(new StubTlsHandler());
        machine.Start();
        await machine.ProcessResponseAsync(EapMessage.Build(EapMessage.CodeResponse, 0, [EapMessage.TypeIdentity, (byte)'u']));

        // 客户端回应 PEAP 类型但无 flags 字节（数据为空）。
        byte[] versionResponse = EapMessage.Build(EapMessage.CodeResponse, 1, [EapMessage.TypePeap]);

        byte[] next = (await machine.ProcessResponseAsync(versionResponse))!;

        Assert.Equal(EapMessage.CodeFailure, next[0]);
    }

    [Fact]
    public async Task ProcessPeapVersion_WithNonPeapType_ReturnsFailure()
    {
        var machine = new PeapStateMachine(new StubTlsHandler());
        machine.Start();
        await machine.ProcessResponseAsync(EapMessage.Build(EapMessage.CodeResponse, 0, [EapMessage.TypeIdentity, (byte)'u']));

        // 客户端在版本协商阶段回了一个非 PEAP 类型。
        byte[] versionResponse = EapMessage.Build(EapMessage.CodeResponse, 1, [EapMessage.TypeIdentity]);

        byte[] next = (await machine.ProcessResponseAsync(versionResponse))!;

        Assert.Equal(EapMessage.CodeFailure, next[0]);
    }

    [Fact]
    public async Task ProcessTlsHandshake_WhenComplete_AdvancesToHandshakeCompleteAwaitingAck()
    {
        var handler = new StubTlsHandler();
        var machine = new PeapStateMachine(handler);
        machine.Start();
        await machine.ProcessResponseAsync(EapMessage.Build(EapMessage.CodeResponse, 0, [EapMessage.TypeIdentity, (byte)'u']));
        await machine.ProcessResponseAsync(EapMessage.Build(EapMessage.CodeResponse, 1, [EapMessage.TypePeap, 0x00]));

        // 客户端回 TLS 握手数据。
        byte[] tlsResponse = EapMessage.Build(EapMessage.CodeResponse, 2, [EapMessage.TypePeap, 0x16]);

        byte[] next = (await machine.ProcessResponseAsync(tlsResponse))!;

        // 握手完成后，服务器只发 Finished，进入 AwaitingAck（等待客户端空确认），
        // 而非立即进入 InnerIdentity（PEAP 标准两阶段时序）。
        Assert.Equal(PeapState.HandshakeCompleteAwaitingAck, machine.State);
        Assert.True(handler.IsHandshakeComplete);
    }

    [Fact]
    public async Task ProcessEmptyAck_AfterHandshake_AdvancesToInnerIdentity()
    {
        var handler = new StubTlsHandler();
        var machine = new PeapStateMachine(handler);
        machine.Start();
        await machine.ProcessResponseAsync(EapMessage.Build(EapMessage.CodeResponse, 0, [EapMessage.TypeIdentity, (byte)'u']));
        await machine.ProcessResponseAsync(EapMessage.Build(EapMessage.CodeResponse, 1, [EapMessage.TypePeap, 0x00]));

        // 客户端回 TLS 握手数据 → 进入 AwaitingAck。
        byte[] tlsResponse = EapMessage.Build(EapMessage.CodeResponse, 2, [EapMessage.TypePeap, 0x16]);
        await machine.ProcessResponseAsync(tlsResponse);

        // 客户端回空确认（EAP-Response/PEAP，flags=0、无 TLS 负载），回显服务器 Finished 那轮的 id=2。
        byte[] emptyAck = EapMessage.Build(EapMessage.CodeResponse, 2, [EapMessage.TypePeap, 0x00]);
        byte[] next = (await machine.ProcessResponseAsync(emptyAck))!;

        Assert.Equal(PeapState.InnerIdentity, machine.State);
    }

    [Fact]
    public void CompleteInnerAuthentication_Success_ReturnsEapSuccess()
    {
        var machine = new PeapStateMachine(new StubTlsHandler());

        byte[] final = machine.CompleteInnerAuthentication(true);

        Assert.Equal(PeapState.Success, machine.State);
        Assert.Equal(EapMessage.CodeSuccess, final[0]);
    }

    [Fact]
    public void CompleteInnerAuthentication_Failure_ReturnsEapFailure()
    {
        var machine = new PeapStateMachine(new StubTlsHandler());

        byte[] final = machine.CompleteInnerAuthentication(false);

        Assert.Equal(PeapState.Failure, machine.State);
        Assert.Equal(EapMessage.CodeFailure, final[0]);
    }

    [Fact]
    public async Task ProcessResponse_FirstPacketAcceptsArbitraryIdentifier()
    {
        // 客户端主动发起 EAP（如 Cisco 2960 透传的首个 EAP-Response/Identity），
        // 起始 id 为 1 而非 0。状态机未发出任何请求，应接受任意 id 作为会话基准，
        // 而非误判「标识符不匹配」回 EAP-Failure。
        var machine = new PeapStateMachine(new StubTlsHandler());

        byte[] response = EapMessage.Build(EapMessage.CodeResponse, 1,
            [EapMessage.TypeIdentity, (byte)'l', (byte)'i', (byte)'u', (byte)'b', (byte)'e', (byte)'i']);

        byte[] next = (await machine.ProcessResponseAsync(response))!;

        Assert.Equal(PeapState.PeapVersion, machine.State);
        Assert.Equal("liubei", machine.UserName);
        Assert.Equal(EapMessage.TypePeap, next[4]);
        // 会话基准基于首包 id=1，下一个请求 id 应为 2。
        Assert.Equal(2, next[1]);
    }

    [Fact]
    public async Task ProcessResponse_WithMismatchedIdentifier_ReturnsFailure()
    {
        var machine = new PeapStateMachine(new StubTlsHandler());
        machine.Start(); // 发出 id=0 的 Identity 请求

        // 客户端回显错误的标识符（id=7），应返回 EAP-Failure。
        byte[] response = EapMessage.Build(EapMessage.CodeResponse, 7,
            [EapMessage.TypeIdentity, (byte)'a']);

        byte[] next = (await machine.ProcessResponseAsync(response))!;

        Assert.Equal(EapMessage.CodeFailure, next[0]);
        Assert.Equal(PeapState.Identity, machine.State); // 状态不推进
    }

    [Fact]
    public async Task ProcessResponse_IdentifiersIncrementAcrossRounds()
    {
        var machine = new PeapStateMachine(new StubTlsHandler());
        byte[] start = machine.Start();
        Assert.Equal(0, start[1]); // 首个请求 id=0

        // 每轮响应的标识符必须递增。
        byte[] r1 = (await machine.ProcessResponseAsync(EapMessage.Build(EapMessage.CodeResponse, 0, [EapMessage.TypeIdentity, (byte)'u'])))!;
        Assert.Equal(1, r1[1]);

        byte[] r2 = (await machine.ProcessResponseAsync(EapMessage.Build(EapMessage.CodeResponse, 1, [EapMessage.TypePeap, 0x00])))!;
        Assert.Equal(2, r2[1]);
    }

    [Fact]
    public void ExtractResponse_ReconstructsStandard50ByteResponse_WithIdent()
    {
        // 构造隧道内 EAP-MSCHAPv2 响应报文（RFC 2759 附录 A）：
        //   Code + Identifier + Length(2) + Type(26) + OpCode(2) + MSCHAPv2-ID + MS-Length(2) + Value-Size(1) + Value(49)
        byte ident = 0x2A;
        // RFC 2759 附录 A 内层 Value 布局：PeerChallenge[0..15] + Reserved[16..23] + NTResponse[24..47] + Flags[48]。
        byte[] value = new byte[49];
        value[0] = 0x10;                                    // Peer-Challenge[0]
        value[15] = 0x20;                                   // Peer-Challenge[15]
        value[16] = 0x00;                                   // Reserved[0]
        value[23] = 0x00;                                   // Reserved[7]
        value[24] = 0x33;                                   // NT-Response[0]
        value[47] = 0x44;                                   // NT-Response[23]
        value[48] = 0x01;                                   // Flags（末尾）

        byte[] payload = new byte[6 + 49];
        payload[0] = EapMessage.TypeMsChapV2;               // Type
        payload[1] = 0x02;                                  // OpCode = Response
        payload[2] = ident;                                 // MSCHAPv2-ID
        payload[3] = 0x00;                                  // MS-Length 高字节
        payload[4] = 0x36;                                  // MS-Length 低字节（=54）
        payload[5] = 49;                                    // Value-Size
        value.CopyTo(payload, 6);

        byte[] innerResponse = EapMessage.Build(EapMessage.CodeResponse, 1, payload);

        byte[] extracted = MsChapV2.ExtractResponse(innerResponse);

        // 应产出 50 字节标准 Ms-Chap2-Response：Ident + Flags + PeerChallenge + Reserved + NTResponse。
        Assert.Equal(50, extracted.Length);
        Assert.Equal(ident, extracted[0]);                  // Ident 取自 MSCHAPv2-ID
        Assert.Equal(0x01, extracted[1]);                   // Flags 对齐到 [1]
        Assert.Equal(0x10, extracted[2]);                   // Peer-Challenge[0] 对齐到 [2]
        Assert.Equal(0x20, extracted[17]);                  // Peer-Challenge[15] 对齐到 [17]
        Assert.Equal(0x33, extracted[26]);                  // NT-Response[0] 对齐到 [26]
        Assert.Equal(0x44, extracted[49]);                  // NT-Response[23] 对齐到 [49]
    }

    [Fact]
    public void ExtractResponse_ThenParseResponse_AlignsWithSingleRoundParsing()
    {
        // 验证内层提取的响应经公共 ParseResponse 解析后，PeerChallenge/NTResponse 与
        // 单轮侧（RFC 2548 布局）完全一致，避免两处偏移漂移。
        byte ident = 0x0B;
        byte[] value = new byte[49];
        byte[] peerChallenge = Enumerable.Range(0, 16).Select(i => (byte)(0xA0 + i)).ToArray();
        byte[] ntResponse = Enumerable.Range(0, 24).Select(i => (byte)(0xC0 + i)).ToArray();
        // RFC 2759 附录 A 内层 Value 布局：PeerChallenge[0..15], Reserved[16..23], NTResponse[24..47], Flags[48]。
        peerChallenge.CopyTo(value, 0);
        ntResponse.CopyTo(value, 24);

        byte[] payload = new byte[6 + 49];
        payload[0] = EapMessage.TypeMsChapV2;
        payload[1] = 0x02;                                  // Response
        payload[2] = ident;                                 // MSCHAPv2-ID
        payload[3] = 0x00;
        payload[4] = 0x36;
        payload[5] = 49;
        value.CopyTo(payload, 6);

        byte[] innerResponse = EapMessage.Build(EapMessage.CodeResponse, 1, payload);
        byte[] extracted = MsChapV2.ExtractResponse(innerResponse);

        // 公共解析。
        (byte[] parsedPeerChallenge, byte[] parsedNtResponse) = MsChapV2.ParseResponse(extracted);

        Assert.Equal(peerChallenge, parsedPeerChallenge);
        Assert.Equal(ntResponse, parsedNtResponse);
    }
}
