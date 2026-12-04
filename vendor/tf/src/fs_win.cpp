#include "fs_win.h"

#include <windows.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstdint>
#include <objbase.h>
#include <filesystem>
#include <system_error>
#include <vector>

#include "errors.h"
#include "win_path.h"

namespace tf {
namespace fs = std::filesystem;

namespace {

// 全部走 Win32 + \\?\ 前缀：std::filesystem 在 MSVC 上不保证 >260 字符可用。
bool AttrExists(const std::wstring& longPath, DWORD& attrs) {
    attrs = ::GetFileAttributesW(longPath.c_str());
    return attrs != INVALID_FILE_ATTRIBUTES;
}

bool IsDirAttr(DWORD attrs) { return (attrs & FILE_ATTRIBUTE_DIRECTORY) != 0; }

bool HasExtendedUncPrefix(const std::wstring& path) {
    if (path.size() < 8 || path[0] != L'\\' || path[1] != L'\\' || path[2] != L'?' ||
        path[3] != L'\\') return false;
    return (path[4] == L'U' || path[4] == L'u') &&
           (path[5] == L'N' || path[5] == L'n') &&
           (path[6] == L'C' || path[6] == L'c') && path[7] == L'\\';
}

std::wstring TempPrefixFor(const std::wstring& target) {
    std::wstring normalized = AbsolutePath(target);
    uint64_t hash = 14695981039346656037ull;
    for (wchar_t ch : normalized) {
        hash ^= static_cast<uint64_t>(static_cast<uint16_t>(ch));
        hash *= 1099511628211ull;
    }
    static constexpr wchar_t kHex[] = L"0123456789abcdef";
    std::wstring hex(16, L'0');
    for (size_t i = 0; i < hex.size(); ++i) {
        hex[hex.size() - 1 - i] = kHex[hash & 0x0Fu];
        hash >>= 4;
    }
    return L".tf.tmp." + hex + L".";
}

}  // namespace

std::wstring AbsolutePath(const std::wstring& path) {
    if (path.empty()) return path;
    // 已绝对化（含 \\?\ 与 UNC）原样返回
    if (path.size() >= 4 && path[0] == L'\\' && path[1] == L'\\' && path[2] == L'?' && path[3] == L'\\') {
        return path;
    }
    if (path.size() >= 2 && path[0] == L'\\' && path[1] == L'\\') return path;

    std::wstring padded = path;
    for (wchar_t& c : padded) {
        if (c == L'/') c = L'\\';
    }
    // GetFullPathNameW 不要求路径存在，且天然处理 .. 与 .
    DWORD need = ::GetFullPathNameW(padded.c_str(), 0, nullptr, nullptr);
    if (need == 0) {
        ThrowWin32(ExitCode::Io, L"cannot resolve path '" + path + L"'", ::GetLastError());
    }
    std::wstring out(need, L'\0');
    const DWORD got = ::GetFullPathNameW(padded.c_str(), need, out.data(), nullptr);
    if (got == 0 || got >= need) {
        ThrowWin32(ExitCode::Io, L"cannot resolve path '" + path + L"'", ::GetLastError());
    }
    out.resize(got);
    return out;
}

std::wstring ParentDir(const std::wstring& path) {
    const std::wstring p = AbsolutePath(path);
    const size_t cut = p.find_last_of(L"\\/");
    if (cut == std::wstring::npos) return L".";
    if (cut == 2 && p.size() >= 3 && p[1] == L':') return p.substr(0, 3);  // "C:\"
    if (p.rfind(L"\\?\\", 0) == 0 && p.size() >= 7 && p[5] == L':' && cut == 6) {
        return p.substr(0, 7);  // "\\?\C:\"
    }
    if (cut == 0) return p.substr(0, 1);
    return p.substr(0, cut);
}

std::wstring FileName(const std::wstring& path) {
    const size_t cut = path.find_last_of(L"\\/");
    return (cut == std::wstring::npos) ? path : path.substr(cut + 1);
}

bool PathExists(const std::wstring& path) {
    DWORD attrs = 0;
    return AttrExists(ToLongPath(AbsolutePath(path)), attrs);
}

bool IsDirectory(const std::wstring& path) {
    DWORD attrs = 0;
    return AttrExists(ToLongPath(AbsolutePath(path)), attrs) && IsDirAttr(attrs);
}

bool MakeDirs(const std::wstring& dir, bool parents, bool dry_run) {
    std::wstring abs = AbsolutePath(dir);
    for (wchar_t& ch : abs) if (ch == L'/') ch = L'\\';
    DWORD attrs = 0;
    if (AttrExists(ToLongPath(abs), attrs)) {
        if (!IsDirAttr(attrs)) {
            throw TfError(ExitCode::Io,
                          "path exists but is not a directory: " + detail::NarrowFromWide(abs));
        }
        return false;
    }

    // 先识别路径根，UNC 的 \server\share 是不可创建的根，不是普通目录组件。
    std::wstring root;
    size_t pos = 0;
    if (HasExtendedUncPrefix(abs)) {
        const size_t serverEnd = abs.find(L'\\', 8);
        if (serverEnd == std::wstring::npos) {
            throw TfError(ExitCode::Usage, "UNC path must include a share name");
        }
        const size_t shareEnd = abs.find(L'\\', serverEnd + 1);
        if (shareEnd == std::wstring::npos) {
            root = abs + L"\\";
            pos = abs.size();
        } else {
            root = abs.substr(0, shareEnd + 1);
            pos = shareEnd + 1;
        }
    } else if (abs.rfind(L"\\\\?\\", 0) == 0 && abs.size() >= 7 && abs[5] == L':' &&
               abs[6] == L'\\') {
        root = abs.substr(0, 7);
        pos = 7;
    } else if (abs.rfind(L"\\\\", 0) == 0) {
        const size_t serverEnd = abs.find(L'\\', 2);
        if (serverEnd == std::wstring::npos) {
            throw TfError(ExitCode::Usage, "UNC path must include a share name");
        }
        const size_t shareEnd = abs.find(L'\\', serverEnd + 1);
        if (shareEnd == std::wstring::npos) {
            root = abs + L"\\";
            pos = abs.size();
        } else {
            root = abs.substr(0, shareEnd + 1);
            pos = shareEnd + 1;
        }
    } else if (abs.size() >= 3 && abs[1] == L':' && abs[2] == L'\\') {
        root = abs.substr(0, 3);
        pos = 3;
    } else {
        throw TfError(ExitCode::Usage, "directory path is not absolute: " + detail::NarrowFromWide(abs));
    }

    std::vector<std::wstring> segments;
    while (pos < abs.size()) {
        while (pos < abs.size() && abs[pos] == L'\\') ++pos;
        if (pos >= abs.size()) break;
        const size_t end = abs.find(L'\\', pos);
        const size_t stop = (end == std::wstring::npos) ? abs.size() : end;
        if (stop > pos) segments.push_back(abs.substr(pos, stop - pos));
        pos = stop;
    }

    std::wstring cur = root;
    bool created = false;
    for (size_t index = 0; index < segments.size(); ++index) {
        if (!cur.empty() && cur.back() != L'\\') cur += L'\\';
        cur += segments[index];
        const bool is_final = (index + 1 == segments.size());
        DWORD current_attrs = 0;
        if (AttrExists(ToLongPath(cur), current_attrs)) {
            if (!IsDirAttr(current_attrs)) {
                throw TfError(ExitCode::Io, "not a directory: " + detail::NarrowFromWide(cur));
            }
            continue;
        }
        if (!parents && !is_final) {
            throw TfError(ExitCode::NotFound,
                          "parent directory does not exist: " + detail::NarrowFromWide(cur) +
                              " (use --parents to create it)");
        }
        if (dry_run) {
            created = true;
            continue;
        }
        if (!::CreateDirectoryW(ToLongPath(cur).c_str(), nullptr)) {
            const DWORD e = ::GetLastError();
            if (e != ERROR_ALREADY_EXISTS) {
                ThrowWin32(ExitCode::Io, L"cannot create directory '" + cur + L"'", e);
            }
            DWORD raced_attrs = 0;
            if (!AttrExists(ToLongPath(cur), raced_attrs) || !IsDirAttr(raced_attrs)) {
                throw TfError(ExitCode::Io,
                              "path appeared during directory creation but is not a directory: " +
                                  detail::NarrowFromWide(cur));
            }
        } else {
            created = true;
        }
    }

    if (!dry_run && !IsDirectory(abs)) {
        throw TfError(ExitCode::Io, "failed to create directory: " + detail::NarrowFromWide(abs));
    }
    return created;
}

bool CreateEmptyFile(const std::wstring& path, bool parents, bool dry_run) {
    const std::wstring abs = AbsolutePath(path);
    DWORD attrs = 0;
    if (AttrExists(ToLongPath(abs), attrs)) {
        if (IsDirAttr(attrs)) {
            throw TfError(ExitCode::Io, "target is a directory: " + detail::NarrowFromWide(abs));
        }
        return false;
    }

    const std::wstring parent = ParentDir(abs);
    if (dry_run) {
        if (parents) {
            MakeDirs(parent, true, true);
        } else if (!IsDirectory(parent)) {
            throw TfError(ExitCode::NotFound,
                          "parent directory does not exist: " + detail::NarrowFromWide(parent) +
                              " (use --parents to create it)");
        }
        return true;
    }
    if (parents) MakeDirs(parent, true);
    else if (!IsDirectory(parent)) {
        throw TfError(ExitCode::NotFound,
                      "parent directory does not exist: " + detail::NarrowFromWide(parent) +
                          " (use --parents to create it)");
    }

    HANDLE h = ::CreateFileW(ToLongPath(abs).c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW,
                             FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) {
        const DWORD e = ::GetLastError();
        if (e == ERROR_FILE_EXISTS || e == ERROR_ALREADY_EXISTS) return false;
        ThrowWin32(ExitCode::Io, L"cannot create file '" + abs + L"'", e);
    }
    ::CloseHandle(h);
    return true;
}

bool SameFileIdentity(const std::wstring& a, const std::wstring& b) {
    auto open = [](const std::wstring& path) -> HANDLE {
        HANDLE h = ::CreateFileW(ToLongPath(AbsolutePath(path)).c_str(), GENERIC_READ,
                                 FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr,
                                 OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (h == INVALID_HANDLE_VALUE) {
            const DWORD e = ::GetLastError();
            const ExitCode code = (e == ERROR_FILE_NOT_FOUND || e == ERROR_PATH_NOT_FOUND)
                                      ? ExitCode::NotFound
                                      : ExitCode::Io;
            ThrowWin32(code, L"cannot inspect file identity for '" + path + L"'", e);
        }
        return h;
    };
    HANDLE ha = open(a);
    HANDLE hb = INVALID_HANDLE_VALUE;
    try {
        hb = open(b);
        BY_HANDLE_FILE_INFORMATION ia{};
        BY_HANDLE_FILE_INFORMATION ib{};
        if (!::GetFileInformationByHandle(ha, &ia) || !::GetFileInformationByHandle(hb, &ib)) {
            ThrowWin32(ExitCode::Io, L"cannot query file identity", ::GetLastError());
        }
        const bool same = ia.dwVolumeSerialNumber == ib.dwVolumeSerialNumber &&
                          ia.nFileIndexHigh == ib.nFileIndexHigh &&
                          ia.nFileIndexLow == ib.nFileIndexLow;
        ::CloseHandle(hb);
        ::CloseHandle(ha);
        return same;
    } catch (...) {
        if (hb != INVALID_HANDLE_VALUE) ::CloseHandle(hb);
        ::CloseHandle(ha);
        throw;
    }
}
void BackupFile(const std::wstring& path, const std::wstring& suffix) {
    const std::wstring abs = AbsolutePath(path);
    const std::wstring dst = abs + (suffix.empty() ? L".bak" : suffix);
    if (!::CopyFileW(ToLongPath(abs).c_str(), ToLongPath(dst).c_str(), FALSE)) {
        ThrowWin32(ExitCode::Io, L"cannot create backup '" + dst + L"'", ::GetLastError());
    }
}

std::wstring TempSiblingPath(const std::wstring& target) {
    GUID guid{};
    const HRESULT hr = ::CoCreateGuid(&guid);
    if (FAILED(hr)) {
        throw TfError(ExitCode::Io, "cannot generate a unique temporary file identifier");
    }
    wchar_t text[40] = {};
    if (::StringFromGUID2(guid, text, static_cast<int>(sizeof(text) / sizeof(text[0]))) == 0) {
        throw TfError(ExitCode::Io, "cannot format a temporary file identifier");
    }
    std::wstring id(text);
    id.erase(std::remove(id.begin(), id.end(), L'{'), id.end());
    id.erase(std::remove(id.begin(), id.end(), L'}'), id.end());
    id.erase(std::remove(id.begin(), id.end(), L'-'), id.end());

    const std::wstring dir = ParentDir(target);
    std::wstring p = dir;
    if (!p.empty() && p.back() != L'\\' && p.back() != L'/') p += L'\\';
    p += TempPrefixFor(target) + id;
    return p;
}

void CleanupStaleTemps(const std::wstring& target) {
    const std::wstring dir = ParentDir(target);
    const std::wstring prefix = TempPrefixFor(target);
    const std::wstring pattern = dir + (dir.back() == L'\\' ? L"" : L"\\") + prefix + L"*";

    WIN32_FIND_DATAW fd{};
    HANDLE h = ::FindFirstFileW(ToLongPath(pattern).c_str(), &fd);
    if (h == INVALID_HANDLE_VALUE) return;

    constexpr long long kMaxAgeSec = 24 * 3600;
    const long long now = static_cast<long long>(std::chrono::duration_cast<std::chrono::seconds>(
                                                     std::chrono::system_clock::now().time_since_epoch())
                                                     .count());
    // FILETIME (1601-01-01) -> Unix epoch
    constexpr long long kEpochDiffSec = 11644473600LL;

    do {
        if ((fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) continue;
        const long long fileSec =
            static_cast<long long>((static_cast<unsigned long long>(fd.ftLastWriteTime.dwHighDateTime)
                                    << 32) |
                                   fd.ftLastWriteTime.dwLowDateTime) /
                10000000LL -
            kEpochDiffSec;
        if (now - fileSec <= kMaxAgeSec) continue;
        const std::wstring full =
            dir + (dir.back() == L'\\' ? L"" : L"\\") + std::wstring(fd.cFileName);
        ::DeleteFileW(ToLongPath(full).c_str());
    } while (::FindNextFileW(h, &fd));
    ::FindClose(h);
}

}  // namespace tf
