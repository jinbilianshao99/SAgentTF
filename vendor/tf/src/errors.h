#pragma once
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>

#include <stdexcept>
#include <string>
#include <string_view>

namespace tf {

enum class ExitCode : int {
    Ok = 0,
    Io = 1,
    Usage = 2,
    NotFound = 3,
    Locked = 4,
    Encoding = 5,
    OutOfRange = 6,
};

class TfError : public std::runtime_error {
public:
    TfError(ExitCode code, std::string msg)
        : std::runtime_error(std::move(msg)), code_(code) {}
    ExitCode code() const noexcept { return code_; }

private:
    ExitCode code_;
};

namespace detail {

inline std::string NarrowFromWide(std::wstring_view w) {
    if (w.empty()) return {};
    const int n = ::WideCharToMultiByte(CP_UTF8, 0, w.data(), static_cast<int>(w.size()),
                                        nullptr, 0, nullptr, nullptr);
    if (n <= 0) return {};
    std::string s(static_cast<size_t>(n), '\0');
    ::WideCharToMultiByte(CP_UTF8, 0, w.data(), static_cast<int>(w.size()),
                          s.data(), n, nullptr, nullptr);
    return s;
}

inline std::string Win32Message(DWORD err) {
    LPWSTR buf = nullptr;
    const DWORD n = ::FormatMessageW(
        FORMAT_MESSAGE_ALLOCATE_BUFFER | FORMAT_MESSAGE_FROM_SYSTEM | FORMAT_MESSAGE_IGNORE_INSERTS,
        nullptr, err, MAKELANGID(LANG_NEUTRAL, SUBLANG_DEFAULT),
        reinterpret_cast<LPWSTR>(&buf), 0, nullptr);
    std::string out;
    if (n > 0 && buf != nullptr) {
        std::wstring w(buf, n);
        while (!w.empty() && (w.back() == L'\r' || w.back() == L'\n' || w.back() == L' ')) {
            w.pop_back();
        }
        out = NarrowFromWide(w);
    }
    if (buf != nullptr) ::LocalFree(buf);
    if (out.empty()) out = "unknown error";
    return out;
}

}  // namespace detail

[[noreturn]] inline void ThrowWin32(ExitCode code, std::wstring_view what, DWORD err) {
    std::string msg = detail::NarrowFromWide(what);
    msg += ": ";
    msg += detail::Win32Message(err);
    msg += " (Win32 ";
    msg += std::to_string(static_cast<unsigned long long>(err));
    msg += ")";
    throw TfError(code, std::move(msg));
}

}  // namespace tf
