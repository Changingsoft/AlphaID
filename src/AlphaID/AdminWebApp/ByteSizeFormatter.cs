using System.Globalization;

namespace AdminWebApp;

/// <summary>
/// 字节用量格式化：按 1024 进制自适应选择 B / kB / MB / GB / TB，最多保留两位小数（去掉末尾的 0）。
/// </summary>
/// <remarks>
/// <para>
/// 例：<c>1023</c> → <c>1023 B</c>；<c>1536</c> → <c>1.5 kB</c>；<c>1572864</c> → <c>1.5 MB</c>；
/// <c>1073741824</c> → <c>1 GB</c>。
/// </para>
/// <para>
/// 四舍五入到两位小数后若达到 1024（如 1048575 B → 1023.999 kB），进位到下一单位，避免出现 <c>1024 kB</c>。
/// </para>
/// </remarks>
public static class ByteSizeFormatter
{
    private static readonly string[] Units = ["B", "kB", "MB", "GB", "TB"];

    /// <summary>
    /// 格式化字节数。
    /// </summary>
    /// <param name="bytes">字节数；负数按 0 处理。</param>
    public static string Format(long bytes)
    {
        if (bytes <= 0)
            return "0 B";

        if (bytes < 1024)
            return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");

        double value = bytes;
        int unitIndex = 0;
        while (value >= 1024 && unitIndex < Units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        double rounded = Math.Round(value, 2, MidpointRounding.AwayFromZero);
        if (rounded >= 1024 && unitIndex < Units.Length - 1)
        {
            rounded /= 1024;
            unitIndex++;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{rounded:0.##} {Units[unitIndex]}");
    }

    /// <summary>
    /// 格式化可空字节数；<c>null</c> 返回 <c>-</c>。
    /// </summary>
    public static string Format(long? bytes) => bytes.HasValue ? Format(bytes.Value) : "-";
}
