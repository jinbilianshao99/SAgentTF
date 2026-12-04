# tf — Windows 逐行文本文件编辑器

[![C++17](https://img.shields.io/badge/C%2B%2B-17-blue.svg)](https://en.cppreference.com/w/cpp/17)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-lightgrey.svg)]()
[![License](https://img.shields.io/badge/license-MIT-green.svg)](LICENSE)

一个用 C++17 写的单文件命令行工具，用于在 Windows 上**创建目录、创建文件，并对文本文件做逐行追加、插入、改写、删除**。

> 当前版本 **1.5.1（M3.1）**。在 M1/M2 数据安全与边界加固、M3 工程化的基础上，M3.1 将 CMake/Ninja 作为跨 IDE 的统一入口，提供 CLion、VS Code、Visual Studio 和命令行工作流，并增加 Linux + MinGW-w64 Windows 交叉编译配置。

> **核心理念：载荷永不走命令行参数。**
> 内容一律从标准输入或 --from <文件> 流式读入，因此完全绕开 cmd.exe 的 8191 字符限制。

---

## 目录

- [为什么需要它](#为什么需要它)
- [特性](#特性)
- [快速开始](#快速开始)
- [命令一览](#命令一览)
- [常用示例](#常用示例)
- [选项参考](#选项参考)
- [行为约定](#行为约定)
- [退出码](#退出码)
- [构建](#构建)
- [测试](#测试)
- [性能实测](#性能实测)
- [项目结构](#项目结构)
- [常见问题](#常见问题)
- [已知限制](#已知限制)
- [许可证](#许可证)

---

## 为什么需要它

在 Windows 上用脚本改文本文件，最常见的失败不是「写不进去」，而是**命令行参数被截断**：

| 环节 | 长度上限 |
|---|---|
| cmd.exe 命令行 | **8191 字符**（硬上限，不可调） |
| CreateProcess 命令行 | 32767 字符 |
| PowerShell 向原生 exe 传参 | 受 CreateProcess 上限约束 |

所以 Set-Content -Value $hugeString 这类写法在载荷超过几千字符后就会失败或截断。

tf 从设计上就避开了这个问题 —— 内容只走 stdin 或文件，从不经过 argv：

```powershell
# 会失败：载荷在 argv 里
$big = 'x' * 100000
Set-Content -Path a.txt -Value $big

# 一定成功：载荷走管道
$big | .\tf.exe append -f a.txt

# 一定成功：载荷走文件（推荐，无编码歧义）
.\tf.exe append -f a.txt --from .\big.txt
```

---

## 特性

### 功能

- **创建目录**：多级、幂等，已存在不报错
- **创建文件**：幂等，已存在不截断
- **逐行追加**：O(1)，耗时与文件大小无关
- **插入行**：在指定行之前插入任意多行
- **改写行**：1 行换成 1..N 行，0 行即删除
- **删除行**：单行或区间，支持负索引（从末尾数）
- **读取行**：按行号区间输出，保留原行尾
- **统计行数**：便于脚本校验

### 正确性

| 特性 | 说明 |
|---|---|
| **行尾逐行保真** | 每行记住自己原本的 CRLF / LF，混合行尾的文件改写后仍然混合 |
| **末行无换行保真** | 这是有意义的状态，改写末行不会凭空添加换行 |
| **BOM 保真** | 探测、保留、只在文件头写一次，绝不污染中间行 |
| **编码严格校验** | 非法字节立即报错并给出行号与偏移，绝不静默替换成问号 |
| **原子写入** | 改写走临时文件 + ReplaceFileW，崩溃不会损坏原文件 |
| **失败可回滚** | append 中途出错会截断回原始长度，不留半截数据 |
| **并发协作锁** | 侧车锁文件独占，第二个进程立即失败而非写坏文件 |
| **Unicode 与长路径** | 全程 wmain + \\?\ 前缀，支持超过 260 字符的路径 |

### 工程质量

- **零第三方依赖**，仅链接 Windows 系统组件 KERNEL32.dll 与 OLE32.dll
- **静态链接 CRT**，产物可直接复制到任意 Windows 10/11 x64 机器
- **编译器警告**：MSVC `/W4`，Clang/GCC `-Wall -Wextra -Wpedantic`
- **98 条自动化断言（含 M1/M2 回归）+ 4,000+ 随机差分测试**

---

## 快速开始

### 1. 构建

推荐使用 CMake + Ninja；CLion、VS Code、Visual Studio 或命令行共用同一套工程配置：

```powershell
git clone <repo-url>
cd tf
cmake --preset windows-ninja-release
cmake --build --preset windows-ninja-release --parallel
```

构建产物位于 `out\build\windows-ninja-release\tf.exe`。

**前置条件**：CMake 3.21+、Ninja，以及 Windows C++ 工具链（MSVC Build Tools + Windows SDK，或 MinGW-w64）。不要求安装完整 Visual Studio IDE。

CLion / VS Code 的配置步骤见 [开发环境指南](docs/IDE_GUIDE.zh-CN.md)。

### 2. 验证

```powershell
.\out\build\windows-ninja-release\tf.exe --version
# tf 1.5.1

.\out\build\windows-ninja-release\tf.exe --help
```

### 3. 三十秒上手

```powershell
$tf = '.\out\build\windows-ninja-release\tf.exe'

# 建目录（多级、幂等）
& $tf mkdir D:\proj\logs\2026 --parents

# 建文件（幂等）
& $tf create -f D:\proj\logs\2026\app.log --parents

# 逐行追加（载荷走管道，无长度限制）
'first line' | & $tf append -f D:\proj\logs\2026\app.log

# 改第 1 行
& $tf replace -f D:\proj\logs\2026\app.log -n 1 -t 'REPLACED'

# 删最后一行
& $tf delete -f D:\proj\logs\2026\app.log -n -1

# 看结果
& $tf count -f D:\proj\logs\2026\app.log
& $tf read  -f D:\proj\logs\2026\app.log
```

> **不建议**把 tf 加入 PATH 后直接输 tf：Visual Studio 自带同名 tf.exe（Team Foundation 命令行）。请用完整路径或改名。

---

## 命令一览

```
tf <command> [options] [content-source]
```

| 命令 | 语法 | 重写整文件 | 说明 |
|---|---|---|---|
| mkdir | tf mkdir <dir> [--parents] | — | 创建目录，多级、幂等 |
| create | tf create -f <file> [--parents] | — | 创建空文件，已存在则不动 |
| count | tf count -f <file> | 只读 | 输出行数 |
| stat | tf stat -f <file> | 只读 | 一行返回 lines / bytes / bom / encoding / empty |
| read | tf read -f <file> [-n i] [-m k] | 只读 | 输出第 i..i+k-1 行，保留原行尾 |
| append | tf append -f <file> [src] | **否**（O(1)） | 在文件末尾追加 N 行 |
| insert | tf insert -f <file> -n i [src] | 是 | 在第 i 行**之前**插入 |
| replace | tf replace -f <file> -n i [src] | 是 | 用 N 行替换第 i 行（N=0 即删除） |
| delete | tf delete -f <file> -n i [-m k] | 是 | 删除第 i 行起共 k 行 |

### 内容来源（三选一，默认 stdin）

| 形式 | 说明 |
|---|---|
| （省略） | 从标准输入逐行读 |
| -t <text> | 单行文本，**不能含换行**；只适合短文本 |
| --from <path> | 从文件逐行读，大块内容首选 |

---

## 常用示例

### 创建目录与文件

```powershell
& $tf mkdir D:\proj\logs\2026 --parents     # 建三级目录
& $tf create -f D:\proj\logs\2026\app.log --parents
```

### 追加内容（三种方式）

> 1.2.0 起，append 的目标不存在时会自动创建（需 --parents 才建中间目录），不用先 create。

```powershell
# 方式 1：管道（适合 ASCII，注意 PowerShell 代码页）
Get-Content .\big.csv | & $tf append -f D:\proj\data.csv

# 方式 2：从文件（推荐，直接按字节读，无编码转换）
& $tf append -f D:\proj\data.csv --from .\big.csv

# 方式 3：单行直给
& $tf append -f .\a.txt -t 'one short line'
```

### 改写指定行

```powershell
# 把第 42 行换成新内容
& $tf replace -f .\a.txt -n 42 -t 'TIMEOUT=30'

# 用补丁文件的 2 行替换第 7 行
& $tf replace -f .\a.txt -n 7 --from .\patch.txt

# 用 0 行替换 = 删除该行
'' | Set-Content empty.src -NoNewline
& $tf replace -f .\a.txt -n 5 --from empty.src
```

### 插入与删除

```powershell
# 在第 1 行之前插入（文件头注释）
& $tf insert -f .\a.txt -n 1 -t '# generated by tf'

# 删除第 10 行
& $tf delete -f .\a.txt -n 10

# 删除最后 3 行
& $tf delete -f .\a.txt -n -3 -m 3

# 清空文件内容但保留文件
$n = [int](& $tf count -f big.txt)
if ($n -gt 0) { & $tf delete -f big.txt -n 1 -m $n }
```

### 安全操作

```powershell
# 试运行：跑完整计算但不落盘
& $tf replace -f .\a.txt -n 42 -t 'X' --dry-run -v

# 改写前自动备份为 a.txt.bak
& $tf replace -f .\a.txt -n 42 -t 'X' --backup

# 自定义备份后缀
& $tf replace -f .\a.txt -n 42 -t 'X' --backup=.orig
```

### 处理 GBK 编码的旧文件

```powershell
& $tf replace -f legacy.txt -n 3 -t '新值' --encoding gbk
& $tf read -f legacy.txt -n 1 --encoding gbk    # 输出始终是 UTF-8
```

> **PowerShell 陷阱**：-t 后的空字符串会被 PowerShell 丢弃，必须用等号形式 --text=。

---

## 选项参考

| 选项 | 短 | 默认 | 说明 |
|---|---|---|---|
| --file <path> | -f | 必填 | 目标文件 |
| --line <i> | -n | — | 行号，1 起始；负数从末尾数（-1 = 最后一行） |
| --count <k> | -m | 1 | 影响行数 |
| --text <s> | -t | — | 单行内容，不能含换行 |
| --from <path> | | — | 内容文件（- 表示 stdin） |
| --encoding <enc> | | utf8 | utf8 或 gbk，同时作用于读与写 |
| --eol <policy> | | keep | keep 逐行保真 / crlf / lf |
| --bom <policy> | | keep | keep / add / strip |
| --parents | -p | 关 | 允许创建缺失的父目录 |
| --backup[=<后缀>] | -b | 关，.bak | 改写前复制 <目标><后缀> |
| --dry-run | | 关 | 只报告，不落盘 |
| --strict | | 关 | 越界报错而非容忍 |
| --flush-every <n> | | 0 | 每 n 行刷盘（0 = 结束时一次） |
| --max-line <bytes> | | 64 MiB | 单行正文上限（CRLF 不计入），最大 512 MiB，扩容前检查 |
| --lock-timeout <ms> | | 0 | 等锁时长（0 = 立即失败） |
| --quiet | -q | 关 | 抑制标准输出（read/count/stat 的结果也隐藏），错误仍写 stderr |
| --verbose | -v | 关 | 输出统计到 stderr |

参数按命令作用域生效；不支持的选项会返回 usage 错误。完整作用域见《使用手册》§6.2。

参数支持三种写法，可混用：-n 3、--line 3、--line=3。

---

## 行为约定

### 行号

| 写法 | 含义 |
|---|---|
| -n 1 | 第一行 |
| -n -1 | 最后一行 |
| -n 0 | **永远非法**，退出码 6 |

负数需要先完整扫描文件才知道总行数，因此是 O(文件大小)。

各命令边界（设文件有 N 行）：

| 命令 | 合法范围 | 越界时 |
|---|---|---|
| read | 任意非 0 | 空输出，exit 0（--strict 下 exit 6） |
| insert | 1 .. N+1 | exit 6（N+1 等价 append；空文件 1 合法） |
| replace | 1 .. N | exit 6 |
| delete | 任意非 0 | 容忍（--strict 下 exit 6） |

### 行尾

| 情形 | 行为 |
|---|---|
| 既有行 | 逐行保留原本的 CRLF / LF |
| 新增行 | 跟随文件首个带行尾的行的风格；空文件用 CRLF |
| --eol crlf / --eol lf | 强制统一全部行 |
| 末行原本无换行 | **保持无换行**；append 时先补一个行尾防止粘连 |

### BOM

| 原文件 | --bom keep | --bom add | --bom strip |
|---|---|---|---|
| 无 BOM | 无 | 有 | 无 |
| 有 BOM | 有 | 有 | 无 |

> append 是例外：它只写 EOF，无法改文件头。非空文件上 --bom add/strip 会直接报错（退出码 2），而不是把 BOM 写到中段。

### 行数口径

行数 = 0x0A 的个数 +（末字节不是 0x0A 时为 1，否则为 0）。

| 内容 | 行数 |
|---|---|
| （空文件） | 0 |
| a（无换行） | 1 |
| a + LF | 1 |
| a + LF + LF | 2 |

---

## 退出码

| 码 | 含义 | 典型场景 |
|---|---|---|
| **0** | 成功 | 正常完成、--dry-run、create 幂等命中、delete 容忍越界 |
| **1** | I/O 错误 | 权限不足、只读文件、磁盘满、目标是目录 |
| **2** | 用法错误 | 未知命令/选项、参数冲突、-t 含换行、append 无法满足的 BOM 策略 |
| **3** | 找不到 | 文件或父目录不存在且未加 --parents |
| **4** | 被占用 | 侧车锁被另一个 tf 实例持有 |
| **5** | 编码错误 | 非法字节序列、超出 --max-line |
| **6** | 行号越界 | -n 0、超出文件行数、--strict 下的越界删除 |

错误一律写 stderr，格式：tf: error: <消息> (Win32 N)。

---

## 构建

### 推荐：CMake + Ninja（IDE 无关）

Windows x64 Release：

```powershell
cmake --preset windows-ninja-release
cmake --build --preset windows-ninja-release --parallel
```

Debug：

```powershell
cmake --preset windows-ninja-debug
cmake --build --preset windows-ninja-debug --parallel
```

构建目录分别为 `out/build/windows-ninja-release` 和 `out/build/windows-ninja-debug`。CLion 和 VS Code 可直接读取 `CMakePresets.json`，不需要 `.sln`、`.vcxproj` 或两套独立构建脚本。

### 其他编译器 / 生成器

| 场景 | Configure Preset | 说明 |
|---|---|---|
| Windows + MSVC + Ninja | `windows-ninja-release` | 默认推荐，不需要 Visual Studio IDE |
| Windows + MinGW-w64 + Ninja | `windows-ninja-mingw-release` | 需将 MinGW `bin` 和 Ninja 加入 PATH |
| Windows + Visual Studio Generator | `windows-vs2022-release` | 可选多配置生成器 |
| Linux + MinGW-w64 交叉编译 | `linux-mingw-release` | 生成 Windows PE `.exe`，不能作为 Linux 程序运行 |

Linux 交叉编译：

```bash
cmake --preset linux-mingw-release
cmake --build --preset linux-mingw-release --parallel
```

### 快捷脚本

```bat
build.bat         rem Release
build.bat debug   rem Debug (MSVC/Ninja)
```

脚本优先使用当前 shell/IDE 已配置的编译器；未发现编译器时会尝试定位 MSVC Build Tools 并初始化 x64 环境。要求 CMake 与 Ninja 在 PATH 中。

### 可选质量检查

MSVC 静态分析：

```powershell
cmake --preset windows-ninja-release -DTF_ENABLE_MSVC_ANALYZE=ON
cmake --build --preset windows-ninja-release --parallel
```

警告即错误：追加 `-DTF_WARNINGS_AS_ERRORS=ON`。Clang-Tidy：追加 `-DTF_ENABLE_CLANG_TIDY=ON`，并确保已安装 `clang-tidy`。

### 编译选项

| 选项 | 值 | 说明 |
|---|---|---|
| C++ 标准 | C++17 | 必须 |
| MSVC 警告 | `/W4 /permissive-` | 可选 `/WX` |
| GCC/Clang 警告 | `-Wall -Wextra -Wpedantic` | 可选 `-Werror` |
| MSVC 字符集 | `/utf-8` | 源码与执行字符集均为 UTF-8 |
| MSVC 运行库 | `/MT` | 静态链接，发布产物不依赖 VC++ 运行时 |

## 测试

**Windows 构建依赖**：CMake 3.21+、Ninja、Windows C++ 工具链；运行 PowerShell 回归需要 Windows PowerShell 5.1 或 PowerShell 7，差分 fuzz 需要 Python 3。完整 CLion/VS Code 配置见 [开发环境指南](docs/IDE_GUIDE.zh-CN.md)。

```bat
tests\run_all_tests.bat          rem quick：常规回归 + 0.15 GB 深度 + 400×2 fuzz
tests\run_all_tests.bat full     rem quick + 1 GB 深度 + 2000×2 fuzz
```

测试已由 CTest 统一编排。也可以按标签单独运行：

```bat
ctest --preset windows-ninja-quick
ctest --preset windows-ninja-full
ctest --test-dir out\build\windows-ninja-release --output-on-failure -L regression
ctest --test-dir out\build\windows-ninja-release --output-on-failure -L fuzz
```

CTest 自动把当前构建的 `tf.exe` 路径通过 `TF_EXE` 传给 PowerShell/Python 测试，不依赖源码根目录中的旧可执行文件。

六个套件：

| 套件 | 规模 | 内容 |
|---|---|---|
| run_tests.ps1 | 41 条 | 字节级功能与边界断言 |
| m1_regression.ps1 | 10 项检查 | 目录语义、dry-run、副作用、同文件追加、GBK 严格转换与回滚 |
| m2_regression.ps1 | 17 项检查（含多组参数场景） | 整数边界、分片 BOM、CRLF 行长边界、stat 错误、quiet 与 CLI 参数作用域 |
| deep_tests.ps1 | 12 条 | 规模（1 GB）、内存、并发、崩溃安全 |
| fuzz.py + model.py | 4,000+ 用例 | 与独立 Python 参考模型逐字节比对 |
| docs_tests.ps1 | 18 条 | 校验使用手册的每条行为声明 |

CTest 会逐项显示通过/失败状态和对应标签。所有选定测试通过后，CTest 报告 `100% tests passed`，`tests\run_all_tests.bat` 额外输出 `[test] ALL SELECTED TESTS PASSED.`。具体测试数量取决于配置时是否检测到 PowerShell 与 Python 3。

测试覆盖的关键边界：EOL 混合保真、BOM 只写一次、末行无换行、负索引、越界、并发锁冲突、--dry-run 零副作用、--backup、Unicode 与 261 字符路径、改写中被强杀后文件完整性。

---

## 性能实测

测试环境：Windows 11 x64，本地 SSD，MSVC 2022 Release。

### 1 GB 文件（1,048,576 行，每行 1025 字节）

| 操作 | 耗时 | 峰值内存 |
|---|---|---|
| count | **651 ms** | 5 MB |
| append（单行） | **46 ms** | 5 MB |
| read -n 1 | 28 ms | 5 MB |
| read -n -1（需扫全文） | 1,245 ms | 5 MB |
| replace（单行） | ~13.6 s | **5 MB** |
| delete（单行） | ~13.6 s | 5 MB |

**关键结论**：

- 峰值内存恒为 **5 MB**，与文件大小无关 —— 流式处理的直接证据。
- append 是 **46 ms / 1 GB**，与文件大小无关。
- 改写类是 O(文件大小)，1 GB 约 13.6 秒，受磁盘写入带宽限制。

### 冷缓存提醒

| 1 GB append | 耗时 |
|---|---|
| 首次（冷缓存 + 杀毒扫描） | 3,906 ms |
| 第二次 | 15 ms |
| 第三次 | 15 ms |

> 测性能前务必先热身，否则测的是环境而不是程序。-v 报告的 elapsed_ms 是程序内部耗时，比外部 wall time 更准。

---

## 发布打包

在 Windows + Ninja + 可用 C++ 工具链环境执行（不要求完整 Visual Studio IDE）：

```bat
package.bat
```

脚本先构建并运行 quick 测试，再通过 CPack 生成：

- `tf-1.5.1-windows-x64.zip`：`tf.exe`、README、`MANUAL.zh-CN.md` 中文手册、M3 与 M3.1 发布记录和许可证。
- `tf-1.5.1-source.zip`：由 `scripts/package_source.py` 按文件白名单生成，包含源码、构建配置、测试和文档；排除 `.git`、IDE 缓存、构建产物与测试临时目录。

GitHub Actions 在 Windows Server 2022 上使用 Ninja + MSVC 运行构建和 CTest；另有 Ubuntu + MinGW-w64 交叉编译作业，用于验证 Windows PE 目标的 GCC 构建兼容性。普通 push/PR 运行 quick，手动触发工作流运行 quick + full。

---

## 项目结构

```
tf\
├── CMakeLists.txt          构建、CTest、CPack 配置
├── CMakePresets.json       Ninja / Visual Studio / MinGW Presets
├── .clang-tidy             可选 clang-tidy 检查集合
├── package.bat             构建、测试与 ZIP 发布
├── build.bat               Ninja 一键构建（自动初始化可用编译器）
├── .vscode\                VS Code 推荐扩展、任务和调试配置
├── cmake\toolchains\      Linux MinGW-w64 交叉编译工具链
├── docs\IDE_GUIDE.zh-CN.md CLion / VS Code / 命令行指南
├── README.md               本文件
├── 使用手册.md              完整手册（1,300+ 行）
├── LICENSE                 MIT 许可证
├── M3迭代记录.md            M3 工程化变更记录
├── M3.1-IDE迭代记录.md      跨 IDE 构建优化记录
├── .github\workflows\build.yml  Windows CI
├── scripts\package_source.py 源码白名单打包器
├── .gitignore
├── src\
│   ├── main.cpp            wmain 入口、异常到退出码映射
│   ├── cli.*               参数解析、用法文本
│   ├── errors.h            ExitCode 与 TfError
│   ├── codec.*             UTF-8 严格校验、GBK 转换、BOM 常量
│   ├── win_path.h          \\?\ 长路径转换（唯一实现）
│   ├── byteio.*            Win32 句柄上的裸字节读写、文件探测
│   ├── line_reader.*       字节级切行 + 逐行解码 + EOL/BOM 探测
│   ├── line_writer.*       编码 + EOL/BOM 策略 + 64 KiB 输出缓冲
│   ├── source.*            内容源抽象：stdin / -t / --from
│   ├── fs_win.*            mkdir、create、backup、临时名、过期清理
│   ├── lock_win.*          侧车独占锁
│   ├── atomic_win.*        ReplaceFileW + MoveFileExW 兜底
│   └── editor.*            八个命令的实现
└── tests\
    ├── run_tests.ps1       主回归（41 条）
    ├── deep_tests.ps1      深度测试（12 条）
    ├── docs_tests.ps1      文档行为校验（18 条）
    ├── fuzz.py             差分模糊测试驱动
    ├── model.py            独立参考模型（Python 重写的语义规格）
    ├── release_metadata.py 版本/文档/Presets 一致性检查
    └── run_all_tests.bat   CTest 快速/完整测试入口
```

23 个源文件，约 2,200 行 C++。

---

## 常见问题

### 为什么改写要重写整个文件？

因为任意行长度的改写与删除无法就地完成：新内容可能比原行长（放不下）或短（留下垃圾字节）。整文件重写是唯一能保证正确性的方式，代价是 O(文件大小)。

如果只需要追加，用 append —— 那是 O(1) 的。

### 为什么锁加在侧车文件上？

ReplaceFileW 要求替换瞬间目标文件没有任何打开的句柄。若锁加在目标文件上，就必须在替换前释放锁 —— 那正好留下竞态窗口。锁在独立的 .tf.lock 上才能**全程持有**。

### 会不会把文件写坏？

不会。改写走临时文件 + 原子替换，任何时刻磁盘上至少有一个完整版本。append 中途失败会截断回原始长度。深度测试专门验证了「改写中被强杀」后文件仍完整可解析。

### 编码错了怎么办？

tf **绝不静默替换**非法字节，而是报出行号与偏移后退出（码 5），原文件不动。

```powershell
# 确认是不是 GBK 文件
& $tf read -f a.txt -n 1 --encoding gbk
```

### 为什么 -t 空字符串报 missing value？

PowerShell 会丢弃传到原生程序的空字符串参数。用等号形式：--text=。

### 中文管道乱码？

PowerShell 5.1 的管道按系统 ANSI 代码页转换。改用 --from：

```powershell
'中文内容' | Set-Content -Path t.src -Encoding UTF8
& $tf append -f a.txt --from t.src
```

### 能否按内容定位而不是行号？

刻意不支持。行号寻址语义清晰，内容匹配会引入「匹配到多行怎么办」「匹配到 0 行算不算错」等歧义。外层用 PowerShell 拿行号即可：

```powershell
$lines = @(& $tf read -f a.txt -n 1 -m 1000000)
for ($i = 0; $i -lt $lines.Count; $i++) {
    if ($lines[$i] -like 'TIMEOUT=*') { & $tf replace -f a.txt -n ($i + 1) -t 'TIMEOUT=30'; break }
}
```

---

## 已知限制

| 限制 | 说明 | 规避 |
|---|---|---|
| 改写是 O(文件大小) | 1 GB 约 13.6 s | 追加用 append（O(1)） |
| 负索引需全量扫描 | -n -1 在 GB 文件上约 1.2 s | 已知行号时用正索引 |
| 锁是协作式的 | 不阻止记事本等其他程序 | 操作期间勿用其他程序打开 |
| 网络共享替换非强原子 | SMB 语义限制 | 关键场景先复制到本地 |
| append 不能改文件头 | 无法 add/strip BOM | 用 replace 触发全量重写 |
| 单行上限 64 MiB | 防失控分配 | --max-line 调整 |
| 无按内容定位 | 只有行号寻址 | 外层 read + 脚本找行号 |
| 只支持 UTF-8 / GBK | 不含 UTF-16 | 先用其他工具转码 |
| 与 VS 自带 tf.exe 同名 | 加入 PATH 会冲突 | 用完整路径或改名 |

---

## 文档

| 文件 | 内容 |
|---|---|
| README.md | 本文件 —— 概览与速查 |
| 使用手册.md | **完整手册**：每个命令、每个选项、行号语义、EOL/BOM/编码规则、并发机制、退出码、实测性能、12 个 PowerShell 配方、故障排查、内部实现 |

---

## 许可证

MIT License，详见 [LICENSE](LICENSE)。
