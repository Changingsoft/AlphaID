using AlphaId.Radius.Authentication;

namespace AlphaId.Radius;

/// <summary>
/// 表示一个通过 MAC 地址认证（MAB）的无用户网络设备，例如网络打印机、IP 电话、IoT 设备等。
/// 这些设备没有用户名密码，仅通过 MAC 地址识别并放行。
/// </summary>
public class RadiusDevice
{
    /// <summary>
    /// for persistence.
    /// </summary>
    protected RadiusDevice()
    {
    }

    /// <summary>
    /// 使用 MAC 地址创建一个 MAB 设备。
    /// </summary>
    /// <param name="macAddress">MAC 地址（支持 <c>aabbccddeeff</c>、<c>AA-BB-CC-DD-EE-FF</c>、<c>AA:BB:CC:DD:EE:FF</c> 等格式，存储时归一化）。</param>
    /// <param name="name">设备名称（可选，便于管理）。</param>
    public RadiusDevice(string macAddress, string? name = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(macAddress);
        MacAddress = MacAuthenticator.NormalizeMac(macAddress);
        Name = name;
        Enabled = true;
        WhenCreated = DateTimeOffset.UtcNow;
        // 同 RadiusClient：新建时就填好修改时间，避免管理界面显示 0001-01-01。
        WhenChanged = WhenCreated;
    }

    /// <summary>
    /// 设备标识。
    /// </summary>
    public int Id { get; protected set; }

    /// <summary>
    /// 归一化后的 MAC 地址（小写、无分隔符，如 <c>aabbccddeeff</c>）。
    /// </summary>
    public string MacAddress { get; set; } = null!;

    /// <summary>
    /// 设备名称。
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// 是否启用。禁用后，该设备将无法通过 MAC 认证接入网络。
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// 归属（如所属部门、位置等）。预留字段，暂不强制关联组织体系。
    /// </summary>
    public string? Owner { get; set; }

    /// <summary>
    /// 归属主体（<c>NaturalPerson.Id</c>）。用量与并发上限按主体统计，MAB 设备需分配归属人才能计入个人用量。
    /// </summary>
    public string? SubjectId { get; set; }

    /// <summary>
    /// 备注。
    /// </summary>
    public string? Remark { get; set; }

    /// <summary>
    /// 创建时间。
    /// </summary>
    public DateTimeOffset WhenCreated { get; protected set; }

    /// <summary>
    /// 最后修改时间。
    /// </summary>
    public DateTimeOffset WhenChanged { get; set; }
}
