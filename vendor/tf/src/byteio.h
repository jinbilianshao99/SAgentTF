#pragma once
#include <cstddef>
#include <cstdint>
#include <limits>
#include <memory>
#include <stdexcept>
#include <string>

namespace tf {

// 裸字节读取侧。read 返回 0 表示 EOF。
class ByteSource {
public:
    virtual ~ByteSource() = default;
    virtual size_t read(char* dst, size_t n) = 0;
};

// 裸字节写入侧。
class ByteSink {
public:
    virtual ~ByteSink() = default;
    virtual void write(const char* p, size_t n) = 0;
    virtual void flush() = 0;
};

// 打开失败抛 TfError(ExitCode::Io) 或 NotFound。
std::unique_ptr<ByteSource> OpenFileSource(const std::wstring& path);
std::unique_ptr<ByteSource> OpenStdinSource();
std::unique_ptr<ByteSink> OpenStdoutSink();
// 探测：是否存在 / 是否为空 / 末字节是否为 0x0A。
struct FileProbe {
    bool exists = false;
    bool empty = true;
    bool ends_with_lf = false;
    bool starts_with_bom = false;
    uint64_t size_bytes = 0;
};
FileProbe ProbeFile(const std::wstring& path);

enum class SinkMode { Append };

class FileByteSink final : public ByteSink {
public:
    FileByteSink(const std::wstring& path, SinkMode mode);
    // 原子独占创建临时文件；若名称已存在，返回 nullptr 并设置 already_exists。
    static std::unique_ptr<FileByteSink> TryCreateExclusive(const std::wstring& path,
                                                            bool& already_exists);
    ~FileByteSink() override;
    FileByteSink(const FileByteSink&) = delete;
    FileByteSink& operator=(const FileByteSink&) = delete;

    void write(const char* p, size_t n) override;
    void flush() override;
    uint64_t sizeBytes() const;
    const std::wstring& path() const { return path_; }

private:
    FileByteSink(const std::wstring& path, void* handle);
    std::wstring path_;
    void* handle_ = nullptr;
};

// --dry-run 用：计数但不落盘。
class NullByteSink final : public ByteSink {
public:
    void write(const char* p, size_t n) override {
        (void)p;
        if (n > std::numeric_limits<uint64_t>::max() - bytes_) {
            throw std::overflow_error("dry-run byte counter overflow");
        }
        bytes_ += static_cast<uint64_t>(n);
    }
    void flush() override {}
    uint64_t bytes() const { return bytes_; }

private:
    uint64_t bytes_ = 0;
};

}  // namespace tf
