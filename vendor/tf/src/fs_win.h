#pragma once
#include <string>

namespace tf {

// 绝对化（不做 \\?\ 前缀，调用方自行处理）。失败抛 TfError(Io)。
std::wstring AbsolutePath(const std::wstring& path);

// 多级、幂等。已存在且是目录返回 false（表示本次未新建）；已存在但不是目录抛 TfError(Io)。
// parents=false 时若父目录不存在抛 TfError(NotFound)。
bool MakeDirs(const std::wstring& dir, bool parents, bool dry_run = false);

// 幂等创建空文件。已存在返回 false。
bool CreateEmptyFile(const std::wstring& path, bool parents, bool dry_run = false);

// 比较文件身份（卷序列号 + 文件索引），可识别硬链接及不同路径别名。
bool SameFileIdentity(const std::wstring& a, const std::wstring& b);

bool PathExists(const std::wstring& path);
bool IsDirectory(const std::wstring& path);

// 复制为 <path><suffix>（覆盖已有备份）。
void BackupFile(const std::wstring& path, const std::wstring& suffix);

// 同目录临时文件名：<dir>\.tf.tmp.<目标路径哈希>.<随机 GUID>；必须以 CREATE_NEW 创建。
std::wstring TempSiblingPath(const std::wstring& target);

// 删除该目标路径哈希前缀下超过 24 小时的 .tf.tmp.* 残留。
void CleanupStaleTemps(const std::wstring& target);

// 目录部分（含尾部无分隔符）。无目录部分时返回 L"."。
std::wstring ParentDir(const std::wstring& path);
std::wstring FileName(const std::wstring& path);

}  // namespace tf
