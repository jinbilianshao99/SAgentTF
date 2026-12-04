#include "editor.h"

#include <windows.h>

#include <algorithm>
#include <exception>
#include <limits>
#include <memory>
#include <string>
#include <utility>

#include "atomic_win.h"
#include "byteio.h"
#include "win_path.h"
#include "errors.h"
#include "fs_win.h"
#include "lock_win.h"
#include "line_reader.h"
#include "line_writer.h"
#include "source.h"

namespace tf {
namespace {

void Out(const std::string& s, bool quiet = false) {
    if (quiet || s.empty()) return;
    HANDLE h = ::GetStdHandle(STD_OUTPUT_HANDLE);
    if (h == nullptr || h == INVALID_HANDLE_VALUE) return;
    size_t offset = 0;
    while (offset < s.size()) {
        const DWORD chunk = static_cast<DWORD>(std::min<size_t>(s.size() - offset, 0x40000000u));
        DWORD wrote = 0;
        if (!::WriteFile(h, s.data() + offset, chunk, &wrote, nullptr) || wrote == 0) {
            ThrowWin32(ExitCode::Io, L"write to stdout failed", ::GetLastError());
        }
        offset += wrote;
    }
}

// 成功时的结果行：让调用方（模型 / 脚本）能确认「哪个文件、变成什么样」。
// 格式：OK <verb> <path> lines=<n> bytes=<n> [extra]
// 失败时由 TfError 走 stderr，退出码非 0。
void ReportOk(const char* verb, const std::wstring& path, const EditStats& st,
              const std::string& extra = std::string(), bool quiet = false) {
    if (quiet) return;
    std::string line = "OK ";
    line += verb;
    line += " ";
    line += detail::NarrowFromWide(path);
    line += " lines=";
    line += std::to_string(st.lines_out);
    line += " bytes=";
    line += std::to_string(st.bytes_out);
    if (!extra.empty()) {
        line += " ";
        line += extra;
    }
    line += "\n";
    Out(line);
}

[[noreturn]] void ThrowRange(int64_t spec) {
    throw TfError(ExitCode::OutOfRange, "line number out of range: " + std::to_string(spec));
}

// 正行号原样返回；负行号从末尾数；0 非法（返回 0）。
int64_t ResolveLine(int64_t spec, uint64_t total) {
    if (spec > 0) return spec;
    if (spec < 0) {
        // 避免 -INT64_MIN 的有符号溢出。
        const uint64_t from_end = static_cast<uint64_t>(-(spec + 1)) + 1;
        if (from_end > total) return 0;
        return static_cast<int64_t>(total - from_end + 1);
    }
    return 0;
}

uint64_t CountLines(const std::wstring& target, const Options& o) {
    LineStream reader(OpenFileSource(target), o.enc, o.max_line);
    LineView v;
    uint64_t n = 0;
    while (reader.next(v)) n = v.lineno;
    return n;
}

// 探测文件的行尾风格（首个带行尾的行）；空文件或无行尾信息时用 CRLF。
Eol ProbeEol(const std::wstring& target, const Options& o) {
    if (o.eol == EolPolicy::CrLf) return Eol::CrLf;
    if (o.eol == EolPolicy::Lf) return Eol::Lf;
    if (!PathExists(target)) return Eol::CrLf;
    LineStream probe(OpenFileSource(target), o.enc, o.max_line);
    LineView v;
    while (probe.next(v)) {
        if (v.eol != Eol::None) return v.eol;
    }
    return Eol::CrLf;
}

// append 的回滚守卫：append 是就地写 EOF，中途失败（内容源编码错误、磁盘满）
// 会留下半截数据。记录原始长度，异常时截断回去；成功时 release。
class AppendRollback {
public:
    AppendRollback(std::wstring path, uint64_t original_size, bool enabled, bool remove_on_rollback)
        : path_(std::move(path)), size_(original_size), enabled_(enabled),
          remove_on_rollback_(remove_on_rollback) {}
    ~AppendRollback() {
        if (!enabled_ || released_) return;
        try { rollback(); } catch (...) { /* 显式异常路径会报告；析构仅作最后兜底。 */ }
    }
    AppendRollback(const AppendRollback&) = delete;
    AppendRollback& operator=(const AppendRollback&) = delete;

    void rollback() {
        if (!enabled_ || released_) return;
        HANDLE h = ::CreateFileW(ToLongPath(path_).c_str(), GENERIC_WRITE, FILE_SHARE_READ, nullptr,
                                 OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (h == INVALID_HANDLE_VALUE) {
            const DWORD e = ::GetLastError();
            ThrowWin32(ExitCode::Io, L"cannot open file for append rollback '" + path_ + L"'", e);
        }
        LARGE_INTEGER pos{};
        pos.QuadPart = static_cast<LONGLONG>(size_);
        if (!::SetFilePointerEx(h, pos, nullptr, FILE_BEGIN) || !::SetEndOfFile(h) ||
            !::FlushFileBuffers(h)) {
            const DWORD e = ::GetLastError();
            ::CloseHandle(h);
            ThrowWin32(ExitCode::Io, L"cannot restore original file length for '" + path_ + L"'", e);
        }
        ::CloseHandle(h);
        if (remove_on_rollback_ && !::DeleteFileW(ToLongPath(path_).c_str())) {
            const DWORD e = ::GetLastError();
            if (e != ERROR_FILE_NOT_FOUND && e != ERROR_PATH_NOT_FOUND) {
                ThrowWin32(ExitCode::Io, L"cannot remove newly created append target '" + path_ + L"'", e);
            }
        }
        released_ = true;
    }

    void release() { released_ = true; }

private:
    std::wstring path_;
    uint64_t size_;
    bool enabled_;
    bool remove_on_rollback_;
    bool released_ = false;
};

// tmp 文件的 RAII 守卫：任何中途失败（编码错误、-t 含换行、磁盘满）都不得留下残留。
class TempGuard {
public:
    // rvalue 构造用于独立守卫；借用构造用于让守卫晚于文件句柄析构。
    explicit TempGuard(std::wstring path)
        : owned_path_(std::move(path)), path_(&owned_path_), armed_(!owned_path_.empty()) {}
    TempGuard(const std::wstring& path, bool borrow) : path_(borrow ? &path : nullptr) {}
    ~TempGuard() {
        if (armed_ && !released_ && path_ != nullptr && !path_->empty()) {
            ::DeleteFileW(ToLongPath(*path_).c_str());
        }
    }
    TempGuard(const TempGuard&) = delete;
    TempGuard& operator=(const TempGuard&) = delete;
    void arm() { armed_ = true; }
    void release() { released_ = true; }

private:
    std::wstring owned_path_;
    const std::wstring* path_ = nullptr;
    bool armed_ = false;
    bool released_ = false;
};

// 所有重写类命令共用的骨架：锁 -> 建 tmp -> 流式遍历并按 plan 改写 -> 原子替换。
struct RewritePlan {
    int64_t requested_line = 0;  // CLI 行号，允许负数
    int64_t span = 1;
    bool is_insert = false;
    bool clamp_span = false;     // delete 非 strict 时将越界范围截到 EOF
    bool ignore_past_eof = false; // delete 非 strict 且起点越过 EOF 时按 no-op 处理
};

EditStats RewriteFile(const Options& o, RewritePlan plan, ContentSource& content) {
    const std::wstring target = AbsolutePath(o.path);
    std::unique_ptr<FileLock> lock;
    if (!o.dry_run) {
        lock = std::make_unique<FileLock>(target, o.lock_timeout_ms);
        CleanupStaleTemps(target);
    }

    // 任何依赖行数的判断都必须在锁内完成，避免并发编辑导致旧行号被用于新文件。
    const uint64_t total_u = CountLines(target, o);
    if (total_u > static_cast<uint64_t>(std::numeric_limits<int64_t>::max())) {
        throw TfError(ExitCode::OutOfRange, "file has more lines than the supported line-number range");
    }
    const int64_t total = static_cast<int64_t>(total_u);
    const FileProbe fp = ProbeFile(target);
    if (!fp.exists) {
        throw TfError(ExitCode::NotFound, "file does not exist: " + detail::NarrowFromWide(target));
    }
    if (o.enc == Encoding::Gbk && o.bom == BomPolicy::Add) {
        throw TfError(ExitCode::Usage, "UTF-8 BOM cannot be added when --encoding gbk is selected");
    }
    if (o.enc == Encoding::Gbk && o.bom == BomPolicy::Keep && fp.starts_with_bom) {
        throw TfError(ExitCode::Encoding,
                      "file has a UTF-8 BOM but --encoding gbk was selected; use --bom strip or --encoding utf8");
    }

    if (plan.is_insert) {
        if (plan.requested_line < 0) {
            plan.requested_line = ResolveLine(plan.requested_line, total_u);
        }
        const bool insert_out_of_range =
            plan.requested_line <= 0 ||
            (total == std::numeric_limits<int64_t>::max()
                 ? plan.requested_line > total
                 : plan.requested_line > total + 1);
        if (insert_out_of_range) ThrowRange(plan.requested_line);
    } else {
        const int64_t resolved = ResolveLine(plan.requested_line, total_u);
        if (resolved <= 0 || resolved > total) {
            if (plan.ignore_past_eof && !o.strict && resolved > total) {
                EditStats no_op;
                no_op.no_op = true;
                return no_op;
            }
            ThrowRange(plan.requested_line);
        }
        plan.requested_line = resolved;
        if (plan.span < 1) ThrowRange(plan.requested_line);
        const int64_t available = total - plan.requested_line + 1;
        if (plan.span > available) {
            if (!plan.clamp_span || o.strict) ThrowRange(plan.requested_line);
            plan.span = available;
        }
    }

    const int64_t target_line = plan.requested_line;
    const uint64_t span_end_u = plan.is_insert
        ? static_cast<uint64_t>(target_line)
        : static_cast<uint64_t>(target_line) + static_cast<uint64_t>(plan.span) - 1;
    const Eol master = ProbeEol(target, o);

    std::wstring tmp;
    // 必须先于 sink 声明：异常退出时先关闭文件句柄，再由守卫删除临时文件。
    TempGuard tmp_guard(tmp, true);
    std::unique_ptr<ByteSink> sink;
    std::unique_ptr<FileByteSink> temp_sink;
    if (o.dry_run) {
        sink = std::make_unique<NullByteSink>();
    } else {
        bool created = false;
        for (int attempt = 0; attempt < 8; ++attempt) {
            tmp = TempSiblingPath(target);
            bool collision = false;
            temp_sink = FileByteSink::TryCreateExclusive(tmp, collision);
            if (temp_sink) {
                created = true;
                tmp_guard.arm();
                break;
            }
            if (!collision) break;
        }
        if (!created) {
            throw TfError(ExitCode::Io, "could not allocate a unique temporary sibling file");
        }
        sink = std::move(temp_sink);
    }
    EditStats st;
    // 被替换区间到达 EOF 且原末行无换行时，替换内容最后一行也不加行尾。
    const bool replaced_span_reaches_eof =
        !plan.is_insert && span_end_u == total_u;
    const Eol content_last_eol =
        (replaced_span_reaches_eof && !fp.ends_with_lf) ? Eol::None : master;
    const bool insert_needs_fixup =
        plan.is_insert && static_cast<uint64_t>(target_line) > total_u && !fp.ends_with_lf && total_u > 0;

    {
        LineStream reader(OpenFileSource(target), o.enc, o.max_line);
        LineWriter writer(std::move(sink), o.enc, o.eol, o.bom,
                          [&reader] { return reader.hasBom(); }, o.flush_every);

        bool content_done = false;
        auto emit_content = [&](Eol last_eol) {
            if (content_done) return;
            content_done = true;
            LineView cv;
            if (!content.next(cv)) return;
            std::string pending(cv.utf8);
            while (content.next(cv)) {
                writer.writeLine(pending, master);
                pending.assign(cv.utf8);
            }
            writer.writeLine(pending, last_eol);
        };

        LineView line;
        while (reader.next(line)) {
            ++st.lines_in;
            const int64_t ln = static_cast<int64_t>(line.lineno);
            if (target_line == ln) {
                if (plan.is_insert) {
                    emit_content(master);
                } else {
                    emit_content(content_last_eol);
                    continue;
                }
            } else if (!plan.is_insert && static_cast<uint64_t>(ln) > static_cast<uint64_t>(target_line) &&
                       static_cast<uint64_t>(ln) <= span_end_u) {
                continue;
            }
            writer.writeLine(line.utf8, line.eol);
        }

        if (plan.is_insert && !content_done && static_cast<uint64_t>(target_line) > st.lines_in) {
            if (insert_needs_fixup) writer.writeEol(master);
            emit_content(master);
        }
        writer.finish();
        st.lines_out = writer.linesWritten();
        st.bytes_out = writer.bytesWritten();
    }

    if (o.dry_run) {
        ReportOk("dry-run", target, st, "no changes written", o.quiet);
        return st;
    }
    if (o.backup) BackupFile(target, o.backup_suffix);
    AtomicReplace(target, tmp);
    tmp_guard.release();
    return st;
}

}  // namespace

EditStats RunMkdir(const Options& o) {
    const bool created = MakeDirs(o.path, o.parents, o.dry_run);
    EditStats st;
    ReportOk(o.dry_run ? "dry-run" : "mkdir", AbsolutePath(o.path), st,
             created ? (o.dry_run ? "would-create=1" : "created=1") : "created=0 (already exists)", o.quiet);
    return st;
}

EditStats RunCreate(const Options& o) {
    const bool created = CreateEmptyFile(o.path, o.parents, o.dry_run);
    EditStats st;
    ReportOk(o.dry_run ? "dry-run" : "create", AbsolutePath(o.path), st,
             created ? (o.dry_run ? "would-create=1" : "created=1") : "created=0 (already exists)", o.quiet);
    return st;
}

EditStats RunCount(const Options& o) {
    const std::wstring target = AbsolutePath(o.path);
    const uint64_t n = CountLines(target, o);
    EditStats st;
    st.lines_in = n;
    st.lines_out = n;
    Out(std::to_string(n) + "\n", o.quiet);
    return st;
}

EditStats RunRead(const Options& o) {
    const std::wstring target = AbsolutePath(o.path);
    EditStats st;

    int64_t start = o.has_line ? o.line : 1;
    if (start == 0) ThrowRange(o.line);
    if (start < 0) {
        const uint64_t total = CountLines(target, o);
        if (total > static_cast<uint64_t>(std::numeric_limits<int64_t>::max())) {
            throw TfError(ExitCode::OutOfRange,
                          "file has more lines than the supported negative line-number range");
        }
        start = ResolveLine(o.line, total);
        if (start == 0) ThrowRange(o.line);
    }
    const uint64_t start_u = static_cast<uint64_t>(start);
    const uint64_t count_minus_one = static_cast<uint64_t>(o.count - 1);
    const uint64_t end_u = count_minus_one > std::numeric_limits<uint64_t>::max() - start_u
                               ? std::numeric_limits<uint64_t>::max()
                               : start_u + count_minus_one;

    LineStream reader(OpenFileSource(target), o.enc, o.max_line);
    std::unique_ptr<ByteSink> read_sink;
    if (o.quiet) read_sink = std::make_unique<NullByteSink>();
    else read_sink = OpenStdoutSink();
    LineWriter writer(std::move(read_sink), Encoding::Utf8, EolPolicy::Keep, BomPolicy::Strip,
                      [] { return false; }, 0);
    LineView line;
    bool any = false;
    while (reader.next(line)) {
        ++st.lines_in;
        const uint64_t ln = line.lineno;
        if (ln < start_u) continue;
        if (ln > end_u) break;
        writer.writeLine(line.utf8, line.eol);
        ++st.lines_out;
        any = true;
    }
    writer.finish();
    if (!any && o.strict) ThrowRange(start);
    return st;
}

EditStats RunStat(const Options& o) {
    const std::wstring target = AbsolutePath(o.path);
    const FileProbe fp = ProbeFile(target);
    if (!fp.exists) {
        throw TfError(ExitCode::NotFound, "file does not exist: " + detail::NarrowFromWide(target));
    }
    const uint64_t total = CountLines(target, o);
    // FileProbe guarantees metadata failures are surfaced instead of reporting bytes=0.
    EditStats st;
    st.lines_out = total;
    st.bytes_out = fp.size_bytes;
    std::string extra = "bom=";
    extra += fp.starts_with_bom ? "1" : "0";
    extra += " encoding=";
    extra += (o.enc == Encoding::Gbk) ? "gbk" : "utf8";
    extra += " empty=";
    extra += fp.empty ? "1" : "0";
    ReportOk("stat", target, st, extra, o.quiet);
    return st;
}

EditStats RunAppend(const Options& o) {
    const std::wstring target = AbsolutePath(o.path);
    const std::wstring parent = ParentDir(target);
    std::unique_ptr<FileLock> lock;

    // 锁文件位于目标目录，因此只有真实写操作才创建父目录/锁文件。
    if (!o.dry_run) {
        if (!IsDirectory(parent)) {
            if (o.parents) MakeDirs(parent, true);
            else throw TfError(ExitCode::NotFound,
                               "parent directory does not exist: " + detail::NarrowFromWide(parent) +
                                   " (use --parents to create it)");
        }
        lock = std::make_unique<FileLock>(target, o.lock_timeout_ms);
        CleanupStaleTemps(target);
    } else if (o.parents) {
        MakeDirs(parent, true, true);
    } else if (!IsDirectory(parent)) {
        throw TfError(ExitCode::NotFound,
                      "parent directory does not exist: " + detail::NarrowFromWide(parent) +
                          " (use --parents to create it)");
    }

    if (PathExists(target) && IsDirectory(target)) {
        throw TfError(ExitCode::Io, "append target is a directory: " + detail::NarrowFromWide(target));
    }
    bool exists = PathExists(target);
    FileProbe fp = exists ? ProbeFile(target) : FileProbe{};
    if (o.enc == Encoding::Gbk && (o.bom == BomPolicy::Add || fp.starts_with_bom)) {
        throw TfError(ExitCode::Usage, "UTF-8 BOM is incompatible with append using --encoding gbk");
    }

    // 先打开内容源并做身份检查，再创建缺失目标，避免输入文件不存在/自追加时留下空目标。
    std::unique_ptr<ContentSource> content =
        MakeContentSource(o.text, o.from, o.enc, o.max_line);
    if (exists && !o.from.empty() && o.from != L"-" && SameFileIdentity(target, o.from)) {
        throw TfError(ExitCode::Usage, "append source and target refer to the same file");
    }

    Eol master = exists ? ProbeEol(target, o) : Eol::CrLf;
    bool needs_eol_fixup = fp.exists && !fp.empty && !fp.ends_with_lf;
    bool is_empty = !fp.exists || fp.empty;

    if (!is_empty) {
        if (o.bom == BomPolicy::Add && !fp.starts_with_bom) {
            throw TfError(ExitCode::Usage,
                          "append cannot add a BOM to a non-empty file (it writes at EOF); "
                          "use 'tf replace' or rewrite the file instead");
        }
        if (o.bom == BomPolicy::Strip && fp.starts_with_bom) {
            throw TfError(ExitCode::Usage,
                          "append cannot strip the BOM of a non-empty file (it writes at EOF); "
                          "use 'tf replace' or rewrite the file instead");
        }
    }

    uint64_t original_size = 0;

    bool created_target = false;
    if (!exists && !o.dry_run) {
        created_target = CreateEmptyFile(target, false);
        exists = true;
    }
    // 创建目标后立即安装清理守卫；后续探测若失败，也不会遗留空文件。
    TempGuard created_target_guard(created_target ? target : std::wstring());

    if (exists && !fp.exists) {
        // CreateEmptyFile 可能因外部进程并发创建而返回 false，重新读取实际状态。
        fp = ProbeFile(target);
        master = ProbeEol(target, o);
        needs_eol_fixup = fp.exists && !fp.empty && !fp.ends_with_lf;
        is_empty = !fp.exists || fp.empty;
        if (!created_target && !o.from.empty() && o.from != L"-" && SameFileIdentity(target, o.from)) {
            throw TfError(ExitCode::Usage, "append source and target refer to the same file");
        }
        if (!is_empty && ((o.bom == BomPolicy::Add && !fp.starts_with_bom) ||
                          (o.bom == BomPolicy::Strip && fp.starts_with_bom))) {
            throw TfError(ExitCode::Usage, "requested BOM policy cannot be applied to the append target");
        }
        if (o.enc == Encoding::Gbk && (o.bom == BomPolicy::Add || fp.starts_with_bom)) {
            throw TfError(ExitCode::Usage, "UTF-8 BOM is incompatible with append using --encoding gbk");
        }
    }

    std::unique_ptr<ByteSink> sink;
    if (o.dry_run) {
        sink = std::make_unique<NullByteSink>();
    } else {
        auto file_sink = std::make_unique<FileByteSink>(target, SinkMode::Append);
        original_size = file_sink->sizeBytes();  // 从已打开的独占写句柄读取，避免 size/open 之间的竞态。
        sink = std::move(file_sink);
    }
    AppendRollback rollback(target, original_size, !o.dry_run, created_target);
    created_target_guard.release();
    EditStats st;
    try {
        const BomPolicy append_bom = is_empty ? o.bom : BomPolicy::Strip;
        {
            LineWriter writer(std::move(sink), o.enc, o.eol, append_bom, [] { return false; },
                              o.flush_every);
            LineView cv;
            bool first = true;
            while (content->next(cv)) {
                if (first && needs_eol_fixup) writer.writeEol(master);
                writer.writeLine(cv.utf8, master);
                first = false;
            }
            writer.finish();
            st.lines_out = writer.linesWritten();
            st.bytes_out = writer.bytesWritten();
        }
        rollback.release();
    } catch (...) {
        const std::exception_ptr original = std::current_exception();
        if (!o.dry_run) {
            try {
                rollback.rollback();
            } catch (const std::exception& rollback_error) {
                throw TfError(ExitCode::Io,
                              std::string("append failed and rollback also failed: ") + rollback_error.what());
            }
        }
        std::rethrow_exception(original);
    }
    ReportOk(o.dry_run ? "dry-run" : "append", target, st,
             o.dry_run ? "no changes written" : std::string(), o.quiet);
    return st;
}

EditStats RunInsert(const Options& o) {
    const std::wstring target = AbsolutePath(o.path);
    if (!PathExists(target)) {
        throw TfError(ExitCode::NotFound, "file does not exist: " + detail::NarrowFromWide(target));
    }
    RewritePlan plan;
    plan.requested_line = o.line;
    plan.is_insert = true;
    std::unique_ptr<ContentSource> content =
        MakeContentSource(o.text, o.from, o.enc, o.max_line);
    EditStats st = RewriteFile(o, plan, *content);
    if (!o.dry_run) ReportOk("insert", target, st, std::string(), o.quiet);
    return st;
}

EditStats RunReplace(const Options& o) {
    const std::wstring target = AbsolutePath(o.path);
    if (!PathExists(target)) {
        throw TfError(ExitCode::NotFound, "file does not exist: " + detail::NarrowFromWide(target));
    }
    RewritePlan plan;
    plan.requested_line = o.line;
    plan.span = 1;
    std::unique_ptr<ContentSource> content =
        MakeContentSource(o.text, o.from, o.enc, o.max_line);
    EditStats st = RewriteFile(o, plan, *content);
    if (!o.dry_run) ReportOk("replace", target, st, std::string(), o.quiet);
    return st;
}

EditStats RunDelete(const Options& o) {
    const std::wstring target = AbsolutePath(o.path);
    if (!PathExists(target)) {
        throw TfError(ExitCode::NotFound, "file does not exist: " + detail::NarrowFromWide(target));
    }
    RewritePlan plan;
    plan.requested_line = o.line;
    plan.span = o.count;
    plan.clamp_span = true;
    plan.ignore_past_eof = true;
    EmptySource content;
    EditStats st = RewriteFile(o, plan, content);
    if (!o.dry_run) ReportOk("delete", target, st, st.no_op ? "no-op=1" : std::string(), o.quiet);
    return st;
}

EditStats Run(const Options& o) {
    switch (o.verb) {
        case Verb::Mkdir: return RunMkdir(o);
        case Verb::Create: return RunCreate(o);
        case Verb::Count: return RunCount(o);
        case Verb::Read: return RunRead(o);
        case Verb::Stat: return RunStat(o);
        case Verb::Append: return RunAppend(o);
        case Verb::Insert: return RunInsert(o);
        case Verb::Replace: return RunReplace(o);
        case Verb::Delete: return RunDelete(o);
        default: return {};
    }
}

}  // namespace tf
