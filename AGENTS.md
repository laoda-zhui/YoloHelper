# YoloHelper 发布规则

- 每个新软件版本都在 `YOLOStudio.csproj` 更新版本号，并在 `scripts/release-history.json` 新增同版本的中英文日志。提交后，从 `main` 运行 PowerShell 7.4+ 的 `./scripts/Publish-Release.ps1`。仅准备本地包时加 `-BuildOnly`。发布前如先打包测试，请用 `-BuildOnly -SignFeed -RestoreBases`，确保旧版本缓存缺失时仍可生成最近三个版本的增量包。
- 脚本生成 Windows x64 安装包、便携 ZIP、旧版累计清单和签名清单。有合适的基准版本时，也生成增量 ZIP。推送源码和标签并发布 GitHub Latest 后，校验每个公开下载附件的大小和 SHA-256。随后脚本自动部署到 EdgeOne Makers 的原有免费项目，校验更新站全部文件。应用优先使用 https://update.huchengrui.me/，GitHub 备用。
- 发布签名使用 Windows 当前用户 CNG 密钥 `YoloHelper.Release.v1`。只提交公钥。不要在更换电脑后直接创建同名密钥。仅恢复更新站时运行 `./scripts/Publish-UpdateSite.ps1 -ReleaseDirectory <已发布版本产物目录>`，只读核验可加 `-VerifyOnly`。详见 [双线路更新](docs/plans/PLAN-1.36.14.md)。
- 保留 `%LOCALAPPDATA%\YoloHelperRelease` 中近期版本的完整 ZIP 和发布记录 `release-receipt.json`。GitHub 附件保留最近三个增量基准，合计限制为 32 MiB。网站发布时自动补齐从 v1.36.14 起的所有较早正式版到最新版的直达补丁，使用独立签名清单，保留发布目录中的 `site-deltas`。完整 ZIP 始终可用。
- 发布中断时用同一命令、同一提交和同一产物目录续传。保留原签名清单和构建收据。网站清单和首页相同会跳过部署并再次校验所有文件。仅在需要修复站点时对独立发布脚本加 `-Redeploy`。检查 `site-receipt.json` 中的版本、提交和文件记录，详见[发布与恢复](docs/plans/PLAN-1.36.15.md)。某处发布受阻时，在交付说明里写明已完成的渠道及阻塞原因。

## 开发目录

- 本机使用 `E:\YoloStudioDev`。存在此目录时，直接运行 `dotnet build` 的 `bin` 和 `obj` 会按源码目录分别放到 `E:\YoloStudioDev\build`。Windows 便携包的发布暂存和安装包的解压暂存会放到 `E:\YoloStudioDev\Temp`，运行结束自动清理。
- 运行 QA 时，从仓库调用 `./scripts/Invoke-DevTask.ps1 -Task { param($scratch) ... }`。把测试副本、解压目录和其他大体积测试产物放在 `$scratch` 下。子命令的临时文件和 YoloStudio 构建产物也会写入该目录，任务结束后清理。在此目录内运行 `dotnet build` 或 `dotnet publish` 时加 `--disable-build-servers`，避免编译服务继续占用文件。需要保留的测试记录应先输出或另存。
- 其他机器可将 `YOLOSTUDIO_DEV_ROOT` 设为自己可写的绝对路径。没有该变量且 `E:\YoloStudioDev` 不存在时，构建使用仓库的默认 `bin` 和 `obj`，临时任务使用系统临时目录。
