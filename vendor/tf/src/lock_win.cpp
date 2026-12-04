#include "lock_win.h"

#include <windows.h>

#include <thread>

#include "errors.h"
#include "fs_win.h"
#include "win_path.h"

namespace tf {
namespace {

using tf::ToLongPath;

std::wstring LockPathFor(const std::wstring& target) {
    const std::wstring dir = ParentDir(target);
    std::wstring p = dir;
    if (!p.empty() && p.back() != L'\\' && p.back() != L'/') p += L'\\';
    p += L"." + FileName(target) + L".tf.lock";
    return p;
}

}  // namespace

FileLock::FileLock(const std::wstring& target, uint32_t timeout_ms) {
    lock_path_ = LockPathFor(target);
    const std::wstring full = ToLongPath(lock_path_);
    const ULONGLONG deadline = ::GetTickCount64() + timeout_ms;
    for (;;) {
        HANDLE h = ::CreateFileW(full.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_ALWAYS,
                                 FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_NORMAL, nullptr);
        if (h != INVALID_HANDLE_VALUE) {
            handle_ = h;
            return;
        }
        const DWORD e = ::GetLastError();
        if (e == ERROR_SHARING_VIOLATION || e == ERROR_ACCESS_DENIED) {
            if (timeout_ms > 0 && ::GetTickCount64() < deadline) {
                ::Sleep(50);
                continue;
            }
            throw TfError(ExitCode::Locked,
                          "target is locked by another tf instance: " +
                              detail::NarrowFromWide(lock_path_) +
                              " (retry later or raise --lock-timeout)");
        }
        ThrowWin32(ExitCode::Io, L"cannot acquire lock '" + lock_path_ + L"'", e);
    }
}

FileLock::~FileLock() {
    if (handle_ == nullptr) return;
    ::CloseHandle(static_cast<HANDLE>(handle_));
    handle_ = nullptr;
    // 尽力删除侧车锁文件，避免目录里堆积 .<name>.tf.lock。
    // 竞态安全：任何持有者都以 dwShareMode=0 打开，此时 DeleteFileW 必然失败，
    // 因此删除只会在无人持锁时成功；失败则静默忽略（下一个持有者会复用它）。
    ::DeleteFileW(ToLongPath(lock_path_).c_str());
}

}  // namespace tf
