namespace AlphaId.Radius.Eap;

/// <summary>
/// PEAP（Protected EAP，RFC 2716）协议层的 TLS 数据分片与重组。
/// </summary>
/// <remarks>
/// <para>
/// PEAP 在 TLS 记录之上定义了分片机制（RFC 2716 §3.1 的 flags 位），用于当单条 TLS 消息
/// 超过一个 RADIUS 报文（≤ 4096 字节，RFC 2865）的承载能力时，把 TLS 数据拆成多个
/// EAP-Request/Response-PEAP 报文，跨多个 RADIUS Access-Challenge/Access-Request 传输。
/// </para>
/// <para>flags 位定义：</para>
/// <list type="bullet">
///   <item><c>0x80</c>（L，Length included）：首个分片，flags 之后紧跟 4 字节 Message Length。</item>
///   <item><c>0x40</c>（M，More fragments）：本分片之后还有后续分片。</item>
///   <item><c>0x20</c>（S，PEAP Start）：可忽略。</item>
/// </list>
/// <para>
/// 分片顺序：首片 flags=<c>L|M</c>（含 Message Length），中间片 flags=<c>M</c>，末片 flags=<c>0</c>。
/// 接收方按 M 位累积分片，直到 M 位清除，再拼接出完整 TLS 数据。
/// </para>
/// <para>
/// Message Length 语义（RFC 2716 §3.1 / [MS-PEAP] §2.2.2）：L 位后的 4 字节 TLS Message Length
/// 是「未分片 TLS 数据的总长度」，即纯 TLS 数据的字节数（不含 EAP 头、Type、Flags）。
/// 这与 EAP 报文的 Length 字段（含所有头）不同，二者不可混用。
/// </para>
/// </remarks>
public static class PeapFragmentation
{
    /// <summary>L 位：长度包含（首片）。</summary>
    public const byte FlagLengthIncluded = 0x80;

    /// <summary>M 位：还有后续分片。</summary>
    public const byte FlagMoreFragments = 0x40;

    /// <summary>
    /// 单个 RADIUS 报文可安全承载的 PEAP TLS 数据预算（字节）。
    /// </summary>
    /// <remarks>
    /// RADIUS 报文上限 4096 字节，扣除报文头（20）、State 属性（约 2+16~34）、
    /// Message-Authenticator 属性（2+16）、以及分片后每个 253 字节 EAP-Message 属性的 2 字节头，
    /// 保守预留约 1000 字节开销，取 3000 字节的 TLS 载荷预算，避免贴近上限导致编码越界。
    /// </remarks>
    public const int FragmentPayloadBudget = 3000;

    /// <summary>
    /// 判断一个 PEAP EAP 报文是否需要分片（其 PEAP 载荷超过单报文预算）。
    /// </summary>
    /// <param name="eapMessage">完整 EAP-Request/Response-PEAP 报文。</param>
    public static bool NeedsFragmentation(ReadOnlySpan<byte> eapMessage)
    {
        if (eapMessage.Length < 6 || eapMessage[4] != EapMessage.TypePeap)
            return false;

        // PEAP 载荷 = 报文长度 - EAP 头(4) - Type(1) - Flags(1)。
        int payloadLength = eapMessage.Length - 6;
        return payloadLength > FragmentPayloadBudget;
    }

    /// <summary>
    /// 把一个大 PEAP EAP 报文拆成多个 PEAP 分片报文（RFC 2716），按顺序返回。
    /// </summary>
    /// <param name="eapMessage">完整 EAP-Request/Response-PEAP 报文（含 Type + Flags + TLS 数据）。</param>
    /// <returns>分片序列；若无需分片则返回仅含原报文的单元素数组。</returns>
    public static IReadOnlyList<byte[]> Fragment(ReadOnlySpan<byte> eapMessage)
    {
        if (!NeedsFragmentation(eapMessage))
            return [eapMessage.ToArray()];

        // 提取 PEAP 载荷（Type(1) + Flags(1) 之后的 TLS 数据）。
        // 注意：原始报文里 Type 之后的 flags 字节在此被忽略，分片会用新的 flags 重新编码。
        ReadOnlySpan<byte> tlsData = eapMessage.Slice(6);

        // 分片数据总长度（用于 M 位判断与逐片推进）。
        int payloadLength = tlsData.Length;

        // RFC 2716 §3.1 / [MS-PEAP] §2.2.2：L 位后的 4 字节 TLS Message Length 是
        // 「未分片 TLS 数据的总长度」，即 EAP 头(4) + Type(1) + Flags(1) 之后、纯 TLS 数据的字节数，
        // 而非整个 EAP 报文长度。wpa_supplicant / Windows 原生 PEAP 均按此语义写入与校验。
        int messageLength = tlsData.Length;

        var fragments = new List<byte[]>();
        int offset = 0;
        bool first = true;

        while (offset < payloadLength)
        {
            int remaining = payloadLength - offset;
            bool isLast = remaining <= FragmentPayloadBudget;

            int fragmentPayloadLength = isLast ? remaining : FragmentPayloadBudget;
            byte flags = 0x00;

            if (first)
                flags |= FlagLengthIncluded;   // L：首片含总长度。

            if (!isLast)
                flags |= FlagMoreFragments;    // M：还有后续。

            // 分片报文布局：EAP头(4) + Type(25) + Flags(1) + [Length(4) 若 L] + TLS fragment。
            int lengthFieldSize = first ? 4 : 0;
            var fragment = new byte[4 + 1 + 1 + lengthFieldSize + fragmentPayloadLength];

            fragment[0] = eapMessage[0]; // Code（Request/Response）
            fragment[1] = eapMessage[1]; // Identifier（分片沿用同一标识符）
            int eapLength = fragment.Length;
            fragment[2] = (byte)(eapLength >> 8);
            fragment[3] = (byte)(eapLength & 0xFF);
            fragment[4] = EapMessage.TypePeap;
            fragment[5] = flags;

            int cursor = 6;
            if (first)
            {
                // 4 字节 Message Length（网络字节序）：未分片 TLS 数据的总长度。
                fragment[cursor++] = (byte)(messageLength >> 24);
                fragment[cursor++] = (byte)(messageLength >> 16);
                fragment[cursor++] = (byte)(messageLength >> 8);
                fragment[cursor++] = (byte)(messageLength & 0xFF);
            }

            tlsData.Slice(offset, fragmentPayloadLength).CopyTo(fragment.AsSpan(cursor));
            fragments.Add(fragment);

            offset += fragmentPayloadLength;
            first = false;
        }

        return fragments;
    }

    /// <summary>
    /// 分片重组状态：跨多个 EAP 报文累积 PEAP TLS 分片，重组出完整 EAP 报文。
    /// </summary>
    public sealed class Reassembler
    {
        // 完整 EAP 报文的固定头部长度：EAP头(4) + Type(1) + Flags(1)。
        private const int PeapHeaderLength = 6;

        private byte[]? _buffer;
        private int _expectedLength = -1;   // 未分片 TLS 数据的总长度（Message Length 字段的值，不含 6 字节 PEAP 头）。
        private int _filled;
        private byte _code;
        private byte _identifier;

        /// <summary>是否已收齐完整 TLS 数据。</summary>
        public bool IsComplete => _expectedLength >= 0 && _filled == _expectedLength;

        /// <summary>
        /// 喂入一个 PEAP 分片报文，返回重组是否完成。
        /// </summary>
        /// <param name="eapMessage">EAP-Request/Response-PEAP 分片报文。</param>
        /// <param name="assembledEapMessage">重组完成后，输出完整 EAP-Request/Response-PEAP 报文（含头，flags=0）。</param>
        /// <exception cref="EapFormatException">分片序列非法（如乱序、长度不符）。</exception>
        public bool TryAppend(ReadOnlySpan<byte> eapMessage, out byte[] assembledEapMessage)
        {
            assembledEapMessage = [];

            if (eapMessage.Length < PeapHeaderLength || eapMessage[4] != EapMessage.TypePeap)
                throw new EapFormatException("非 PEAP 报文，无法作为分片处理。");

            byte flags = eapMessage[5];
            int cursor = PeapHeaderLength;

            // 首片（L 位）：解析 4 字节 Message Length（未分片 TLS 数据总长度），
            // 并记录 EAP 头信息（供重组完整报文）。
            if ((flags & FlagLengthIncluded) != 0)
            {
                if (eapMessage.Length < 10)
                    throw new EapFormatException("PEAP 首片缺少 4 字节长度字段。");

                _expectedLength = (eapMessage[cursor] << 24) | (eapMessage[cursor + 1] << 16)
                                  | (eapMessage[cursor + 2] << 8) | eapMessage[cursor + 3];
                cursor += 4;

                if (_expectedLength < 0)
                    throw new EapFormatException("PEAP 分片总长度非法。");

                _code = eapMessage[0];
                _identifier = eapMessage[1];
                _buffer = new byte[_expectedLength];
                _filled = 0;
            }
            else if (_buffer == null)
            {
                // 无 L 位且尚无累积缓冲：视为「单报文承载的完整无分片消息」，原样返回。
                assembledEapMessage = eapMessage.ToArray();
                return true;
            }

            // 拷贝本片 TLS 数据。
            int fragmentLength = eapMessage.Length - cursor;
            eapMessage.Slice(cursor, fragmentLength).CopyTo(_buffer!.AsSpan(_filled));
            _filled += fragmentLength;

            // 检查是否收齐（M 位清除，或累计 TLS 数据长度已达标）。
            int expectedPayloadLength = _expectedLength;
            bool more = (flags & FlagMoreFragments) != 0;
            if (!more || _filled >= expectedPayloadLength)
            {
                if (_filled != expectedPayloadLength)
                    throw new EapFormatException($"PEAP 分片重组长度不符：期望 {expectedPayloadLength}，实收 {_filled}。");

                // 重组完整 EAP-Request/Response-PEAP 报文：EAP头(4) + Type(25) + flags(0) + TLS 数据。
                var full = new byte[PeapHeaderLength + _expectedLength];
                full[0] = _code;
                full[1] = _identifier;
                int eapLength = full.Length;
                full[2] = (byte)(eapLength >> 8);
                full[3] = (byte)(eapLength & 0xFF);
                full[4] = EapMessage.TypePeap;
                full[5] = 0x00; // flags：重组后无分片标志。
                _buffer!.CopyTo(full, PeapHeaderLength);

                assembledEapMessage = full;
                // 收齐后立即重置累积状态：同一 Reassembler 会被会话复用处理后续报文，
                // 否则下一轮无 L 位的完整报文会误用旧缓冲区（Destination is too short）。
                Reset();
                return true;
            }

            return false;
        }

        /// <summary>重置累积状态。</summary>
        public void Reset()
        {
            _buffer = null;
            _expectedLength = -1;
            _filled = 0;
        }
    }
}
