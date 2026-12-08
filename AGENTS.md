# YoloHelper 发布规则

- 每个新的软件版本都要推送对应源码并发布到 [GitHub Releases](https://github.com/laoda-zhui/YoloHelper/releases)。随 Release 上传 Windows x64 便携 ZIP，使用与应用版本一致的 `vX.Y.Z` 标签。
- 用 `scripts/New-UpdateManifest.ps1` 根据最终 ZIP 和 UTF-8 中英文更新日志生成 `YoloHelper-update.json`，随同 ZIP 上传。更新清单和 ZIP 核对无误后，将公开稳定版设置为 Latest。
- 发布后核对标签所指的提交、公开下载链接和 ZIP 的 SHA-256。发布受阻时在交付说明里写明原因。
