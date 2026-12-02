using AlphaId.Radius.Eap;
using Xunit;

namespace AlphaId.Radius.Tests;

/// <summary>
/// PEAP 协议层 TLS 分片（RFC 2716）与重组测试。
/// </summary>
public class PeapFragmentationTest
{
    /// <summary>
    /// 构造一个完整的 EAP-Request/PEAP 报文（Type + Flags + TLS 数据）。
    /// </summary>
    private static byte[] BuildPeapEapMessage(byte[] tlsData)
    {
        var result = new byte[6 + tlsData.Length];
        result[0] = EapMessage.CodeRequest;
        result[1] = 7; // 任意标识符
        int length = result.Length;
        result[2] = (byte)(length >> 8);
        result[3] = (byte)(length & 0xFF);
        result[4] = EapMessage.TypePeap;
        result[5] = 0x00; // 原报文 flags（分片时会被重写）
        tlsData.CopyTo(result, 6);
        return result;
    }

    [Fact]
    public void NeedsFragmentation_SmallPayload_ReturnsFalse()
    {
        byte[] small = BuildPeapEapMessage(new byte[100]);
        Assert.False(PeapFragmentation.NeedsFragmentation(small));
    }

    [Fact]
    public void NeedsFragmentation_LargePayload_ReturnsTrue()
    {
        byte[] large = BuildPeapEapMessage(new byte[PeapFragmentation.FragmentPayloadBudget + 1]);
        Assert.True(PeapFragmentation.NeedsFragmentation(large));
    }

    [Fact]
    public void Fragment_LargePayload_ProducesMultipleFragments_WithCorrectFlags()
    {
        // 构造 3.5 倍预算的 TLS 数据 → 应产生 4 个分片（3 个满片 + 1 个尾片）。
        int total = PeapFragmentation.FragmentPayloadBudget * 3 + 500;
        var tlsData = new byte[total];
        for (int i = 0; i < total; i++)
            tlsData[i] = (byte)(i & 0xFF);

        byte[] eap = BuildPeapEapMessage(tlsData);
        IReadOnlyList<byte[]> fragments = PeapFragmentation.Fragment(eap);

        Assert.Equal(4, fragments.Count);

        // 首片：L|M 位 + 4 字节长度字段。
        Assert.Equal(EapMessage.TypePeap, fragments[0][4]);
        Assert.Equal(PeapFragmentation.FlagLengthIncluded | PeapFragmentation.FlagMoreFragments, fragments[0][5]);
        int declaredLength = (fragments[0][6] << 24) | (fragments[0][7] << 16) | (fragments[0][8] << 8) | fragments[0][9];
        Assert.Equal(total, declaredLength);

        // 中间片：仅 M 位，无长度字段。
        Assert.Equal(PeapFragmentation.FlagMoreFragments, fragments[1][5]);
        Assert.Equal(PeapFragmentation.FlagMoreFragments, fragments[2][5]);

        // 末片：无 L/M 位。
        Assert.Equal(0x00, fragments[3][5]);
    }

    [Fact]
    public void Reassembler_RoundTripsFragments_ToOriginalTlsData()
    {
        int total = PeapFragmentation.FragmentPayloadBudget * 2 + 333;
        var tlsData = new byte[total];
        for (int i = 0; i < total; i++)
            tlsData[i] = (byte)(i * 31 & 0xFF);

        byte[] eap = BuildPeapEapMessage(tlsData);
        IReadOnlyList<byte[]> fragments = PeapFragmentation.Fragment(eap);

        var reassembler = new PeapFragmentation.Reassembler();
        byte[]? assembled = null;
        foreach (byte[] fragment in fragments)
        {
            if (reassembler.TryAppend(fragment, out byte[] result))
            {
                assembled = result;
                break;
            }
        }

        Assert.NotNull(assembled);
        // 重组产物是完整 EAP 报文，其 PEAP 载荷（index 6 起）应等于原始 TLS 数据。
        Assert.Equal(EapMessage.CodeRequest, assembled![0]);
        Assert.Equal(EapMessage.TypePeap, assembled[4]);
        Assert.Equal(0x00, assembled[5]); // flags 归零
        Assert.Equal(tlsData, assembled.AsSpan(6).ToArray());
    }

    [Fact]
    public void Reassembler_SingleUnfragmentedMessage_ReturnsPayloadDirectly()
    {
        var tlsData = new byte[200];
        for (int i = 0; i < tlsData.Length; i++)
            tlsData[i] = (byte)i;

        byte[] eap = BuildPeapEapMessage(tlsData); // flags=0，无 L/M 位

        var reassembler = new PeapFragmentation.Reassembler();
        bool complete = reassembler.TryAppend(eap, out byte[] assembled);

        Assert.True(complete);
        Assert.Equal(eap, assembled); // 无分片时原样返回
    }

    [Fact]
    public void Fragment_NonPeapMessage_ReturnsSingleElement()
    {
        // 非 PEAP 报文（如 Identity）不参与分片，原样返回。
        byte[] identity = EapMessage.Build(EapMessage.CodeRequest, 1, [EapMessage.TypeIdentity]);
        IReadOnlyList<byte[]> fragments = PeapFragmentation.Fragment(identity);

        Assert.Single(fragments);
        Assert.Equal(identity, fragments[0]);
    }

    [Fact]
    public void Reassembler_LengthMismatch_Throws()
    {
        // 手工构造一个非法分片序列：首片声明总长 200 字节（L 位），
        // 但紧随其后的「末片」（M 位已清除）只携带 100 字节，累计 100 < 声明 200，
        // 应在 M 位清除时抛长度不符异常。
        var reassembler = new PeapFragmentation.Reassembler();

        // 首片：L 位 + 声明长度 200 + 100 字节数据（无 M 位，故意让重组在首片后即「收尾」）。
        var firstFragment = new byte[4 + 1 + 1 + 4 + 100];
        firstFragment[0] = EapMessage.CodeRequest;
        firstFragment[1] = 1;
        int firstLen = firstFragment.Length;
        firstFragment[2] = (byte)(firstLen >> 8);
        firstFragment[3] = (byte)(firstLen & 0xFF);
        firstFragment[4] = EapMessage.TypePeap;
        firstFragment[5] = PeapFragmentation.FlagLengthIncluded; // 仅 L 位，无 M 位
        firstFragment[6] = 0x00; // 总长度高字节
        firstFragment[7] = 0x00;
        firstFragment[8] = 0x00;
        firstFragment[9] = 200;  // 声明总长 200

        // 首片后无 M 位 → 立即「收尾」，但实收 100 < 声明 200，应抛异常。
        Assert.Throws<EapFormatException>(() => reassembler.TryAppend(firstFragment, out _));
    }
}
