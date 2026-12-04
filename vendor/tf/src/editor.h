#pragma once
#include <cstdint>
#include <string>

#include "cli.h"

namespace tf {

struct EditStats {
    uint64_t lines_in = 0;
    uint64_t lines_out = 0;
    uint64_t bytes_out = 0;
    bool no_op = false;
};

// 命令实现。全部在失败时抛 TfError，不返回错误码。
EditStats RunMkdir(const Options& o);
EditStats RunCreate(const Options& o);
EditStats RunCount(const Options& o);
EditStats RunRead(const Options& o);
EditStats RunStat(const Options& o);
EditStats RunAppend(const Options& o);
EditStats RunInsert(const Options& o);
EditStats RunReplace(const Options& o);
EditStats RunDelete(const Options& o);

EditStats Run(const Options& o);

}  // namespace tf
