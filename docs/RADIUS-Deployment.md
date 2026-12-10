# Alpha ID RADIUS 服务部署指南

本文档说明如何部署已实现的 Alpha ID RADIUS 服务（`AlphaId.RadiusService`）。

RADIUS 服务是一个独立的 .NET Worker 后台服务，通过 UDP 协议监听 **1812（认证）** 与 **1813（计费）** 端口，为网络接入设备（NAS，如无线 AP、交换机、VPN 网关）提供 AAA 能力（认证 / 授权 / 计费）。

- **认证**：RFC 2865，支持 PAP、MS-CHAPv2、PEAP（EAP-TLS 隧道）、MAB（MAC 认证）四种方式。
- **计费**：RFC 2866，事件流（Start / Interim-Update / Stop）持久化到 `AccountingSession` 表。

---

## 目录

1. [架构概览](#架构概览)
2. [前置条件](#前置条件)
3. [构建与发布](#构建与发布)
4. [数据库准备](#数据库准备)
5. [配置](#配置)
6. [运行服务](#运行服务)
7. [防火墙与端口](#防火墙与端口)
8. [NAS 侧配置对接](#nas-侧配置对接)
9. [PEAP 证书配置](#peap-证书配置)
10. [多实例与负载均衡](#多实例与负载均衡)
11. [运维与监控](#运维与监控)
12. [常见问题](#常见问题)

---

## 架构概览

RADIUS 服务由两个常驻后台服务组成：

| 服务 | 类 | 监听端口 | 职责 |
|---|---|---|---|
| 认证服务器 | `RadiusUdpServer` | 1812 | 接收 `Access-Request`，完成认证，回发 Accept / Reject / Challenge |
| 计费服务器 | `RadiusAccountingServer` | 1813 | 接收 `Accounting-Request`，持久化记账，回发 `Accounting-Response` |

两个服务均为 singleton 常驻后台，通过 `Microsoft.Extensions.Hosting.WindowsServices` / `Systemd` 承载为 Windows 服务或 systemd 单元。

### 项目结构

| 项目 | 职责 |
|---|---|
| `AlphaId.Radius` | 协议层：报文编解码、认证器计算、EAP/PEAP 状态机、MS-CHAPv2（纯函数，零副作用） |
| `AlphaId.RadiusService` | 服务层：两个 UDP 后台服务、认证/计费扩展点、DI 装配 |
| `AlphaId.EntityFramework` | 持久化：`RadiusClient`、`RadiusDevice`、`AccountingSession`、`RadiusAuthLog` 实体及 `RadiusDbContext` |

### 认证方式

| 方式 | 标志位 | 说明 |
|---|---|---|
| PAP | `Pap` | 账号 + 密码（明文密码经 RADIUS 加密传输） |
| MS-CHAPv2 | `MsChapV2` | 挑战-响应式账号密码认证 |
| PEAP | `Peap` | EAP 多轮认证，TLS 隧道内层 MS-CHAPv2 |
| MAB | `Mab` | MAC 地址认证（无用户设备，如打印机、IoT） |

客户端（NAS）可勾选允许的认证方法（`RadiusClient.AllowedAuthenticationMethods`，`[Flags]` 枚举），服务端在认证分发时按此策略拦截未勾选的方法。

---

## 前置条件

- **.NET 运行时**：目标框架为 `net8.0` / `net10.0`（二选一即可，按发布时选择的 TFM 安装对应运行时）。
- **SQL Server**：与 Alpha ID 平台共享同一数据库（`DefaultConnection`），版本要求与 `Microsoft.EntityFrameworkCore.SqlServer` 一致。
- **端口权限**：绑定 1812 / 1813 端口需要管理员权限（Unix 下为特权端口，需 root 或 `setcap`）。
- **证书**：生产环境启用 PEAP 时需准备 TLS 服务器证书（见 [PEAP 证书配置](#peap-证书配置)）。

---

## 构建与发布

在解决方案根目录执行：

```bash
# 构建（默认 Debug，按用户偏好仅做 Debug 构建验证）
dotnet build src/AlphaID/AlphaId.RadiusService/AlphaId.RadiusService.csproj -c Debug

# 发布（以 net10.0 为例，选择目标平台）
dotnet publish src/AlphaID/AlphaId.RadiusService/AlphaId.RadiusService.csproj \
    -c Release -f net10.0 -r win-x64 --self-contained false \
    -o artifacts/radius-service
```

发布产物目录 `artifacts/radius-service` 即为可部署内容，含 `AlphaId.RadiusService.dll`、`appsettings.json` 及全部依赖。

> 提示：本项目通过 MinVer 管理版本，Debug 构建跳过版本计算（`MinVerSkip`），发布 Release 时自动生成版本号。

---

## 数据库准备

RADIUS 服务与 Alpha ID 平台共享数据库，其专属表通过 `RadiusDbContext` 的 EF Core 迁移管理。数据库的创建/升级统一由 **DatabaseTool** 完成（五阶段流程：Drop → Migrate → PostMigrate → InitData → TestingData）。

### 迁移列表

`RadiusDbContext` 的迁移位于 `src/AlphaID/AlphaId.EntityFramework/Migrations/RadiusDb/`：

| 迁移 | 说明 |
|---|---|
| `AddRadiusClientAndDevice` | 建 `RadiusClient`、`RadiusDevice` 表 |
| `AddAccountingSession` | 建 `AccountingSession` 计费事件流表 |
| `AddAccountingSessionClass` | 计费会话关联认证 `SessionClass` |
| `AddRadiusAuthLog` | 建 `RadiusAuthLog` 认证日志表 |
| `ReplaceAuthFieldsWithFlags` | 认证方法字段收敛为 `AllowedAuthenticationMethods` 枚举（含历史回填） |

### 执行步骤

1. 配置 `DatabaseTool/appsettings.json` 的连接字符串（指向与 RADIUS 服务相同的数据库）与 `DatabasePreparationOptions`：

   ```json
   {
     "ConnectionStrings": {
       "DefaultConnection": "Server=<DB Server>;Database=AlphaID;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true"
     },
     "DatabasePreparationOptions": {
       "AddInitData": true,
       "AddTestingData": false,
       "ApplyMigrations": true,
       "DropDatabase": false,
       "OverwriteInitData": false
     }
   }
   ```

2. 运行 DatabaseTool：

   ```bash
   dotnet run --project src/AlphaID/DatabaseTool/DatabaseTool.csproj -c Debug
   ```

DatabaseTool 会为包括 `RadiusDbContext` 在内的全部 DbContext 应用迁移，创建 RADIUS 相关表。

> **重要**：`RadiusDbContext` 已纳入 DatabasePreparation 的 `ManagedContextTypes`，因此会自动随 DatabaseTool 迁移，无需单独执行 `dotnet ef database update`。

---

## 配置

RADIUS 服务的配置位于 `appsettings.json` 的 `RadiusServer` 节。完整示例：

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Server=<DB Server>;Database=AlphaID;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true"
  },
  "RadiusServer": {
    "ListenAddress": "0.0.0.0",
    "AuthenticationPort": 1812,
    "AccountingPort": 1813,
    "ReceiveBufferSize": 4096,
    "ResponseCacheTtlSeconds": 10,
    "AccountingInterimIntervalSeconds": 0,
    "StateSigningKey": "<随机字符串，至少 32 字节>",
    "PeapCertificate": {
      "Source": "SelfSigned",
      "SubjectName": "CN=AlphaID-RADIUS-PEAP",
      "StoreLocation": "LocalMachine",
      "StoreName": "My",
      "PfxPath": "",
      "PfxPassword": ""
    }
  },
  "Serilog": {
    "MinimumLevel": {
      "Default": "Information"
    }
  }
}
```

### 配置项说明

| 配置项 | 默认值 | 说明 |
|---|---|---|
| `ListenAddress` | `0.0.0.0` | 认证监听地址 |
| `AuthenticationPort` | `1812` | RADIUS 标准认证端口 |
| `AccountingPort` | `1813` | RADIUS 标准计费端口 |
| `ReceiveBufferSize` | `4096` | 接收缓冲区大小（字节） |
| `ResponseCacheTtlSeconds` | `10` | 认证响应缓存 TTL（秒），用于请求重传去重（RFC 2865 §2.5） |
| `AccountingInterimIntervalSeconds` | `0` | 认证成功时下发的 `Acct-Interim-Interval`（秒），指示 NAS 周期上报 `Interim-Update`；0 表示不下发 |
| `StateSigningKey` | `null` | EAP 会话 State 令牌的 HMAC-SHA256 签名密钥（防伪造），见下方说明 |
| `PeapCertificate` | — | PEAP 证书配置，见 [PEAP 证书配置](#peap-证书配置) |

### `StateSigningKey` 说明

用于对下发给客户端的 EAP State 令牌签名，防止攻击者伪造 State 导致会话串扰/劫持。

- 建议配置为足够随机的字符串（至少 32 字节）。
- **多实例部署时各实例必须共享同一密钥**，否则一个实例下发的 State 在另一个实例上无法校验。
- 若未配置，服务端将在进程启动时生成一次性随机密钥——进程重启后旧 State 失效（内存会话本就会随重启丢失，通常可接受），但**不适用于多实例负载均衡场景**。

---

## 运行服务

### 直接运行（调试）

```bash
dotnet run --project src/AlphaID/AlphaId.RadiusService/AlphaId.RadiusService.csproj -c Debug
```

### Windows 服务

发布后，以管理员权限注册并启动：

```powershell
# 注册为 Windows 服务
sc.exe create AlphaIdRadius `
    binPath= "C:\Path\To\AlphaId.RadiusService.exe" `
    start= auto

# 启动
sc.exe start AlphaIdRadius
```

### Linux（systemd）

创建 `/etc/systemd/system/alphaid-radius.service`：

```ini
[Unit]
Description=Alpha ID RADIUS Service
After=network.target

[Service]
WorkingDirectory=/opt/alphaid-radius
ExecStart=/usr/bin/dotnet /opt/alphaid-radius/AlphaId.RadiusService.dll
Restart=always
RestartSec=10
User=alphaid

[Install]
WantedBy=multi-user.target
```

启用并启动：

```bash
sudo systemctl daemon-reload
sudo systemctl enable --now alphaid-radius
```

---

## 防火墙与端口

需在服务器防火墙放行以下 **UDP** 端口（RADIUS 基于 UDP，不是 TCP）：

| 端口 | 用途 |
|---|---|
| `1812/UDP` | 认证（Access-Request） |
| `1813/UDP` | 计费（Accounting-Request） |

- **Windows**：`New-NetFirewallRule` 或「高级安全 Windows 防火墙」添加入站规则。
- **Linux**：`firewall-cmd --add-port=1812/udp --permanent`（或 `ufw allow 1812/udp`）。

> RADIUS 使用 UDP 而非 TCP，务必放行 UDP 协议，只放行 TCP 会导致 NAS 无法接入。

---

## NAS 侧配置对接

在 RADIUS 服务所在数据库（或通过 AdminWebApp 的 RADIUS 管理界面）中，为每个 NAS（AP / 交换机 / VPN 网关）创建**客户端记录**，包含：

| 字段 | 说明 |
|---|---|
| 名称 | NAS 标识 |
| IP 地址 | NAS 的来源 IP 或 CIDR（如 `192.168.1.0/24`） |
| 共享密钥（SharedSecret） | 与 NAS 侧配置的共享密钥一致，用于认证器 MD5 校验 |
| 允许的认证方法 | 勾选 PAP / MS-CHAPv2 / PEAP / MAB（决定该 NAS 可用的认证方式） |

然后在 NAS 设备上配置 RADIUS 服务器地址（`<服务器 IP>:1812`）与相同的共享密钥。

### 认证方式与 NAS 配置对应

| 场景 | 勾选的方法 | NAS 侧配置 |
|---|---|---|
| 无线 802.1X（WPA2/WPA3-Enterprise）账号密码 | `PEAP`（或 `PAP`/`MsChapV2`） | 启用 802.1X，认证服务器指向 RADIUS |
| 有线交换机端口账号密码 | `PAP` / `MsChapV2` | 802.1X 或 Web 认证 |
| 无用户设备（打印机、IoT） | `Mab` | 启用 MAB，将设备 MAC 录入 `RadiusDevice` |

> 注意：家庭/个人版 WPA2-PSK 不经过 RADIUS，无需在此配置。

---

## PEAP 证书配置

PEAP 使用 TLS 建立隧道，需要服务器证书。`PeapCertificate` 配置两种来源：

### 开发（自签名，默认）

```json
"PeapCertificate": {
  "Source": "SelfSigned",
  "SubjectName": "CN=AlphaID-RADIUS-PEAP"
}
```

服务端自动生成自签名证书，仅用于开发/测试。

### 生产（证书库 / PFX）

**Windows 证书库**：

```json
"PeapCertificate": {
  "Source": "Store",
  "SubjectName": "CN=your-radius.example.com",
  "StoreLocation": "LocalMachine",
  "StoreName": "My"
}
```

将证书（含私钥）导入服务器的「个人（My）」证书存储，服务按 `SubjectName` 查找。

**Linux / 跨平台（PFX 文件）**：

```json
"PeapCertificate": {
  "Source": "Store",
  "SubjectName": "CN=your-radius.example.com",
  "PfxPath": "/etc/alphaid-radius/peap.pfx",
  "PfxPassword": "<pfx 密码>"
}
```

> 生产证书建议由受信任的 CA 签发，且客户端需信任该 CA（否则 802.1X 客户端会提示证书不受信）。

---

## 多实例与负载均衡

RADIUS 服务支持多实例部署，但需注意：

1. **共享数据库**：所有实例指向同一数据库，`RadiusClient`、`RadiusDevice` 等配置天然一致。
2. **共享 `StateSigningKey`**：EAP/PEAP 多轮认证依赖 State 令牌签名，多实例必须配置**相同的 `StateSigningKey`**，否则 State 跨实例无法校验。
3. **会话状态是内存态**：EAP 会话状态存于单实例内存（`EapSessionStore`），因此**同一个 EAP 认证的多轮报文必须路由到同一实例**。建议在 NAS 或负载均衡器上按来源 IP 做会话保持（粘性）。
4. **计费与认证独立**：认证（1812）与计费（1813）可独立扩容，计费报文无跨轮状态，可自由负载均衡。

---

## 运维与监控

### 日志

服务使用 Serilog，默认输出到控制台。可通过调整 `Serilog` 配置节扩展 sink（文件、Seq 等）。

关键运行日志：

| 日志 | 含义 |
|---|---|
| `RADIUS 服务器已启动，监听 {Address}:{Port}（认证）` | 认证服务就绪 |
| `RADIUS 计费服务器已启动...` | 计费服务就绪 |
| `来自 {Remote} 的 EAP 报文 Message-Authenticator 校验失败` | 存在伪造/篡改报文，建议关注来源 IP |

### 认证日志与记账查询

- **认证日志**：每次真实执行的认证（成功/失败）写入 `RadiusAuthLog` 表，可在 AdminWebApp 的 RADIUS → Auth logs 页面查询。
- **记账记录**：NAS 上报的 `Accounting-Request` 事件流持久化到 `AccountingSession` 表，可在 AdminWebApp 的 RADIUS → Accounting 页面查询。

### 健康检查

RADIUS 服务基于 UDP，无 HTTP 端点。可用如下方式探测存活：

- 向 1812 端口发送一个构造的 `Access-Request`，观察是否收到 `Access-Reject`（来源未注册时）响应。
- 或检查服务进程/系统服务状态（Windows 服务、systemd 单元）。

---

## 常见问题

### Q1：NAS 发送请求无响应？

- 检查服务器防火墙是否放行 **UDP** 1812/1813 端口。
- 检查 NAS 是否已在 RADIUS 中注册为客户端，且**来源 IP** 与客户端记录匹配。
- 检查共享密钥是否与 NAS 侧一致（不一致会导致认证器校验失败而静默丢弃）。

### Q2：PEAP 认证客户端提示证书不受信？

- 确认生产证书由客户端信任的 CA 签发，或已将自签名证书导入客户端信任库。
- 确认 `PeapCertificate.Source` 配置正确，证书含私钥。

### Q3：多实例下 PEAP 认证中断？

- 确认各实例 `StateSigningKey` 一致。
- 确认同一 EAP 认证的多轮报文被路由到同一实例（会话粘性）。

### Q4：数据库迁移报「有待定的变更」（pending model changes）？

- 通常是迁移文件与模型不同步。确保生成迁移前程序集已编译到最新（不要用 `--no-build` 生成迁移），并重新运行 DatabaseTool。

### Q5：启动报端口占用？

- 1812 / 1813 可能被其他 RADIUS 服务（如 Windows NPS、FreeRADIUS）占用，需停用冲突服务或改端口。
