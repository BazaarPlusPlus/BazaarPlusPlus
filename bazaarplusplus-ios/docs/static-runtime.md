# 静态 Mono 运行时

`MONO_AOT_MODE_INTERP_ONLY` 允许动态生成跳板，不能据此声称满足 iOS 设备约束。`runtime/bridge/il2cpp_on_mono.c::il2cpp_init` 在静态构建中注册生成表中的全部 AOT 模块并选择 `MONO_AOT_MODE_INTERP`；`runtime/mono/build.sh` 为 device 和 simulator-aot 禁用 JIT。静态目标还对齐 Mono 自带 `sdks/builds/ios.mk` 的配置禁用 .NET Remoting；这不影响普通本地委托，但不承诺支持远程代理和跨 AppDomain remoting。 Simulator 和 device 构建都使用静态路径。

## 编译与加载

`runtime/mono/build-aot.sh` 使用同一份已应用补丁的源码编译 macOS ARM64 Boehm 主机编译器，`runtime/mono/aot-host/main.c` 只负责调用其 `mono_main`。主机和目标都禁用 Remoting，并使用相同 TLS 配置；`runtime/mono/patches/0006-no-remoting-build.patch` 补齐 Unity 分支在此配置下的声明和条件编译；主机保留编译器，设备和对应 Simulator 禁用 JIT。不能只按 Mono revision 选择 Unity 自带编译器：它的 GC、架构或编译功能配置可能不同，生成的 AOT 包装器会与目标运行时不兼容。脚本以对应 Apple SDK 汇编目标平台对象。

完整构建从最终的 Managed 目录选择 `tools/mono_aot.py` 中存在的程序集。每个 DLL 用 `full,interp,deterministic` 生成 ARM64 汇编，再分别以 iphoneos 和 iphonesimulator 的目标三元组汇编。仅 corlib 扩大五种静态跳板池，`nopagetrampolines` 禁止动态分配跳板页。构建按 CPU 数并行，按 DLL 及其在 Managed 中的全部传递依赖、主机编译器、脚本内容、参数和 SDK 目标在 `~/.cache/bpp-ios/aot-v1/` 复用对象文件。每次重新生成注册表和 `libbpp_aot.a`。单个模块的编译日志在 `build/aot-<target>/`。直接使用 `--app-only` 要求已链接清单及对应 DLL 和依赖摘要不变。

### Harmony 与编译器方法排除

构建用 Unity 自带的 Mono 在独立进程中运行 `tools/HarmonyTargets.cs`。它加载暂存目录的模组、游戏和 HarmonyX，调用 HarmonyX 的补丁发现逻辑，合并类与方法上的特性，预加载暂存程序集并调用 HostPlatformKey.UseIos，再执行动态 TargetMethod(s)，不安装补丁。只使用可信的模组。当前 HarmonyX 支持 Enumerator（同时保留外层方法和 MoveNext），没有 Async 枚举值。升级 HarmonyX 时需要复验其内部发现接口。若动态目标为空且对应 Prepare 明确返回 false，记录该版本缺失的可选接口。其他解析错误中止构建。

`build/aot-<target>/harmony-aot-exclude.txt` 每行是程序集简单名、冒号和八位小写十六进制 MethodDef 令牌。令牌由暂存 DLL 决定，可区分重载并覆盖同一定义的泛型实例。构建将 Harmony 清单和 `tools/mono_aot.py` 的 `COMPILER_EXCLUDES` 按暂存程序集取并集，排序去重后写入同目录的 `aot-exclude.txt`。无模组时仍应用编译器排除项。对象缓存键包含本程序集及其传递依赖的排除项摘要，覆盖跨程序集内联。`linked-aot.json` 记录完整清单的 SHA-256。审计和 `--app-only` 从实际 Managed 重新导出并比对。审计还会从包内元数据核对每个编译器排除令牌对应的类型和方法名。

补丁 0012 对普通方法和额外实例保留方法表索引，跳过代码生成、内联及直接调用。虚调用、委托和普通调用找不到原生方法体时，通过解释器入口执行。已重定向的方法在首次解析 PLT 时不能提前转换原方法，否则会跳过补丁 0008 的慢路径。值类型的解箱跳板表未命中时，使用解释器入口对应的通用跳板。模组主程序集默认保留解释执行，便于用 `--app-only` 替换。Harmony、BepInEx 及除 Mono.Cecil、MonoMod.Utils 外的补丁基础库仍由解释器执行。

Release / TestFlight 构建可给 `tools/build.py` 加 `--aot-mod` 或设置 `BPP_IOS_AOT_MOD=1`，额外编译已暂存的 BazaarPlusPlus、BazaarPlusPlus.Mobile 和 BazaarPlusPlus.Ios.Helper。Core、ModApi、Storage 已在默认列表。命令行 `--no-aot-mod` 可覆盖环境变量，恢复开发模式。缺少 HOT 程序集时会打印警告，未安装模组时忽略仅供模组使用的可选依赖。

`linked-aot.json` 记录 `aotMod`、模块名、MVID 和依赖摘要。审计按清单中的模式复核包内 DLL。`--app-only` 须沿用相同开关，切换模式、更新已编译的模组或从旧清单升级时须先完整构建。

补丁 0013 让没有 AOT 模块的 internal call 和 P/Invoke 通过原方法进入解释器，再生成解释器可执行的原生调用包装器。AOT 调用者使用托管 ABI，解释器入口按托管大小收发结构体，并保留异常展开所需的 LMF。直接解释 AOT 包装器会在 InputSystem 初始化时遇到不支持的指令 0xF0 0x0e。

`runtime/mono/patches/0005-aot-branch-islands.patch` 修复 `mono/mini/aot-runtime.c::method_address_resolve`：ARM64 的 `BL` 会修改返回地址，属于方法体，不能当作链接器跳转岛继续追踪；`B` 到自身也必须停止。UnityFramework 链接后观察到错误方法入口和自循环，原逻辑会在载入 AOT 方法表时一直占用主线程。`tests/test_aot_branch.py` 直接编译该解析函数，验证调用、跳转链和自循环。

### 1.0.13639 ARM64 验证

Unity 6000.3.27f2、Release 模组和真实 FMOD 下，两端从 40 个静态模块增至 50 个。新增 UnityEngine.CoreModule、UnityEngine.AudioModule、Unity.Collections、BazaarPlusPlus.Storage、Microsoft.Data.Sqlite、SQLitePCLRaw.core、SQLitePCLRaw.batteries_v2、SQLitePCLRaw.provider.e_sqlite3、Mono.Cecil 和 MonoMod.Utils。

逐一恢复下列 15 个 MethodDef 均能复现主机编译器崩溃。两端共用同一套令牌，本次另有 176 个 Harmony 目标。

- CoreModule 的 `UnsafeUtility.EnumEquals<T>`（`06000464`）触发 `mono_local_cprop` 崩溃。三种 OutArray 的 `BindingsMarshaller.ConvertToUnmanaged` 在生成托管包装器时触发 `create_custom_attr` 崩溃。
- `encode_method_ref` 无法编码间接原生调用包装器。涉及 CoreModule 的三个 `CreateAndCallbackPinned`、AudioModule 的 `ProcessorHeader.InvokeProcessor`、Unity.Collections 的六个 BurstDirectCall 入口和 MonoMod.Utils 的 `PlatformDetection.GetMachineNamePosix`。

SixLabors.ImageSharp 在输出汇编后于 `acfg_free → mono_destroy_compile` 释放无效指针，无法定位到单个方法，整库保留解释执行。

两端并行构建，计时取自 `mono_aot.py`，包含排除项导出、对象生成和归档。体积单位为字节，基线为 3d3434c3 的同版本游戏与模组。

| 目标 | AOT 冷编译 / 50 项全命中 | UnityFramework 基线 | 本次 | 增量 |
| --- | --- | ---: | ---: | ---: |
| Simulator arm64 | 28.98 s / 3.67 s | 223,450,400 | 256,420,320 | 32,969,920 |
| Device arm64 | 28.36 s / 6.39 s | 259,073,856 | 292,322,600 | 33,248,744 |

未签名 Device 包用 `package-ipa.py` 的 `package()` 做 Deflate 1 级压缩，从 3,588,511,809 增至 3,596,296,308 字节（+7,784,499）。未验证签名、真机安装或真机运行。

iPhone 18 Pro 模拟器（iOS 27.2）保留登录和磁盘缓存，每次重启进程。从 Unity 的 `Built from` 到 `SystemLoader -> OnComplete`，包含网络认证，未计进程启动前段和菜单绘制。基线使用本机 master 产物，新包重新编译同版本 Release 模组。

| 静态模块 | 各次耗时（秒） | 中位数（秒） |
| --- | --- | ---: |
| 40 | 8.851、10.585、9.801、8.455 | 9.326 |
| 50 | 13.370、12.673、10.158、9.520、8.822 | 10.158 |

全部样本中位数增加 0.832 秒。新包第一次启动与 IPA 压缩并行。仅看各自最后三次，中位数从 9.801 秒降至 9.520 秒，未观察到稳定的启动收益。新包完成自动登录、主菜单、设置和 Resume，进入第 2 天事件选择。启动日志显示插件初始化成功，未见 JIT、MVID、跳板或 Harmony 错误。两版均有 HUD 旧输入接口异常和 Addressables 缺失资源提示。

## Unity 外壳

`tools/build.py` 基于同版本 Unity 导出创建派生工程。当前关闭链接器代码合并，Simulator 还关闭代码裁剪；普通裁剪/合并配置下观察到初始化失败。设备版需要裁剪 `libiPhone-lib.a` 中未使用的代码，否则会引入玩家包未提供的 Enlighten 路径和 ASTC 编码器符号。脚本从 shim、Mono 和 AOT 归档提取已定义的公共 C 入口（排除编译器 block 描述符等内部符号），通过链接器 `-u` 显式保留，防止仅经动态查找访问的运行时入口被裁掉。此配置偏重保留入口，尚未优化体积。

Simulator 的引擎是 UnityRuntime.framework，设备引擎是 libiPhone-lib.a。两者都将 shim、Mono 和 AOT 模块正常链接进 UnityFramework，无需环境变量注入动态库。设备端保留 Unity 生成的类、模块和 icall 注册文件，而不链接 GameAssembly。

样例保留 iOS 场景资源，换入样例 Mono 程序集及 iOS UnityEngine 程序集。它不验证任意 Mac 资源可在设备上加载。

设备目标另由 `runtime/engine/prepare-device.py::prepare` 校验原始引擎归档哈希，在派生副本中替换两个纹理解压入口并修正锁定的 SerializedFile 平台读取指令。`runtime/engine/device_texture.cpp::DecompressNativeTexture` 将 BC 格式交给共享 CPU 解码器，其他格式交回引擎。全部修改发生在链接和签名前，不修改设备上的可执行页面。脚本从该归档生成完整 icall 注册清单；`tools/audit-device.py::audit` 检查最终框架保留了清单中的入口。类和模块注册仍沿用 Unity 导出；icall 清单完整不代表类、shader 和全部资源在真机上已兼容。

应用在两种平台都静态链接从固定源码构建的 SQLite、Alembic；设备链接保留其动态查找入口。FMOD 与 Resonance Audio 使用供应商的原生静态库，游戏集成使用版本锁定的派生补丁；嵌入式启动器仅 Burst 仍保留 Simulator Mac 重定向。

## 验证层次

运行时由 App 回归验证：Simulator 上启动内置游戏，要求静态 AOT 初始化、游戏服务器认证和全部启动任务成功。没有物理设备时，验证止于 Simulator 执行和设备链接。

The Bazaar 实际加载先后耗尽默认拆箱池和泛型上下文池。`runtime/mono/patches/0007-unbox-trampoline-option.patch` 修复 `aot-compiler.c::mono_aot_parse_options` 对 `nunbox-arbitrary-trampolines` 的前缀长度计算，否则传入容量会被解析为零。`runtime/mono/build-aot.sh` 拥有各类固定池容量；`tests/test_aot_branch.py` 直接执行解析赋值验证参数生效。扩池不引入动态代码生成，也不代表容量无限或所有游戏可用。更大游戏仍需记录容量失败和长期运行结果。设备签名、内存、长期运行、插件迁移仍需单独验证。
