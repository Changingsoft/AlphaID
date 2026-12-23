# 调试托管账户

托管账户主要是指在目录服务中管理的用户账户。AlphaID支持对托管账户的关联管理，例如同步修改登录密码等。

## 调试目录服务账户

我们使用ADLDS来模拟目录服务，要调试目录服务账户，你需要先准备ADLDS相关服务。

- 目录服务相关资料在`/eng/ADLDS`文件夹内，辅助脚本在`/eng/scripts`。
- 样例数据不再预先创建目录服务或目录账户；目录服务与账户关联需按下文在管理中心中配置。

以下是准备ADLDS的步骤。

### 1、添加ADLDS功能。

请从控制面板--程序--打开关闭Windows功能，添加Active Directory轻型目录服务。

![安装Active Directory轻型目录服务](/docs/Toturials/Install-AD-LDS.jpg)

### 2、从开始菜单找到打开“Active Directory轻型目录服务安装向导”

实例名和描述可以随意填写，实例名将用作Windows服务的名称。如下图。
![实例名称和描述](/docs/Toturials/Add-ADLDS-instance-wizard1.png)

请确保端口号为LDAP常用端口，如下图。

> 如果你计划使用其他端口号，请务必在管理中心的目录服务配置中填写带端口号的服务器地址（例如 `localhost:636`）。

![端口号](/docs/Toturials/Add-ADLDS-instance-wizard2.png)

创建一个名为`DC=changingsoft,DC=com`的命名分区

![命名分区](/docs/Toturials/Add-ADLDS-instance-wizard3.png)

添加用户类架构

![用户类架构](/docs/Toturials/Add-ADLDS-instance-wizard4.png)

### 3、恢复实例状态

请从LDF文件恢复用户条目。它位于`/eng/ADLDS/users.ldf`。

``` powershell
ldifde -i -f "<LDF_FILE>" -s localhost -v
```

这将把相关调试用户添加到目录中。要浏览目录内容，可以使用ADSI编辑器或其他目录浏览器程序。


### 4、准备数据库并在管理中心配置目录服务

先运行 `DatabaseTool` 准备数据库（迁移与内置/样例数据；**该工具不会自动写入 `DirectoryService` / `LogonAccount`**）。

``` powershell
.\DatabaseTool.exe --environment Development
```

然后启动 `AdminWebApp`，按以下步骤添加目录服务并绑定账户：

1. 进入 **系统设置 → 目录服务**，点击「添加目录服务」，填写名称、服务器 `localhost`、LDAP 类型 `ADLDS`、Root DN `DC=changingsoft,DC=com`、用户 OU、UPN 后缀等连接参数并保存；
2. 进入 **用户管理 → 打开用户（如 `liubei`）→ 账户 → 托管账户**，选择「创建新账户」或「绑定已有账户」，关联到 AD LDS 中的对应用户条目。

要用 `SSMS` 检查配置结果，可查看数据库表 `DirectoryService` 与 `LogonAccount` 中是否存在数据行。

### 5、导出和备份

若要导出目录数据，可使用以下命令，这将生成可用来恢复实例状态的可导入的ldf文件。

``` powershell
ldifde -f "<OUTPUT_FILE>" -s localhost -d DC=changingsoft,DC=com -r "(objectClass=user)" -l dn,objectClass,cn,distinguishedName,instanceType,name,objectCategory,msDS-UserAccountDisabled,sn,givenName,displayName,mobile -v
```