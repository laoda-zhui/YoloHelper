# YoloHelper 发布规则

- 每个新软件版本都在 `YOLOStudio.csproj` 更新版本号，并在 `scripts/release-history.json` 新增同版本的中英文日志。提交后，从 `main` 运行 PowerShell 7.4+ 的 `./scripts/Publish-Release.ps1`。仅准备本地包时加 `-BuildOnly`。
- 脚本生成 Windows x64 安装包、便携 ZIP 和累计更新清单。有合适的基准版本时，也生成增量 ZIP。先推送源码和标签并发布 GitHub Latest，再同步 Gitee 附件。两个渠道都校验公开下载的 SHA-256，Gitee 校验完成后才推进 `update-feed`，随后清理旧版软件包与增量包。
- 保留 `%LOCALAPPDATA%\YoloHelperRelease` 中近期版本的完整 ZIP 和发布记录 `release-receipt.json`。脚本使用最多三个 v1.20.0 或更新的近期版本作为增量基准，发布时核对这些 ZIP 的 GitHub 摘要。增量包合计限制为 32 MiB，完整 ZIP 始终可用。
- 发布中断时用同一命令、同一提交和同一产物目录续传。某处发布受阻时，在交付说明里写明已完成的渠道及阻塞原因。
