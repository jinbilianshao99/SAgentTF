# SAgentTF 内置 tf 1.5.1 集成说明

## 源码与版本来源

- 源码目录：`vendor/tf/`
- 预期运行版本：`tf 1.5.1`
- 权威提示词：`assets/tf_prompt.txt`
- 构建入口：`tools/build_tf.ps1`
- 运行时释放位置：`%APPDATA%\\SAgentTF\\bin\\tf.exe`

源码 ZIP 不携带生成的 `assets/tf.exe`。正式构建会从 `vendor/tf` 重新构建并验证版本，避免可执行文件与源码错配。

## 构建依赖

- CMake 3.21+
- Ninja
- C++17 Windows 工具链：MSVC 或 MinGW-w64
- PowerShell 5.1

不要求 Visual Studio IDE。使用 MSVC 时，从 Developer PowerShell 启动；使用 MinGW 时确保 `g++.exe` 在 PATH，或通过 `-CxxCompiler` 显式指定。

```powershell
.\\tools\\build_tf.ps1
# 显式指定 MinGW 编译器：
.\\tools\\build_tf.ps1 -CxxCompiler 'C:\\mingw64\\bin\\g++.exe'
```

## 缓存与完整性

`assets/tf.version` 保存版本、生成 exe SHA-256 和源码指纹。只有三个值都匹配时才跳过重建。源码指纹由 CMakeLists 与 `vendor/tf/src` 构建输入计算。

## 嵌入方式

- SDK-style `SAgentTF.csproj` 通过 `EnsureEmbeddedTfVersion` 目标在非设计时构建阶段先构建 tf，然后动态嵌入 `assets/tf.exe`。
- `build.ps1` 手动编译时执行相同构建与版本校验，并以 `tf.exe` 资源名嵌入。
- `assets/tf_prompt.txt` 独立作为 `tf_prompt.txt` 资源。内置和自定义系统提示词都会加载它。

## 文件覆盖协议

`tf_write overwrite`：取得 `.<文件名>.tf.lock`；检测 BOM 和 CRLF/LF；严格验证已有内容是可按 UTF-8 读取；写同目录随机临时文件；回读比较、SHA-256 后原子替换。UTF-16/UTF-32 或疑似 GBK 的文件不会被隐式覆盖。

## 发布

```powershell
python .\\tools\\package_source.py
```

源码包包含 tf 完整源码与许可/文档，不包含 `assets/tf.exe` 和构建产物。用户拿到源码包后应在自己的 Windows 工具链环境执行 `build.ps1`。
