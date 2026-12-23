# 实名认证

## 概述

实名认证是指通过与自然人个体关联的、由权威机构签发的证明材料来证明自然人姓名等信息的真实性和有效性。

实名认证在某些企业应用中较为重要，能够明确建立起账户身份与自然人个体之间的明确关系，有助于溯源和人力资源管理。

## 实现

实名认证功能是一个可扩展的特性，通过 `IdSubjects.RealName` 项目提供领域模型，`AlphaId.EntityFramework/RealName` 提供 EF Core 存储（`RealNameDbContext`）。核心组件：

### 实名认证管理

- `RealNameManager<T>`：管理自然人的实名认证信息。每个自然人的实名认证信息用派生自 `RealNameAuthentication` 的类型表示（如 `DocumentedRealNameAuthentication`，其证明材料为 `IdentityDocument`，具体如中国居民身份证 `ChineseIdCardDocument`）。一个自然人可以有多个实名认证记录。
- `RealNameAuthentication` 记录 `PersonName`、`ValidatedAt`、`ValidatedBy`、`ExpiresAt`（可空）、`Remarks` 等信息，其本身不会验证个人真实性与有效性——创建认证时即视为信息已经审核通过。
- `RealNameManager<T>.AuthenticateAsync(person, authentication)` 在保存认证记录的同时，会把认证中的姓名写回自然人的 `FamilyName` / `GivenName` / `MiddleName` / `Name`。
- `RealNameManager<T>.IsAuthenticated(personId)` 当前只判断该自然人是否存在实名认证记录，**不检查 `ExpiresAt` 是否过期**；需要判断有效期时请由调用方检查 `ExpiresAt`。
- `RealNameManager<T>.ResetAsync(personId)` 会删除该自然人的全部实名认证记录。

### 实名认证请求与审核

`RealNameRequestManager<T>` 负责实名认证的申请与审核：

- 创建请求（`CreateAsync`）会写入 `WhenCommitted`；若配置了 `IRealNameRequestAuditorProvider`，会依次调用各 `IRealNameRequestAuditor` 自动审核，全部通过则自动走 `AcceptAsync`。
- `AcceptAsync` 设置审核结果与 `AuditTime`，并调用 `request.CreateAuthentication()` 生成 `RealNameAuthentication` 后交由 `RealNameManager<T>.AuthenticateAsync` 生效；`RefuseAsync` 记录拒绝审核结果。
- 具体请求类型如 `ChineseIdCardRealNameRequest`（中国居民身份证），请求记录与证明材料（`IdentityDocumentAttachment` 等）保存在 `RealNameDbContext`。

鉴于实名认证的复杂多样性，可以基于 `IRealNameRequestAuditor` 等扩展点实现适合组织的审核业务逻辑；管理端页面位于 `AdminWebApp/Areas/RealName`。

### 个人信息更改约束

目前**没有**领域层的全局实名认证拦截器（不存在 `RealNameInterceptor` 之类的统一 SaveChanges 拦截器）。现有限制仅体现在 `AuthCenterWebApp` 用户设置 → 个人资料 → 姓名修改页面：页面加载时检查是否存在实名认证记录，若存在则返回错误提示禁止修改姓名。其他入口（如管理中心的个人资料维护、API）不自动受此限制，如需全局约束应在业务层或新的拦截器机制中统一实现。
