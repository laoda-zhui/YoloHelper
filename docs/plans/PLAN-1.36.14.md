# ✅ v1.36.14 双线路更新

[路线图](../../ROADMAP.md) · [下载中心](https://update.huchengrui.me/) · [发布脚本](../../scripts/Publish-Release.ps1)

## 目标与边界

在 GitHub 不可达的网络中完成版本检查、增量升级和完整升级。保持 GitHub Releases 和原有更新协议，让已安装的旧版继续更新。v1.36.13 及更早的客户端没有更新站地址，无法连接 GitHub 时需要从下载中心手动升级一次。安装包可升级卸载器，便携 ZIP 或应用内更新仅替换应用文件。

## 客户端流程

- 启动时优先请求 `https://update.huchengrui.me/YoloHelper-stable.json`。有新版本时只弹出一次提示，繁忙时等待任务结束。手动检查且更新站版本与本地相同时，最多额外等 3 秒向 GitHub 核实，以覆盖镜像同步窗口。检查失败时依次尝试 GitHub 最新发布的签名清单和 API 指向的正式版本签名清单。
- 发布清单使用 ECDSA P-256 / SHA-256。校验二进制载荷的签名后才读取版本、文件大小、分块摘要、增量基准和双语日志。GitHub API 只用于定位版本。下载 URL 由客户端从固定站点、版本号和固定命名生成。更新站只允许 HTTPS 直连，GitHub 仅可跳转至允许的 HTTPS 下载域名。
- 增量包优先。更新站每块最多 8 MiB，并行数不超过 3。每个分块校验 SHA-256，遇到可重试错误再取一次该块。GitHub 提供原始 ZIP。两条线路的最终文件都要核对总大小及摘要。切换来源时重新下载该包。增量不适用或本地基础文件不匹配时回退到完整 ZIP。取消后清理临时文件，不跨会话续传。
- 安装前检查版本、文件路径、重复文件、解压总量和组件完整性。原进程退出后由独立更新程序执行替换。失败时尝试按相反顺序恢复备份。应用保留工作区和现有 Python 环境。
- 下载中心支持中英文、浅色与深色，浏览器在本地合并分块，验证签名与摘要后保存安装包或便携 ZIP。浏览器依赖站点提供的页面和公钥，应用内则使用编译进程序的公钥。更新清单签名不等同于 Windows Authenticode 签名。

## 发布与恢复

在本机使用 PowerShell 7.4+、.NET 10 SDK、Inno Setup、已授权的 GitHub CLI 和腾讯云 EdgeOne CLI。首次使用 EdgeOne CLI 时运行 `edgeone login --site china`，选择部署原项目的免费工作区。脚本支持 `-EdgeOneCli` 指定命令路径。仅部署临时目录中生成的网站文件，不上传源码工作目录、凭据或本地设置。

正式签名密钥保存在当前 Windows 用户 CNG 存储中，名称为 `YoloHelper.Release.v1`。发布前比对 [公钥](../../Assets/UpdateSigningKey.txt)。不要向仓库或聊天粘贴私钥。重装系统或迁移账户前，需要将密钥安全备份并在新环境验证配对。丢失私钥后，同名新密钥不能给现有客户端签发更新。若要更换公钥，先用原密钥发布信任新公钥的过渡版本，并为跳过过渡版的用户保留手动升级入口。

1. 从干净的 main 提交运行 `./scripts/Publish-Release.ps1 -BuildOnly` 生成原始安装包、便携包、累计清单和可用的增量包。仅生成本地包无需签名密钥。正式发布者可再加 `-SignFeed` 生成供本地回归测试的签名清单。
2. 运行 `./scripts/Publish-Release.ps1`，校验构建收据并签名。原始清单仍命名为 `YoloHelper-update.json`。签名清单作为独立附件保存，重跑时须复用首份签名。先发布并回读 GitHub 附件，再用 EdgeOne CLI 将页面、清单和版本化分块一次部署到原项目，逐个从公网下载校验。只在两侧均通过后标记发布完成。
3. 镜像失败时，使用同一发布目录重跑 `./scripts/Publish-UpdateSite.ps1 -ReleaseDirectory $directory`。该命令只允许部署与 GitHub Latest 相同的版本和附件。可加 `-VerifyOnly` 只读核验站点。保持域名、DNS、免费证书和存储配额有效。免费版单文件限制 25 MB，项目存储额度 5 GB，无 SLA。只在当前站点保留最新版本的文件。关注历史部署的空间占用。
4. 下载源暂时不可用时保留另一个来源。若已公开发布的程序需要修复，发布更高版本。旧版已签名的完整文件不得原地覆盖。

## 复测

在仓库根目录运行。测试副本和大文件均放入隔离临时目录，需要本地保存的旧发布 ZIP。浏览器用例需要 Edge 和 Node.js 的 `playwright-core`，可通过 `NODE_PATH` 指向仓库外的依赖目录。

```powershell
$directory = Join-Path $env:LOCALAPPDATA 'YoloHelperRelease/v1.36.14'
./scripts/qa/Test-UpdateRestart.ps1
./scripts/Test-Updates.ps1 -ReleaseDirectory $directory -Web
./scripts/Test-Updates.ps1 -ReleaseDirectory $directory -Web -Online -IncludeGitHub
```

## 发布结果

[GitHub v1.36.14](https://github.com/laoda-zhui/YoloHelper/releases/tag/v1.36.14) 的 8 个附件和更新站的 25 个文件均已下载核验。Windows 11 x64 本地回归通过 6,004 项断言，含公网测试的回归通过 10,239 项断言。测试覆盖签名损坏、错误重定向、网络中断、坏块重试、取消、本地文件缺失和安装回滚。Edge 从更新站下载的安装包和便携 ZIP 与构建摘要相符。阻断更新站时，经 GitHub 下载的增量包和完整包均可用。

使用 v1.36.11 至 v1.36.13 原版程序库读取模拟 GitHub 响应并应用真实增量包，v1.36.10 使用完整包，四组各核对 500 个文件。隔离重启测试核对进程更替、版本、无关文件保留和临时任务清理。未覆盖 Windows 10 真机、校园网和用户实际安装目录。
