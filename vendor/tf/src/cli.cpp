#include "cli.h"

#include <windows.h>

#include <cerrno>
#include <cwchar>
#include <limits>
#include <string_view>

#include "errors.h"
#include "tf/version.h"

namespace tf {
namespace {

std::string ToUtf8(std::wstring_view w) { return detail::NarrowFromWide(w); }

[[noreturn]] void Usage(const std::string& why) {
    throw TfError(ExitCode::Usage, why + " (run 'tf --help' for usage)");
}

int64_t ParseInt(const std::wstring& s, const char* opt) {
    if (s.empty()) Usage(std::string("missing value for ") + opt);
    size_t digit = (s[0] == L'+' || s[0] == L'-') ? 1 : 0;
    if (digit == s.size()) Usage(std::string("invalid integer for ") + opt + ": '" + ToUtf8(s) + "'");
    for (size_t i = digit; i < s.size(); ++i) {
        if (s[i] < L'0' || s[i] > L'9') {
            Usage(std::string("invalid integer for ") + opt + ": '" + ToUtf8(s) + "'");
        }
    }
    errno = 0;
    wchar_t* end = nullptr;
    const long long v = std::wcstoll(s.c_str(), &end, 10);
    if (end == s.c_str() || end == nullptr || *end != L'\0') {
        Usage(std::string("invalid integer for ") + opt + ": '" + ToUtf8(s) + "'");
    }
    if (errno == ERANGE) {
        Usage(std::string("integer out of range for ") + opt + ": '" + ToUtf8(s) + "'");
    }
    return static_cast<int64_t>(v);
}

uint64_t ParseU64(const std::wstring& s, const char* opt) {
    if (s.empty()) Usage(std::string("missing value for ") + opt);
    for (wchar_t ch : s) {
        if (ch < L'0' || ch > L'9') {
            Usage(std::string(opt) + " must be an unsigned decimal integer");
        }
    }
    errno = 0;
    wchar_t* end = nullptr;
    const unsigned long long v = std::wcstoull(s.c_str(), &end, 10);
    if (end == s.c_str() || end == nullptr || *end != L'\0') {
        Usage(std::string("invalid integer for ") + opt + ": '" + ToUtf8(s) + "'");
    }
    if (errno == ERANGE) {
        Usage(std::string("integer out of range for ") + opt + ": '" + ToUtf8(s) + "'");
    }
    return static_cast<uint64_t>(v);
}

// 拆分 "--name=value"
bool SplitEq(const std::wstring& a, std::wstring& name, std::wstring& value) {
    const size_t eq = a.find(L'=');
    if (eq == std::wstring::npos) return false;
    name = a.substr(0, eq);
    value = a.substr(eq + 1);
    return true;
}

Verb ParseVerb(const std::wstring& v) {
    if (v == L"mkdir") return Verb::Mkdir;
    if (v == L"create") return Verb::Create;
    if (v == L"count") return Verb::Count;
    if (v == L"stat") return Verb::Stat;
    if (v == L"read") return Verb::Read;
    if (v == L"append") return Verb::Append;
    if (v == L"insert") return Verb::Insert;
    if (v == L"replace") return Verb::Replace;
    if (v == L"delete") return Verb::Delete;
    if (v == L"--help" || v == L"-h" || v == L"help") return Verb::Help;
    if (v == L"--version" || v == L"version") return Verb::Version;
    Usage("unknown command: '" + ToUtf8(v) + "'");
}

}  // namespace

Options ParseArgs(int argc, wchar_t** argv) {
    Options o;
    if (argc <= 1) {
        o.verb = Verb::Help;
        return o;
    }
    int i = 1;
    o.verb = ParseVerb(argv[i++]);
    if (o.verb == Verb::Help || o.verb == Verb::Version) return o;

    bool verb_seen = false;
    for (; i < argc; ++i) {
        std::wstring a = argv[i];
        if (a.empty()) continue;

        std::wstring name = a;
        std::wstring inline_val;
        bool has_inline = false;
        if (a.size() > 2 && a[0] == L'-' && a[1] == L'-') {
            has_inline = SplitEq(a, name, inline_val);
        }

        auto take = [&](const char* opt) -> std::wstring {
            if (has_inline) return inline_val;
            if (i + 1 >= argc) Usage(std::string("missing value for ") + opt);
            return argv[++i];
        };
        auto require_switch = [&](const char* opt) {
            if (has_inline) Usage(std::string(opt) + " does not accept a value");
        };

        if (name == L"-f" || name == L"--file") {
            o.path = take("--file");
        } else if (name == L"--from") {
            o.from = take("--from");
            if (o.from.empty()) Usage("--from path must not be empty (use '-' for stdin)");
        } else if (name == L"-t" || name == L"--text") {
            o.text = ToUtf8(take("--text"));
        } else if (name == L"-n" || name == L"--line") {
            o.line = ParseInt(take("--line"), "--line");
            o.has_line = true;
        } else if (name == L"-m" || name == L"--count") {
            o.count = ParseInt(take("--count"), "--count");
            o.has_count_option = true;
        } else if (name == L"--encoding") {
            const std::wstring v = take("--encoding");
            o.has_encoding_option = true;
            if (v == L"utf8" || v == L"utf-8") o.enc = Encoding::Utf8;
            else if (v == L"gbk" || v == L"936") o.enc = Encoding::Gbk;
            else Usage("--encoding must be utf8 or gbk");
        } else if (name == L"--eol") {
            const std::wstring v = take("--eol");
            o.has_eol_option = true;
            if (v == L"keep") o.eol = EolPolicy::Keep;
            else if (v == L"crlf") o.eol = EolPolicy::CrLf;
            else if (v == L"lf") o.eol = EolPolicy::Lf;
            else Usage("--eol must be keep, crlf or lf");
        } else if (name == L"--bom") {
            const std::wstring v = take("--bom");
            o.has_bom_option = true;
            if (v == L"keep") o.bom = BomPolicy::Keep;
            else if (v == L"add") o.bom = BomPolicy::Add;
            else if (v == L"strip") o.bom = BomPolicy::Strip;
            else Usage("--bom must be keep, add or strip");
        } else if (name == L"--parents" || name == L"-p") {
            require_switch("--parents");
            o.parents = true;
            o.has_parents_option = true;
        } else if (name == L"--dry-run") {
            require_switch("--dry-run");
            o.dry_run = true;
            o.has_dry_run_option = true;
        } else if (name == L"-q" || name == L"--quiet") {
            require_switch("--quiet");
            o.quiet = true;
        } else if (name == L"-v" || name == L"--verbose") {
            require_switch("--verbose");
            o.verbose = true;
        } else if (name == L"--strict") {
            require_switch("--strict");
            o.strict = true;
            o.has_strict_option = true;
        } else if (name == L"--flush-every") {
            o.flush_every = ParseU64(take("--flush-every"), "--flush-every");
            o.has_flush_every_option = true;
        } else if (name == L"--max-line") {
            const uint64_t n = ParseU64(take("--max-line"), "--max-line");
            constexpr uint64_t kMaxLineHardLimit = 512ull * 1024 * 1024;
            if (n == 0) Usage("--max-line must be positive");
            if (n > kMaxLineHardLimit || n > std::numeric_limits<size_t>::max()) {
                Usage("--max-line exceeds the 512 MiB hard limit");
            }
            o.max_line = static_cast<size_t>(n);
            o.has_max_line_option = true;
        } else if (name == L"--lock-timeout") {
            const uint64_t n = ParseU64(take("--lock-timeout"), "--lock-timeout");
            if (n > std::numeric_limits<uint32_t>::max()) {
                Usage("--lock-timeout must be <= 4294967295 ms");
            }
            o.lock_timeout_ms = static_cast<uint32_t>(n);
            o.has_lock_timeout_option = true;
        } else if (name == L"--backup" || name == L"-b") {
            o.backup = true;
            o.has_backup_option = true;
            if (has_inline) {
                if (inline_val.empty()) Usage("--backup suffix must not be empty");
                o.backup_suffix = inline_val;
            }
        } else if (name == L"--help" || name == L"-h") {
            require_switch("--help");
            o.verb = Verb::Help;
            return o;
        } else if (name[0] == L'-') {
            Usage("unknown option: '" + ToUtf8(name) + "'");
        } else if (!verb_seen && o.path.empty()) {
            o.path = a;  // mkdir 支持位置参数
            verb_seen = true;
        } else {
            Usage("unexpected argument: '" + ToUtf8(a) + "'");
        }
    }

    // Validate option scope. Reject options that would otherwise be silently ignored.
    if (o.path.empty()) Usage("missing target path (-f/--file)");
    if (o.text.has_value() && !o.from.empty()) Usage("--text and --from are mutually exclusive");
    if (o.text.has_value() &&
        (o.text->find('\n') != std::string::npos || o.text->find('\r') != std::string::npos)) {
        Usage("-t/--text cannot contain a line break; use --from <file> or stdin instead");
    }
    if (o.count < 1) Usage("--count must be >= 1");

    const bool is_mkdir = o.verb == Verb::Mkdir;
    const bool is_create = o.verb == Verb::Create;
    const bool is_count = o.verb == Verb::Count;
    const bool is_read = o.verb == Verb::Read;
    const bool is_stat = o.verb == Verb::Stat;
    const bool is_append = o.verb == Verb::Append;
    const bool is_insert = o.verb == Verb::Insert;
    const bool is_replace = o.verb == Verb::Replace;
    const bool is_delete = o.verb == Verb::Delete;
    const bool is_rewrite = is_insert || is_replace || is_delete;
    const bool is_content_reader = is_count || is_read || is_stat || is_append || is_rewrite;
    const bool is_content_writer = is_append || is_rewrite;
    const bool has_payload = is_append || is_insert || is_replace;

    auto require_scope = [](bool supplied, bool allowed, const char* option) {
        if (supplied && !allowed) Usage(std::string(option) + " is not supported by this command");
    };
    require_scope(o.has_encoding_option, is_content_reader, "--encoding");
    require_scope(o.has_eol_option, is_content_writer, "--eol");
    require_scope(o.has_bom_option, is_content_writer, "--bom");
    require_scope(o.has_parents_option, is_mkdir || is_create || is_append, "--parents");
    require_scope(o.has_dry_run_option, is_mkdir || is_create || is_content_writer, "--dry-run");
    require_scope(o.has_strict_option, is_read || is_delete, "--strict");
    require_scope(o.has_flush_every_option, is_content_writer, "--flush-every");
    require_scope(o.has_max_line_option, is_content_reader, "--max-line");
    require_scope(o.has_lock_timeout_option, is_content_writer, "--lock-timeout");
    require_scope(o.has_backup_option, is_rewrite, "--backup");
    require_scope(o.has_count_option, is_read || is_delete, "--count");
    require_scope(o.has_line || o.line != 0, is_read || is_insert || is_replace || is_delete, "--line");
    require_scope(o.text.has_value() || !o.from.empty(), has_payload, "--text/--from");

    if (is_read && !o.has_line) o.line = 1;
    if ((is_insert || is_replace) && !o.has_line) Usage("this command requires --line");
    if (is_delete && !o.has_line) Usage("delete requires --line");
    if (is_append && o.has_line) Usage("append does not take --line (it writes at EOF)");
    if (is_delete && (o.text.has_value() || !o.from.empty())) Usage("delete takes no content source");

    return o;
}

void PrintUsage() {
    static const char* kText =
        "tf - Windows line-oriented text file editor\n"
        "\n"
        "USAGE\n"
        "  tf <command> [options] [content-source]\n"
        "\n"
        "COMMANDS\n"
        "  mkdir   <dir>                  create directory (multi-level, idempotent)\n"
        "  create  -f <file>              create empty file (idempotent)\n"
        "  count   -f <file>              print number of lines\n"
        "  stat    -f <file>              print lines/bytes/bom/encoding on one line\n"
        "  read    -f <file> [-n i] [-m k]\n"
        "                                 print lines i..i+k-1 with original EOL\n"
        "  append  -f <file>              append N lines at EOF (O(1), no rewrite)\n"
        "  insert  -f <file> -n i         insert N lines before line i (i=count+1 -> EOF)\n"
        "  replace -f <file> -n i         replace line i with N lines (N=0 -> delete)\n"
        "  delete  -f <file> -n i [-m k]  delete k lines starting at i\n"
        "\n"
        "CONTENT SOURCE (default: stdin)\n"
        "  (none)          read lines from stdin\n"
        "  -t, --text <s>  one line, no embedded newline\n"
        "  --from <path>   read lines from a file ('-' means stdin)\n"
        "\n"
        "OPTIONS\n"
        "  -f, --file <path>        target file\n"
        "  -n, --line <i>           1-based line number; negative counts from EOF (-1 = last)\n"
        "  -m, --count <k>          number of lines to affect (default 1)\n"
        "      --encoding <enc>     utf8 (default) or gbk\n"
        "      --eol <policy>       keep (default), crlf, lf\n"
        "      --bom <policy>       keep (default), add, strip\n"
        "  -p, --parents            create missing parent directories\n"
        "  -b, --backup[=<suffix>]  copy target to <target><suffix> (default .bak) before rewrite\n"
        "      --dry-run            report only, write nothing\n"
        "      --strict             out-of-range --count is an error instead of being clamped\n"
        "      --flush-every <n>    flush to disk every n lines (0 = at end)\n"
        "      --max-line <bytes>   per-line limit (default 64 MiB, hard max 512 MiB)\n"
        "      --lock-timeout <ms>  wait for the sidecar lock (0 = fail immediately)\n"
        "  -q, --quiet              suppress all stdout, including read/count/stat data\n"
        "  -v, --verbose            print line/byte statistics\n"
        "  -h, --help               show this help\n"
        "      --version            show version\n"
        "\n"
        "EXIT CODES\n"
        "  0 ok   1 I/O   2 usage   3 not found   4 locked   5 encoding   6 out of range\n"
        "\n"
        "NOTES\n"
        "  Options are command-scoped; unsupported options are usage errors.\n"
        "  Payload never travels through argv. Feed content via stdin or --from\n"
        "  so the 8191-character limit of cmd.exe / PowerShell never applies.\n";
    HANDLE h = ::GetStdHandle(STD_OUTPUT_HANDLE);
    DWORD wrote = 0;
    if (h != nullptr && h != INVALID_HANDLE_VALUE) {
        ::WriteFile(h, kText, static_cast<DWORD>(std::char_traits<char>::length(kText)), &wrote,
                    nullptr);
    }
}

void PrintVersion() {
    static const char* kText = "tf " TF_VERSION_STRING "\n";
    HANDLE h = ::GetStdHandle(STD_OUTPUT_HANDLE);
    DWORD wrote = 0;
    if (h != nullptr && h != INVALID_HANDLE_VALUE) {
        ::WriteFile(h, kText, static_cast<DWORD>(std::char_traits<char>::length(kText)), &wrote,
                    nullptr);
    }
}

}  // namespace tf
