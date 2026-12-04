#include "atomic_win.h"

#include <windows.h>

#include "errors.h"
#include "win_path.h"

namespace tf {
namespace {

using tf::ToLongPath;
}  // namespace

void AtomicReplace(const std::wstring& dst, const std::wstring& tmp) {
    const std::wstring d = ToLongPath(dst);
    const std::wstring t = ToLongPath(tmp);

    if (::ReplaceFileW(d.c_str(), t.c_str(), nullptr, REPLACEFILE_IGNORE_MERGE_ERRORS, nullptr,
                       nullptr)) {
        return;
    }
    const DWORD first_err = ::GetLastError();

    if (::MoveFileExW(t.c_str(), d.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)) {
        return;
    }
    const DWORD second_err = ::GetLastError();

    std::string msg = "cannot replace '" + detail::NarrowFromWide(dst) + "': ReplaceFileW -> " +
                      detail::Win32Message(first_err) + " (" +
                      std::to_string(static_cast<unsigned long long>(first_err)) +
                      "); MoveFileExW -> " + detail::Win32Message(second_err) + " (" +
                      std::to_string(static_cast<unsigned long long>(second_err)) + ")";
    throw TfError(ExitCode::Io, std::move(msg));
}

}  // namespace tf
