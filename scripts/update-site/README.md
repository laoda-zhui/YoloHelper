# YoloHelper 下载中心

[正式网站](https://update.huchengrui.me/) · [完整发布流程](../../docs/plans/PLAN-1.36.15.md)

页面使用已签名的稳定版清单显示版本、下载大小和最近三版日志。预览图片与字体由本站提供，打开页面时无需访问第三方服务。网页资源与桌面更新包相互独立。不要直接将源码目录上传到站点，HTML 中的公钥与资源版本由发布脚本写入。

## 统计后台

「访问与下载」展示网页指标。「热更新」单独列出各目标版本的完成次数和占比，点击版本可筛选趋势、每日或分时明细和 CSV。选择全部版本时，两个或三个版本会分色对比，更多版本默认绘制合计曲线，明细仍按版本分列。版本指升级成功后启动的版本，历史记录没有升级前的版本号。

## 访问与下载统计

在初次配置的 Windows 账户中双击 [Open-SiteStats.cmd](../Open-SiteStats.cmd)，选择「是」，在[数据后台](https://update.huchengrui.me/admin/)的登录框中粘贴密钥。辅助程序会在 60 秒后清除仍留在剪贴板里的本次密钥。请勿把密钥发到聊天、工单、日志或 GitHub。登录有效期为 8 小时，退出会撤销当前会话。

后台提供今天、昨天、近 7 天、近 30 天及自定义日期范围，单次最多查询 90 天。点每日明细的日期可按小时查看。按软件版本筛选后，CSV 导出覆盖当前筛选范围内的总计、时段、文件类型、版本。所有日期按北京时间计算。首次启用之前的时段标为未采集。

| 指标 | 含义 |
|---|---|
| 独立访客 | 在所选时间内访问或下载的浏览器去重数。随机标识有效期 30 天，清缓存或换设备会影响人数估算 |
| 浏览次数 | 下载中心在可见标签页中打开的次数，刷新会再次计数 |
| 校验人数与校验通过次数 | 分片按签名清单逐一校验，通过后交给浏览器下载管理器。统计按浏览器去重，不保证最终保存 |
| 发起率 | 发起人数除以独立访客。没有访客时显示横线 |
| 已校验流量 | 按已完成文件的实际字节数求和。实际出站流量还包含静态资源、重试、热更新等，请查 EdgeOne 控制台 |
| 失败与取消 | 下载或校验失败、用户主动取消分别统计。直接关闭页面可能没有结束记录 |
| 热更新完成 | 从 v1.36.17 起，未关闭匿名统计的用户在应用内更新成功并启动新版后上报。按接收时间、目标版本和单次任务计数，独立于网页访客和下载 |

客户端向同一统计接口发送 updated 操作、新版本号及单次随机任务编号。只接受本站当前版本。统计库存储编号的带密钥摘要，同一查询区间去重。安装包升级、手动解压、失败和回滚不计入。没有设备标识，不代表升级人数。上报可能缺失或被模拟，不能用来推算成功率。

下载中心提前加载当前语言的四张功能图。手机和电脑都在网页内下载分片、显示进度、重试并验证分片及完整文件的 SHA-256，全部通过后才交给浏览器保存。请保持页面打开，GitHub 备用下载不计入统计。已停止采集和展示访客来源，旧记录兼容读取。

访客可在页尾「隐私与统计」停用，网站也尊重 DNT 和 GPC。统计服务排除已登录的管理员及可识别的自动测试。服务端将时间、版本、事件、文件类型、字节和浏览器标识的带密钥摘要写入本项目的 EdgeOne Blob。统计库不保存原始 IP、设备指纹、完整来源地址或原始浏览器标识。明细会跨部署保留，当前没有自动删除历史记录的任务。标识到期仅影响去重。统计接口只返回汇总，不提供访客身份或个人下载记录。网页上报可能缺失或被模拟，不能据此判断实际安装量或活跃用户数。

## 管理与验证

已配置的项目正常更新无需重复初始化。新环境需要使用已授权的免费 EdgeOne 项目，首次配置在 PowerShell 7.4+ 运行 `./scripts/Initialize-SiteStats.ps1 -Configure`。该命令只上传随机密钥的校验摘要，原密钥由 Windows 当前用户加密保存在 `%LOCALAPPDATA%\YoloHelperRelease\Stats\admin.bin`。更换电脑或重装前请在受信任的密码管理器中备份原密钥，加密文件本身无法跨账户使用。切勿在不匹配的项目上覆盖环境变量。

发布后首次运行 `./scripts/Initialize-SiteStats.ps1 -Activate`。后续不加参数即可验证登录、隔离读写、汇总与退出。后台「统计口径与数据范围」中的「检查统计服务」也可验证存储。诊断数据用单独的前缀并在检查后删除。项目使用免费套餐，云函数调用及存储均有额度限制。超过限制或网络中断可能漏记事件，客户端下载、签名校验和更新不依赖该接口。

## 只更新网页

在 PowerShell 7.4+ 中从仓库根目录运行。浏览器测试使用 Node.js、Edge 和 `playwright-core`。需要将 `$release` 设置为 GitHub Latest 对应的原发布目录，里面应已有发布收据和签名清单。

```powershell
$release = Join-Path $env:LOCALAPPDATA 'YoloHelperRelease/v1.36.16'
./scripts/Test-SiteStats.ps1 -ReleaseDirectory $release
./scripts/Test-Updates.ps1 -ReleaseDirectory $release -Web
./scripts/Publish-UpdateSite.ps1 -ReleaseDirectory $release
./scripts/Test-SiteStats.ps1 -ReleaseDirectory $release -Online
./scripts/Test-Updates.ps1 -ReleaseDirectory $release -Web -Online
```

先在本地检查布局与交互，提交并推送源文件后执行发布命令和公网回归。网页发布不会创建客户端新版本。脚本将素材、后台、函数和托管配置计入资源版本，首页、清单、函数版本和访问验证一致时跳过部署并回读全部公开文件。增加资源时同步维护 `UpdateMirror.ps1` 的允许清单。发布目录的 `site-receipt.json` 保存各公开文件摘要，其中 `commit` 指向应用的发行提交。

本机 EdgeOne CLI 使用 1.7.11，脚本从配套依赖中读取 `@edgeone/pages-blob@0.0.20` 并核对摘要。也可在 `scripts/update-site` 运行 `npm install --ignore-scripts --no-package-lock`。本机浏览器测试使用 `$env:NODE_PATH='E:\YoloStudioDev\tools\update-web-qa\node_modules'`。离线测试中的访客数据均为模拟数据，公网测试只在核对页面文件摘要后使用当前 Windows 账户的密钥登录。请勿提交含真实统计的截图或 CSV。

## 示例与授权

首页的检测框取自对本站 WebP 样图的离线推理。模型为 COCO 预训练 YOLOv8m，Ultralytics 8.4.230，CPU，输入尺寸 640，展示置信度至少 0.40 的结果。图上的数值是每个目标的置信度。功能预览来自 v1.36.15 的 WPF 界面，使用隔离的样例项目。更换演示图后，需重新生成检测数据。

- [飞鹰](https://images.unsplash.com/photo-1611689342806-0863700ce1e4)、[汽车](https://images.unsplash.com/photo-1503376780353-7e6692767b70)和[冲浪](https://images.unsplash.com/photo-1502680390469-be75c86b636f)使用 [Unsplash 许可](https://unsplash.com/license)，已裁剪和压缩。许可适用于照片及缩略图。
- [Manrope 拉丁字符可变字体](https://fonts.gstatic.com/s/manrope/v23/xn7gYHE41ni1AdIRggexSg.woff2) 由 Manrope 项目作者提供，依照 [SIL Open Font License 1.1](media/manrope-OFL.txt) 随站点分发。中文使用系统字体。
- 后台操作图标来自 [Lucide](https://lucide.dev/)，版本 0.468.0，许可声明随 SVG 保留在后台 HTML 中。
- 照片、字体各自遵循对应许可。网页代码遵循仓库的 [AGPL-3.0-only](../../LICENSE)。

## 从 v1.36.14 起直接增量升级

GitHub 发布附件会按已公开的稳定版本选择最近三个基准版本，缺少的便携 ZIP 会自动下载并校验大小和 SHA-256。提前构建用于发布的包时使用 `./scripts/Publish-Release.ps1 -BuildOnly -SignFeed -RestoreBases`。单独使用 `-BuildOnly` 保留离线构建方式，只读本地收据。已有发布目录会复用原始签名和附件。三个补丁总计最多 32 MiB，超出预算或本地程序文件不匹配时仍支持完整更新。

更新站单独覆盖从 v1.36.14 起至最新版之前的所有公开稳定版。正常发布时，`Publish-UpdateSite.ps1` 自动查找 GitHub 主清单未覆盖的基准版本，为每个版本生成直达最新版的差异包，补入网站签名清单。每个补丁仍须小于完整 ZIP，按 8 MiB 分片，最终签名清单上限为 512 KiB。仅校验模式不生成补丁，显式 `-FullOnly` 的新构建也不自动补包。

对于已经发布但缺少网站补丁的版本，可先运行 `./scripts/New-SiteDeltas.ps1 -ReleaseDirectory $release`，再运行 `./scripts/Test-Updates.ps1 -ReleaseDirectory $release -PreviousClients -Web`。通过后用 `./scripts/Publish-UpdateSite.ps1 -ReleaseDirectory $release` 上线，最后给测试命令加 `-Online` 复测。网站使用单独签名的增量列表，保留 GitHub 上的原始签名、版本号、安装包和便携包。补丁位于发布目录内的 `site-deltas`，请保留供后续网站部署复用。早于 v1.36.14 的客户端不支持从网站检查更新。
