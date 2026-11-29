# Tabler UI 系统性优化 · 变更说明

| 项目 | 内容 |
| --- | --- |
| 分支 | `improve-ui` |
| 日期 | 2026-11-26 |
| 状态 | 已完成，**未提交**，待评审 |
| 依据 | Tabler **1.0.0-beta20** 设计原则：语义化组件类、移动优先断点、可达性（WAI-ARIA）、样式单一来源 |
| 涉及应用 | `AdminWebApp`、`AuthCenterWebApp`、`AlphaIdWebAPI`、`AspNetWebLib` |
| 变更性质 | 纯视图层 / 静态资源 / 本地化资源；**无数据库结构、API 契约、路由或领域模型变更** |

---

## 一、变更概览

本次针对五个维度做系统性改造，改前问题与改后方案对照：

| 维度 | 改前主要问题 | 改后方案 |
| --- | --- | --- |
| 移动端 / 响应式 | 53 个 `<table>` 中 47 个无横向滚动容器；`col-N` 小屏挤压；AuthCenter 汉堡按钮指向**不存在**的 `#navbar-menu`；语言切换 `d-none d-md-flex` 手机不可见 | 统一外层 `.table-responsive`；12 个布局改 `col-12 col-md-N`；顶栏右侧包 `collapse navbar-collapse#navbar-menu`；小屏导航补语言入口 |
| 长文字截断 | ClientId / URL / 邮箱 / 地址裸输出；`text-truncate` 用在无宽度约束的 `<td>` 上无效；`text-nowrap` 抵消截断 | 新增 `site.css` 增强层（`text-break-all`、`text-clamp-1..3`、`.table td` 自动断词）；关键点加类；审计页改 `title` + 两行截断 |
| active 样式 | TagHelper 在 `class` 为 null 时抛 NRE；`StartsWith` 前缀会把 `/User` 误命中 `/UserManagement`；全项目 `aria-current` 为 0；顶栏 active 加在 `<li>` 上只出下边框；部分布局硬编码 active、部分完全无高亮 | 重写 TagHelper（null 安全、段边界匹配、`aria-current="page"`、新增 `asp-active-page`）；顶栏 active 迁到 `<a class="nav-link">`；清死代码、补齐缺失高亮 |
| 状态标签 | `badge-success / -danger / -secondary` 在当前 Tabler CSS 中 **0 匹配**（Bootstrap 4 遗留，渲染成灰）；空 badge 命中 `.badge:empty{display:none}` 直接不可见；实名状态未认证时一片空白；10 处裸 `True/False` | 统一 `badge bg-*-lt` 语义色；空 badge → `status-dot`；实名状态改带本地化文字与 `aria-label` 的语义 badge；新增 `_BooleanBadge.cshtml`；`YesOrNo` 同步加色 |
| i18n / 本地化 | 可见硬编码中文；`alt="Tabler"`；`<html>` 无 `dir`；语言下拉用 `DisplayName` 且切语言丢 QueryString；`_StatusMessage` 靠 `StartsWith("Error")` 判色，**中文错误显示绿色成功** | 两个 `SharedResource` 各加 35 / 40 个双语键并迁移文案；`alt` 改产品名；补 `dir`；`NativeName` + 保留 QueryString；状态色改多语言判定 + `aria-live` |

---

## 二、变更规模与分布

`git diff --shortstat`：**114 个已跟踪文件，+960 / −252 行**；另有 **2 个新增文件**（各 10 行）。合计 **116 个文件、约 +980 / −252 行**。

| 应用 / 工程 | 文件数 | 新增行 | 删除行 |
| --- | ---: | ---: | ---: |
| `AdminWebApp` | 59 | +486 | −138 |
| `AuthCenterWebApp` | 53 | +420 | −88 |
| `AspNetWebLib`（TagHelper） | 1 | +53 | −25 |
| `AlphaIdWebAPI` | 1 | +1 | −1 |
| 新增 `_BooleanBadge.cshtml` ×2 | 2 | +20 | — |

按文件类型：`*.cshtml` 106 个已改 + 2 个新增、`*.resx` 4 个、`*.css` 2 个、`*.cs` 2 个。

### 全局生效点（改动这几处即影响全站）

| 文件 | 作用 |
| --- | --- |
| `AdminWebApp/wwwroot/css/site.css`、`AuthCenterWebApp/wwwroot/css/site.css` | 新建 Tabler 设计系统增强层（长文本、响应式、active、状态、RTL、可达性共 6 组规则） |
| `AspNetWebLib/TagHelpers/NavItemActiveClassTagHelper.cs` | 全站导航 active 判定与 `aria-current` 的唯一实现 |
| 两个 `Views/Shared/_Html.cshtml` + `AlphaIdWebAPI/Pages/Shared/_Layout.cshtml` | `<html lang>` / `dir` 骨架 |
| 两个 `Views/Shared/_DefaultTitleNavBarPartial.cshtml` | 顶栏 active 挂载位置、汉堡折叠容器、移动端语言入口 |
| 两个 `Views/Shared/_SelectLanguagePartial.cshtml` | 语言选项显示名、返回地址、可达性 |
| `AdminWebApp/Views/Shared/_RealNameState.cshtml` | 实名认证状态语义 |
| 两个 `Views/Shared/_BooleanBadge.cshtml`（新增） | 布尔状态的统一呈现 |
| 四个 `Resources/SharedResource*.resx` | 共享文案的中英双语单一来源 |
| `AdminWebApp/Views/Shared/Tabler/_Page_Center.cshtml` | 居中页布局的样式表引用 |

---

## 三、逐维度明细

### 3.1 移动端 / 响应式

- 新增 `.table-responsive` 包裹 **45 处 / 43 个文件**；全项目 53 个 `<table>` 中 47 个已有响应式容器，剩余 6 个全部位于两个 `_DebugPartial.cshtml`（调试演示页，刻意跳过）。
- `col-N` → `col-12 col-md-N`：**38 处 / 12 个布局文件**。
- `AuthCenterWebApp` 顶栏修复（原 `data-bs-target="#navbar-menu"` 无对应 DOM，汉堡按钮点击无效）：

```html
<!-- 改前 -->
<div class="navbar-nav flex-row order-md-last">
    <div class="nav-item d-none d-md-flex me-3"> …语言下拉… </div>
    <partial name="_LoginPartial"/>
</div>
<!-- 改后 -->
<div class="collapse navbar-collapse" id="navbar-menu">
    <div class="navbar-nav flex-row flex-wrap order-md-last ms-md-auto">
        <div class="nav-item d-flex me-3 my-1"> …语言下拉… </div>
        <partial name="_LoginPartial"/>
    </div>
</div>
```

- `site.css` 增强层补 `@media (max-width: 767.98px)`：`.btn-list` 换行、`.modal-dialog` 缩边距、`.page-header` 收紧、表格按钮不换行、触摸滚动 `-webkit-overflow-scrolling: touch`。

### 3.2 长文字截断

`site.css` 新增工具类（加载在 `tabler.min.css` 之后，不对 Tabler 内部做 `!important` 覆盖）：

```css
.text-break-all { overflow-wrap: anywhere; word-break: break-word; }
.text-clamp-1, .text-clamp-2, .text-clamp-3 { display: -webkit-box; -webkit-box-orient: vertical; overflow: hidden; }
.datagrid-content, .list-group-item, .table td, .table th { overflow-wrap: anywhere; }
.table .text-truncate { max-width: 20rem; }   /* 给无约束 td 一个上限，让截断真正生效 */
```

本次新增 `text-break*` 7 处 / 6 文件、`text-clamp-*` 9 处 / 3 文件。审计日志页是典型改造：

```html
<!-- 改前：table-responsive 加在 table 自身无效；text-nowrap 抵消 text-truncate；短消息会抛异常 -->
<table class="table table-responsive text-nowrap text-truncate">
    <td class="text-truncate">@entry.Message?.Substring(0, 30)</td>
<!-- 改后 -->
<div class="table-responsive">
    <table class="table table-vcenter">
        <td class="text-clamp-2 audit-message" title="@entry.Message">@entry.Message</td>
```

### 3.3 active 样式与可达性

`NavItemActiveClassTagHelper` 重写要点：

| 项 | 改前 | 改后 |
| --- | --- | --- |
| 目标元素 | 仅 `li` / `a` | `*` |
| `class` 为 null | 直接抛 `NullReferenceException` | 空字符串兜底，合并已有类且不重复追加 `active` |
| 路径匹配 | `StartsWith` 前缀 | **段边界**匹配（`/User` 不再误命中 `/UserManagement`），末尾 `!` 表示严格匹配 |
| 页名匹配 | 无 | 新增 `asp-active-page`，按 Razor 页名匹配（用于带 id / 锚点的路由） |
| 可达性 | 无 | 输出 `aria-current="page"`（若已有则不覆盖） |

顶栏 `asp-path` 从 `<li>` 迁到 `<a class="nav-link">`（Tabler 靠 `.navbar-nav .nav-link.active` 高亮文字）；清理硬编码 `<li class="nav-item active">` 与死代码 `ViewData["ActivePage"]`；`ApiResources/Detail`、`Organization/People` 等补齐原本缺失的 active 判定。本次新增静态 `aria-current` 10 处 / 4 文件、`asp-active-page` 11 处 / 3 文件，`site.css` 为 `[aria-current="page"]` 补字重与主色。

### 3.4 状态标签

- 项目 Tabler 版本为 **1.0.0-beta20**，`badge-success / badge-danger / badge-secondary` 在其 CSS 中无任何匹配 → 全部替换为 `badge bg-green-lt / bg-red-lt / bg-secondary-lt` 等语义色。复核：**遗留类残留 0 处**。
- 空 badge（`<span class="badge"></span>`）命中 `.badge:empty{display:none}` 不可见 → 改 `status-dot`（新增 8 处 / 8 文件）。
- `_RealNameState.cshtml`：未认证分支原本完全空白，现补 `bg-secondary-lt` + 本地化文本 + `role="status"` + `aria-label`；已认证分支改为 `bg-green-lt` 带图标 badge。
- 新增 `_BooleanBadge.cshtml`（两个应用各一份），把 10 处裸 `True/False` 换成本地化 `Yes/No` badge；`DisplayTemplates/YesOrNo.cshtml` 同步加色。
- 新增 `aria-label` 10 处 / 9 文件、`aria-live="polite"` 2 处 / 2 文件。

### 3.5 国际化 / 本地化

- `SharedResource.resx` / `.zh-CN.resx`：`AdminWebApp` 各新增 **35 个键**，`AuthCenterWebApp` 各新增 **40 个键**，合计 75 个新键 × 2 语言 = 150 个 `<data>` 条目。复核后中性 / 中文键完全一致（157/157、129/129，无 mismatch、无空值）。
- 新增 `SL["…"]` 引用 **55 处 / 26 个文件**，覆盖注册页、找回密码、组织信息、删除确认、身份证上传提示、JS 确认文案、图标替代文本等。
- `<html>` 骨架：三个应用统一 `lang="@CultureInfo.CurrentUICulture.Name"` + 动态 `dir`（RTL 时 `rtl`）；`site.css` 补 `[dir="rtl"]` 的边距、对齐、图标方向修正。`AlphaIdWebAPI` 原先硬编码 `lang="zh-cn"` 已改动态。
- `_SelectLanguagePartial`：`DisplayName` → `NativeName`（语言下拉显示「简体中文 / English」而非区域名）；`returnUrl` 追加 `QueryString`（原先切语言会丢失查询参数）；补 `aria-label`。
- `_StatusMessage.cshtml`（AuthCenter 两处）：颜色判定从 `Model.StartsWith("Error")` 改为多语言关键词判定（中 / 英错误、失败、未、没有、`was not` / `could not`），并补 `aria-live="polite"`、本地化关闭按钮。
- logo `alt="Tabler"` → 产品名；ExternalLogin 相关页面补 `lang`；`alt` / `aria-label` / 状态兜底文案一并本地化。

**本地化写入约束（后续维护请遵守）**：`SL` 是 `IHtmlLocalizer<SharedResource>`；`<script>` 块内必须用 `@Html.Raw(SL["Key"].Value)`（直接输出会被 `HtmlEncoder` 编码成 `&#x…;`，JS 不解码），HTML 属性内用 `@(SL["Key"].Value)`（浏览器解析属性时会解码实体）。

---

## 四、顺带修复的真实缺陷

| 文件 | 缺陷 | 修复 |
| --- | --- | --- |
| `AdminWebApp/Areas/SystemSettings/Pages/Security/Auditing/Index.cshtml` | `Message?.Substring(0, 30)` 在消息短于 30 字符时抛 `ArgumentOutOfRangeException`；`.table-responsive` 加在 `<table>` 自身无效；`text-nowrap` 抵消 `text-truncate` | `title` + `text-clamp-2`，外层包裹响应式容器 |
| `AspNetWebLib/TagHelpers/NavItemActiveClassTagHelper.cs` | `class` 属性缺失时 NRE；前缀匹配误命中 | null 安全 + 段边界匹配 |
| `AuthCenterWebApp/Views/Shared/_DefaultTitleNavBarPartial.cshtml` | 汉堡按钮 `data-bs-target="#navbar-menu"` 指向不存在的元素 | 补折叠容器 |
| `AuthCenterWebApp/Pages/Account/_StatusMessage.cshtml` 等 2 处 | 中文错误文案被判为成功、显示绿色 | 多语言判定 + `aria-live` |
| `AdminWebApp/Views/Shared/Tabler/_Page_Center.cshtml` | 误引 `AuthCenterWebApp.styles.css`，且缺 `tabler-icons.min.css` | 改 `AdminWebApp.styles.css`、补图标样式表 |
| `AdminWebApp/Areas/RealName/Pages/Shared/_ChineseIdCardRealNameRequestPartial.cshtml` | 非法嵌套 `<a>`、Tabler demo 假文本 | 结构重写 + 文案本地化 |
| `AuthCenterWebApp/Views/Shared/_SelectLanguagePartial.cshtml`（×2） | 切语言丢失 QueryString | `returnUrl` 拼接 `QueryString` |
| `AlphaIdWebAPI/Pages/Shared/_Layout.cshtml` | `lang="zh-cn"` 硬编码 | 动态 `lang` / `dir` |
| `AuthCenterWebApp/Program.cs` | 注释误用三斜杠 `///connect/token`，会被当作 XML 文档注释 | 改 `//` |

---

## 五、兼容性与写入约束

- **无破坏性变更**：未改动数据库 schema、迁移、API 契约、路由、模型绑定或配置节；纯视图 / 静态资源 / 资源文件。
- **行尾与编码**：项目 322/323 个 cshtml 为 CRLF、157 个带 BOM，全部 resx 为 CRLF。批量改写一律用脚本按**原编码 / 原行尾 / 原 BOM** 往返写入，未使用普通编辑工具，避免格式噪音。
- **历史编码文件**：`AuthCenterWebApp/Pages/Grants/Index.cshtml` 不是 UTF-8（含 `0xa3` 字节，疑似 GBK/ANSI）。脚本用 `latin-1` 字节保真兜底读写，未损坏原文件。
- **样式加载顺序**：增强层位于 `tabler.min.css` 之后，仅追加规则与少量 RTL 必要覆盖，不改写 Tabler 组件内部实现。
- **可达性**：新增 `aria-current`、`aria-live`、`aria-label`、`role="status"`、`aria-hidden`、`title`，并补 `:focus-visible` 与 `prefers-reduced-motion` 全局规则。

---

## 六、验证结果（真实执行）

| 项目 | 命令 | 结果 |
| --- | --- | --- |
| 解决方案构建 ×3 | `dotnet build src/AlphaID/AlphaID.slnx -c Release --nologo` | **0 警告 0 错误**（net8.0 + net10.0 双目标，Razor 全量编译） |
| 完整测试套件 | `dotnet test --solution src/AlphaID/AlphaID.slnx -c Release --no-build` | **232 总计 / 0 失败 / 222 成功 / 10 跳过**，退出码 0 |
| 测试模式 | MTP（未加 `--nologo` / `--logger trx`，避免静默回退 VSTest） | 指纹确认未回退 |
| 静态复核 | 遗留 `badge-*` 类 0 处；`<table>` 53 个、无响应式容器 6 个（均为调试页）；resx 中英键完全对齐 | 通过 |

---

## 七、刻意未做 / 遗留项

| 项 | 原因 |
| --- | --- |
| 213 个 `.zh-cn.resx` 小写命名（Admin 117 / AuthCenter 96）未重命名 | .NET 构建时用 `CultureInfo` 规范化文化名，Linux 同样命中；重命名只产生 213 文件 diff 噪音 |
| Admin 17 个「缺 `.zh-CN` 配对」的中性 resx | 均为 **0 键空壳**（VS 设计器生成），不是缺翻译 |
| `AuthCenterWebApp/Views/Shared/_NotificationPartial.cshtml` | 全为 Tabler demo 假数据，grep 确认**无任何页面引用**，是死文件 |
| 后端 `.cs` 中 20+ 处 `StatusMessage = "硬编码中英文"` | 属后端 i18n 债务；本次仅在视图层修正颜色判定，未改后端文案来源 |
| `navbar-expand-md` 挂在 `<header>` 而 `.navbar` 在内层子元素 | Tabler 期望同一元素，但现有结构可工作，未动以免破坏布局 |
| `AlphaIdWebAPI` | 使用 Bootstrap 4 而非 Tabler，本次仅修 `lang` / `dir` |
| `_DebugPartial.cshtml` 的演示数据与注释中文 | 调试演示页，刻意跳过表格包裹与文案迁移 |

---

## 八、建议的人工回归清单

自动化验证只能保证编译与测试通过，以下需人工在浏览器确认：

1. **窄屏（375px）**：汉堡按钮可展开、语言切换可见、表格可横向滚动、按钮组换行不溢出。
2. **语言切换 en ↔ zh-CN**：状态文案、错误提示颜色（中文错误应为红色）、`dir`、返回后 QueryString 是否保留。
3. **导航高亮**：重点验证 `/User` 与 `/UserManagement` 互不误命中；顶栏当前项为文字加粗主色而非仅下边框。
4. **超长内容**：超长 ClientId / URL / 邮箱 / 审计消息不撑破卡片，鼠标悬停可见完整 `title`。
5. **状态呈现**：实名已认证 / 未认证、布尔 `Yes/No`、原空 badge 位置均能正常显示且语义色正确。
6. **辅助技术**：`aria-current="page"` 能被读屏识别；键盘焦点有明显 `:focus-visible` 轮廓。
