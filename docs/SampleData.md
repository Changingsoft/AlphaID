# Alpha ID 样例数据

使用 DatabaseTool 创建数据库时可选写入样例数据（`AddTestingData=true`），供开发调试和集成回归测试使用。
数据本身定义在 `AlphaId.TestingData` 项目（参见 [DatabaseTool/README.md](../src/AlphaID/DatabaseTool/README.md) §2.1.2），
完整字段（昵称、简介、拼音、出生日期、地址、头像、外部登录、银行账户、密码历史等）以 `AlphaId.TestingData/SampleData.*.cs` 为准。

集成测试会自建数据库并自动灌入这些样例数据，无需事先执行 DatabaseTool，也不需要手工准备数据。
两者跑的是同一套装配（`AlphaId.DatabasePreparation`），差别只是 `AddTestingData` 开关。

> `AlphaId.TestingData` **仅供开发调试与集成测试使用**：它只被 `AlphaId.DatabasePreparation` 引用，
> 而产品程序集（WebApp / WebAPI）不引用那一层，因此样例数据不会进入生产。

## 自然人

共 14 个样例自然人；有密码的账号密码明文均为 `Pass123$`（`SampleData.Password`，代码中保留了与历史数据库一致的三种哈希 `PasswordHashA/B/C`）。

|Id|姓名|UserName（登录名）|Email|Phone Number|密码|
|---|---|---|---|---|---|
|`d2480421-8a15-4292-8e8f-06985a1f645b`|刘备|liubei|liubei@sanguo.net|+8613812340001|`Pass123$`|
|`bf16436b-d15f-44b7-bd61-831eacee5063`|关羽|guanyu|guanyu@sanguo.net|+8613812340002|`Pass123$`|
|`c12c61e6-49a3-4f6d-8cea-7f039ec371a1`|张飞|zhangfei|zhangfei@sanguo.net|+8613812340003|`Pass123$`|
|`f23eef91-e089-4164-99a7-909cdae5eac7`|诸葛亮|zhugeliang||+8613812340004|`Pass123$`|
|`020d87bb-a337-457c-af6d-53bc2d355579`|曹操|caocao|||`Pass123$`|
|`1ccfec51-9ad1-456c-8e1e-ce4839d2ca3d`|孙权|sunquan||+8613812340006|`Pass123$`|
|`9662c73b-78d3-4bde-96ac-017c0f754b68`|孙策|sunce||+8613812340011|`Pass123$`|
|`77750ac0-813b-4da9-91df-540432117d46`|周瑜|zhouyu||+8613812340012|`Pass123$`|
|`0f7fc2c8-34b6-417e-a4e4-604bd4cbac01`|董卓|dongzhuo||+8613812340009|`Pass123$`|
|`2b8e184c-c6a5-45d7-8132-8aa53eaf3fd4`|吕布|lvbu||+8613812340007|`Pass123$`|
|`cc9b802c-26ee-409b-ab7f-951f5bd26190`|袁绍|yuanshao||+8613812340010|`Pass123$`|
|`c2f7cf9b-4dec-4c05-8451-da58c9b0f39f`|杨修|yangxiu||+8613812340008|`Pass123$`|
|`adbb8d41-2a89-42b0-a272-5e0a9a324bb5`|司马昭|simazhao||+8613812340013|`Pass123$`|
|`704bdb5a-bf01-4744-b8c2-f9da7cb28933`|花木兰|jjfjj||+8613887451234|无|

> 有密码的用户同时写入了 `NtHash`（供 RADIUS 的 MS-CHAPv2 / PEAP 认证使用）。

## 组织

|ID|名称|住所|负责人|联系方式|
|---|---|---|---|---|
|`1c86b543-0c92-4cd8-bcd5-b4e462847e59`|北魏集团|许都|曹操|0374-88910001|
|`5288b813-e1f4-4fd3-a342-6f21a4c3fef7`|东吴集团|建业|孙权|025-20481536|
|`a7be43af-8b49-450e-a600-90a8748e48a5`|蜀汉集团|成都|刘备|028-76008888|
|`c50f590b-5757-4e64-aaf8-0c924dc4e912`|诸葛丞相府管理公司|四川省成都市浆洗街28号|潘益|028-76152421|

补充：北魏集团成立日期 `1996-10-07`；蜀汉集团带有 WGS 84 坐标（经度 `104.140346772`，纬度 `30.674521447`，不可取整）；东吴集团曾用名「改名前的有限公司」（弃用日期 `2022-06-01`）。

## 组织关系

|组织|个人|职务（Title）|特性|
|---|---|---|---|
|北魏集团|曹操||创建者（Owner）|
|东吴集团|孙权||创建者（Owner）|
|东吴集团|孙策|||
|蜀汉集团|刘备|皇帝|创建者（Owner）|
|蜀汉集团|关羽|汉寿亭侯||
|蜀汉集团|张飞|将军||
|蜀汉集团|诸葛亮|丞相||

> 样例成员的可见性使用默认值 `Private`；诸葛丞相府管理公司当前没有成员。

## 管理后台角色

|用户|角色|
|---|---|
|刘备（`liubei`）|`Administrators`|
