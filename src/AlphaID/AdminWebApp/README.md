# Alpha Admin Web Application

Alpha Admin Web Application 是用于管理 Alpha ID 的 Web 应用程序，供组织的标识管理员使用。

## Database Migrations

所有 DbContext 的迁移统一位于 `src/AlphaID/AlphaId.EntityFramework/Migrations/`，由 `DatabaseTool` 和集成测试共用的 `AlphaId.DatabasePreparation` 装配并应用。AdminWebApp 使用的 `OperationalDbContext` 迁移位于 `Migrations/AdminWebAppDb/`。

### Create migrations

不要在本目录单独执行 `dotnet ef migrations add`；请使用 `AlphaId.EntityFramework/Add-Migrations.ps1` 一次生成全部上下文的迁移，或按单条命令模板执行（必须提供 `--project`、`--startup-project DatabaseTool.csproj`、`--framework` 与 `--output-dir`）：

```powershell
.\AlphaId.EntityFramework\Add-Migrations.ps1 <MigrationTitle>
```

详见 [`src/AlphaID/DatabaseTool/README.md`](../DatabaseTool/README.md) 的「创建迁移」一节。

### Apply migrations

使用 `DatabaseTool` 执行迁移（数据库连接串配置在 `DatabaseTool` 的 appsettings 或环境变量中）：

```powershell
dotnet run --project src/AlphaID/DatabaseTool/DatabaseTool.csproj -c Debug
```

参数与配置节说明见 [`src/AlphaID/DatabaseTool/README.md`](../DatabaseTool/README.md)。
