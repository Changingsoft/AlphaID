using Xunit;

namespace IdSubjects.Tests;

/// <summary>
/// 针对 <see cref="NtHash"/> 的单元测试。
/// 测试向量来源于公开的 RFC / 密码学资料，用于校验 MD4 与 NT-Hash 派生的正确性。
/// </summary>
public class NtHashTest
{
    /// <summary>
    /// 校验 NT-Hash 使用 RFC 1320 附录中的已知 MD4 测试向量。
    /// 由于空密码的 UTF-16LE 编码为空字节序列，其 NT-Hash 等价于空消息的 MD4。
    /// </summary>
    [Theory]
    // 空密码：MD4("") = 31d6cfe0d16ae931b73c59d7e0c089c0
    [InlineData("", "31d6cfe0d16ae931b73c59d7e0c089c0")]
    // "password"：广泛使用的 NT-Hash 已知值。
    [InlineData("password", "8846f7eaee8fb117ad06bdd830b7586c")]
    public void Compute_ShouldReturnExpectedNtHash(string password, string expected)
    {
        string actual = NtHash.Compute(password);
        Assert.Equal(expected, actual);
    }

    /// <summary>
    /// NT-Hash 结果应始终为 32 位十六进制小写字符串。
    /// </summary>
    [Fact]
    public void Compute_ShouldReturnLowercaseHex32()
    {
        string hash = NtHash.Compute("some-password");
        Assert.Equal(32, hash.Length);
        Assert.Matches("^[0-9a-f]{32}$", hash);
    }

    /// <summary>
    /// 相同密码应产生一致的哈希，不同密码应产生不同的哈希。
    /// </summary>
    [Fact]
    public void Compute_ShouldBeDeterministicAndDistinct()
    {
        string a1 = NtHash.Compute("hello");
        string a2 = NtHash.Compute("hello");
        string b = NtHash.Compute("world");

        Assert.Equal(a1, a2);
        Assert.NotEqual(a1, b);
    }

    /// <summary>
    /// null 密码应抛出 ArgumentNullException。
    /// </summary>
    [Fact]
    public void Compute_NullPassword_ShouldThrow()
    {
        Assert.Throws<ArgumentNullException>(() => NtHash.Compute(null!));
    }
}
