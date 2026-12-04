#include "line_writer.h"

#include <limits>
#include <string>

#include "errors.h"

namespace tf {

struct LineWriter::Impl {
    // 输出缓冲：逐行写若不聚合，每行会产生一次 WriteFile 系统调用
    // （100 万行实测约 2 s）。聚合到 64 KiB 后是同一个语义、少两个数量级的调用。
    static constexpr size_t kBufCap = 64 * 1024;

    std::unique_ptr<ByteSink> sink;
    Encoding enc;
    EolPolicy eol_policy;
    BomPolicy bom_policy;
    std::function<bool()> bom_probe;
    uint64_t flush_every;
    std::string scratch;
    std::string buf;
    uint64_t lines = 0;
    uint64_t bytes = 0;
    bool bom_done = false;
    bool finished = false;

    void drain() {
        if (buf.empty()) return;
        sink->write(buf.data(), buf.size());
        buf.clear();
    }

    void emit(const char* p, size_t n) {
        if (n == 0) return;
        if (n > std::numeric_limits<uint64_t>::max() - bytes) {
            throw TfError(ExitCode::OutOfRange, "output byte counter overflow");
        }
        bytes += static_cast<uint64_t>(n);
        if (n >= kBufCap) {
            drain();
            sink->write(p, n);
            return;
        }
        if (buf.size() + n > kBufCap) drain();
        buf.append(p, n);
    }

    void flushAll() {
        drain();
        sink->flush();
    }

    void emitBomOnce() {
        if (bom_done) return;
        bom_done = true;
        bool write_bom = false;
        switch (bom_policy) {
            case BomPolicy::Add: write_bom = true; break;
            case BomPolicy::Strip: write_bom = false; break;
            case BomPolicy::Keep: write_bom = bom_probe ? bom_probe() : false; break;
        }
        if (write_bom) {
            if (enc == Encoding::Gbk) {
                throw TfError(ExitCode::Usage, "UTF-8 BOM is not valid for --encoding gbk");
            }
            emit(kUtf8Bom, kUtf8BomLen);
        }
    }
};

LineWriter::LineWriter(std::unique_ptr<ByteSink> sink, Encoding enc, EolPolicy eol_policy,
                       BomPolicy bom_policy, std::function<bool()> source_has_bom,
                       uint64_t flush_every)
    : p_(new Impl()) {
    p_->sink = std::move(sink);
    p_->enc = enc;
    p_->eol_policy = eol_policy;
    p_->bom_policy = bom_policy;
    p_->bom_probe = std::move(source_has_bom);
    p_->flush_every = flush_every;
}

LineWriter::~LineWriter() = default;

void LineWriter::writeLine(std::string_view utf8, Eol eol) {
    Impl& s = *p_;
    if (s.lines == std::numeric_limits<uint64_t>::max()) {
        throw TfError(ExitCode::OutOfRange, "output line counter overflow");
    }
    s.emitBomOnce();
    size_t bad = 0;
    if (!EncodeFromUtf8(utf8, s.enc, s.scratch, bad)) {
        throw TfError(ExitCode::Encoding,
                      "cannot encode line " + std::to_string(s.lines + 1) + " as " +
                          std::string(s.enc == Encoding::Utf8 ? "UTF-8" : "GBK") +
                          " (bad byte offset " + std::to_string(bad) + ")");
    }
    s.emit(s.scratch.data(), s.scratch.size());

    Eol effective = eol;
    if (s.eol_policy == EolPolicy::CrLf) effective = Eol::CrLf;
    else if (s.eol_policy == EolPolicy::Lf) effective = Eol::Lf;
    if (effective != Eol::None) s.emit(EolText(effective), EolLen(effective));

    ++s.lines;
    if (s.flush_every > 0 && (s.lines % s.flush_every) == 0) s.flushAll();
}

void LineWriter::writeEol(Eol eol) {
    Impl& s = *p_;
    s.emitBomOnce();
    Eol effective = eol;
    if (s.eol_policy == EolPolicy::CrLf) effective = Eol::CrLf;
    else if (s.eol_policy == EolPolicy::Lf) effective = Eol::Lf;
    if (effective != Eol::None) s.emit(EolText(effective), EolLen(effective));
}

void LineWriter::finish() {
    Impl& s = *p_;
    if (s.finished) return;
    s.finished = true;
    s.emitBomOnce();
    s.flushAll();
}

uint64_t LineWriter::linesWritten() const { return p_->lines; }

uint64_t LineWriter::bytesWritten() const { return p_->bytes; }

}  // namespace tf
