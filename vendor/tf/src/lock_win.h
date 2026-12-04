#pragma once
#include <cstdint>
#include <string>

namespace tf {

// 侧车独占锁：<dir>\.<name>.tf.lock，共享模式 0。
// 为什么锁侧车而不是目标文件：原子替换要求替换瞬间目标无打开句柄，
// 锁在目标上就必须在替换前释放，正好留下 TOCTOU 窗口。
class FileLock {
public:
    FileLock(const std::wstring& target, uint32_t timeout_ms);
    ~FileLock();
    FileLock(const FileLock&) = delete;
    FileLock& operator=(const FileLock&) = delete;

private:
    void* handle_ = nullptr;
    std::wstring lock_path_;
};

}  // namespace tf
