# 结对 sub 声明（Pairwise Subject）

> 状态：设计已定稿，按本方案实现。用户端的“我用过的应用”页面不在本期范围；跨依赖方令牌交换（RFC 8693）另行排期。

## 概述

结对 sub 声明是指在一个信任体系下，对任一特定用户，访问任一依赖方业务系统时，签发用户与该依赖方系统结对关联的 sub 声明，在依赖方系统内部能够唯一地标识用户。

同一个用户在不同的依赖方系统中获得的 sub 声明不同，且不可反算追踪，以避免依赖方系统在整个信用体系下采集用户信息或追踪用户活动轨迹。结对 sub 声明能有效限制信息采集扩大化，保护用户隐私并提高跟踪难度。

### 问题背景

在一个内部自治的互信系统里，使用一个固定且唯一的用户标识（例如创建用户时随机产生的 UUID）是简单有效的。但在独立或对立的系统之间，这个固定值可能被某个依赖方用来在信任体系的其他依赖方处采集信息、追踪用户。

## 术语与约定

- **本地主体标识（local subject id）**：`NaturalPerson.Id`。登录 Cookie、会话、同意记录、授权记录（Grants）、审计事件等内部数据始终使用本地主体标识，不使用结对值。
- **依赖方标识**：`client_id`（Duende `Client.ClientId`）。一个客户端就是一个依赖方。
- **盐（salt）**：`Clients.PairWiseSubjectSalt`。为空（null 或空白）表示该客户端使用 `public` 主体类型；非空表示使用 `pairwise`。不引入 `subject_type`、`sector_identifier_uri` 等额外客户端元数据。
- **与 OIDC Core §8.1 的差异**：标准以 sector identifier（通常是 `redirect_uri` 的 host，或 `sector_identifier_uri`）为粒度，并要求同一 sector 内多个客户端得到相同的 sub。本实现按 `client_id` 划分依赖方，粒度更细、隔离更强，属于有意偏离标准；不依赖 `redirect_uri`（客户端可配置多个回调地址且可随时修改，若参与哈希，首次签发结果会取决于用户从哪个入口登录）。将来若引入 sector，需发布新算法版本并重置映射。
- **不依赖 `redirect_uri`**：哈希输入只含 `client_id`、本地主体标识、盐。

## 结对值生成

### 算法与格式（v1）

```
pairwise_sub = base64url_nopad(
    HMAC-SHA256(
        key  = UTF8(client.PairWiseSubjectSalt),
        data = ASCII("AlphaID-Pairwise-v1") || 0x00 || UTF8(client_id) || 0x00 || UTF8(person_id)
    )
)
```

- 输出固定 43 个 base64url 字符（256 bit，无 `=` 填充），满足 OIDC 对 `sub` 不超过 255 ASCII 字符的要求。
- 域分隔前缀 `AlphaID-Pairwise-v1` 用于区分用途与算法版本；表格中 `Algorithm` 列记录生成时使用的版本。
- `client_id` 参与消息哈希：即使两个客户端误用同一把盐，也会得到不同的结对值，不能跨客户端关联。
- 盐由强随机数生成，建议 32 字节 base64url（43 字符，列宽上限 200）；管理界面可手工录入，但非空时不少于 16 字符。
- 本地主体标识不进入输出值，也不出现在其他声明里。

### 生成时机

结对值在**签发令牌时**产生：只要客户端启用了 pairwise，首次为该（客户端，用户）组合签发令牌时计算并持久化；此后一律读取持久化值。因为只有签发过令牌才会产生结对值，持久化记录也天然成为“该用户与哪些依赖方建立过结对关系”的审计依据。

## 持久化

表 `OidcPairwiseSubject`（`AlphaIdDbContext`，`AlphaIdDb` 迁移）：

| 列 | 类型/约束 | 说明 |
| --- | --- | --- |
| `Id` | 自增主键 | |
| `ClientId` | nvarchar(200)，必填 | 依赖方客户端标识 |
| `SubjectId` | nvarchar(50)，必填 | 本地主体标识 `NaturalPerson.Id` |
| `PairwiseSubjectId` | nvarchar(64)，必填 | 结对的 `sub` |
| `Algorithm` | nvarchar(16)，必填 | 算法版本，当前为 `v1` |
| `CreatedAt` | datetimeoffset，必填 | 首次生成时间 |
| `LastIssuedAt` | datetimeoffset，必填 | 最近一次用于签发的时间 |
| `ResetAt` | datetimeoffset，可空 | 为空表示活跃；非空表示已被重置（软失效） |

索引：

- `(ClientId, SubjectId)` 唯一，过滤条件 `[ResetAt] IS NULL`；
- `(ClientId, PairwiseSubjectId)` 唯一，过滤条件 `[ResetAt] IS NULL`；
- `(SubjectId)` 普通索引（按用户审计查询）。

### 生命周期与规则

| 场景 | 行为 |
| --- | --- |
| 盐为空（public） | 直接返回本地主体标识；不查表、不写表 |
| 盐非空，尚无活跃记录 | 按当前盐计算 → 插入 → 返回 |
| 盐非空，已有活跃记录 | 直接返回已有值；修改盐不影响已有记录（`LastIssuedAt` 更新） |
| 修改盐 | 已存在的结对值保持不变，只影响尚未建立结对的新用户或重置后的用户 |
| 清空盐 | 切换为 public，直接使用本地主体标识；持久化记录保留不动 |
| 清空盐后重新设置盐 | 未重置的已有记录仍有效，继续返回原结对值（而非按新盐重算） |
| 重置（按客户端整体） | 将该客户端所有活跃记录的 `ResetAt` 置为当前时间（软失效），不删除历史行；下次签发按当前盐重新计算并插入新行 |
| 并发首次生成 | 依赖过滤唯一索引兜底：插入冲突时捕获 `DbUpdateException`、分离实体并重读已有活跃行返回 |

### 重置的边界

- 仅作废结对映射；**不**撤销该客户端下用户的授权/同意记录（`PersistedGrants` / consent），**不**主动吊销已签发且未过期的令牌，不改动会话。
- 重置后，重置前签发的旧 access token 仍可被资源服务器按 bearer 校验，但调用 `MembershipController` 等需要反查本地用户的接口时，`(client_id, sub)` 已查不到活跃映射，反查失败（返回空结果/无权限），需等客户端用新令牌重新授权。
- 重置是破坏性操作：旧结对值永久不再被 IdP 认可；若需“彻底断开”，应另外撤销该客户端的授权。
- 管理后台记录操作日志（记录操作者与 ClientId）。

## 令牌与端点中的作用范围

- **ID Token**：`sub` 替换为结对值。
- **Access Token（JWT 与引用令牌）**：`sub` 同样替换为结对值（客户端可直接解码 JWT，若保留本地 ID 则隐私目的落空）。
- **UserInfo**：返回的 `sub` 与 ID Token 一致。
- **Back-channel Logout Token**：`sub` 使用对应客户端的结对值；`sid` 不变。
- **Introspection / Refresh**：内省结果取自令牌自身声明，自动为结对值；刷新重新走签发路径，读取持久化记录，值稳定。
- **Device flow / CIBA / ROPC**：与授权码流程走同一签发路径。
- **Client Credentials**：无用户主体，不涉结对。
- 内部会话（ServerSideSessions）、同意（Consent）、Grants 页面仍使用本地主体标识；`sub` 之外的其他声明（`email`、`preferred_username`、`profile` 等）不因结对而改变——结对只解决 `sub` 的跨依赖方关联。

### 接入点（Duende IdentityServer 7.4.12）

Duende 不内置 pairwise，`Client.PairWiseSubjectSalt` 只是模型字段。本实现扩展：

- `IClaimsService`：继承 `DefaultClaimsService`，重写 `GetIdentityTokenClaimsAsync` / `GetAccessTokenClaimsAsync`，将结果中的 `sub` 替换为 `PairwiseSubjectService.GetSubjectIdAsync(clientId, salt, localSubjectId)` 的返回值。`ValidatedRequest.Client` 提供客户端及其盐。
- `IUserInfoResponseGenerator`：继承 `UserInfoResponseGenerator`，重写 `ProcessAsync`，用同一服务替换响应字典中的 `sub`。客户端取自 `UserInfoRequestValidationResult.TokenValidationResult.Client`。
- Back-channel logout：继承 `LogoutNotificationService`，重写 `GetBackChannelLogoutNotificationsAsync`，对返回的 `BackChannelLogoutRequest` 按 `ClientId` 找到客户端盐并改写 `SubjectId`。
- 用户声明/校验：由于 `AddAspNetIdentity` 的 `ProfileService<T>` 按主体 `sub` 查用户，UserInfo 校验与取声明会以结对值查不到用户；用 `PairwiseSubjectProfileService` 包装它，在 `GetProfileDataAsync` / `IsActiveAsync` 中把结对 `sub` 反查为本地主体标识后再继续。
- Discovery：Duende 7.4 的 `CustomEntries` 不会覆盖内置的 `subject_types_supported`（仍只输出 `public`），因此以 `PairwiseSubjectDiscoveryResponseGenerator` 覆盖 `IDiscoveryResponseGenerator`，在结果中写入 `["public", "pairwise"]`。
- 上述服务在 `AddIdentityServer(...)` 之后注册覆盖默认实现。

### 反查

- `IPairwiseSubjectService.ResolveLocalSubjectIdAsync(clientId, pairwiseSubjectId)` 只查活跃记录（`ResetAt IS NULL`），返回本地主体标识或 null。
- `MembershipController`：从 JWT 读取 `client_id` 与 `sub`；若 `(client_id, sub)` 命中活跃映射，使用本地主体标识查询组织成员；未命中则按 public 语义直接使用 `sub`（保持 `client_id` 缺失或 public 客户端的原有行为）。
- 其他 Cookie 场景可继续用 `ClaimsPrincipalExtensions.SubjectId()`（Cookie 中始终是本地主体标识）。

## 管理界面与审计

- 客户端详情“高级”页：保留 `PairWiseSubjectSalt` 输入框，补充非空时不少于 16 字符校验、“生成随机盐”按钮（32 字节随机 → base64url），并更新说明文字；显示该客户端活跃结对数量并提供“重置结对 Sub”操作（需手工输入 ClientId 确认，操作后写入日志）。
- 用户详情新增“OIDC 依赖方”页：只读展示该用户的结对记录（客户端名称/ClientId、结对 sub、创建时间、最近签发时间、状态：活跃或已重置及重置时间），包括已软失效的历史行；不提供单用户重置。
- AuthCenter 用户端不提供“我用过的应用”页面（本期不做）。

## 后续：跨依赖方声明转换（RFC 8693）

依赖方之间的声明转换按 RFC 8693 OAuth 2.0 Token Exchange 实现，另行排期。届时基于本表与反查能力，让依赖方 A 用所持令牌子 `subject_token` 向 IdP 换取面向依赖方 B（`audience=B`）的令牌，新令牌的 `sub` 为 B 的结对值；首期只做冒充语义（无 `actor_token`），要求客户端认证、校验 `subject_token` 归属、按用户同意与策略签发并记录审计。不提供非标准的“sub 翻译”公开接口。
