# WARP 白名单管理器（WarpWhitelist）

给 Cloudflare WARP 用的 Windows 图形界面小工具：管理 split tunnel 的**白名单（include）模式**——
只有列表里的域名 / IP / 网段走 WARP 隧道，其余流量直连。

> 实测环境：Cloudflare WARP 2026.9.4083.0，Free / Consumer 账户，Windows 11。
> 走的是未公开的本地配置路径，WARP 升级或重置设置后可能失效 / 被覆盖，详见「注意事项」。

## 功能

- 顶部显示当前 split tunnel 模式（include 白名单 / exclude 黑名单）与 WARP 连接状态
- 白名单条目管理
  - 添加：支持域名、IPv4 / IPv6、CIDR 网段，也支持直接粘贴链接（带不带 `https://` 都行，自动取出其中的主机名，
    如 `https://www.pixiv.net/artworks/123` → `www.pixiv.net`）；自动识别类型并做格式校验；重复条目（不区分大小写）会被拦下
  - 删除选中（支持多选，列表里按 Delete 键同效）、清空
- **应用并生效**：自动备份 → 停止 CloudflareWARP 服务 → 写 settings.json → 启动服务 → 用 warp-cli 回读校验；
  任何一步失败都会回滚到应用前的配置
- 从 exclude 切到 include 前明确提示（原黑名单规则会被替换）
- 导入 / 导出白名单文本文件（每行一条，`#` 开头为注释；导入时逐行校验并报告无效行，每行同样支持链接写法）
- 恢复备份：列出每次应用 / 恢复时留下的备份（含内容摘要），选中即可恢复（同样带校验与回滚）
- 未应用更改提示（底部状态栏）、有未应用更改时退出确认、有更改时刷新会先确认丢弃
- 黑金配色（黑灰白做中性色、金做主色，绿 / 橙 / 红做语义色）的方角界面：
  Win11 对顶层窗口的默认圆角已用 DWM 接口关掉，标题栏切成深色，列表 / 对话框都是自绘配色

## 运行

双击 `dist\WarpWhitelist.exe`，会弹 UAC（写 `C:\ProgramData\Cloudflare\settings.json` 和启停服务都需要管理员）。
要求本机已装 .NET 8 Desktop Runtime（win-x64）。

## 原理

- WARP 客户端 GUI 的 Split Tunnel 只给 exclude（黑名单）配置；本机 `warp-cli` 在 include 模式下
  `tunnel host add` / `tunnel ip add` 返回 `Not yet implemented.`，所以白名单只能走配置文件。
- 模式由 `C:\ProgramData\Cloudflare\settings.json` 的顶层键决定：
  `excluded_ips` / `excluded_hosts`（exclude）↔ `included_ips` / `included_hosts`（include）。
  条目格式为 `[["值", null], ...]`；其它字段原样保留。
- warp-svc 运行时会重写该文件，所以必须先停 `CloudflareWARP` 服务再写，写完重启服务。
- 每次应用 / 恢复前的备份放在 `C:\ProgramData\Cloudflare\WarpWhitelistBackups\settings-<时间>.json`。

## 注意事项

- include 模式是 WARP 客户端未公开的本地路径；官方正规做法是在 Zero Trust 控制台的 device profile 里配置。
- WARP 升级、或在客户端里点“恢复默认值”，可能把模式打回 exclude；这时用「恢复备份…」或重新添加条目再应用即可。
- 应用或恢复备份都会重启 CloudflareWARP 服务，当前 WARP 连接会中断。
- include 模式下 DNS 的走向（是否也按白名单）没有实测，连上 WARP 后请自行确认实际流量走向。
- 白名单为空时不允许应用（空列表没有意义）。

## 构建

    dotnet publish -c Release -o dist
    # 产物：dist\WarpWhitelist.exe（win-x64，框架依赖单文件）

## 目录结构

    WarpWhitelist.csproj       项目文件（net8.0-windows / WinForms / 单文件）
    app.manifest               requireAdministrator + 支持 Win10/11
    Program.cs                 入口
    MainForm.cs                主窗口（状态 / 列表 / 输入 / 导入导出 / 应用 / 恢复）
    BackupDialog.cs            备份选择框
    UiDialog.cs                自绘的方形消息 / 确认框
    UiStyle.cs                 配色与按钮工厂
    Native.cs                  DWM 去圆角
    Core/
      SplitTunnelSettings.cs   settings.json 读写（include/exclude 键切换、备份、还原）
      EntryValidator.cs        条目校验、类型识别、WhitelistEntry
      WarpServiceController.cs SCM P/Invoke：停止 / 启动 CloudflareWARP
      WarpCli.cs               warp-cli 只读调用：状态、回读校验
      WhitelistApplier.cs      应用白名单 / 恢复备份的流程编排与回滚
      WhitelistTextFile.cs     文本文件导入 / 导出

## 许可

MPL-2.0（见 LICENSE）
