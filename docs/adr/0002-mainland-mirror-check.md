# 大陆镜像地址写入发布清单并在记录时核对

大陆镜像是手工上传到蓝奏云的安装包分享页。此前它的地址由 `release/downloads.ts` 里的规则按版本号拼接，官网和 installer 各自计算，蓝奏云上的文件名或分享后缀一旦没按约定上传，链接就失效，而且没有任何检查能发现。现在地址改为发布者的显式输入：`mirror` 逐平台核对分享页确实提供该平台已上传的安装包，再把地址记录到版本目录；`promote` 把记录写进该平台的 Platform Release Manifest（以及双平台的 Release Manifest）的 `downloads[平台键].mainlandUrl`，按平台提升见 [ADR 0003](0003-per-platform-release-promotion.md)。官网和 installer 只读 manifest，installer 直接使用 Tauri updater 已经取回的同一份清单，不再有第二个地址来源。

记录在该平台提升前可以覆盖，提升后拒绝修改，与 [ADR 0001](0001-product-release-promotion.md) 的一次写入一致：已发布的镜像地址和其他已发布事实一样，修改需要新版本。镜像仍然只是网络兜底，不是第二个发布权威，所以 `promote` 缺少记录时拒绝，但 `--without-mainland-mirror` 允许显式、有日志地跳过；`mirror` 核对不通过时拒绝，但 `--allow-unverified-mirror` 允许把地址记录为未核对。没有静默绕过。

否决的方案：保留拼接规则并只加核对，规则会被烧进每个已发布的 installer，换主机或换后缀就让所有旧客户端的兜底链接失效，而且 manifest 里始终缺少可读的事实；发布后允许追加或改写 `mainlandUrl`，会让 `latest.json` 出现第二个写入者和两种有效状态；让 installer 的自动更新走镜像，蓝奏云只有分享页没有可校验签名的直链，做不到。代价是发布多一步逐平台记录、一次对第三方页面格式的依赖，以及 5.4.0 及更早 installer 自行拼接的旧地址不再维护，它们升级到新版本后才读取清单。核对只证明文件名，不证明字节，也只在核对那一刻成立。

2026-10-22 注：[ADR 0010](0010-android-release-platform.md) 让 Android 成为发布平台。Android 第一版没有大陆镜像（APK 超出蓝奏云单文件上限），`promote --platform android` 不读也不要求镜像记录，`mirror`、`verify-mirror` 拒绝 Android。这是平台表里的规则，不是逐次的跳过，所以不经过 `--without-mainland-mirror`；桌面平台"缺少记录时拒绝、没有静默绕过"的规则不变。

2026-11-01 注：[ADR 0012](0012-android-app.md) 取代 ADR 0010，并沿用"Android 没有大陆镜像、`promote --platform android` 不读镜像记录"这条平台规则。

2026-11-13 注：Android 也有大陆镜像了（用户决定）。上面那条平台规则的理由是 APK 放不进蓝奏云：当时注入版 APK 有 2.8 GB。ADR 0012 的 Android App APK 现在约 67 MB，6.3.2 的 APK 已经手动上传到蓝奏云。所以 Android 改用桌面的规则：`mirror --platform android` 核对分享页提供的是 Android App APK（`release/manifest.ts` 的 `mirrorFileName`），再记录地址；`promote --platform android` 缺少记录时拒绝，`--without-mainland-mirror` 显式跳过。地址写进 `latest/android-aarch64.json` 的 `downloads["android-aarch64"].mainlandUrl`。Android App 携带的发布文档（`androidCarriedRelease`）不含这个地址，因为它在记录镜像之前就已打进 APK。`mirror-all` 和不带 `--platform` 的 `verify-mirror` 仍只看 Windows 与 macOS；`verify-mirror --latest` 看三个平台。蓝奏云的单文件上限仍是风险：APK 超过上限时，Android 用 `--without-mainland-mirror` 提升。

2026-11-21 注：大陆镜像从蓝奏云换成自建服务器（用户决定，蓝奏云不再使用）。6.4.3 已带着阿里云服务器上的地址提升，那份记录未经核对（`verified: false`），按一次写入规则保持不变；下一个版本起用腾讯云服务器 1.14.150.142，由 `release.yml` 的 `mainland-mirror` job 在上传后推送并记录，`promote` 仍在本机手动执行。`mirror --platform` 不再接受地址：它从 R2 下载发布的文件并核对，用 rsync 推到镜像，再按镜像主机、版本和文件名推导地址，完整读回后比较大小和 sha256，通过才记录。核对因此证明的是字节而不只是文件名，上面"核对只证明文件名，不证明字节"的限制不再成立，对第三方页面格式的依赖和蓝奏云的单文件上限也一并消失；核对仍只在那一刻成立。`verify-mirror` 改用同样的字节核对，不限主机，6.4.3 的地址也能复核。`mirror-all` 删除：它的用处是把两个手工取得的分享页地址放进一次命令里核对，地址不再由人提供；它在记录前做的检查，双平台 `promote` 自己都会做（两个 fragment 的版本与提交、R2 产物的大小和 sha256、两份镜像记录）。地址仍写进版本目录的记录和 manifest，官网与 installer 照旧只读 manifest，不在客户端推导：推导只发生在写入方，换主机只影响之后的版本。

2026-11-30 修订：[ADR 0027](0027-candidate-builds-and-per-platform-commits.md) 引入候选构建区后，`mirror` 推送路径改为 `<version>/<buildId>/<fileName>`（避免同一版本新提交重编触发镜像主机 `rrsync -no-overwrite` 冲突），候选镜像记录存于 `candidates/<version>/<buildId>/<platform>/mirror/mainland.json`，`promote` 锁定 `promoted.json` 后即冻结镜像记录并固化到版本目录。
