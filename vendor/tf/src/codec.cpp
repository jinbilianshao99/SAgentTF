#include "codec.h"

#include <windows.h>

namespace tf {
namespace {
constexpr UINT kGbkCodePage = 936;
}  // namespace

std::string WideToUtf8(std::wstring_view w) {
    if (w.empty()) return {};
    const int n = ::WideCharToMultiByte(CP_UTF8, 0, w.data(), static_cast<int>(w.size()), nullptr, 0,
                                        nullptr, nullptr);
    if (n <= 0) return {};
    std::string out(static_cast<size_t>(n), '\0');
    ::WideCharToMultiByte(CP_UTF8, 0, w.data(), static_cast<int>(w.size()), out.data(), n, nullptr,
                          nullptr);
    return out;
}

std::wstring Utf8ToWide(std::string_view u) {
    if (u.empty()) return {};
    const int n = ::MultiByteToWideChar(CP_UTF8, 0, u.data(), static_cast<int>(u.size()), nullptr, 0);
    if (n <= 0) return {};
    std::wstring out(static_cast<size_t>(n), L'\0');
    ::MultiByteToWideChar(CP_UTF8, 0, u.data(), static_cast<int>(u.size()), out.data(), n);
    return out;
}

bool IsAscii(std::string_view s) {
    for (const unsigned char c : s) {
        if (c >= 0x80) return false;
    }
    return true;
}

bool IsValidUtf8(std::string_view s, size_t& bad_offset) {
    const size_t n = s.size();
    size_t i = 0;
    while (i < n) {
        const unsigned char c = static_cast<unsigned char>(s[i]);
        if (c < 0x80) {
            ++i;
            continue;
        }
        size_t need = 0;
        unsigned int cp = 0;
        if ((c & 0xE0) == 0xC0) {
            need = 1;
            cp = c & 0x1Fu;
        } else if ((c & 0xF0) == 0xE0) {
            need = 2;
            cp = c & 0x0Fu;
        } else if ((c & 0xF8) == 0xF0) {
            need = 3;
            cp = c & 0x07u;
        } else {
            bad_offset = i;
            return false;
        }
        // 续字节必须齐备：需要 s[i+1 .. i+need] 全部存在
        if (i + need >= n) {
            bad_offset = i;
            return false;
        }
        for (size_t k = 1; k <= need; ++k) {
            const unsigned char t = static_cast<unsigned char>(s[i + k]);
            if ((t & 0xC0) != 0x80) {
                bad_offset = i;
                return false;
            }
            cp = (cp << 6) | (t & 0x3Fu);
        }
        bool overlong = false;
        if (need == 1 && cp < 0x80) overlong = true;
        if (need == 2 && cp < 0x800) overlong = true;
        if (need == 3 && cp < 0x10000) overlong = true;
        if (overlong || cp > 0x10FFFF || (cp >= 0xD800 && cp <= 0xDFFF)) {
            bad_offset = i;
            return false;
        }
        i += need + 1;
    }
    return true;
}

bool IsValidGbk(std::string_view s, size_t& bad_offset) {
    const size_t n = s.size();
    size_t i = 0;
    while (i < n) {
        const unsigned char c = static_cast<unsigned char>(s[i]);
        if (c < 0x80) {
            ++i;
            continue;
        }
        if (c < 0x81 || c == 0xFF) {
            bad_offset = i;
            return false;
        }
        if (i + 1 >= n) {
            bad_offset = i;
            return false;
        }
        const unsigned char t = static_cast<unsigned char>(s[i + 1]);
        const bool trail_ok = (t >= 0x40 && t <= 0x7E) || (t >= 0x80 && t <= 0xFE);
        if (!trail_ok) {
            bad_offset = i;
            return false;
        }
        i += 2;
    }
    return true;
}

bool DecodeToUtf8(std::string_view bytes, Encoding enc, std::string& out, size_t& bad_offset) {
    if (IsAscii(bytes)) {
        out.assign(bytes);
        return true;
    }
    if (enc == Encoding::Utf8) {
        if (!IsValidUtf8(bytes, bad_offset)) return false;
        out.assign(bytes);
        return true;
    }
    if (!IsValidGbk(bytes, bad_offset)) return false;
    const int nw = ::MultiByteToWideChar(kGbkCodePage, MB_ERR_INVALID_CHARS, bytes.data(),
                                         static_cast<int>(bytes.size()), nullptr, 0);
    if (nw <= 0) {
        bad_offset = 0;
        return false;
    }
    std::wstring w(static_cast<size_t>(nw), L'\0');
    const int converted = ::MultiByteToWideChar(kGbkCodePage, MB_ERR_INVALID_CHARS, bytes.data(),
                                                static_cast<int>(bytes.size()), w.data(), nw);
    if (converted != nw) {
        bad_offset = 0;
        return false;
    }
    out = WideToUtf8(w);
    if (!w.empty() && out.empty()) {
        bad_offset = 0;
        return false;
    }
    return true;
}

bool EncodeFromUtf8(std::string_view utf8, Encoding enc, std::string& out, size_t& bad_offset) {
    if (IsAscii(utf8)) {
        out.assign(utf8);
        return true;
    }
    if (!IsValidUtf8(utf8, bad_offset)) return false;
    if (enc == Encoding::Utf8) {
        out.assign(utf8);
        return true;
    }
    const std::wstring w = Utf8ToWide(utf8);
    if (w.empty() && !utf8.empty()) {
        bad_offset = 0;
        return false;
    }
    // CP936 不是 Unicode 编码：禁止 best-fit 映射，并检查默认字符替换。
    // 否则 emoji、部分扩展汉字等可能悄悄变成 '?'，造成不可逆的数据损坏。
    BOOL used_default = FALSE;
    const DWORD flags = WC_NO_BEST_FIT_CHARS;
    const int nb = ::WideCharToMultiByte(kGbkCodePage, flags, w.data(), static_cast<int>(w.size()),
                                         nullptr, 0, nullptr, &used_default);
    if (nb <= 0 || used_default) {
        bad_offset = 0;
        return false;
    }
    out.assign(static_cast<size_t>(nb), '\0');
    used_default = FALSE;
    const int written = ::WideCharToMultiByte(kGbkCodePage, flags, w.data(), static_cast<int>(w.size()),
                                               out.data(), nb, nullptr, &used_default);
    if (written != nb || used_default) {
        out.clear();
        bad_offset = 0;
        return false;
    }
    return true;
}

}  // namespace tf
