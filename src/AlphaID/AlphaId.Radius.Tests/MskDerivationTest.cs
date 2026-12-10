using AlphaId.Radius.Authentication;
using Xunit;

namespace AlphaId.Radius.Tests;

public class MskDerivationTest
{
    [Fact]
    public void DeriveKeyMaterial_MatchesIndependentImplementation()
    {
        // 确定性输入：master_secret = 0..47，client_random = 0..31，server_random = 32..63。
        // 期望值由独立的 Python 实现（P_SHA256）交叉计算得到，锚定 C# 的 PRF 拼接顺序。
        byte[] masterSecret = Enumerable.Range(0, 48).Select(i => (byte)i).ToArray();
        byte[] clientRandom = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        byte[] serverRandom = Enumerable.Range(32, 32).Select(i => (byte)i).ToArray();

        byte[] keyMaterial = MskDerivation.DeriveKeyMaterial(masterSecret, clientRandom, serverRandom);

        Assert.Equal(128, keyMaterial.Length);
        // Python 独立计算的 Key_Material 前 64 字节。
        Assert.Equal(
            "46C24A4F8BDD3F709CCD6141473C85F8DB012CBF595B04BC1D2620E12B2E7604" +
            "4FA9AEF1078B442C2F4DA71029DC6C8D2AAA9850F8B8F12718551015A06A20E1",
            Convert.ToHexString(keyMaterial.AsSpan(0, 64)));
    }

    [Fact]
    public void SplitServerMppeKeys_UsesRfc5216ServerPerspective()
    {
        // 构造已知的 128 字节 Key_Material（字节 0..127）。
        byte[] keyMaterial = Enumerable.Range(0, 128).Select(i => (byte)i).ToArray();

        (byte[] sendKey, byte[] recvKey) = MskDerivation.SplitServerMppeKeys(keyMaterial);

        Assert.Equal(32, sendKey.Length);
        Assert.Equal(32, recvKey.Length);
        // 服务器视角：Recv-Key = 前 32 字节，Send-Key = 后 32 字节（[MS-PEAP] §3.1.5.7）。
        Assert.Equal(Enumerable.Range(32, 32).Select(i => (byte)i).ToArray(), sendKey);
        Assert.Equal(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray(), recvKey);
    }
}
