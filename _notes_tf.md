## tf 1.2.0

### 新增：`stat` 命令

一行返回文件状态，模型确认「写了多少字」不再需要额外命令：

```
OK stat E:\proj\a.txt lines=162 bytes=8906 bom=0 encoding=utf8 empty=0
```

| 字段 | 含义 |
|---|---|
| `lines=` | 总行数（末行无换行也算一行） |
| `bytes=` | 文件总字节数（UTF-8 中文约 3 字节/字） |
| `bom=` | 是否有 UTF-8 BOM |
| `encoding=` | 当前 `--encoding` 设置 |
| `empty=` | 文件是否为空 |

### 改进：`append` 目标不存在时自动创建

1.1.0 及以前，`append` 到不存在的文件会直接报错，要求先 `create`。写入场景里这是多一步往返。

1.2.0 起 `append` 自动创建目标文件；`--parents` 仍然控制是否创建中间目录。

### 修复：`--parents` 在目录不存在时失败

1.1.0 有一个真实 bug：锁文件写在目标目录里，但目录还不存在时 `FileLock` 以 `ERROR_PATH_NOT_FOUND` 失败（退出码 1），`--parents` 形同虚设。现在**先建目录、再取锁**。

### 兼容性

- `count` 仍输出纯数字；`read` 仍原样输出行，不破坏已有脚本
- 结果行 `OK ...` 格式与 1.1.0 一致

### 回归

```
regression : passed 41, failed 0
docs       : passed 18, failed 0
deep       : passed 12, failed 0
```

### 下载

```
版本     1.2.0
大小     219,136 字节
依赖     仅 KERNEL32.dll
```

### License

MIT
