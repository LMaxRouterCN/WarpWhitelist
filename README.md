# WARP 白名单管理器（WarpWhitelist）

给 Cloudflare WARP 用的 Windows 图形界面小工具：管理 split tunnel 的**白名单（include）模式**——
只有列表里的域名 / 通配域名 / IP / 网段走 WARP 隧道，其余流量直连。

> 实测环境：Cloudflare WARP 2026.9.4083.0，Free / Consumer 账户，Windows 11。
> 走的是未公开的本地配置路径，WARP 升级或重置设置后可能失效 / 被覆盖，详见「注意事项」。

## 功能

- 顶部显示当前 split tunnel 模式（include 白名单 / exclude 黑名单）与 WARP 连接状态
- 白名单条目管理
  - 添加：支持域名、**通配域名**（`*.example.com`）、IPv4 / IPv6、CIDR 网段，也支持直接粘贴链接（带不带 `https://` 都行，
    自动取出其中的主机名，如 `https://www.pixiv.net/artworks/123` → `www.pixiv.net`）；自动识别类型并做格式校验；
    重复条目（不区分大小写）会被拦下
  - **批量粘贴**：输入框里一次粘贴多行（换行 / 空格分隔）时，自动逐条识别、逐条校验并汇总结果
  - **补齐根域 + 通配（默认开启）**：添加域名时自动展开成 `pixiv.net` + `*.pixiv.net` 两条，裸域和各级子域一起走 WARP；
    输入框下方的复选框可关闭，并会实时预览将要添加的内容
  - **覆盖感知查重**：新条目被已有通配罩住（如已有 `*.pixiv.net` 再加 `www.pixiv.net`）时标为「已被 *.pixiv.net 覆盖」；
    新添加的通配把已有旧条目罩住时（如已有 `www.pixiv.net` 再补 `*.pixiv.net`），会弹框确认后清理冗余旧条目
  - 右键菜单：「补齐根域 + 通配（*.根域）」把选中的已有域名一键升级成 根域 + 通配；「移除所选」
  - 删除选中（支持多选，列表里按 Delete 键同效）、清空
- **应用并生效**：自动备份 → 停止 CloudflareWARP 服务 → 写 settings.json → 启动服务 → 用 warp-cli 回读校验 → 清空 DNS 缓存；
  任何一步失败都会回滚到应用前的配置
- **清 DNS 缓存** 按钮：手动清一次系统 DNS 解析缓存（通配 / 域名规则依赖解析时动态插路由，缓存了旧结果时会不生效）
- **嗅探域名（DNS 缓存）**：盯住系统 DNS 缓存，把新解析出来、还不被白名单覆盖的域名列出来，勾选后一键并入——
  专门用来发现跨根域的第三方资源域名（比如 pixiv 的图床 `i.pximg.net` → 建议 `pximg.net` + `*.pximg.net`）。
  用法：点「开始嗅探」（会先自动清一次系统 DNS 缓存）→ 到浏览器里 **Ctrl+F5 强刷**目标页面 → 新解析出的域名以金色「新增」置顶，
  勾选后「添加勾选」；「清空列表」只屏蔽当前列表、不会停止嗅探。注意：浏览器自身也有 DNS 缓存（普通刷新不一定重新查询），
  浏览器开了「安全 DNS（DoH）」则查询不经过系统 DNS，嗅探抓不到。
- 从 exclude 切到 include 前明确提示（原黑名单规则会被替换）
- 导入 / 导出白名单文本文件（每行一条，`#` 开头为注释；支持通配域名；导入时逐行校验并报告无效行，每行同样支持链接写法）
- 恢复备份：列出每次应用 / 恢复时留下的备份（含内容摘要），选中即可恢复（同样带校验与回滚）
- 未应用更改提示（底部状态栏）、有未应用更改时退出确认、有更改时刷新会先确认丢弃
- 黑金配色（黑灰白做中性色、金做主色，绿 / 橙 / 红做语义色）的方角界面：
  Win11 对顶层窗口的默认圆角已用 DWM 接口关掉，标题栏切成深色，列表 / 菜单 / 对话框都是自绘配色

## 为什么要通配、为什么只加主域名不够

- 白名单里的域名是**精确匹配**：加 `www.pixiv.net` 只管 `www.pixiv.net` 这一个主机名。
- 一个网站的资源往往分布在别的子域、甚至别的根域：`accounts.pixiv.net`、`oauth.secure.pixiv.net`、图床 `i.pximg.net`……
  这些没被罩住的请求走直连，于是页面打不开 / 图片裂开。
- WARP 桌面端支持 `*.example.com` 通配：匹配任意层级的子域（`a.example.com`、`a.b.example.com`），**但不含裸域 `example.com`**，
  所以推荐成对写 `example.com` + `*.example.com`（工具默认就会帮你补齐）。
- 跨根域的第三方域名（如 `i.pximg.net`）通配主域罩不到，用「嗅探域名…」在浏览器里刷一遍页面就能抓出来。
- 通配域名校验不允许 `*.com`、`*.co.uk`、`*.github.io` 这种把整个公共后缀罩住的范围（公共后缀表内嵌自 publicsuffix.org）。

## 运行

双击 `dist\WarpWhitelist.exe`，会弹 UAC（写 `C:\ProgramData\Cloudflare\settings.json` 和启停服务都需要管理员）。
要求本机已装 .NET 8 Desktop Runtime（win-x64）。

## 原理

- WARP 客户端 GUI 的 Split Tunnel 只给 exclude（黑名单）配置；本机 `warp-cli` 在 include 模式下
  `tunnel host add` / `tunnel ip add` 返回 `Not yet implemented.`，所以白名单只能走配置文件。
- 模式由 `C:\ProgramData\Cloudflare\settings.json` 的顶层键决定：
  `excluded_ips` / `excluded_hosts`（exclude）↔ `included_ips` / `included_hosts`（include）。
  条目格式为 `[["值", null], ...]`；其它字段原样保留。
- 通配条目同样写在 `included_hosts` 里，值就是 `*.example.com`（实测 Free / Consumer 账户 + include 模式可用，
  `warp-cli settings list` 可原样回读）。
- 域名类规则的生效方式是：**解析该域名时把解析出的 IP 动态插进路由表走 WARP 隧道**。
  所以 DNS 已经缓存过的域名要先清缓存（应用成功后会自动清一次）；浏览器如果开了「安全 DNS（DoH）」会绕过系统 DNS，
  可能让域名 / 通配规则不生效，需要关掉或把 WARP 解析器加入 DoH 例外。
- warp-svc 运行时会重写该文件，所以必须先停 `CloudflareWARP` 服务再写，写完重启服务。
- 每次应用 / 恢复前的备份放在 `C:\ProgramData\Cloudflare\WarpWhitelistBackups\settings-<时间>.json`。

## 注意事项

- include 模式是 WARP 客户端未公开的本地路径；官方正规做法是在 Zero Trust 控制台的 device profile 里配置。
- WARP 升级、或在客户端里点“恢复默认值”，可能把模式打回 exclude；这时用「恢复备份…」或重新添加条目再应用即可。
- 应用或恢复备份都会重启 CloudflareWARP 服务，当前 WARP 连接会中断几秒。
- 白名单为空时不允许应用（空列表没有意义）。
- 嗅探器读的是系统 DNS 客户端缓存（WMI `MSFT_DNSClientCache`），只能看到走系统解析的域名；DoH 流量看不到。

## 构建

    dotnet publish -c Release -o dist
    # 产物：dist\WarpWhitelist.exe（win-x64，框架依赖单文件）

## 目录结构

    WarpWhitelist.csproj       项目文件（net8.0-windows / WinForms / 单文件；内嵌公共后缀表，依赖 System.Management）
    app.manifest               requireAdministrator + 支持 Win10/11
    Program.cs                 入口
    MainForm.cs                主窗口（状态 / 列表 / 输入 / 右键菜单 / 导入导出 / 应用 / 恢复 / 清 DNS 缓存 / 嗅探入口）
    SnifferDialog.cs           域名嗅探框（盯 DNS 缓存、勾选建议条目）
    BackupDialog.cs            备份选择框
    UiDialog.cs                自绘的方形消息 / 确认框
    ThemeCheckBox.cs           自绘方角复选框（黑金配色）
    UiStyle.cs                 配色、按钮工厂、深色右键菜单渲染器
    Native.cs                  DWM 去圆角 / 深色标题栏
    Resources/
      public_suffix_list.dat   公共后缀表（publicsuffix.org，MPL-2.0，随程序内嵌）
    Core/
      SplitTunnelSettings.cs   settings.json 读写（include/exclude 键切换、备份、还原）
      EntryValidator.cs        条目校验、类型识别（域名 / 通配域名 / IP / 网段）、WhitelistEntry
      PublicSuffix.cs          公共后缀表解析与可注册根域（eTLD+1）推导
      EntryCoverage.cs         通配覆盖判定（某域名是否已被现有条目罩住）
      WhitelistPlanner.cs      添加计划（新增 / 重复 / 被覆盖 / 清理冗余）、根域配对、嗅探建议
      DnsCache.cs              清空 DNS 缓存、枚举系统 DNS 缓存域名（WMI）
      WarpServiceController.cs SCM P/Invoke：停止 / 启动 CloudflareWARP
      WarpCli.cs               warp-cli 只读调用：状态、回读校验
      WhitelistApplier.cs      应用白名单 / 恢复备份的流程编排与回滚
      WhitelistTextFile.cs     文本文件导入 / 导出

## 第三方

- `Resources/public_suffix_list.dat`：来自 [publicsuffix.org](https://publicsuffix.org/list/)，MPL-2.0 许可。

## 许可

MPL-2.0（见 LICENSE）
