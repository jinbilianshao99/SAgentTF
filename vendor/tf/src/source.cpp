#include "source.h"

#include "byteio.h"
#include "errors.h"
#include "fs_win.h"

namespace tf {

bool InlineSource::next(LineView& out) {
    if (done_) return false;
    done_ = true;
    if (text_.find('\n') != std::string::npos || text_.find('\r') != std::string::npos) {
        throw TfError(ExitCode::Usage,
                      "-t/--text cannot contain a line break; use --from <file> or stdin instead");
    }
    if (IsAscii(text_)) {
        out.utf8 = std::string_view(text_);
    } else {
        size_t bad = 0;
        if (!DecodeToUtf8(text_, Encoding::Utf8, hold_, bad)) {
            throw TfError(ExitCode::Encoding,
                          "-t/--text is not valid UTF-8 (byte offset " + std::to_string(bad) + ")");
        }
        out.utf8 = std::string_view(hold_);
    }
    out.eol = Eol::None;
    out.lineno = 1;
    return true;
}

StreamSource::StreamSource(std::unique_ptr<ByteSource> src, Encoding enc, size_t max_line)
    : inner_(new LineStream(std::move(src), enc, max_line)) {}

StreamSource::~StreamSource() = default;

bool StreamSource::next(LineView& out) { return inner_->next(out); }

uint64_t StreamSource::lines() const { return inner_->linesRead(); }

std::unique_ptr<ContentSource> MakeContentSource(const std::optional<std::string>& inline_text,
                                                 const std::wstring& from_path, Encoding enc,
                                                 size_t max_line) {
    if (inline_text.has_value()) {
        return std::make_unique<InlineSource>(*inline_text);
    }
    if (from_path.empty() || from_path == L"-") {
        return std::make_unique<StreamSource>(OpenStdinSource(), enc, max_line);
    }
    // 相对路径不能直接加 \\?\ 前缀，必须先绝对化
    return std::make_unique<StreamSource>(OpenFileSource(AbsolutePath(from_path)), enc, max_line);
}

}  // namespace tf
