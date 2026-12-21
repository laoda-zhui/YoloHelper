# ✅ v1.36.15 下载中心入口与发布自动化

[路线图](../../ROADMAP.md) · [下载中心](https://update.huchengrui.me/) · [签名与双线路更新](PLAN-1.36.14.md)

## 用户如何找到网址

- 默认「环境部署」页右上角显示可点击的「下载中心 · update.huchengrui.me」。切到其他页后，左下角齿轮菜单仍有独立的「下载中心」和域名。
- 在「设置 → 更新」单独显示可点击的完整网址和「复制网址」按钮。复制成功后显示居中提示。剪贴板忙时保留完整网址并提示重试。检查更新和打开网页互相独立。
- 更新提示中的网页按钮按本次可用来源显示「下载中心」或 GitHub，悬停可查看网址。

![设置中的下载中心](../images/download-center-zh.png)

## 发布与恢复

在已配置好签名密钥、GitHub CLI、EdgeOne CLI 及构建工具的发布电脑上，更新版本号和双语日志，提交并在干净的 `main` 分支用 PowerShell 7.4+ 运行以下命令。

```powershell
./scripts/Publish-Release.ps1
```

1. 核对仓库、版本、发布账号和已启用的免费工作区。打包并签名，记录 `release-receipt.json`。同一提交再次运行时校验并复用原文件和签名。
2. 先推送 GitHub 源码和标签，向草稿上传附件。遇到中断时重新检查附件，最多尝试三次，只补传缺失的附件。校验通过后发布 Latest，逐个下载核对大小与 SHA-256。
3. 用已验证的本地文件生成网页、清单和分块，核对 GitHub Latest 后部署到原 EdgeOne 项目。若首页与两份清单已经一致，跳过部署。无论是否跳过，都重新下载核对站点文件，在发布目录写入 `site-receipt.json`。记录包括版本、提交、网址、验证时间、每个文件的路径、大小与摘要。
4. 中断后在同一提交运行原命令即可。GitHub 已通过时也可以单独运行以下命令恢复网站。加 `-VerifyOnly` 只读检查。确认站点文件缺失或损坏时加 `-Redeploy` 重新部署。两项不能同时使用。保留原版本的构建目录和密钥，不覆盖已公开的版本。

```powershell
$directory = Join-Path $env:LOCALAPPDATA 'YoloHelperRelease/v1.36.15'
./scripts/Publish-UpdateSite.ps1 -ReleaseDirectory $directory
```

## 验收

发布前先运行 `./scripts/Publish-Release.ps1 -BuildOnly -SignFeed`。以下命令使用同一份正式候选包、本机归档的旧版本、Edge 和仓库外的 `playwright-core`。最后一条命令在两个渠道发布完成后运行。

```powershell
$directory = Join-Path $env:LOCALAPPDATA 'YoloHelperRelease/v1.36.15'
./scripts/Test-Updates.ps1 -ReleaseDirectory $directory -PreviousClients -Web
./scripts/qa/Test-UpdateRestart.ps1
./scripts/Test-Updates.ps1 -ReleaseDirectory $directory -PreviousClients -Web -Online -IncludeGitHub
```

- 检查中英文、浅色和深色、窄窗口和常规窗口。验证默认页标题、齿轮菜单、完整网址、复制按钮和更新弹窗。
- 归档客户端测试先比对基准 ZIP 与构建收据，再在隔离目录调用旧版本的更新代码。断言来源和包类型，并将重建的全部文件与新便携包逐个比对。仅使用可信的本机发布归档。
- 检查损坏签名、断网、部分下载、取消、回滚和重新启动。在线验证两个来源及浏览器下载结果。

## 发布结果

[GitHub v1.36.15](https://github.com/laoda-zhui/YoloHelper/releases/tag/v1.36.15) 与 [下载中心](https://update.huchengrui.me/) 均已发布。程序提交为 `4c6d09721b6bfd4c6ac11bb27fdb185a75684fee`。以下结果来自 Windows 11 x64。

| 验证项 | 结果 |
| --- | --- |
| 发布 | 单条命令完成 GitHub 发布、8 个附件回读、EdgeOne 同步与 25 个网站文件的大小及 SHA-256 校验。重复构建复用原签名。HTTP 自动跳转 HTTPS，版本清单返回 `no-store`。 |
| 软件界面 | 中英文、深浅主题和两种窗口宽度通过。隔离副本用模拟浏览器和剪贴板处理点击，12 次链接、40 次复制和 40 次剪贴板占用提示符合预期。 |
| 更新服务 | 本地回归通过 7,578 项断言，含公网测试的回归通过 11,805 项断言。覆盖三轮共 57 次模拟故障、96 次更新检查（最多同时 8 次）、12 次取消、损坏分块重试、备用下载和安装回滚。另行验证了三个进程的隔离重启和任务清理。 |
| 旧版程序库 | 原版 v1.36.14 通过更新站下载 4,900,202 字节的增量包，未请求 GitHub。原版 v1.36.13 和 v1.36.12 分别通过 GitHub 下载对应增量包。三组各重建并比对 500 个文件。 |
| 备用源与网页 | 屏蔽更新站后，从真实 GitHub 下载增量包和完整包均通过。Edge 浏览器从线上下载中心取得的安装包和便携 ZIP 均通过完整性验证。 |
| 中断与保护 | 模拟 8 个附件完成 3 个后中断，恢复时仅补传其余 5 个。遇到公开附件冲突时保留原文件。分别改动隔离副本中的两份清单、增量包、便携包和安装包，五项均被拒绝。 |

未在 Windows 10 真机或校园网实测。测试在隔离目录内完成，未运行安装包覆盖现有安装，未改动用户项目。
