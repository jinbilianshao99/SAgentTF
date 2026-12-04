#pragma once
#include <cstdint>
#include <memory>
#include <string>
#include <string_view>

#include "byteio.h"
#include "codec.h"

namespace tf {

enum class Eol { None, Lf, CrLf };

inline const char* EolText(Eol e) {
    switch (e) {
        case Eol::CrLf: return "\r\n";
        case Eol::Lf: return "\n";
        default: return "";
    }
}

inline size_t EolLen(Eol e) {
    switch (e) {
        case Eol::CrLf: return 2;
        case Eol::Lf: return 1;
        default: return 0;
    }
}

// utf8 指向 LineStream 内部缓冲，调用 next() 后失效。
struct LineView {
    std::string_view utf8;
    Eol eol = Eol::None;
    uint64_t lineno = 0;
};

// 按 0x0A 切行 + 逐行解码。常量内存。
// 语义：
//   "a\nb"  -> ["a" Lf, "b" None]
//   "a\n"   -> ["a" Lf]
//   空文件   -> 无行
//   "\n"    -> ["" Lf]
// 首 3 字节为 UTF-8 BOM 时跳过并置 hasBom()。
// 单行正文字节数超过 max_line 抛 TfError(ExitCode::Encoding)，CRLF 行结束符不计入正文长度。
// 解码失败抛 TfError(ExitCode::Encoding，含行号与偏移)。
class LineStream {
public:
    LineStream(std::unique_ptr<ByteSource> src, Encoding enc, size_t max_line);
    ~LineStream();
    LineStream(const LineStream&) = delete;
    LineStream& operator=(const LineStream&) = delete;

    bool next(LineView& out);

    bool hasBom() const;
    // 首个带行尾的行的风格；尚无样本时返回 CrLf。
    Eol dominantEol() const;
    uint64_t bytesRead() const;
    uint64_t linesRead() const;

private:
    struct Impl;
    std::unique_ptr<Impl> p_;
};

}  // namespace tf
