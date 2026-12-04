# tf 开发环境指南：CLion、VS Code 与命令行

> 适用版本：tf 1.5.1（M3.1）  
> 工程入口：CMake 3.21+  
> 默认生成器：Ninja

## 1. 先区分 IDE、编译器和目标平台

tf 是一个 **Windows 原生程序**，文件系统、锁、原子替换和控制台 I/O 直接使用 Win32 API。因此：

- CLion、VS Code、Visual Studio 都只是编辑/调试前端，不决定项目必须使用哪一种 IDE。
- CMake 是唯一工程描述；Ninja 或 Visual Studio Generator 是构建后端；MSVC、MinGW-w64 或兼容的 Clang 工具链才是真正的编译器。
- 在 Windows 上可以原生构建和运行。
- 在 Manjaro、Ubuntu 等 Linux 主机上，可以用 MinGW-w64 **交叉编译 Windows `.exe`**，但不能把它当作 Linux 原生程序运行。运行时回归仍由 Windows CI 或 Windows 主机完成。

不需要安装完整 Visual Studio IDE。选择 MSVC 时只需安装 Microsoft C++ Build Tools（MSVC x64/x86 工具和 Windows SDK）；也可以选择可用的 MinGW-w64 工具链。

## 2. 统一构建命令

所有 IDE 都调用同一组 CMake Presets。Windows 上的默认方案是 Ninja：

```powershell
cmake --preset windows-ninja-release
cmake --build --preset windows-ninja-release --parallel
ctest --preset windows-ninja-quick
```

Debug：

```powershell
cmake --preset windows-ninja-debug
cmake --build --preset windows-ninja-debug --parallel
```

完整测试：

```powershell
ctest --preset windows-ninja-full
```

需要 CMake 3.21+、Ninja，以及一个能生成 Windows x64 程序的编译器/SDK。使用 MSVC 时，可从 **Developer PowerShell for VS / Build Tools** 启动 IDE，确保 `cl.exe`、链接器和 Windows SDK 环境可用。这里需要的是编译工具，不是 Visual Studio IDE。

## 3. CLion

1. 安装 CLion 和一个 Windows C++ 工具链：Microsoft Visual C++ Build Tools，或 MinGW-w64。
2. 在 CLion 中选择 **Open**，打开包含 `CMakeLists.txt` 的项目根目录，不要打开 `src/` 子目录。
3. 在 `Settings | Build, Execution, Deployment | Toolchains` 中配置编译器、调试器和构建工具。优先使用 Ninja。
4. CLion 会读取项目根目录的 `CMakePresets.json`，导入当前主机可用的 Configure/Build Presets。Windows 主机选择 `Windows x64 - Ninja Release` 或 `Windows x64 - Ninja Debug`；Linux 主机选择 `Linux x64 - MinGW-w64 Windows Cross-build`。
5. 选择 `tf` 作为运行目标。CLion 会从 CMake 模型获得 include 路径、编译定义和生成的 `version.h`，不需要单独维护 `.sln` 或 `.vcxproj`。
6. 在 CLion 的 CTest 面板运行测试；也可以在内置 Terminal 使用 `ctest --preset windows-ninja-quick`。

如果使用 MinGW-w64，请将 CLion Toolchain 指向 MinGW 的 `g++.exe`、`gdb.exe` 和 Ninja。也可以在命令行使用 `windows-ninja-mingw-release` 预设。

## 4. VS Code

### 推荐扩展

打开项目时，VS Code 会提示安装 `.vscode/extensions.json` 中的推荐扩展：

- **CMake Tools**：读取 Presets、配置、构建、运行和发现 CTest。
- **C/C++**：代码补全、诊断和 Windows 调试器集成。

### 使用步骤

1. 安装 CMake 3.21+、Ninja 和 C++ 工具链。
2. 使用 MSVC 时，从 Developer PowerShell 启动 VS Code：

   ```powershell
   code .
   ```

   如果 VS Code 已打开，也可以在其终端中先运行 VS Build Tools 的 `vcvars64.bat`，再重新执行 CMake Configure。
3. 打开项目根目录，CMake Tools 会读取当前主机可用的 Configure Presets；Windows 主机选择 `windows-ninja-release`，Linux 主机选择 `linux-mingw-release`（需要先安装 MinGW-w64）。
4. 在状态栏选择 Configure Preset / Build Preset；Windows 选择 `windows-ninja-release`，Linux 交叉编译选择 `linux-mingw-release`，通过 `CMake: Select Configure Preset` 可切换其他配置。
5. 使用 `CMake: Build` 编译。Windows 原生构建可使用 CMake Tools 测试视图或任务 `tf: CTest Quick`；Linux 交叉构建使用任务 `tf: Verify cross-build metadata (Linux)`，Windows 运行时测试仍在 Windows 主机执行。
6. `.vscode/launch.json` 提供了 MSVC 调试入口，默认参数为 `--help`，可按调试场景修改 `args`。

如果使用 MinGW-w64，把对应编译器加入 PATH，并在命令面板选择 `windows-ninja-mingw-release`。MinGW 调试请在 CLion 或 VS Code 中选择 GDB/MinGW 调试配置，而不是 `cppvsdbg`。

## 5. 纯命令行构建

### Windows + MSVC Build Tools

在已初始化 MSVC 环境的 PowerShell/CMD 中：

```powershell
cmake --preset windows-ninja-release
cmake --build --preset windows-ninja-release --parallel
ctest --preset windows-ninja-quick
```

也提供快捷脚本：

```bat
build.bat
build.bat debug
 tests\run_all_tests.bat quick
```

`build.bat` 会优先使用当前 shell 已配置的编译器；如果未发现编译器，会尝试通过 `vswhere` 定位已安装的 C++ Build Tools 并调用 `vcvars64.bat`。该脚本要求 PATH 中有 CMake 和 Ninja。

### Windows + MinGW-w64

将 MinGW-w64 的 `bin` 目录和 Ninja 加入 PATH：

```powershell
cmake --preset windows-ninja-mingw-release
cmake --build --preset windows-ninja-mingw-release --parallel
ctest --preset windows-ninja-mingw-quick
```

### Linux（Manjaro / Ubuntu）交叉编译 Windows 目标

在 Manjaro 可使用发行版仓库或 AUR 中提供的 MinGW-w64 工具链；Ubuntu/Debian 可安装 `mingw-w64` 和 `ninja-build`。确认以下命令存在：

```bash
x86_64-w64-mingw32-g++ --version
x86_64-w64-mingw32-windres --version
ninja --version
```

然后在项目根目录执行：

```bash
cmake --preset linux-mingw-release
cmake --build --preset linux-mingw-release --parallel
ctest --test-dir out/build/linux-mingw-release --output-on-failure -L release
```

生成文件为 `out/build/linux-mingw-release/tf.exe`。这是 Windows PE 程序，不是 Linux ELF 程序。PowerShell、Win32 文件操作、并发和深度运行测试不在 Linux 交叉编译主机上执行；它们由 Windows CI 负责。

## 6. 用户本地配置

共享配置放在 `CMakePresets.json`；个人机器差异放在 `CMakeUserPresets.json`。后者已加入 `.gitignore`，不要提交本机绝对路径、私有 SDK 路径或本地编译器路径。

例如，需要个人追加一个配置时，可以新建 `CMakeUserPresets.json` 并继承项目预设，而不要直接修改团队共享的 `CMakePresets.json`。

## 7. 常见问题

### CMake 提示找不到 Ninja

安装 Ninja 并确保 `ninja.exe` 在 PATH；CLion 可以使用其配置的 Ninja 路径，但命令行脚本要求 PATH 可发现 Ninja。

### CMake 提示找不到 `cl.exe`

从 Developer PowerShell 启动 IDE，或执行对应 Visual Studio Build Tools 安装目录中的 `VC/Auxiliary/Build/vcvars64.bat`。不需要安装 Visual Studio IDE。

### CLion 能索引代码，但 CMake 配置失败

确认选中了 Windows 工具链。tf 使用 Win32 API；普通 Linux GCC/Clang 不能直接构建本机 Linux 版本。Linux 主机应配置 MinGW-w64 交叉工具链并使用 `linux-mingw-release`。

### VS Code 提示找不到编译器或链接器

CMake Tools 负责调用 CMake，不会代替安装编译器和 Windows SDK。检查 `cl.exe`、`link.exe`、Windows SDK 或 MinGW-w64 是否在所选工具链环境中。Linux 交叉构建后只能运行元数据检查，不能在 Linux 上调试/运行生成的 Windows `.exe`。

### 想继续使用 Visual Studio Generator

仍保留可选预设：

```powershell
cmake --preset windows-vs2022-release
cmake --build --preset windows-vs2022-release --config Release --parallel
ctest --preset windows-vs2022-quick
```

## 8. 官方工具文档

- [CLion：CMake Presets](https://www.jetbrains.com/help/clion/cmake-presets.html)
- [CLion：CMake Toolchains / Profiles](https://www.jetbrains.com/help/clion/cmake-profile.html)
- [VS Code：CMake Tools 与 Presets](https://code.visualstudio.com/docs/cpp/cmake-linux)
- [CMake：CMake Presets 手册](https://cmake.org/cmake/help/latest/manual/cmake-presets.7.html)
