# Alpha ID 中的安全审计

## 概述

安全审计用于记录账户管理、登录/注销、授权同意、令牌颁发、RADIUS 认证与执行控制等关键事件，供安全事件分析与复盘使用。Alpha ID 基于 Serilog 日志基础设施实现安全审计，并将需要留存的审计事件写入数据库 `AuditLog` 表。

## 审计事件来源

系统中的审计事件来自两条链路：

1. **Duende IdentityServer 事件**：登录成功/失败、注销、授权同意/拒绝、授权撤销、令牌相关事件等（由 Duende 的事件服务产生，经 `AuthCenterWebApp` 注册的 `AuditLogEventSink` 写入日志）；
2. **IdSubjects 账户管理事件**：由 `IdSubjects.SecurityAuditing` 定义并通过 `IEventService`（Web 端实现为 `WebAppEventService`）引发，当前在 `ApplicationUserManager` 中触发，覆盖自然人的创建、更新、删除以及密码的修改/重置/移除。

## 账户管理审计事件

事件 ID 定义在 `IdSubjects/SecurityAuditing/Events/EventIds.cs`（基址 `2000`），类别均为 `Account Management`：

| 事件 | 事件 ID | 类型 | 触发场景 |
|---|---|---|---|
| `CreatePersonSuccess` | 2000 | Success | 成功创建自然人 |
| `CreatePersonFailure` | 2001 | Failure | 创建自然人失败（含 Identity 错误） |
| `UpdatePersonSuccess` | 2002 | Success | 成功更新自然人 |
| `UpdatePersonFailure` | 2003 | Failure | 更新自然人失败 |
| `DeletePersonSuccess` | 2004 | Success | 成功删除自然人 |
| `DeletePersonFailure` | 2005 | Failure | 删除自然人失败 |
| `ChangePasswordSuccess` | 2006 | Success | 修改、重置或移除密码成功（含管理员重置与用户修改） |
| `ChangePasswordFailure` | 2007 | Failure | 修改/重置密码失败（密码历史、最短使用期限、校验错误等） |

> 另：Duende IdentityServer 自身事件使用 Duende 的事件 ID 与名称，事件开关在 `AuthCenterWebApp` 的 `IdentityServer` 配置中（`options.Events.RaiseSuccessEvents/FailureEvents/InformationEvents/ErrorEvents`）控制。

## 配置审计策略

- `AuditEventsOptions` 控制 `IdSubjects` 事件是否被引发：`RaiseSuccessEvents`、`RaiseFailureEvents`、`RaiseInformationEvents`、`RaiseErrorEvents`。默认值为 `Success=true`、`Failure=true`、`Information=false`、`Error=false`。
- `AuthCenterWebApp/appsettings.json` 中的 `AuditEventsOptions` 节把上述四项均配置为 `true`；`AdminWebApp` 未显式配置时使用默认值。
- Duende 事件开关位于 `AuthCenterWebApp/Program.cs` 的 `AddIdentityServer(options => { options.Events... })` 中，当前四项均开启。

## 审计日志的存储与查询

- `AuthCenterWebApp` 与 `AdminWebApp` 的 Serilog 配置会过滤 `SourceContext` 为以下两个来源的日志：
  - `Duende.IdentityServer.Events.DefaultEventService`
  - `IdSubjects.SecurityAuditing.DefaultEventService`
- 命中的事件经 Serilog 的 SQL Server sink 写入数据库表 `AuditLog`，并附带 `EventId`、`Source` 列。事件正文以 JSON 形式记入日志消息，包含类别、事件类型、用户名、操作者 IP 等字段。
- 实体模型为 `IdSubjects.SecurityAuditing.AuditLogEntry`（`LoggingDbContext.AuditLog`，迁移位于 `AlphaId.EntityFramework/Migrations/LoggingDb/`）。
- 管理中心通过 `AuditLogViewer` 查询日志，页面位于 **系统设置 → 安全 → 审计**（`AdminWebApp/Areas/SystemSettings/Pages/Security/Auditing/Index`）。
- 如需将审计日志同时发送到文件、Seq 等专门日志中心，可在 `Program.cs` 的 Serilog 审计日志管线中追加对应 sink。

## 其他审计记录

- **RADIUS 认证日志**：每次真实执行的 RADIUS 认证（成功/失败）记录在独立的 `RadiusAuthLog` 表，在管理中心 **RADIUS → 认证日志** 查看。
- **RADIUS 执行审计**：配额超限自动执行（Disconnect / CoA）与管理员手动强制下线记录在独立的 `RadiusEnforcementLog` 表，在管理中心 **RADIUS → 执行日志** 查看。
- **Kerberos**：Alpha ID 不实现 Kerberos KDC，Kerberos 场景保留 Active Directory 或其他 KDC 组件提供，因此系统无 Kerberos 相关审计事件。
