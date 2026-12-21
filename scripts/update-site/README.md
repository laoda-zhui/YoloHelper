# YoloHelper 下载中心

[正式网站](https://update.huchengrui.me/) · [完整发布流程](../../docs/plans/PLAN-1.36.15.md)

页面使用已签名的稳定版清单显示版本、下载大小和最近三版日志。预览图片与字体由本站提供，打开页面时无需访问第三方服务。网页资源与桌面更新包相互独立。不要直接将源码目录上传到站点，HTML 中的公钥与资源版本由发布脚本写入。

## 只更新网页

在 PowerShell 7.4+ 中从仓库根目录运行。浏览器测试使用 Node.js、Edge 和 `playwright-core`。需要将 `$release` 设置为 GitHub Latest 对应的原发布目录，里面应已有发布收据和签名清单。

```powershell
$release = Join-Path $env:LOCALAPPDATA 'YoloHelperRelease/v1.36.15'
./scripts/Test-Updates.ps1 -ReleaseDirectory $release -Web
./scripts/Publish-UpdateSite.ps1 -ReleaseDirectory $release
./scripts/Test-Updates.ps1 -ReleaseDirectory $release -Web -Online
```

先在本地检查布局与交互，再提交并推送源文件，然后执行发布命令和公网回归。网页发布不会创建客户端新版本。首页与两份清单一致时，脚本跳过部署并回读全部文件。素材文件名和 SHA-256 会参与资源版本计算；单独调整托管配置时需要显式使用 `-Redeploy`。增加图片时同步维护 `UpdateMirror.ps1` 的允许清单。发布目录的 `site-receipt.json` 保存站点各文件摘要，其中 `commit` 指向应用的发行提交。

## 示例与授权

首页的检测框取自对本站 WebP 样图的离线推理。模型为 COCO 预训练 YOLOv8m，Ultralytics 8.4.230，CPU，输入尺寸 640，展示置信度至少 0.40 的结果。图上的数值是每个目标的置信度。功能预览来自 v1.36.15 的 WPF 界面，使用隔离的样例项目。更换演示图后，需重新生成检测数据。

- [飞鹰](https://images.unsplash.com/photo-1611689342806-0863700ce1e4)、[汽车](https://images.unsplash.com/photo-1503376780353-7e6692767b70)和[冲浪](https://images.unsplash.com/photo-1502680390469-be75c86b636f)使用 [Unsplash 许可](https://unsplash.com/license)，已裁剪和压缩。许可适用于照片及缩略图。
- [Manrope 拉丁字符可变字体](https://fonts.gstatic.com/s/manrope/v23/xn7gYHE41ni1AdIRggexSg.woff2) 由 Manrope 项目作者提供，依照 [SIL Open Font License 1.1](media/manrope-OFL.txt) 随站点分发。中文使用系统字体。
- 照片、字体各自遵循对应许可。网页代码遵循仓库的 [AGPL-3.0-only](../../LICENSE)。
