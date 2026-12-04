#include <windows.h>

#include <exception>
#include <string>

#include "cli.h"
#include "editor.h"
#include "errors.h"

namespace {

int RunMain(int argc, wchar_t** argv) {
    using namespace tf;

    Options o = ParseArgs(argc, argv);
    if (o.verb == Verb::Help) {
        PrintUsage();
        return static_cast<int>(ExitCode::Ok);
    }
    if (o.verb == Verb::Version) {
        PrintVersion();
        return static_cast<int>(ExitCode::Ok);
    }

    const ULONGLONG t0 = ::GetTickCount64();
    const EditStats st = Run(o);
    const ULONGLONG elapsed = ::GetTickCount64() - t0;

    if (o.verbose && !o.quiet) {
        std::string msg = "lines_in=" + std::to_string(st.lines_in) +
                          " lines_out=" + std::to_string(st.lines_out) +
                          " bytes_out=" + std::to_string(st.bytes_out) +
                          " elapsed_ms=" + std::to_string(elapsed) + "\n";
        HANDLE h = ::GetStdHandle(STD_ERROR_HANDLE);
        DWORD wrote = 0;
        if (h != nullptr && h != INVALID_HANDLE_VALUE) {
            ::WriteFile(h, msg.data(), static_cast<DWORD>(msg.size()), &wrote, nullptr);
        }
    }
    if (o.dry_run && !o.quiet) {
        std::string msg = "dry-run: " + std::to_string(st.lines_in) + " line(s) in, " +
                          std::to_string(st.lines_out) + " line(s) out, nothing written\n";
        HANDLE h = ::GetStdHandle(STD_ERROR_HANDLE);
        DWORD wrote = 0;
        if (h != nullptr && h != INVALID_HANDLE_VALUE) {
            ::WriteFile(h, msg.data(), static_cast<DWORD>(msg.size()), &wrote, nullptr);
        }
    }
    return static_cast<int>(ExitCode::Ok);
}

}  // namespace

int wmain(int argc, wchar_t** argv) {
    try {
        return RunMain(argc, argv);
    } catch (const tf::TfError& e) {
        const std::string msg = std::string("tf: error: ") + e.what() + "\n";
        HANDLE h = ::GetStdHandle(STD_ERROR_HANDLE);
        DWORD wrote = 0;
        if (h != nullptr && h != INVALID_HANDLE_VALUE) {
            ::WriteFile(h, msg.data(), static_cast<DWORD>(msg.size()), &wrote, nullptr);
        }
        return static_cast<int>(e.code());
    } catch (const std::exception& e) {
        const std::string msg = std::string("tf: fatal: ") + e.what() + "\n";
        HANDLE h = ::GetStdHandle(STD_ERROR_HANDLE);
        DWORD wrote = 0;
        if (h != nullptr && h != INVALID_HANDLE_VALUE) {
            ::WriteFile(h, msg.data(), static_cast<DWORD>(msg.size()), &wrote, nullptr);
        }
        return static_cast<int>(tf::ExitCode::Io);
    } catch (...) {
        return static_cast<int>(tf::ExitCode::Io);
    }
}
