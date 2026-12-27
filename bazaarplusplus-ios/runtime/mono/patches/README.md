# Mono 补丁

上游与运行时依赖的 revision 由根目录 `toolchain.lock.json` 持有。`series` 定义应用顺序。

| 补丁 | 内容 |
|---|---|
| 0001 | Apple SDK 构建修复、程序集加载诊断、避免自动抓取与运行时无关的托管子模块 |
| 0002 | Apple Silicon 的 W^X：arm64 Simulator 和 macOS 上的 AOT 编译器进程需要 MAP_JIT 与 `pthread_jit_write_protect_np` 才能写入跳板。设备不 JIT，不受影响 |
| 0003 | Boehm 保存 GC callbacks 并扫描 Mono 解释器栈 |
| 0004 | 固定基础库语义的字符串哈希解释器 intrinsic |
| 0005 | ARM64 AOT 方法地址解析不把 `BL` 当作跳转岛，并在自循环处停止 |
| 0006 | 禁用 .NET Remoting 时补齐 Unity 分支的声明和条件编译 |
| 0007 | 修正 `nunbox-arbitrary-trampolines` 参数的前缀长度 |
| 0008 | 解释器方法重定向 `mono_interp_redirect_method`：调用被重定向的方法时，`method_entry` 把 frame 换成目标方法，目标代码读到的都是它自己的数据；被重定向的方法不再被内联，内联过它的根方法会重新转换。Harmony 补丁用它代替需要可写代码的原生 detour |
| 0009 | 解释器沿用 JIT 的可见性规则：方法自带 `skip_visibility`，或程序集带 `SkipVerification`（`/unsafe` 编译器会生成）时，不检查调用目标和字段的可见性。桌面 JIT 上能跑的模组代码在解释器上也能跑 |
| 0010 | 解释器经 native-to-interp 入口返回 struct 时，按 `sig->pinvoke` 取大小。原逻辑总是用 `mono_class_native_size`：struct 含引用字段时，这个大小把引用类型的字段也算进去，远大于实际大小，`memcpy` 会写穿栈上的 `CallContext`，盖掉上层跳板保存的 fp 和 lr。AOT 代码调用返回这种 struct 的解释器方法都会触发，例如 `Task.Run<struct>` |
| 0011 | 在 `GC_init` 之前用正确声明的 `pthread_get_stackaddr_np` 设置 `GC_stackbottom`。构建定义了 `_XOPEN_SOURCE`，`<pthread.h>` 因此不声明这个函数，bdwgc 的 `GC_get_main_stack_base` 把它当作返回 `int` 的隐式声明，栈地址被截断到 32 位。栈顶低于栈指针时，Boehm 完全不扫描初始线程的栈，主线程上只由原生帧或 AOT 帧引用的对象会被提前回收。不能全局定义 `_DARWIN_C_SOURCE`：它会让 0002 用的 `pthread_jit_write_protect_np` 在 Simulator 上编译失败。bdwgc 自身不打补丁（`bootstrap.py` 要求子模块干净），它的 `GC_get_stack_base` 仍被截断，但 Mono 和引擎都不调用 |
| 0012 | AOT 方法级排除（`0012-aot-exclude-methods.patch`）：按清单排除 Harmony 目标与已知导致 AOT 主机编译器崩溃的 MethodDef，保留方法表索引但跳过代码生成、内联与直接调用，使这些方法经解释器入口执行；已重定向方法在首次解析 PLT 时不提前转换原方法，值类型解箱跳板未命中时走通用解释器跳板 |
| 0013 | 解释器原生调用包装（`0013-interp-native-wrappers.patch`）：没有 AOT 模块的 internal call 与 P/Invoke 经原方法进入解释器并生成解释器可执行的原生调用包装器，按托管 ABI/结构体大小收发并保留异常展开所需的 LMF，避免直接解释 AOT 包装器在 InputSystem 初始化时触发未支持指令 |
| 0014 | 区分 `gsharedvt` / `interp_in` / `runtime_invoke` 包装器签名的调用约定（`0014-gsharedvt-signature-callconv.patch`）：`mono_metadata_signature_equal` 忽略 `call_convention`、`sentinelpos` 与 `pinvoke`，导致 `mscorlib` 中 `Console.Write(..., __arglist)` 的 `MONO_CALL_VARARG` 五参静态签名污染 `gsharedvt_out_sig` 缓存与 AOT 去重表，非变参五参静态方法（如 `SelectableExtensions.SetNavigation`）经解释器调用时命中 iOS ARM64 vararg ABI 包装器并从栈读出野指针触发 `CODESIGNING` 崩溃。改用 `mini_signature_abi_equal` 校验调用约定、变参哨兵位与 `pinvoke` |

补丁编号不复用。`BPP_TRACE_LOAD=1` 打开 0001 加入的程序集加载诊断。

使用 `python3 runtime/mono/bootstrap.py --check` 检查可重放性和本地文件等价性。验证从上游提交读取原文件，在临时目录应用完整序列，再与当前工作目录比较；不会反向修改工作中的 Mono checkout。

原实验 checkout 还有若干未用于 native runtime 构建的托管子模块处于不完整/不同 revision 状态。本项目不把它们的 gitlink 漂移当作运行时补丁。仅固定实际依赖的 corefx 和 bdwgc；完整托管类库构建不在当前构建范围内。

更新补丁时同时更新此说明和实验依据。已有的 Mono 本地修改不应通过 reset/checkout 丢弃。

已知限制：0008 重新转换内联过原方法的根方法，这条路径还没有测试。iOS host 在 `BeforeSceneLoad` 应用全部补丁，那时游戏代码还没运行，内联的根方法还不存在。
