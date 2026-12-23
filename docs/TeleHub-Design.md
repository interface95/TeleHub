# TeleHub 首版设计

适用场景为**一名管理员、一台服务器、SQLite 持久化、本机 Redis 缓存**。本稿描述计划中的实现，配套 [OpenAPI 3.0.3 接口草案](./telehub.openapi.yaml) 可用于接口评审和前端模拟。现有页面仍使用浏览器内的演示数据。

## 1. 先把产品行为定下来

管理员一次导入一批账号信息。系统给每个账号分配独立的对外 GUID，随后列表、搜索、分组与导出都使用本地数据。**只有显式提交某个 GUID 的状态查询，才查询该账号的脱敏通知状态。有效缓存命中时直接复用，缓存未命中才访问授权来源。** 不启动逐号监听、定时刷新或后台轮询。

首版用演示数据源跑通流程。将来可替换为经授权的脱敏状态源，它只提供最近通知时间或明确的无通知结果。当前原型里标为 Session 的条目是样例。正式导入入口命名为“导入账号清单”，只接收账号元数据。系统不接收 Telegram 会话文件、认证密钥、登录码、两步验证密码或消息原文。下文的管理员密码只用于登录 TeleHub 管理后台。

| 页面 | 保留的交互 | 接入后端后的规则 |
|---|---|---|
| 账号管理 | 批量导入、详情、复制完整 GUID、分组、状态计数、搜索、分页 | 数据重启后保留。支持名称、脱敏手机号、完整 GUID 及页面缩写搜索。状态计数按所有未删除账号统计，分页总数按筛选结果统计 |
| 行内与批量操作 | 三点菜单提供导出 API、导出文件、重置 GUID、移动分组、删除账号 | 行内操作只处理该行。翻页保留勾选，改变筛选清空勾选。重置与删除先展示数量、名称和缩略 GUID，再确认 |
| API 预览 | 选择账号或粘贴完整 GUID，查看 JSON | 打开弹窗、换账号和输入编号不触发查询。提交时仅处理一个账号，响应不包含通知正文 |
| 拉取记录 | 全部、15 分钟、1 小时、24 小时、7 天，按结果和关键词筛选，独立分页 | 按时间倒序。历史保留原编号，失效后标识“已失效”并移除复制入口。预览只预选本页仍有效的账号。此页不提供文件导出 |
| 代理管理 | 名称、HTTP 或 SOCKS5、启停、编辑、数量统计 | 延续原型的清单管理。名称唯一，新增默认停用，不保存地址、口令，不参与状态查询 |
| 设置 → 账号安全 | 修改登录密码 | 部署时设置的初始密码可一直使用，直到主动修改。改密后所有管理端登录会话失效，需用新密码重新登录 |
| 设置 → 查询与下载限制 | 分开设置状态查询和文件下载的启停、最短间隔、每分钟次数、每日次数、缓存时长 | 保存到服务端，下一次请求生效。显示已用次数、剩余额度和下次允许时间。恢复浏览器偏好不影响这些限制 |
| 设置 → 使用偏好 | 浅色、深色、跟随系统，标准或紧凑行高，每页数量，默认导入分组 | 保留浏览器偏好。首次默认深色、标准行高、8 条。当前分组筛选优先于默认导入分组。恢复默认不影响登录密码和业务数据 |

### 两类导出

| 入口 | 格式与字段 | 范围 |
|---|---|---|
| 导出文件 | CSV 或 JSON。严格投影 `name`、`guid`、`group`、`status`、`lastPulledAt` | 只导出账号列表。可选单行、已勾选、当前页、全部筛选结果 |
| 导出 API | TXT 每行一个通知状态地址，CSV 包含账号名、GUID 和状态地址 | 同上。地址不含访问凭据，调用需要独立授权。未配置外部访问时保留 `.invalid` 示例并明确标注 |

当前原型的 `.invalid` 地址只作展示。启用外部接口后，用受信任配置中的 HTTPS 基址拼接第 4 节的 POST 路径，禁止从请求 Host 或导入文件推断基址。导出说明标注 POST、独立授权与 Idempotency-Key。打开下载的地址不会执行查询。

账号文件与当前本地版保持一致。CSV 表头为“账号名称、GUID、分组、上次拉取结果、上次拉取时间（UTC）”，使用 UTF-8 BOM、CRLF、引号转义及公式前缀防护。JSON 使用上述英文字段名。两者的 `status` 都使用页面中文显示值。未拉取时 JSON 时间为 `null`，CSV 时间留空。账号文件不含手机号、历史明细和 API 地址。下载不会新增拉取记录。

## 2. 项目结构和现有代码的对应关系

沿用参考项目的 .NET 10 技术基线，在独立的 TeleHub 仓库中建立一个 Web 项目和一个测试项目。API、页面同源部署，开发时用静态样例模式，生产配置显式选择数据源。没有配置有效数据源时不能静默返回模拟成功。

| 现有依据 | TeleHub 决策 |
|---|---|
| 参考项目的 SDK 与 Web 项目配置 | 采用 `net10.0`、Web SDK、可空检查、隐式 using。SDK 按参考项目的 10.0.400 和 latestFeature 对齐，EF Core、Sqlite、Design 与工具统一为 10.x 的同一补丁版本 |
| 参考项目的 API 启动配置 | 保留 Minimal API、路由分组、静态资源和健康检查的组织方式。Program 只组合依赖与中间件，业务逻辑按功能拆分 |
| 参考项目的测试配置 | 沿用 xUnit v3 和覆盖率采集，集成测试使用临时 SQLite 文件 |
| TeleHub 的 `index.html`、`preview.js`、`preview.css`、`landscapes.svg` | 保留四个页面和现有视觉样式。生产版改用同源 API，保留静态演示作为独立模式。现有 CSP 的 `connect-src 'none'` 仅在联机版改为 `'self'` |

建议落地目录如下，现阶段只交付设计文档。

```text
TeleHub.slnx
src/TeleHub.Api/
  Program.cs
  Features/
    Accounts/       账号、分组、导入、批量操作、导出
    Notifications/  按需状态查询、拉取记录
    Limits/         管理员限额配置、用量核对与缓存策略
    Proxies/        代理清单
    Access/         首次初始化、管理员登录与改密、调用权限
  Persistence/
    TeleHubDbContext.cs
    Configurations/
    Migrations/
  wwwroot/          仅存放公开的页面资源
tests/TeleHub.Tests/
docs/
```

每个功能目录放路由、请求与响应模型、必要的业务处理。直接注入按请求创建的 DbContext，查询只投影需要的列。只有可替换的通知状态来源使用接口 `INotificationStatusSource`。不引用参考项目的桌面应用和客户端程序集。

```mermaid
flowchart LR
  UI["TeleHub 页面"] -->|同源 Cookie| Admin["管理 API"]
  UI -->|显式提交| Check["状态查询"]
  Client["可选的已授权调用方"] -->|受限授权| Check
  Admin --> DB[("本机 SQLite")]
  Admin -->|下载前校验| Limits["权限、授权范围与用量限制"]
  Check --> Limits
  Limits -->|持久化策略与用量| DB
  Limits -->|通过后读取| Cache[("本机 Redis 短期缓存")]
  Check -->|获准且状态缓存未命中| Source["演示或授权的脱敏状态源"]
  Check -->|结果与历史在同一事务提交| DB
```

## 3. 数据模型

内部 `Account.Id` 稳定不变，`PublicId.Guid` 允许轮换。编号的有效期独立保存，记录引用调用时的编号。这样重置、改组、删除都不会把历史改成当前账号信息。

```mermaid
erDiagram
  AccountGroup ||--o{ Account : contains
  Account ||--|{ PublicId : owns
  PublicId ||--o{ PullRecord : identifies
```

| 表 | 主要字段 | 约束与索引 |
|---|---|---|
| AdminCredential | Id、PasswordHash、SecurityStamp、CreatedAt、PasswordChangedAt | 单行，主键限制为 1。PasswordHash 保存框架生成的带盐哈希。SecurityStamp 是每次改密都更新的随机并发标记 |
| LimitSettings | Id、StatusPolicy、DownloadPolicy、Version、UpdatedAt | 单行配置，两套策略按下文的字段分别映射到列。管理员写入时按 Version 做并发检查 |
| UsageEvent | Id、Operation、SubjectId、CallerId、RequestId、PublicGuid?、AcceptedAt、State、DeadlineAt? | 只记录获准请求。索引 (Operation, SubjectId, AcceptedAt)，状态查询另按调用主体和请求 ID 去重。保留期覆盖当日、最近 3600 秒和所有在途操作。已完成查询的长期去重以 PullRecord 为准 |
| AccountGroup | Id、Name、SortOrder | Name 唯一。初始分组沿用运营一组、运营二组、海外业务、测试组 |
| Account | Id、SourceRef、Name、MaskedPhone?、GroupId、LastStatus、LastPulledAt?、Version、CreatedAt、DeletedAt? | 有效行 SourceRef 唯一。按 GroupId、LastStatus、Id 建列表索引。默认排除已删除账号 |
| PublicId | Guid、AccountId、IssuedAt、RevokedAt? | Guid 主键，永不复用。对 RevokedAt 为空的行建立 AccountId 唯一部分索引。有效账号有且仅有一个有效编号 |
| PullRecord | Id、PublicGuid、NameSnapshot、MaskedPhoneSnapshot?、Result、CheckedAt、LastNotificationAt?、CacheHit、ErrorCode?、CallerId、RequestId | PublicGuid 外键指向 PublicId，禁止级联删除。唯一键 (CallerId, RequestId)。索引 (CheckedAt, Id)、(PublicGuid, CheckedAt, Id)、(Result, CheckedAt, Id) |
| ProxyEntry | Id、Name、Protocol、Enabled、Version、UpdatedAt | 规范化名称唯一。Protocol 限 HTTP 和 SOCKS5。独立于账号，不建立虚构的绑定关系 |

- 内部 ID 用正整数，GUID 统一为小写、带连字符的 36 字符文本。时间存 UTC Unix 毫秒整数，响应和文件使用带 Z 的 ISO 8601。页面按本地时间展示。
- LastStatus 限 `idle / success / error`。首次导入为 idle，LastPulledAt 为空。PullRecord.Result 仅有 success 和 error。查询成功且无通知时，LastNotificationAt 为空。状态源不可用时记 error，不能伪装成“没有通知”。
- Account.Version 和 ProxyEntry.Version 是应用维护的整数并发标记。账号管理写入递增版本。拉取摘要另用按时间的条件更新，避免查询行为让管理员的跨页勾选过期。
- 删除采用软删除并撤销当前编号。重新导入相同 SourceRef 生成新账号和新编号。历史按调用时的名称、脱敏号码和编号查阅。通过 PublicId.RevokedAt 判断失效，不依赖过滤后无法读取的账号行。
- 建议拉取明细默认保留 90 天，可配置。维护任务按批清理到期明细，不主动查询账号。旧编号保留撤销标记，导出和访问日志不保存历史明细副本。

## 4. API 与前端对接

完整字段、状态码、鉴权声明见 [OpenAPI](./telehub.openapi.yaml)。管理端使用 `/api` 前缀，按路由组校验管理员身份。健康检查允许匿名访问，`/api/v1` 仅预留单账号通知状态查询。所有限制值均为首版建议，可按负载调整。

| 方法及路径 | 用途 |
|---|---|
| GET /api/health | 存活检查，仅返回健康状态 |
| GET /api/session | 获取已登录管理员信息和防伪请求令牌 |
| POST /api/auth/change-password | 验证当前密码，更新管理员登录密码并注销所有后台会话 |
| GET /api/settings/limits | 管理员读取两套限制策略及配置版本 |
| PUT /api/settings/limits | 原子保存两套策略，版本过期返回 409 |
| GET /api/settings/usage | 管理员查看选定账号的查询用量或自己的下载用量，不触发查询、不消耗额度 |
| GET /api/groups | 加载可用分组 |
| GET /api/accounts | 列表、全局状态计数、筛选总数和分页 |
| GET /api/accounts/{id} | 单个有效账号详情 |
| POST /api/accounts/import | 导入已授权的账号清单，先校验再整批提交 |
| POST /api/accounts/selection | 将全部筛选结果解析成固定的 ID 和版本清单，供用户确认 |
| POST /api/accounts/batch | 单行和批量共用移动、重置、删除逻辑 |
| POST /api/accounts/export | 按固定目标生成账号文件或状态地址文件 |
| POST /api/v1/accounts/{guid}/notification-status | 按需查询一个账号的通知状态。调用会写记录，因此使用 POST |
| GET /api/pull-records | 组合筛选、分页、判断历史编号是否失效 |
| GET、POST /api/proxies | 查询或新增代理条目 |
| PUT /api/proxies/{id} | 编辑名称、协议、启用状态，带预计版本 |

### 现有前端如何接入

| 当前入口 | 接入后行为 |
|---|---|
| `render`、`renderHistory` | 每次只取当前页。取消旧查询或忽略迟到响应。页码从 1 开始，越界回到末页，空列表隐藏页码。两页分别保留筛选和翻页状态 |
| `importPanel`、`confirmAccounts`、`moveGroup` | 从演示数组切换为导入和批量命令。后端成功后再更新列表。409 保留用户上下文并要求重新核对目标 |
| `apiPreview` | 复用当前弹窗。通过同源 Cookie 和防伪头提交。外部授权令牌不进入浏览器。响应里的 null 显示为“暂无通知” |
| `exportPanel`、`downloadFile` | 页面负责选择格式和下载，服务端负责权限、快照及序列化。仅对成功响应下载附件，错误显示在弹窗内 |
| `renderProxies`、`proxyPanel` | 列表更新后重新计算启停数量。界面现有 type 字段映射为 protocol |
| 设置 → 账号安全 | 独立的“修改登录密码”弹窗。只在提交时发送当前密码和新密码，关闭弹窗即清空输入，不经过偏好存储 |
| 设置 → 查询与下载限制 | 从服务端读写策略。查询用量可按账号查看，下载用量按管理员查看。429 显示等待时间并暂时禁用提交，不自动重试 |
| `loadSettings`、`saveSettings` | 保持本地存储。默认分组从名称迁移为 ID，分组丢失时回退到排序第一项 |

### 导入、跨页勾选与批量操作

1. 首版导入 JSON 清单，每条需要非敏感的来源编号 `sourceRef` 和名称，可有已脱敏号码。文件由页面先解析，服务端再次验证字段、长度及格式。来源编号必须命中管理员预先授权的本地清单。清单与导入文件分开维护，导入不能自行授予访问权。来源授权被撤销后停止查询。拒绝未声明字段、原始手机号、重复来源编号和无效分组。建议单次上限 500 条。错误返回行号和错误码，不回显整行。整批失败时不落库。
2. `render()` 改为服务端分页，按 Id 降序。前端用稳定 ID 维护 `Map<id, version>`，不依赖每次请求返回的对象引用。当前页按页面快照取 ID，当前行只取这一行。全部筛选结果调用 selection，复用列表的筛选规则与 Id 降序，取回完整目标后显示准确数量，确认时不重新按条件扩展集合。
3. 单次操作建议最多 2,000 个目标。超限提示缩小筛选范围，不截断。批量写入和导出均校验去重后的目标数、权限、有效状态和版本。出现重复目标、越权或版本冲突时整批失败。新导入账号不能被纳入已确认的删除操作。
4. 移动分组保留编号、上次结果和历史。重置时在一个事务内先撤销旧编号并写入版本，再创建新编号，最后提交。删除时在同一事务撤销编号并标记账号已删除。成功后客户端刷新列表，不清空无关勾选项。
5. 导出在同一读取快照内核对目标和取数，释放事务后生成文件。响应带附件文件名与 `Cache-Control: no-store`。当前导出页的顺序和字段白名单均保留。

例如将两个账号的对外 GUID 轮换，提交的目标包含稳定 ID 和用户确认时看到的版本。

```json
{
  "action": "rotateGuid",
  "targets": [{"id": 12, "version": 3}, {"id": 18, "version": 1}]
}
```

### 一次按需查询如何落库

```mermaid
sequenceDiagram
  participant C as 管理页或已授权调用方
  participant A as TeleHub API
  participant D as SQLite
  participant R as Redis
  participant S as 脱敏状态源
  C->>A: POST 单个 GUID，附请求 ID
  A->>A: 身份、权限、入口限流与输入校验
  A->>D: 验证当前编号并查重
  alt 旧编号或无权访问
    A-->>C: 404，不调用状态源
  else 同一请求已完成且编号仍有效
    A-->>C: 返回原结果
  else 新请求
    A->>D: 短事务检查策略并登记用量
    alt 超过间隔或次数限制
      A-->>C: 429 并提示等待时间
    else 已获准
      A->>R: 尝试读取脱敏状态摘要
      opt 缓存未命中或不可用
        A->>S: 查询此账号的通知时间
        S-->>A: 时间、无通知或失败
      end
      A->>D: 短事务复核编号并提交历史与摘要
      A-->>C: 提交成功后返回状态
    end
  end
```

- 管理页每次主动提交生成新的 `Idempotency-Key`，作为 RequestId，重试沿用原值。先验证当前编号和来源授权，再按调用主体与 RequestId 去重。查重、写事务复核和唯一键冲突后的重读均比较 PublicGuid。相同请求 ID 配不同有效 GUID 返回 409，包括同一账号轮换后的新 GUID。旧 GUID 始终返回 404。去重保留期等同明细保留期。并发重复请求以唯一约束保证只记一次，正在执行的同一请求返回 409，已完成请求按历史重放。
- 在事务外读取状态源，设置超时并传递取消信号。写入前在同一写事务中再次确认授权及编号有效。若已被重置或删除，丢弃结果并返回 404。若已存在同一调用记录则复用其结果。避免把旧请求写到新编号名下。
- 有效查询成功返回 200。来源不可用或超时分别返回 503、504，写一条失败记录并更新摘要。数据库提交失败则两项一起回滚，返回 503。未知编号、鉴权未通过、参数错误和限流不产生拉取历史。
- 摘要以服务端完成时刻为准，较早完成的结果不能覆盖较新的结果。同毫秒按记录 Id 较大的优先。读历史时按 CheckedAt、Id 双降序。保留按页跳转，时间范围和关键词变化归第一页。两个页面的页码与每页条数各自维护。
- 例如下方响应表示成功查询，当前没有可展示的通知。响应不返回账号资料或任何消息内容。

```json
{
  "guid": "1d99bc60-9575-4bf1-8304-9c99ba2482c6",
  "status": "success",
  "lastNotificationAt": null
}
```

## 5. 单机部署及安全边界

### 5.1 首次设置与日常登录

**安装时设置一次，后续沿用。** 单管理员模式下登录页只要求输入 TeleHub 登录密码。初始密码就是正式密码，首次登录无需再改。管理员主动改密后，旧密码立即失效。

| 场景 | 系统行为 |
|---|---|
| 首次部署 | 数据库迁移后，安装人员在服务器本地执行初始化步骤，两次输入自选密码，输入时不回显。校验通过后，在事务中写入唯一的管理员凭据行，首次设置时间与创建时间相同 |
| 尚未初始化 | 提示安装人员完成初始化，管理服务不对外提供业务功能。没有公共初始化接口、注册入口或通用默认密码 |
| 重复安装、升级或重启 | 只读 SQLite 中已有的凭据。重复初始化不覆盖任何值。并发初始化以主键约束保证只有一次成功，不使用覆盖式写入 |
| 日常使用 | GET /login 展示登录页，POST /login 用同一份凭据快照验证密码并签发带对应 SecurityStamp 的 Cookie。若签发前已改密，拒绝旧验证结果，不能给旧登录请求附上新标记。POST /logout 注销当前会话。这些页面表单路由不计入 JSON API |
| 忘记密码 | 仅允许有服务器管理权限的人员在本地显式执行重置流程，按相同密码策略二次确认，原子更新哈希、时间与安全标记，撤销全部管理会话。普通启动和初始化流程均不能重置密码 |

初始化和改密使用相同策略。建议新密码为 15–128 个 Unicode 码点，允许长口令、空格与粘贴，拒绝全空白和常用弱密码。按统一的 NFC 规范化规则校验和比对，不裁剪首尾空格，不截断。使用 ASP.NET Core Identity 的 `PasswordHasher<TUser>` 完成哈希和验证。明文不得写入配置文件、命令行参数、数据库、日志或页面偏好。数据库备份按敏感数据保护。

### 5.2 后台修改登录密码

1. 管理员打开 **设置 → 账号安全 → 修改登录密码**。弹窗包含“当前密码”“新密码”“确认新密码”，提示“保存后，所有设备都需要重新登录”。取消或关闭只清空表单。
2. 前端核对两次新密码一致，向 `POST /api/auth/change-password` 提交 `currentPassword` 和 `newPassword`。确认字段仅用于本地比对。此接口只接受管理员 Cookie 与防伪请求头，不能用外部状态查询凭据改密。
3. 服务端重新验证当前密码、新密码策略和新旧密码不同。使用本次验证时的 SecurityStamp 做并发检查，在同一事务内保存新哈希、新的随机 SecurityStamp 和 UTC 改密时间。冲突、校验失败或写入失败时不执行部分更新。
4. 提交成功后清除当前 Cookie，返回 204。前端清空表单并转到登录页，显示“密码已修改，请使用新密码登录”。旧 Cookie 在后续请求中全部失效。每次验证管理端 Cookie 时通过 `ValidatePrincipal` 核对数据库中的安全标记，失配时拒绝该会话。其他设备下次请求返回 401。
5. 当前密码错误、重复使用旧密码或新密码不合规则返回 400 并提示对应字段。登录失效返回 401，防伪验证失败返回 403，并发修改返回 409，触发限流返回 429。错误及审计日志均不得包含密码、哈希或完整会话标记。改密不修改托管账号的 GUID、分组、拉取记录或外部授权。

### 5.3 查询与下载限制

在 **设置 → 查询与下载限制** 中分两张卡片编辑。以下为建议初值，管理员可以调整。状态查询只涉及通知时间与是否有通知。**Redis、数据库和导出文件均不存放登录验证码、会话凭据或消息正文。**

| 设置项 | 脱敏通知状态查询 | 文件下载 | 允许范围 |
|---|---|---|---|
| 功能开关 | 开启 | 开启 | 关闭后拒绝新请求，返回 403，不影响查看历史和修改配置 |
| 最短请求间隔 | 10 秒 | 5 秒 | 1–3600 秒 |
| 每分钟上限 | 6 次 | 5 次 | 滚动 60 秒，1–60 次 |
| 每日上限 | 100 次 | 30 次 | 每个 UTC 自然日 1–10000 次 |
| 缓存有效期 | 30 秒 | 60 秒 | 0–300 秒，0 表示关闭该项缓存 |

**如何计次**

- 查询以稳定的内部账号 ID 为单位，后台与获准的外部调用共享该账号的额度。轮换 GUID 不清零。下载以管理员身份为单位，单行、批量、当前页、全部筛选，以及“导出文件”和“导出 API”共享同一份下载额度。换格式、换设备、改密码和重新登录不重置用量。
- 一次获准的查询或文件生成请求算一次。下载 100 个账号组成的一个文件只计一次，仍遵守单次最多 2,000 个目标的限制。仅打开弹窗、选择范围、查看用量、校验失败、被限流和已完成查询的幂等重放不计次。**缓存命中也计次**。受理后来源失败、生成失败或下载中断不返还次数，避免失败重试造成资源耗尽。
- 先校验身份、权限、目标版本和参数，再在 SQLite 短写事务内读取当前策略、检查间隔和两个次数窗口，全部满足才登记 UsageEvent。查询以 (CallerId, RequestId) 唯一且绑定原 PublicGuid，防止并发重复扣次。文件下载每次由服务端分配独立请求 ID。完成时在结果事务内把在途状态改为已完成。对超过处理期限的请求，只允许一次从在途改为超时，保留一次用量且丢弃迟到结果。超时清理与用量清理不访问状态源。
- 最短间隔、滚动窗口、每日额度同时生效。达到任一限制，返回 429 和 `Retry-After` 秒数，取所有限制中最长的等待时间并向上取整。页面明确显示限制原因、剩余次数与下次可用时间。每日额度在 UTC 00:00 恢复，间隔和滚动窗口不随午夜清零。管理员调低额度后已用量保留，剩余量最低为 0。
- 例如首次状态查询成功后，第 5 秒再次提交新请求返回 429，至少再等 5 秒。第 12 秒的新请求可命中 30 秒缓存，计为当天第 2 次并写入一条标记为缓存命中的记录。相同请求 ID 的合法重放不会再写入记录。
- 入口对异常流量、重复请求及未登录访问另做基础防护，独立于业务额度。登录、改密、配置保存与查看用量不使用这两份业务额度。

**Redis 的数据边界**

| 用途 | 允许短期保存的数据 | 一致性规则 |
|---|---|---|
| 状态查询 | 成功查询得到的脱敏摘要，只有来源检查时间和可为空的最近通知时间 | 按授权范围、稳定账号 ID、编号版本及策略版本隔离。失败结果不缓存。历史 CheckedAt 为本次请求完成时间，计次用受理时间 AcceptedAt，通知时间仍为来源返回的时间 |
| 文件下载 | 已授权导出的有序目标 ID 与版本清单 | 按管理员、导出种类、格式、目标集合与顺序、策略版本隔离。每次下载仍从 SQLite 快照校验并投影最新字段，按需生成附件。Redis 不保存 CSV、JSON、TXT 正文或下载链接 |

采用绝对过期，命中不续期。重置 GUID、删除、移动分组、撤销授权或更改策略时旧缓存立即不可用。授权和编号有效性始终以服务端当前数据为准。配置版本参与缓存隔离，不参与用量分桶。缓存只存内部读取结果，HTTP 响应使用 `Cache-Control: no-store`。本机 Redis 仅允许服务进程访问。Redis 故障时跳过缓存，继续执行 SQLite 限额检查。无法可靠检查额度时返回 503，不能放行。重启、缓存淘汰和清空缓存均不会重置额度。

### 5.4 访问与运维

- 管理站点同源 HTTPS。Cookie 使用 HttpOnly、Secure 和合适的 SameSite 策略。登录、退出表单与基于 Cookie 的写操作均校验防伪令牌。未登录的管理 API 调用返回 401。
- 对外访问默认关闭。若开启，只允许受信任签发方的 Bearer 身份访问状态查询，校验签名、签发方、受众、有效期、读取权限和目标账号授权。授权绑定稳定账号 ID，发放和吊销交给已有身份系统。GUID 只定位账号，不授予权限。外部身份不得访问管理路由。
- 分别限制登录、修改密码、状态查询和下载频率。业务错误统一使用 Problem Details，附 `code`、`traceId`。日志只记路由模板、内部编号、结果、耗时与跟踪号，不记录请求正文、完整地址、筛选词、凭据或文件内容。反向代理也应用同样规则。
- Web 应用单进程运行，数据库置于站点目录外的本机持久目录，限制服务账号读写权限。启用外键和 WAL，控制写事务长度。数据库忙时有限等待，超时返回可重试错误。生产环境禁用敏感数据日志。
- 发布时先备份并验证可恢复，再从已知迁移版本应用已审查的 EF Core 迁移。SQLite 迁移可能重建表。维护窗口内停写，使用 SQLite 一致性备份，保留上一版应用与配套数据库。失败时停止服务，恢复配套版本并执行健康检查与查询抽验。若恢复了旧数据库，重新开放前须在本地重置管理员密码并轮换安全标记，防止旧密码或旧会话恢复有效。清空旧缓存并在离线状态核对备份后的编号撤销、账号删除、来源授权和用量变化。无法核实时，保持查询与下载关闭，重新确认授权、轮换受影响的标识，并保守地等到所有用量窗口过期再开放。
- 接口错误约定为 400 参数无效、401 未登录、403 权限不足、404 目标不可见、409 版本或幂等键冲突、422 目标过多、429 超出频率限制。错误消息不透露目标账号是否属于其他调用方。
- 首版在同一服务器运行 Web 服务和 Redis，SQLite 持久化业务数据、策略与用量。暂不增加消息队列和独立工作进程。只有观测到持续写锁竞争、写入延迟超标或出现多机部署需求时，再评估服务型数据库。

## 6. 开发顺序与验收

| 阶段 | 交付 | 必须通过的场景 |
|---|---|---|
| 1a. 管理员安全 | 首次设置、登录、退出、后台改密 | 初始密码可重复登录。重启、升级和恢复偏好不覆盖密码。改密后新密码有效、旧密码和两台设备的旧 Cookie 均失效。当前密码错误、并发修改、伪造请求及写入失败均不能覆盖有效密码 |
| 1b. 基础与账号 | 迁移、分组、清单导入、列表与详情 | 重启后仍能查到同一 GUID。重复来源、非法字段整批拒绝。账号状态计数与 8/16/32 分页正确 |
| 2. 按需查询 | 模拟状态源、查询端点、历史页 | 浏览、筛选和导出对状态源调用次数均为 0。显式查询只处理一人。无通知、失败、超时、重复提交、乱序完成和事务回滚分别验证 |
| 3a. 管理操作 | 跨页勾选、批量写入、两类导出 | 勾选 A、B 后对 C 点三点菜单，只影响 C。并发重置仅一次成功。旧编号立即失效，历史显示原编号。新编号复用旧请求 ID 返回 409。删除到空页可重新导入 |
| 3b. 缓存与限制 | 两套策略、Redis、限流反馈 | 验证并发抢最后一次额度、命中缓存照常计次、重复请求不重复计次、跨 UTC 午夜、修改配置即时生效、重启后用量不丢失、Redis 故障和 SQLite 不可用 |
| 4. 联调与部署 | 代理清单、偏好迁移、权限、备份恢复 | 账号导出限定五列，CSV 与 JSON 同范围同数据。历史无导出。代理停用不影响记录。移动端、浅深主题、键盘操作、登录过期与恢复演练通过 |

测试使用临时文件数据库和可控时间的假状态源。先写失败用例，再实现。覆盖真实 SQLite 约束、并发竞争、跨页选择、导出边界与越权访问。适用代码覆盖率目标至少 80%。此处为验收计划，未宣称后端已实现。

## 7. 技术依据

- [Redis 的键淘汰规则](https://redis.io/docs/latest/develop/reference/eviction/)说明缓存可能在过期前被移除。持久额度由 SQLite 维护。HTTP 限流反馈参考 [ASP.NET Core 请求限流](https://learn.microsoft.com/en-us/aspnet/core/performance/rate-limit?view=aspnetcore-10.0)。
- 管理员密码设计参考 [ASP.NET Core 密码哈希](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/consumer-apis/password-hashing?view=aspnetcore-10.0)、[Cookie 身份验证与会话撤销](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/cookie?view=aspnetcore-10.0#react-to-back-end-changes)、[NIST 单因素密码建议](https://pages.nist.gov/800-63-4/sp800-63b.html#passwordver) 和 [OWASP 改密校验](https://cheatsheetseries.owasp.org/cheatsheets/Authentication_Cheat_Sheet.html#change-password-feature)。
- ASP.NET Core 的[路由组](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/route-handlers?view=aspnetcore-10.0#route-groups)支持集中应用授权规则。Cookie 写操作的防护参照[防伪请求文档](https://learn.microsoft.com/en-us/aspnet/core/security/anti-request-forgery?view=aspnetcore-10.0)。
- EF Core 的 [SQLite 提供程序限制](https://learn.microsoft.com/en-us/ef/core/providers/sqlite/limitations)影响时间排序、并发标记和迁移脚本。版本冲突处理参照[应用管理的并发标记](https://learn.microsoft.com/en-us/ef/core/saving/concurrency#application-managed-concurrency-tokens)。
- SQLite 的 [WAL 并发说明](https://sqlite.org/wal.html#concurrency)明确同一时刻只有一个写入者，因此状态源调用放在写事务之外。
