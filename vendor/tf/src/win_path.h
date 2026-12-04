#pragma once
#include <string>

namespace tf {

// Win32 扩展长度路径前缀要求：绝对路径 + 只含反斜杠。
// 相对路径无法加 \\?\ 前缀，调用方必须先 AbsolutePath()。
inline std::wstring ToLongPath(const std::wstring& p) {
    std::wstring s = p;
    for (wchar_t& c : s) {
        if (c == L'/') c = L'\\';
    }
    if (s.size() >= 4 && s[0] == L'\\' && s[1] == L'\\' && s[2] == L'?' && s[3] == L'\\') return s;
    if (s.size() >= 2 && s[0] == L'\\' && s[1] == L'\\') return L"\\\\?\\UNC\\" + s.substr(2);
    return L"\\\\?\\" + s;
}

}  // namespace tf
