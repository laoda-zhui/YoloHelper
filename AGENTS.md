# YoloHelper 发布规则

- 每个新的软件版本都要推送对应源码并发布到 [GitHub Releases](https://github.com/laoda-zhui/YoloHelper/releases)。随 Release 上传 Windows x64 便携 ZIP，使用与应用版本一致的 `vX.Y.Z` 标签。
- 用 `scripts/New-UpdateManifest.ps1` 根据最终 ZIP 和 UTF-8 中英文更新日志生成 `YoloHelper-update.json`，随同 ZIP 上传。更新清单和 ZIP 核对无误后，将公开稳定版设置为 Latest。
- GitHub 公开发布并核对标签、附件和 SHA-256 后，用 `scripts/Sync-GiteeRelease.ps1` 将同一个提交的标签和相同的 ZIP、更新清单及使用指南同步到 [Gitee Releases](https://gitee.com/laodazhui/yolo-helper/releases)。验证 Gitee 公开附件后再更新 `update-feed` 分支。
- 两处均核对公开下载及 ZIP 的 SHA-256。某处发布受阻时，在交付说明里写明已完成的渠道及阻塞原因。
