"""Differential fuzzer: tf.exe vs tests/model.py.

Generates random files, operations and option combinations, runs tf.exe,
and compares the resulting bytes against the independent reference model.

Usage:
    python tests/fuzz.py [iterations] [seed]

Exit code 0 = every generated case agreed with the model.
"""
from __future__ import annotations

import os
import random
import shutil
import subprocess
import sys
import tempfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import model

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
TF = os.environ.get("TF_EXE", os.path.join(ROOT, "tf.exe"))
BOM = b"\xef\xbb\xbf"

ATOMS_LATIN = ["a", "bb", "c", "", "dd", "e f", "1234", "ghi"]
ATOMS_CJK = ["\u4e2d\u6587", "\u6d4b\u8bd5", "\u4e2d a", ""]


def eol_bytes(kind):
    return {"crlf": b"\r\n", "lf": b"\n"}[kind]


def gen_file(rng):
    """Build a random raw file, returning (bytes, encoding_used)."""
    enc = rng.choice(["utf8", "utf8", "utf8", "gbk"])
    atoms = ATOMS_CJK if enc == "gbk" and rng.random() < 0.6 else ATOMS_LATIN
    n = rng.choice([0, 0, 1, 1, 2, 3, 4, 5, 8])
    style = rng.choice(["crlf", "crlf", "lf", "mixed"])
    lines = []
    for _ in range(n):
        text = rng.choice(atoms)
        s = "crlf" if style == "crlf" else ("lf" if style == "lf" else rng.choice(["crlf", "lf"]))
        lines.append((text, s))
    # 末行是否带行尾
    terminate_last = rng.random() < 0.7
    if lines and not terminate_last:
        lines[-1] = (lines[-1][0], "")
    encode = "utf-8" if enc == "utf8" else "gbk"
    body = []
    for text, s in lines:
        body.append(text.encode(encode))
        if s:
            body.append(eol_bytes(s))
    raw = b"".join(body)
    if rng.random() < 0.25:
        raw = BOM + raw
    return raw, enc


def gen_content(rng, enc):
    encode = "utf-8" if enc == "utf8" else "gbk"
    atoms = ATOMS_CJK if enc == "gbk" else ATOMS_LATIN
    n = rng.choice([0, 1, 1, 2, 3])
    parts = []
    for _ in range(n):
        parts.append(rng.choice(atoms).encode(encode))
    # 内容源统一用 LF 分隔，tf 会按目标文件的风格重写行尾
    return b"\n".join(parts) + (b"\n" if parts else b"")


def run_tf(args, cwd):
    p = subprocess.run([TF] + args, cwd=cwd, capture_output=True)
    return p.returncode, p.stderr.decode("utf-8", "replace")


def gen_big_file(rng):
    """大文件变体：用于负索引与区间删除，行数更多。"""
    n = rng.choice([10, 50, 200, 1000])
    style = rng.choice(["crlf", "lf"])
    body = []
    for i in range(n):
        body.append(f"line-{i + 1}".encode())
        body.append(b"\r\n" if style == "crlf" else b"\n")
    if rng.random() < 0.3:
        body = body[:-1]  # 去掉最后的行尾
    return b"".join(body), "utf8"


def one_case(rng, work):
    if rng.random() < 0.15:
        raw, enc = gen_big_file(rng)
    else:
        raw, enc = gen_file(rng)
    target = os.path.join(work, "t.dat")
    with open(target, "wb") as f:
        f.write(raw)

    eol_policy = rng.choice(["keep", "keep", "keep", "crlf", "lf"])
    bom_policy = rng.choice(["keep", "keep", "keep", "add", "strip"])
    op = rng.choice(["append", "insert", "replace", "delete", "replace", "delete"])

    has_bom = raw.startswith(BOM)
    lines = model.decode_lines(model.split_lines(raw, True), enc)
    total = len(lines)

    payload = None
    use_text = False
    if op != "delete":
        if rng.random() < 0.2:
            # -t 单行内容路径
            use_text = True
            one = rng.choice(["replaced", "x", "", "a b c", "中文"])
            payload = one.encode("utf-8" if enc == "utf8" else "gbk")
            new_lines = [one]
        else:
            payload = gen_content(rng, enc)
            with open(os.path.join(work, "in.dat"), "wb") as f:
                f.write(payload)
            new_lines = [s for s, _ in model.decode_lines(model.split_lines(payload, True), enc)]
    else:
        new_lines = []

    if op == "append":
        spec = None
    else:
        style = rng.random()
        if style < 0.35 and total:
            # 负索引：覆盖 -1..-(total+1)
            spec = -rng.randint(1, total + 1)
        elif style < 0.70 and total:
            spec = rng.randint(1, max(1, total + 1))
        else:
            spec = rng.choice([1, 2, 3, total + 1 if total else 1, 0, -1])
        if op == "insert" and total == 0:
            spec = 1

    args = [op, "-f", target, "--encoding", enc, "--eol", eol_policy, "--bom", bom_policy]
    if spec is not None:
        args += ["-n", str(spec)]
    if payload is not None and use_text:
        args += ["-t", payload.decode("utf-8" if enc == "utf8" else "gbk")]
    elif payload is not None:
        args += ["--from", "in.dat"]

    span = 1
    if op == "delete":
        span = rng.choice([1, 1, 2, 5, 50, 1000])
        args += ["-m", str(span)]
        if rng.random() < 0.25:
            args += ["--strict"]

    # 约 8% 的用例走 --dry-run：期望退出码与不 dry-run 时一致，但文件必须逐字节不变
    dry_run = rng.random() < 0.08
    run_args = args + ["--dry-run"] if dry_run else args

    code, err = run_tf(run_args, work)

    # ---- 期望结果 ----
    expect_code = 0
    expect_bytes = None
    try:
        if op == "append":
            expect_bytes = model.do_append(raw, payload, enc, eol_policy, bom_policy,
                                           new_lines=[(s, "") for s in new_lines])
        else:
            resolved = model.resolve_line(spec, total)
            if op == "insert":
                if resolved == 0:
                    expect_code = 6
                elif spec > 0 and spec > total + 1:
                    expect_code = 6
                else:
                    out, _ = model.do_insert(lines, has_bom, resolved, new_lines, enc,
                                             eol_policy, bom_policy)
                    expect_bytes = model.write_bytes(out, has_bom, bom_policy, eol_policy, enc)
            elif op == "replace":
                if resolved == 0 or resolved > total:
                    expect_code = 6
                else:
                    out, _ = model.do_replace(lines, has_bom, resolved, new_lines, enc,
                                              eol_policy, bom_policy)
                    expect_bytes = model.write_bytes(out, has_bom, bom_policy, eol_policy, enc)
            elif op == "delete":
                strict = "--strict" in args
                if resolved == 0:
                    expect_code = 6
                elif resolved > total:
                    if strict:
                        expect_code = 6
                        expect_bytes = raw
                    else:
                        expect_code = 0
                        expect_bytes = raw
                elif resolved + span - 1 > total:
                    if strict:
                        expect_code = 6
                        expect_bytes = raw
                    else:
                        span = total - resolved + 1
                        out, _ = model.do_delete(lines, has_bom, resolved, span, enc,
                                                 eol_policy, bom_policy)
                        expect_bytes = model.write_bytes(out, has_bom, bom_policy, eol_policy, enc)
                else:
                    out, _ = model.do_delete(lines, has_bom, resolved, span, enc,
                                             eol_policy, bom_policy)
                    expect_bytes = model.write_bytes(out, has_bom, bom_policy, eol_policy, enc)
    except model.BomImpossible:
        expect_code = 2
        expect_bytes = raw
    except model.ModelError:
        expect_code = 5
        expect_bytes = raw

    with open(target, "rb") as f:
        got = f.read()

    if dry_run:
        expect_bytes = raw

    problems = []
    if code != expect_code:
        problems.append(f"exit {code} != expected {expect_code}")
    if expect_code == 0 and expect_bytes is not None and got != expect_bytes:
        problems.append(f"bytes differ\n  got     = {got!r}\n  expected= {expect_bytes!r}")
    if problems:
        return {
            "args": args,
            "raw": raw,
            "err": err,
            "problems": problems,
        }
    return None


def main(argv):
    iters = int(argv[1]) if len(argv) > 1 else 500
    seed = int(argv[2]) if len(argv) > 2 else 1234
    rng = random.Random(seed)

    work = tempfile.mkdtemp(prefix="tf-fuzz-")
    failures = []
    try:
        for i in range(iters):
            res = one_case(rng, work)
            if res is not None:
                failures.append(res)
                if len(failures) >= 10:
                    break
            for name in ("t.dat", "in.dat"):
                p = os.path.join(work, name)
                if os.path.exists(p):
                    os.remove(p)
            for extra in os.listdir(work):
                if ".tf.tmp." in extra or extra.endswith(".tf.lock"):
                    try:
                        os.remove(os.path.join(work, extra))
                    except OSError:
                        pass
    finally:
        shutil.rmtree(work, ignore_errors=True)

    if failures:
        print(f"FAIL: {len(failures)} mismatching case(s) of {iters}\n")
        for idx, f in enumerate(failures, 1):
            print(f"--- case {idx} ---")
            print("args  :", " ".join(f["args"]))
            print("input :", f["raw"])
            if f["err"].strip():
                print("stderr:", f["err"].strip())
            for p in f["problems"]:
                print("  " + p)
            print()
        return 1

    print(f"OK: {iters} random cases agreed with the reference model (seed {seed})")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
