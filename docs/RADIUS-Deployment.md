# Alpha ID RADIUS 服务部署指南

本文档说明如何部署和运维 Alpha ID RADIUS 服务（`AlphaId.RadiusService`）。

RADIUS 服务是一个独立的 .NET Worker 后台服务，通过 UDP 协议为网络接入设备（NAS，如交换机、无线 AP、VPN 网关）提供 AAA 能力：

- **认证**：UDP 1812，RFC 2865，支持 PAP、MS-CHAPv2、PEAP（EAP-TLS 隧道内层 MS-CHAPv2）与 MAB（MAC 认证）。
- **计费**：UDP 1813，RFC 2866，处理 Start / Interim-Update / Stop / Accounting-On / Accounting-Off，并将会话聚合为在线/历史会话。
- **用量与配额**：按自然月统计主体上下行用量，支持配额策略、并发终端上限，以及拒绝 / 限速 / 仅留认证页等超限动作。
- **主动控制**：UDP 3799（出站），RFC 5176 Disconnect-Request / CoA-Request；支持配额超限自动执行、失败重试与管理员手动强制下线。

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
9. [配额、限速与主动控制](#配额限速与主动控制)
10. [PEAP 证书配置](#peap-证书配置)
11. [多实例与负载均衡](#多实例与负载均衡)
12. [运维与监控](#运维与监控)
13. [常见问题](#常见问题)

---

## 架构概览

`AlphaId.RadiusService` 中的常驻后台服务：

| 服务 | 类 | 端口/职责 |
|---|---|---|
| 认证服务器 | `RadiusUdpServer` | 监听 1812，处理 `Access-Request`，回发 Accept / Reject / Challenge；认证成功时做配额判定、并发终端准入并下发 `Class`、`Session-Timeout` 与策略属性 |
| 计费服务器 | `RadiusAccountingServer` | 监听 1813，记录 `Accounting-Request`，聚合会话并回发 `Accounting-Response`；计费提交后触发配额超限执行 |
| 配额执行消费者 | `RadiusEnforcementHostedService` | 消费内存队列，发送 RFC 5176 `Disconnect-Request` / `CoA-Request`，写审计日志并更新会话/配额状态 |
| 周期巡检 | `RadiusMaintenanceHostedService` | 按 `MaintenanceIntervalSeconds` 运行：失效会话标记 Stale、回收超时的执行占用、重试到期的配额执行任务 |

以上服务均为 singleton 后台服务，通过 `Microsoft.Extensions.Hosting.WindowsServices` / `Systemd` 承载为 Windows 服务或 systemd 单元。

### 项目结构

| 项目 | 职责 |
|---|---|
| `AlphaId.Radius` | 协议层与领域模型：报文编解码、认证器、EAP/PEAP 状态机、MS-CHAPv2、RFC 5176 动态授权构造/校验、配额策略与属性构造，以及 `RadiusClient`、`RadiusDevice`、计费/会话/配额实体 |
| `AlphaId.RadiusService` | 服务层：UDP 服务器、认证方式、计费存储、配额判定、执行/巡检后台服务、配置选项与 DI 装配 |
| `AlphaId.EntityFramework` | 持久化：`RadiusDbContext`、各实体的映射与 `Migrations/RadiusDb/` 迁移 |
| `AdminWebApp` | 管理中心：RADIUS 客户端/设备/会话/用量/配额/执行日志页面、用户详情「RADIUS 计费」页签；**管理员点击「强制下线」时由 AdminWebApp 进程直接发送 Disconnect-Request** |

### 认证方式

| 方式 | 标志位 | 说明 |
|---|---|---|
| PAP | `Pap` | 账号 + 密码（明文密码经 RADIUS 加密传输） |
| MS-CHAPv2 | `MsChapV2` | 挑战-响应式账号密码认证 |
| PEAP | `Peap` | EAP 多轮认证，TLS 隧道内层 MS-CHAPv2 |
| MAB | `Mab` | MAC 地址认证（无用户设备，如打印机、IoT） |

客户端（NAS）可勾选允许的认证方法（`RadiusClient.AllowedAuthenticationMethods`，`[Flags]` 枚举），服务端在认证分发时按此策略拦截未勾选的方法。认证通过后，服务端会：

1. 解析归属主体：密码类认证查 `NaturalPerson.Id`；MAB 查 `RadiusDevice.SubjectId`（设备归属人）；
2. 按主体配额策略进行配额判定与并发终端准入；
3. 写入 `RadiusAuthSession`（保存下发的 `Class` 与主体、终端、NAS 的关系，并作为并发名额预留）；
4. 在 `Access-Accept` 中下发 `Class`、`Acct-Interim-Interval`、策略属性（如 `Session-Timeout` / `Filter-Id` / Tunnel 属性）。

### 计费与会话模型

| 表/实体 | 用途 |
|---|---|
| `AccountingSession` | 每个计费报文一行原始事件（审计与追溯），关联 `ClientId`、`RadiusSessionId` |
| `RadiusSession` | 会话聚合：每个会话一行，状态 `Online` / `Closed` / `Stale`，保存上下行字节/包数、时长、起止时间、终止原因、`SubjectId`、`PeriodKey`；同一 NAS 同一 `Acct-Session-Id` 只允许一条 `Online` 行 |
| `RadiusAuthSession` | 保存认证成功时下发的 `Class`（`auth-` + 32 位十六进制）与用户名、MAC、主体、认证方式、并发名额预留过期时间 |
| `RadiusQuotaPolicy` | 按主体（`SubjectId`，唯一）的配额策略 |
| `RadiusQuotaState` | 按 `(SubjectId, PeriodKey)` 记录配额执行占用、尝试次数、重试时间 |
| `RadiusEnforcementLog` | 每次 Disconnect / CoA / 手动下线请求的审计日志 |
| `RadiusAuthLog` | 每次真实认证的认证日志 |

计费聚合在事务内对 `RadiusSession` 的计数属性使用「单调取最大值」的原子更新，并对 `AccountingSession` 的归属主体解析（`Class` → `RadiusAuthSession.SubjectId`，否则按归一化 MAC 查 `RadiusDevice.SubjectId`）。因此乱序、重复、迟到的计费报文与多实例并发都不会重复计量。

业务主体归属到 `NaturalPerson.Id`；按自然月统计的周期键为会话开始时间换算到 `BillingTimeZoneId`（默认 `Asia/Shanghai`）后的 `yyyyMM`。配额用量按主体 + 周期对 `RadiusSession` 汇总求和，跨月自动从零开始。

---

## 前置条件

- **.NET 运行时**：目标框架为 `net8.0` / `net10.0`（二选一即可，按发布时选择的 TFM 安装对应运行时）。
- **SQL Server**：与 Alpha ID 平台共享同一数据库（`DefaultConnection`），版本要求与 `Microsoft.EntityFrameworkCore.SqlServer` 一致。
- **端口权限**：入站 UDP 1812 / 1813；使用 CoA/Disconnect 时，运行 RADIUS 服务（以及手动下线所在的 `AdminWebApp`）的机器需要能出站访问 NAS 的 UDP 3799。
- **证书**：生产环境启用 PEAP 时需准备 TLS 服务器证书（见 [PEAP 证书配置](#peap-证书配置)）。
- **连接字符串**：不要包含 `MultipleActiveResultSets=True`（EF Core 不需要，且会导致计费显式事务中的 Savepoints 警告与事务保护退化）。

---

## 构建与发布

在解决方案根目录执行：

```bash
# 构建
dotnet build src/AlphaID/AlphaId.RadiusService/AlphaId.RadiusService.csproj -c Release

# 发布（以 net10.0 为例，选择目标平台）
dotnet publish src/AlphaID/AlphaId.RadiusService/AlphaId.RadiusService.csproj \
    -c Release -f net10.0 -r win-x64 --self-contained false \
    -o artifacts/radius-service
```

发布产物目录 `artifacts/radius-service` 即为可部署内容，含 `AlphaId.RadiusService.dll`、`appsettings.json` 及全部依赖。

> 提示：本项目通过 MinVer 管理版本，Debug 构建跳过版本计算（`MinVerSkip`），发布 Release 时自动生成版本号。

---

## 数据库准备

RADIUS 服务与 Alpha ID 平台共享数据库，其专属表通过 `RadiusDbContext` 的 EF Core 迁移管理。数据库的创建/升级统一由 **DatabaseTool** 完成，流程为四个阶段：`DropDatabase → ApplyMigrations → AddInitData → AddTestingData`（详见 `src/AlphaID/DatabaseTool/README.md`）。

### 迁移列表

`RadiusDbContext` 的迁移位于 `src/AlphaID/AlphaId.EntityFramework/Migrations/RadiusDb/`：

| 迁移 | 说明 |
|---|---|
| `AddRadiusClientAndDevice` | 建 `RadiusClient`、`RadiusDevice` 表 |
| `AddAccountingSession` | 建 `AccountingSession` 计费事件流表 |
| `AddAccountingSessionClass` | 计费会话关联认证 `Class` |
| `AddRadiusAuthLog` | 建 `RadiusAuthLog` 认证日志表 |
| `ReplaceAuthFieldsWithFlags` | 认证方法字段收敛为 `AllowedAuthenticationMethods` 枚举（含历史回填） |
| `AddRadiusSessionAndAuthSession` | 建 `RadiusSession`、`RadiusAuthSession` 聚合/认证会话表；新增 `AccountingSession.ClientId/RadiusSessionId`、`RadiusDevice.SubjectId` |
| `AddRadiusQuotaPolicyAndCapabilities` | 建 `RadiusQuotaPolicy` 表；`RadiusClient` 新增限速/门户能力列 |
| `AddRadiusCoAEnforcement` | 建 `RadiusQuotaState`、`RadiusEnforcementLog` 表；`RadiusClient` 新增 `SupportsCoA`/`CoAPort`/`CoASharedSecret` |
| `AddRadiusConcurrencyLimit` | `RadiusQuotaPolicy.MaxConcurrentTerminals` 与 `RadiusAuthSession.ReservationExpiresAt` |

### 执行步骤

1. 配置 `DatabaseTool/appsettings.json`（或 `appsettings.Production.json`）的连接字符串（指向与 RADIUS 服务相同的数据库）与 `DatabasePreparationOptions`：

   ```json
   {
     "ConnectionStrings": {
       "DefaultConnection": "Server=<DB Server>;Database=AlphaID;Trusted_Connection=True;TrustServerCertificate=True"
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

DatabaseTool 会为包括 `RadiusDbContext` 在内的全部 9 个 DbContext 应用迁移，创建/升级 RADIUS 相关表。

> **重要**：`RadiusDbContext` 已纳入 `AlphaId.DatabasePreparation` 的 `ManagedContextTypes`，因此会自动随 DatabaseTool 迁移，无需单独执行 `dotnet ef database update`。

---

## 配置

RADIUS 服务的配置位于 `AlphaId.RadiusService/appsettings.json` 的 `RadiusServer` 节。示例：

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Server=<DB Server>;Database=AlphaID;Trusted_Connection=True;TrustServerCertificate=True"
  },
  "RadiusServer": {
    "ListenAddress": "0.0.0.0",
    "AuthenticationPort": 1812,
    "AccountingPort": 1813,
    "ReceiveBufferSize": 4096,
    "ResponseCacheTtlSeconds": 10,
    "AccountingInterimIntervalSeconds": 60,
    "ReauthIntervalSeconds": 120,
    "BillingTimeZoneId": "Asia/Shanghai",
    "StaleSessionFactor": 3,
    "MaintenanceIntervalSeconds": 60,
    "EnforcementRetryDelaySeconds": 300,
    "EnforcementClaimTimeoutSeconds": 300,
    "ConcurrencyReservationTtlSeconds": 60,
    "DynamicAuthorizationTimeoutMilliseconds": 3000,
    "DynamicAuthorizationAttempts": 2,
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
| `ListenAddress` | `0.0.0.0` | 认证与计费监听地址 |
| `AuthenticationPort` | `1812` | RADIUS 标准认证端口 |
| `AccountingPort` | `1813` | RADIUS 标准计费端口 |
| `ReceiveBufferSize` | `4096` | 接收缓冲区大小（字节） |
| `ResponseCacheTtlSeconds` | `10` | 认证/计费响应缓存 TTL（秒），用于请求重传去重（RFC 2865 §2.5、RFC 2866 §2.2） |
| `AccountingInterimIntervalSeconds` | `60` | 认证成功时下发的 `Acct-Interim-Interval`（秒），指示 NAS 周期上报 `Interim-Update`；0 表示不下发（流量类配额只能等 Stop 才结算，在线状态也依赖巡检超时判定） |
| `ReauthIntervalSeconds` | `120` | 配置了配额策略的主体在 `Access-Accept` 中下发的 `Session-Timeout`（秒），作为不支持 CoA 的 NAS 的重认证兜底；0 表示不下发 |
| `BillingTimeZoneId` | `Asia/Shanghai` | 自然月计费周期所用 IANA 时区；无法解析时回退到 `Asia/Shanghai`。多实例必须一致 |
| `StaleSessionFactor` | `3` | 在线会话无更新判定为 Stale 的时长倍数（乘以 `AccountingInterimIntervalSeconds`） |
| `MaintenanceIntervalSeconds` | `60` | 周期巡检间隔（秒）：Stale 清理、执行占用回收与失败重试 |
| `EnforcementRetryDelaySeconds` | `300` | 配额执行失败后的重试延迟（秒） |
| `EnforcementClaimTimeoutSeconds` | `300` | 配额执行占用超过该时长（秒）未完成视为实例异常，由巡检回收重试 |
| `ConcurrencyReservationTtlSeconds` | `60` | 并发终端名额预留有效期（秒）：认证通过后若该时间内没有账务 Start 到达，预留自动失效 |
| `DynamicAuthorizationTimeoutMilliseconds` | `3000` | CoA/Disconnect 单次等待 NAS 响应超时（毫秒） |
| `DynamicAuthorizationAttempts` | `2` | CoA/Disconnect 请求最大发送次数（含首次） |
| `StateSigningKey` | `null` | EAP 会话 State 令牌 HMAC-SHA256 签名密钥，见下方说明 |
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

| 端口 | 方向 | 用途 |
|---|---|---|
| `1812/UDP` | 入站 | 认证（Access-Request） |
| `1813/UDP` | 入站 | 计费（Accounting-Request） |
| `3799/UDP` | **出站**（服务所在主机 → NAS） | 主动控制：Disconnect-Request / CoA-Request（RFC 5176） |

- **Windows**：`New-NetFirewallRule` 或「高级安全 Windows 防火墙」添加入站/出站规则。
- **Linux**：`firewall-cmd --add-port=1812/udp --add-port=1813/udp --permanent`（或 `ufw allow 1812/udp` 等）。

> RADIUS 使用 UDP 而非 TCP，务必放行 UDP 协议，只放行 TCP 会导致 NAS 无法接入。
>
> 主动控制由发起方所在进程直接向 NAS 的 `CoAPort`（默认 3799）发包：
> - 配额超限自动执行由 **RadiusService** 发起；
> - 管理中心「强制下线」由 **AdminWebApp** 发起，因此两个应用所在主机都需要有到 NAS 3799/UDP 的出站可达性。

---

## NAS 侧配置对接

在 RADIUS 管理界面（管理中心 → RADIUS → 客户端）或数据库中为每个 NAS（交换机 / AP / VPN 网关）创建**客户端记录**，包含：

| 字段 | 说明 |
|---|---|
| 名称 | NAS 标识 |
| IP 地址 | NAS 的来源 IP 或 CIDR（如 `192.168.1.0/24`），需同时匹配认证与计费报文的源 IP |
| 共享密钥（`SharedSecret`） | 与 NAS 侧配置的共享密钥一致，用于认证器 MD5 校验 |
| 允许的认证方法 | 勾选 PAP / MS-CHAPv2 / PEAP / MAB（决定该 NAS 可用的认证方式） |
| 限速能力（`ThrottleMode`） | 超限动作为「限速」时下发哪种属性；当前支持 `None`（不支持，降级拒绝）/ `FilterId`（引用 NAS 预置限速策略） |
| 仅留认证页能力（`PortalMode`） | 超限动作为「仅留认证页」时下发哪种属性；支持 `None`（降级拒绝）/ `FilterId` / `DynamicVlan`（RFC 3580）/ `CiscoUrlRedirect` |
| 支持 CoA（`SupportsCoA`） | NAS 是否支持 RFC 5176 动态授权；关闭时无法立即断开/限速，只能依赖 `Session-Timeout` |
| CoA 端口（`CoAPort`） | 默认 `3799` |
| CoA 共享密钥（`CoASharedSecret`） | 为空时沿用 `SharedSecret` |

然后在 NAS 设备上配置：

- **认证服务器**：`<服务器 IP>:1812`，共享密钥同上；
- **计费服务器**：`<服务器 IP>:1813`，共享密钥同上（许多设备需单独开启计费并填写地址/密钥）；
- **计费周期上报**：服务端认证成功时下发 `Acct-Interim-Interval`（默认 60 秒），NAS 支持时按其周期发送 `Interim-Update`；若 NAS 只发 Start/Stop，用量只能在 Stop 后结算；
- **回传 `Class`**：计费报文需原样回传认证时下发的 `Class`（RFC 2865 §5.25），服务端据此把会话归属到认证主体；未回传时按 `Calling-Station-Id` 匹配 `RadiusDevice.SubjectId`。

### MAB 设备与归属人

无用户终端（打印机、IoT 等）需在管理中心 → RADIUS → 设备中登记 MAC 地址，并填写**归属主体**（`SubjectId` = `NaturalPerson.Id`）。只有配置了归属人的 MAB 设备，其用量与并发终端名额才会计入个人配额；未归属设备仍可认证并出现在会话统计中，但不套用个人配额策略。

### 配额策略

配额策略可在管理中心 → RADIUS → 配额（全局列表），或用户详情 → RADIUS 计费（按用户维护）中配置，绑定到 `SubjectId`：

| 字段 | 说明 |
|---|---|
| 启用 | 关闭的策略不生效（等同不限） |
| 上行/下行配额 | 自然月累计字节阈值，`null` 为该方向不限；任一方向**达到或超过**阈值即视为超限 |
| 超限动作 | `Reject`（认证直接拒绝）/ `Throttle`（下发限速属性）/ `PortalOnly`（仅放行认证页） |
| 并发终端上限 | `null` 或不大于 0 为不限；按在线去重 MAC 与有效认证预留计数 |
| 限速/门户参数 | `ThrottleFilterId`、`PortalFilterId`、`PortalVlanId`（1–4094）、`PortalUrl` 等按客户端能力使用 |

策略在认证时判定并生效：放行时对配置了启用策略的主体一律附加 `Session-Timeout` 兜底；超限时按动作生成对应属性，NAS 不支持所选能力或策略参数缺失则**降级为拒绝**（`Reply-Message` 提示「用量已超出配额」）。

---

## 配额、限速与主动控制

### 超限动作与 NAS 能力矩阵

| 超限动作 | NAS 支持 CoA | NAS 不支持 CoA |
|---|---|---|
| 拒绝 | 新认证直接拒绝；对在线会话发送 `Disconnect-Request` | 无法立即断开已在线会话；依赖已下发的 `Session-Timeout` 让 NAS 到点重认证，重认证时被拒绝 |
| 限速 | 认证时下发限速属性；在线越限时发 `CoA-Request` 下发限速属性 | 只能等下一次重认证时下发；在线会话无法动态改速 |
| 仅留认证页 | 认证时下发门户属性（Filter-Id / Dynamic VLAN / Cisco 重定向）；在线越限时按能力链发送 CoA 或 Disconnect 后重认证 | 认证时下发；在线会话依赖 `Session-Timeout` 重认证收敛 |

- 自动执行由计费更新（Start / Interim-Update / Stop）后触发：按主体+周期条件更新 `RadiusQuotaState` 抢占执行权，每个周期通常只执行一次；失败释放占用并按 `EnforcementRetryDelaySeconds` 重试。任何失败或降级原因都会记录在 `RadiusEnforcementLog`。
- **并发终端上限**在认证阶段以可串行化事务判定：占用名额 = 在线会话（按归一化 MAC 去重，剔除已超时但巡检尚未清理的失效会话）+ 尚未绑定到在线会话且未过期的认证会话预留（`ConcurrencyReservationTtlSeconds`，默认 60 秒）。同一 MAC 重新认证视为替换自身，不占新名额；超限返回 `Access-Reject` 与「并发终端数已达上限（N）」。
- 管理员在管理中心 → RADIUS → 会话中对在线会话点击「强制下线」：
  - 该请求由 **AdminWebApp** 进程直接发往 NAS 的 `CoAPort`（默认 3799），**不会经过 RadiusService，因此 RadiusService 控制台没有对应日志**；
  - 请求与结果写入 `RadiusEnforcementLog`（类型 `ManualDisconnect`），可在 RADIUS → 执行日志查看（`ResponseCode=41` 表示收到 `Disconnect-ACK`）；
  - 成功后会话立即置为 `Closed`（终止原因 `AdminReset`）。断开不等于封禁：终端通常会在数秒内自动重新认证并建立新会话，如需持续阻止需通过配额策略（拒绝）或禁用账户实现。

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

RADIUS 服务支持多实例部署，需注意：

1. **共享数据库**：所有实例指向同一数据库，客户端、设备、配额策略、会话与执行状态都在数据库中，无需实例间通信。
2. **共享 `StateSigningKey`**：EAP/PEAP 多轮认证依赖 State 令牌签名，多实例必须配置**相同的 `StateSigningKey`**，否则 State 跨实例无法校验。
3. **会话状态是内存态**：EAP 会话状态存于单实例内存（`EapSessionStore`），因此**同一个 EAP 认证的多轮报文必须路由到同一实例**。建议在 NAS 或负载均衡器上按来源 IP 做会话保持（粘性）。
4. **计费与认证独立**：认证（1812）与计费（1813）可独立扩容；计费聚合在事务中使用单调取最大值的原子更新，多实例并发下幂等，可自由负载均衡。
5. **配额执行与并发准入**：状态全部落库并依靠条件更新抢占，谁抢到谁执行（同一任务不会在多实例重复发送）；承担执行的实例需要能出站访问 NAS 的 3799/UDP。管理中心的「强制下线」则由 AdminWebApp 实例直接发包，需保证 AdminWebApp 主机同样可达 NAS 的 3799。
6. **配置一致**：各实例的 `BillingTimeZoneId`、`AccountingInterimIntervalSeconds`、`ReauthIntervalSeconds`、巡检与重试参数应保持一致。

---

## 运维与监控

### 日志

服务使用 Serilog，默认输出到控制台。可通过调整 `Serilog` 配置节扩展 sink（文件、Seq 等）。关键日志示例：

| 日志 | 含义 |
|---|---|
| `RADIUS 服务器已启动，监听 {Address}:{Port}（认证）` | 认证服务就绪 |
| `RADIUS 计费服务器已启动...` | 计费服务就绪 |
| `处理来自 {Remote} 的计费报文...` / `记录计费事件` | 收到并处理计费报文 |
| `主体 {SubjectId} 会话 {SessionId} 已执行 {Kind}` | 配额超限执行成功 |
| `主体 {SubjectId} 会话 {SessionId} 执行 {Kind} 失败：{Reason}` | 执行失败（会按重试延迟重试） |
| `巡检：...` | 失效会话清理、占用回收等 |

### 管理界面

| 页面 | 用途 |
|---|---|
| RADIUS → 客户端 / 设备 | 配置 NAS 共享密钥、认证方法、限速/门户/CoA 能力；MAB 设备归属人 |
| RADIUS → 会话 | 在线/历史会话列表，可按状态筛选，对在线会话点击「强制下线」 |
| RADIUS → 用量 | 按用户 + 自然月汇总会话数、在线数、上下行字节、时长 |
| RADIUS → 配额 | 配额策略列表与编辑（也可在用户详情 → RADIUS 计费中维护单个用户） |
| RADIUS → 执行日志 | `RadiusEnforcementLog`：Disconnect / CoA / 手动下线结果、响应码、错误原因 |
| RADIUS → 认证日志 / 计费 | `RadiusAuthLog` 原始认证记录、`AccountingSession` 原始计费事件流 |
| 用户管理 → 用户详情 → RADIUS 计费 | 该用户本期用量、在线终端、最近执行日志及配额策略表单 |
| 管理中心首页 | 在线用户数、在线设备数（按 `Status=Online` 的在线会话，用户按主体/用户名去重，设备按归一化 MAC 去重） |

### 健康检查

RADIUS 服务基于 UDP，无 HTTP 端点。可用如下方式探测存活：

- 从已注册为客户端的主机/地址向 1812 发送构造的 `Access-Request`（错误密码），应收到 `Access-Reject`；未注册来源的报文会被静默丢弃；
- 或检查服务进程/系统服务状态（Windows 服务、systemd 单元）及控制台启动日志。

---

## 常见问题

### Q1：NAS 发送请求无响应？

- 检查服务器防火墙是否放行 **UDP** 1812/1813 入站端口。
- 检查 NAS 是否已在 RADIUS 中注册为客户端，且**来源 IP**（认证与计费的源地址）都在客户端记录的 IP/CIDR 内。
- 检查共享密钥是否与 NAS 侧一致（不一致会导致认证器校验失败而静默丢弃）。
- 检查 NAS 是否开启计费（计费服务器端口 1813、同一共享密钥）以及是否支持周期上报。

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

### Q6：点击「强制下线」后 RadiusService 无日志、终端仍在线？

- 手动强制下线由 **AdminWebApp** 进程直接发送 `Disconnect-Request`，不经过 RadiusService，因此 RadiusService 无日志；请查看管理中心 → RADIUS → 执行日志（`RadiusEnforcementLog`）确认 `ResponseCode`：
  - `41`（Disconnect-ACK）：交换机/AP 已接受断开，会话已置 `Closed`；若终端仍在线，通常是终端自动重新认证建立了新会话（新 `Acct-Session-Id`），如需持续拦截请用配额策略设为拒绝或禁用账户；
  - 无响应 / 超时：检查客户端是否勾选「支持 CoA」、`CoAPort`（默认 3799）、`CoASharedSecret`/`SharedSecret` 是否与 NAS 一致，以及 **AdminWebApp 所在主机**到 NAS 3799/UDP 的出站网络与防火墙；
  - 提示未启用 CoA：在客户端编辑页勾选「支持 CoA」并保存。

### Q7：配额超限后没有立即断开/限速？

- 确认该用户/设备的会话已归属到主体（计费报文回传 `Class`，MAB 设备已在设备页配置归属人），且配额策略为启用状态、本期用量已达到阈值。
- 确认 NAS 是否勾选「支持 CoA」以及 `ThrottleMode` / `PortalMode` 是否配置了对应能力；NAS 不支持能力时策略会降级为拒绝或依赖 `Session-Timeout`（默认 120 秒）重认证生效。
- 查看 RADIUS → 执行日志是否有失败记录及原因；失败任务按 `EnforcementRetryDelaySeconds`（默认 300 秒）由巡检重试。
- 若 NAS 只发送 Start/Stop、未按 `Acct-Interim-Interval` 上报 `Interim-Update`，流量阈值只能在 Stop 后结算；同时确认 `BillingTimeZoneId` 与预期自然月一致。

### Q8：计费日志出现同一报文反复重传或重复事件？

- 确认已部署最新版本：服务器按 RFC 2866 §4.1 计算 `Accounting-Response` 认证器，`Acct-Status-Type` / `Acct-Terminate-Cause` 等整数属性兼容 1~4 字节大端写法；旧版本可能导致 NAS 丢弃响应后按 `Acct-Delay-Time` 递增反复重传。
- 历史重复事件不影响会话聚合与用量（聚合为单调取最大值），仅影响 `AccountingSession` 原始事件条数。

### Q9：日志出现 `Savepoints are disabled because Multiple Active Result Sets (MARS) is enabled`？

- 从连接字符串中移除 `MultipleActiveResultSets=True`。EF Core 不需要 MARS；本服务的计费聚合在显式事务内调用 `SaveChanges`，开启 MARS 会禁用 savepoint 并在失败时无法自动回滚。
