#include "line_reader.h"

#include <cstring>
#include <limits>
#include <vector>

#include "errors.h"

namespace tf {
namespace {
constexpr size_t kReadChunk = 64 * 1024;
constexpr size_t kMaxRawAllowed = 512ull * 1024 * 1024;  // 硬上界，防失控分配
}  // namespace

struct LineStream::Impl {
    std::unique_ptr<ByteSource> src;
    Encoding enc;
    size_t max_line;

    std::vector<char> buf;   // 读取缓冲
    size_t buf_lo = 0;       // 未消费起点
    size_t buf_hi = 0;       // 有效末尾
    bool eof = false;

    std::vector<char> acc;   // 当前行累积（跨缓冲拼接）
    std::string decoded;     // 解码结果，供 LineView 指向

    uint64_t lineno = 0;
    uint64_t bytes_read = 0;
    bool bom_checked = false;
    bool has_bom = false;
    Eol dominant = Eol::None;
    bool dominant_set = false;

    bool accountRead(size_t got) {
        if (got > std::numeric_limits<uint64_t>::max() - bytes_read) {
            throw TfError(ExitCode::OutOfRange, "input byte counter overflow");
        }
        bytes_read += static_cast<uint64_t>(got);
        return got != 0;
    }

    // 保证 buf 至少还有 1 字节可读；返回 false 表示无更多数据。
    bool fill() {
        if (buf_lo < buf_hi) return true;
        if (eof) return false;
        if (buf.size() < kReadChunk) buf.resize(kReadChunk);
        const size_t got = src->read(buf.data(), buf.size());
        buf_lo = 0;
        buf_hi = got;
        if (!accountRead(got)) {
            eof = true;
            return false;
        }
        return true;
    }

    [[noreturn]] void throwLineTooLong() const {
        const uint64_t next_line = lineno == std::numeric_limits<uint64_t>::max()
                                       ? lineno
                                       : lineno + 1;
        throw TfError(ExitCode::Encoding,
                      "line " + std::to_string(next_line) + " exceeds --max-line (" +
                          std::to_string(max_line) + " bytes)");
    }

    // 在扩容前检查，避免超长无换行输入先占用大量内存再失败。
    void appendRaw(const char* data, size_t count, bool line_terminated = false) {
        if (count > std::numeric_limits<size_t>::max() - acc.size()) throwLineTooLong();
        const size_t raw_size = acc.size() + count;
        const bool ends_with_cr = count > 0 ? data[count - 1] == '\r'
                                             : (!acc.empty() && acc.back() == '\r');
        size_t content_size = raw_size;
        if (line_terminated && ends_with_cr) {
            // CRLF 的 CR 属于行结束符，不占正文的 --max-line 字节额度。
            --content_size;
        } else if (!line_terminated && ends_with_cr && raw_size == max_line + 1) {
            // 暂存一个可能属于 CRLF 的尾部 CR，暂不计入正文；若后续不是 LF
            // 或到达 EOF，next() 会将它按正文处理并执行最终长度检查。
            --content_size;
        }
        if (content_size > max_line || raw_size > max_line + 1) throwLineTooLong();
        if (raw_size > kMaxRawAllowed + 1) {
            throw TfError(ExitCode::Encoding, "line exceeds the 512 MiB hard limit");
        }
        acc.insert(acc.end(), data, data + count);
    }

    void checkBom() {
        if (bom_checked) return;
        // ReadFile on pipes is allowed to return fewer bytes than requested. Keep
        // collecting the prefix until we have 3 bytes or have observed EOF.
        if (!fill()) {
            bom_checked = true;
            return;
        }
        while (buf_hi - buf_lo < kUtf8BomLen && !eof) {
            if (buf_lo > 0) {
                const size_t remaining = buf_hi - buf_lo;
                if (remaining > 0) {
                    std::memmove(buf.data(), buf.data() + buf_lo, remaining);
                }
                buf_lo = 0;
                buf_hi = remaining;
            }
            const size_t room = buf.size() - buf_hi;
            if (room == 0) break;
            const size_t got = src->read(buf.data() + buf_hi, room);
            if (!accountRead(got)) {
                eof = true;
                break;
            }
            buf_hi += got;
        }
        bom_checked = true;
        if (buf_hi - buf_lo >= kUtf8BomLen &&
            std::memcmp(buf.data() + buf_lo, kUtf8Bom, kUtf8BomLen) == 0) {
            has_bom = true;
            buf_lo += kUtf8BomLen;
        }
    }
};

LineStream::LineStream(std::unique_ptr<ByteSource> src, Encoding enc, size_t max_line)
    : p_(new Impl()) {
    p_->src = std::move(src);
    p_->enc = enc;
    p_->max_line = max_line;
}

LineStream::~LineStream() = default;

bool LineStream::next(LineView& out) {
    Impl& s = *p_;
    s.checkBom();

    s.acc.clear();
    bool saw_lf = false;

    for (;;) {
        if (!s.fill()) break;
        const char* base = s.buf.data() + s.buf_lo;
        const size_t avail = s.buf_hi - s.buf_lo;
        const void* hit = std::memchr(base, '\n', avail);
        if (hit != nullptr) {
            const size_t upto = static_cast<size_t>(static_cast<const char*>(hit) - base);
            s.appendRaw(base, upto, true);
            s.buf_lo += upto + 1;
            saw_lf = true;
            break;
        }
        s.appendRaw(base, avail);
        s.buf_lo = s.buf_hi;
    }

    if (!saw_lf && s.acc.empty()) {
        // 无数据：EOF
        return false;
    }
    // 没有 LF 时，末尾 CR 是正文而不是 CRLF 的一部分。
    if (!saw_lf && s.acc.size() > s.max_line) s.throwLineTooLong();

    Eol eol = Eol::None;
    std::string_view raw;
    if (saw_lf) {
        if (!s.acc.empty() && s.acc.back() == '\r') {
            s.acc.pop_back();
            eol = Eol::CrLf;
        } else {
            eol = Eol::Lf;
        }
        if (!s.dominant_set) {
            s.dominant = eol;
            s.dominant_set = true;
        }
    }
    raw = std::string_view(s.acc.data(), s.acc.size());

    size_t bad = 0;
    if (!DecodeToUtf8(raw, s.enc, s.decoded, bad)) {
        throw TfError(ExitCode::Encoding,
                      "invalid " + std::string(s.enc == Encoding::Utf8 ? "UTF-8" : "GBK") +
                          " byte sequence at line " +
                          std::to_string(s.lineno == std::numeric_limits<uint64_t>::max()
                                             ? s.lineno : s.lineno + 1) +
                          ", byte offset " + std::to_string(bad));
    }

    if (s.lineno == std::numeric_limits<uint64_t>::max()) {
        throw TfError(ExitCode::OutOfRange, "line counter overflow");
    }
    ++s.lineno;
    out.utf8 = std::string_view(s.decoded.data(), s.decoded.size());
    out.eol = eol;
    out.lineno = s.lineno;
    return true;
}

bool LineStream::hasBom() const { return p_->has_bom; }

Eol LineStream::dominantEol() const {
    return p_->dominant_set ? p_->dominant : Eol::CrLf;
}

uint64_t LineStream::bytesRead() const { return p_->bytes_read; }

uint64_t LineStream::linesRead() const { return p_->lineno; }

}  // namespace tf
