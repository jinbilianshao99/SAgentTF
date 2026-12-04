#pragma once
#include <cstdint>
#include <memory>
#include <optional>
#include <string>

#include "codec.h"
#include "line_reader.h"

namespace tf {

// 内容来源：stdin / -t 单行 / --from <文件>。
// 统一以 LineView 形式产出，eol 恒为 None（行尾由写入侧按策略决定）。
class ContentSource {
public:
    virtual ~ContentSource() = default;
    virtual bool next(LineView& out) = 0;
    virtual uint64_t lines() const = 0;
};

class InlineSource final : public ContentSource {
public:
    explicit InlineSource(std::string text) : text_(std::move(text)) {}
    bool next(LineView& out) override;
    uint64_t lines() const override { return done_ ? 1 : 0; }

private:
    std::string text_;
    bool done_ = false;
    std::string hold_;
};

// 零行内容源（delete 等无载荷命令使用）。
class EmptySource final : public ContentSource {
public:
    bool next(LineView&) override { return false; }
    uint64_t lines() const override { return 0; }
};

class StreamSource final : public ContentSource {
public:
    StreamSource(std::unique_ptr<ByteSource> src, Encoding enc, size_t max_line);
    ~StreamSource() override;
    bool next(LineView& out) override;
    uint64_t lines() const override;

private:
    std::unique_ptr<LineStream> inner_;
};

// 严格意义上只在需要时探测：from 为空 => stdin。
std::unique_ptr<ContentSource> MakeContentSource(const std::optional<std::string>& inline_text,
                                                 const std::wstring& from_path, Encoding enc,
                                                 size_t max_line);

}  // namespace tf
