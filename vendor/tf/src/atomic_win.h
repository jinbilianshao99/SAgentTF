#pragma once
#include <string>

namespace tf {

// 原子地把 tmp 替换为 dst。
// 优先 ReplaceFileW（保留 dst 的 ACL / 属主 / 创建时间 / 部分属性），
// 失败则退化为 MoveFileExW(MOVEFILE_REPLACE_EXISTING)。
// 失败时 tmp 仍存在，由调用方清理。
void AtomicReplace(const std::wstring& dst, const std::wstring& tmp);

}  // namespace tf
