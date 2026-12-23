# Alpha ID 部署指南

## 需求

### 您组织的IT基础设施

在部署该系统前，如果您的组织通常具有这些IT基础设施服务，则可以支持某些功能特性，或提供更加优秀的应用体验。

* 电子邮件系统

如果组织具有自己的电子邮件系统，则可以借助电子邮件系统来实施用户邮件真实性验证、邮件通知消息、通过邮件重设密码等功能。Alpha ID 使用标准的 SMTP 协议来处理邮件发送。

* 短信发送服务

组织具有从运营商向移动电话号码发送短信的服务，则可以利用短信完成移动电话号码验证、找回密码、多因子登录验证。

> 由于没有标准化的短信接口规范，组织需要自己实现短信发送服务（开发环境下会替换为不实际发送的调试实现）。

### 现有标识基础设施

如果您的组织现存有标识基础设施（例如 Active Directory），则 Alpha ID 的设计目标是替代并形成更通用的基础设施。这意味着 Active Directory 可以被 Alpha ID 纳管，但目前还存在一些限制：

* Alpha ID 已内置独立的 RADIUS 服务（认证、计费/会话聚合、用量配额与 RFC 5176 动态授权），支持 PAP / MS-CHAPv2 / PEAP / MAB 认证方式，可替代 Active Directory + NPS 提供 RADIUS 服务。详见 [RADIUS 服务部署指南](RADIUS-Deployment.md)。
* Alpha ID 的定位是提供通用的身份基础设施（Web 单点登录使用 OIDC/OAuth，网络接入使用内置 RADIUS 服务），**不实现 Kerberos KDC（密钥分发中心）**。Windows 域生态（IIS Windows 集成认证、SMB 文件共享、SQL Server Windows 登录、RDP 域登录等）同时依赖 Kerberos/NTLM、域成员关系、SPN、PAC 等整套实现，单独提供 KDC 并不能替代 Active Directory，因此 Kerberos 不在 Alpha ID 的实现范围内。
* 若组织仍需 Kerberos 协议服务，请保留 Active Directory 或其他 KDC 组件作为域身份服务；Alpha ID 通过 OIDC 联邦与目录服务/托管账户（见下文「与 Active Directory 结合使用时的限制」）与之协同，并按需以 RADIUS 服务替换 NPS。
* 如果您计划纳管 Active Directory，则 Alpha ID 需要部署在 Windows Server 平台上，原因是 Directory Services 组件目前仅在 Windows 平台上支持，我们正在寻求其他跨平台的替代方案。

### Web代理

Web代理，又称为反向代理。如果您的组织具有统一的Web代理服务，则可以利用Web代理简化负载均衡和弹性扩容，还有助于确保您的组织的全球信任证书SSL/TLS私钥得到统一保护和管理。

您需要向组织提出申请，以分配合适的Web代理。申请时，应告知组织您的服务节点的计算能力，以便Web代理可以根据服务节点的负荷合理分配访问流量。

#### Web代理应提供的请求头

Web代理应至少发送以下请求头，以便服务能正确识别客户端和代理转换中的细节：

*请求头不区分大小写*

|Header|Description|
|---|---|
|x-forwarded-for|指示客户端来源IP地址或IP:Port|

#### 在Web代理后采用HTTP通信的注意事项

当客户端与反向代理采用HTTPS通信，但反向代理与本系统采用HTTP通信时，本系统需要反向代理发送以下请求头，以正确识别通信方案。

|Header|Description|
|---|---|
|x-forwarded-proto|指示客户端与反向代理通信采用的方案，值为http或https|

## 预配置

按各应用程序（`AuthCenterWebApp`、`AdminWebApp`、`AlphaIdWebAPI`，以及需要时独立部署的 `AlphaId.RadiusService`）的 `appsettings.json` / 环境配置，填写连接字符串、系统 URL、OIDC/证书等配置。

数据库连接字符串**不要包含 `MultipleActiveResultSets=True`**：EF Core 不需要它，开启后会导致显式事务中 `SaveChanges` 的 Savepoints 被禁用并触发警告。

## 初始运行

运行 `DatabaseTool` 以准备初始数据库（执行迁移并补齐内置数据；生产默认不删除数据库、不写入样例数据）。配置项与参数说明详见 [DatabaseTool 说明](../src/AlphaID/DatabaseTool/README.md)。

## 升级

如果您组织已存在 Alpha ID 旧版本，则执行升级部署：更新程序文件与配置后，运行 `DatabaseTool` 执行迁移并补齐内置数据（默认 `DropDatabase=false`、`ApplyMigrations=true`、`AddInitData=true`、`AddTestingData=false`）。

**执行升级可能具有一定风险，在开始升级前请务必进行详细评估并备份数据。**

## 多实例和负载均衡

Alpha ID 支持多实例部署。

运行实例所需资源有差异时，应在负载均衡器上调整分发比例，以避免遇到性能瓶颈。

系统未内置专用的 HTTP 健康检查端点；可使用依赖方注册的 OIDC 发现文档（如 `/.well-known/openid-configuration`）或任一公开页面做代理层探活。`AlphaId.RadiusService` 为 UDP 服务，请通过系统服务状态与日志监控（详见 [RADIUS 服务部署指南](RADIUS-Deployment.md)）。多实例下 RADIUS 的 EAP 会话粘性、`StateSigningKey` 与端口要求见该文档。

## 限制

### 与Active Directory结合使用时的限制

当Alpha ID计划与Microsoft Active Directory结合使用时，下列系统组件需要部署在加入域环境的Windows Server服务器上，因为操作Active Directory的部分组件目前不支持其他操作系统。
