# DSH 控制器

一个 Windows 小工具，用于**启动 / 停止 / 重启 DeepSeek Harness（dsh web）**。
停止时会结束 DSH 的完整进程树，并**强制释放对应端口**（默认 3080），
即使 DSH 不是本工具启动的也能停掉并释放端口。

## 下载

从 **GitHub Releases** 下载 `DshController.exe`（单文件，双击即用）：
<https://github.com/belldandy114/dsh-controller/releases>

## 分发给别人（单文件）

**只需发 `DshController.exe` 这一个文件**。它完全自包含：

- 配置内嵌，首次运行自动生成，**exe 所在目录始终保持干净**
- 所有运行文件（配置/日志/pid）都放在**用户数据目录**：`%LOCALAPPDATA%\DSHController\`
  （即 `C:\Users\<用户名>\AppData\Local\DSHController`）
- 对方电脑未装 Node.js 时，点「启动」会给出中文提示，不会莫名失败
- 依赖：Windows 10/11（自带 .NET Framework 4.x）；**Node.js**（启动 DSH 需要，首次会联网拉取 dsh 包）

### 便携模式（可选）

如果想让配置/日志跟着 exe 走（例如放在 U 盘随身带），在 exe 同目录放一个
`dsh-controller.json` 即可，程序会优先使用它，日志/pid 也随之生成在 exe 同目录。

## 文件

| 文件 | 说明 |
| --- | --- |
| `DshController.exe` | **单文件完整版**，双击运行，可直接分发 |
| `dshctl.exe` | 命令行版，适合脚本调用 |
| `app.ico` | 程序图标 |
| `Program.cs` / `app.manifest` / `build.ps1` | 源码与构建脚本 |

## 图形界面用法

双击 `DshController.exe`：

- **● 状态区**：每 2 秒刷新，绿色=运行中，灰色=已停止
- **启动**：执行启动命令，等待端口就绪（最多 120 秒），可勾选「启动后自动打开界面」
- **停止**：结束进程树 → 结束端口占用进程 → 轮询直到端口真正释放
- **重启**：先停后启
- **打开界面**：跳转到 `http://127.0.0.1:3080`
- 下方日志区实时显示操作过程；「打开日志文件」「编辑配置」可查看 DSH 输出与改配置

## 命令行用法

```
dshctl status              查看状态（0=运行中，1=已停止）
dshctl start               启动并等待端口就绪
dshctl stop                停止并释放端口
dshctl restart             重启
dshctl open                打开界面
dshctl --config <路径>     指定配置文件（文件或目录；默认查找 exe 同目录 → 数据目录）
```

示例：

```powershell
dshctl status
dshctl stop      # 停止后 3080 端口必定释放，未释放会报超时
dshctl start
```

## 配置项（dsh-controller.json）

```jsonc
{
  "ports": [3080],                        // 要监控/释放的端口，可多个
  "url": "http://127.0.0.1:3080",         // 界面地址
  "startCommand": "npx --yes @deepseek-ai/dsh web",  // 启动命令
  "workingDirectory": ".",                // 命令工作目录（相对路径基于 exe 目录）
  "logFile": "dsh.log",                   // DSH 输出日志（相对路径基于配置文件所在目录）
  "pidFile": "dsh.pid",                   // 记录启动进程 pid 的文件
  "startTimeoutSeconds": 120,             // 等待端口就绪上限
  "stopTimeoutSeconds": 30,               // 等待端口释放上限
  "openBrowserOnStart": true              // 启动后自动打开界面
}
```

## 停止原理（确保端口关闭）

1. 结束本工具启动的进程树：`taskkill /PID <pid> /T /F`（cmd → npx → node 全链路）
2. 用 `netstat -ano` 找出**正在监听配置端口的所有进程**，逐一结束进程树
   ——即使 DSH 是手动/其他方式启动的，也能停掉
3. 轮询直到端口真正释放；超时未释放则报错并列出仍占用的 pid

> 注意：工具按「端口」管理，若 3080 被其他程序占用，停止会一并结束它。
> 请确保该端口上跑的就是 DSH。

## 重新构建

本机无需安装 SDK，直接运行（需 .NET Framework 4.x，Windows 自带）：

```powershell
.\build.ps1
```

## 常见问题

- **点停止提示访问拒绝**：以管理员身份运行（右键 → 以管理员身份运行）。
- **想换端口**：点 GUI 的「编辑配置」，改 `ports` 和 `url`，并确保 DSH 自身也监听该端口。
- **改了配置不生效**：确认改的是数据目录里的那份
  （`%LOCALAPPDATA%\DSHController\dsh-controller.json`，GUI 的「编辑配置」会直接打开它）；
  若 exe 同目录也有一份，便携模式会优先用 exe 同目录的。
