#pragma once
#include <cstdint>
#include <functional>
#include <memory>
#include <string_view>

#include "byteio.h"
#include "codec.h"
#include "line_reader.h"

namespace tf {

enum class EolPolicy { Keep, CrLf, Lf };
enum class BomPolicy { Keep, Add, Strip };

// 逐行写出 + 编码 + 行尾策略。
//   - 构造时即按 bom_policy / source_has_bom 决定是否写出 BOM（只写一次）。
//   - writeLine 的 eol 仅在 EolPolicy::Keep 时生效；CrLf/Lf 覆盖为固定行尾。
//   - eol == Eol::None 且 policy == Keep 时不写行尾（用于保真「末行无换行」）。
//   - flush_every > 0 时每写满该行数调用一次 sink->flush()。
//   - 编码失败抛 TfError(ExitCode::Encoding)。
class LineWriter {
public:
    // source_has_bom 以探针传入并惰性求值：BOM 探测要到首次读行之后才完成，
    // 因此实际写出发生在第一次 writeLine / finish 时（至多一次）。
    LineWriter(std::unique_ptr<ByteSink> sink, Encoding enc, EolPolicy eol_policy,
               BomPolicy bom_policy, std::function<bool()> source_has_bom,
               uint64_t flush_every);
    ~LineWriter();
    LineWriter(const LineWriter&) = delete;
    LineWriter& operator=(const LineWriter&) = delete;

    void writeLine(std::string_view utf8, Eol eol);
    // 只写出一个行尾字节序列（不写内容、不计数行）。用于补齐「末行无换行」。
    void writeEol(Eol eol);
    void finish();

    uint64_t linesWritten() const;
    uint64_t bytesWritten() const;

private:
    struct Impl;
    std::unique_ptr<Impl> p_;
};

}  // namespace tf
