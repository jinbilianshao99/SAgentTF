#pragma once
#include <cstddef>
#include <string>
#include <string_view>

namespace tf {

enum class Encoding { Utf8, Gbk };

inline constexpr char kUtf8Bom[3] = {'\xEF', '\xBB', '\xBF'};
inline constexpr size_t kUtf8BomLen = 3;

// UTF-16 <-> UTF-8；不抛异常，失败返回空串。
std::string WideToUtf8(std::wstring_view w);
std::wstring Utf8ToWide(std::string_view u);

bool IsAscii(std::string_view s);

// 校验。失败时 bad_offset 指向首个非法字节的偏移。
bool IsValidUtf8(std::string_view s, size_t& bad_offset);
bool IsValidGbk(std::string_view s, size_t& bad_offset);

// 外部字节 -> 内部 UTF-8。失败返回 false 且 out 内容未定义。
bool DecodeToUtf8(std::string_view bytes, Encoding enc, std::string& out, size_t& bad_offset);

// 内部 UTF-8 -> 外部字节。失败返回 false 且 out 内容未定义。
bool EncodeFromUtf8(std::string_view utf8, Encoding enc, std::string& out, size_t& bad_offset);

}  // namespace tf
