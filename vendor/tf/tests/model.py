"""Reference model of tf's line semantics.

Used by the differential fuzzer: an independent implementation of the
documented behaviour, written from the spec rather than from the C++.
Any disagreement is either a bug in tf or a bug in this model.
"""
from __future__ import annotations

BOM = b"\xef\xbb\xbf"


class ModelError(Exception):
    pass


def split_lines(data: bytes, has_bom: bool):
    """Split raw bytes into (line_bytes, eol) where eol is 'crlf'|'lf'|''."""
    if has_bom and data.startswith(BOM):
        body = data[len(BOM):]
    else:
        body = data
    if body == b"":
        return []
    ends_with_lf = body.endswith(b"\n")
    parts = body.split(b"\n")
    if ends_with_lf:
        parts.pop()
    out = []
    for i, part in enumerate(parts):
        if i == len(parts) - 1 and not ends_with_lf:
            out.append((part, ""))
        elif part.endswith(b"\r"):
            out.append((part[:-1], "crlf"))
        else:
            out.append((part, "lf"))
    return out


def decode_lines(lines, enc):
    codec = "utf-8" if enc == "utf8" else "gbk"
    return [(s.decode(codec), e) for s, e in lines]


def encode_lines(lines, enc):
    codec = "utf-8" if enc == "utf8" else "gbk"
    out = []
    for s, e in lines:
        try:
            raw = s.encode(codec)
        except UnicodeEncodeError as exc:
            raise ModelError(f"cannot encode {s!r} as {codec}: {exc}") from exc
        out.append((raw, e))
    return out


def dominant_eol(lines):
    for _, e in lines:
        if e:
            return e
    return "crlf"


def write_bytes(lines, has_bom, bom_policy, eol_policy, enc):
    body = []
    if bom_policy == "add":
        body.append(BOM)
    elif bom_policy == "keep" and has_bom:
        body.append(BOM)
    raw = encode_lines(lines, enc)
    for s, e in raw:
        eff = e
        if eol_policy == "crlf":
            eff = "crlf"
        elif eol_policy == "lf":
            eff = "lf"
        body.append(s)
        if eff == "crlf":
            body.append(b"\r\n")
        elif eff == "lf":
            body.append(b"\n")
    return b"".join(body)


def resolve_line(spec: int, total: int) -> int:
    if spec > 0:
        return spec
    if spec < 0:
        k = -spec
        if k > total:
            return 0
        return total - k + 1
    return 0


def do_rewrite(lines, has_bom, op, target, span, content, enc, eol_policy, bom_policy):
    """Replicates editor.cpp::RewriteFile."""
    total = len(lines)
    master = dominant_eol(lines)
    if eol_policy == "crlf":
        master = "crlf"
    elif eol_policy == "lf":
        master = "lf"

    ends_with_lf = total > 0 and lines[-1][1] != ""
    is_insert = op == "insert"
    reaches_eof = (not is_insert) and (target + span - 1 == total)
    content_last_eol = "" if (reaches_eof and not ends_with_lf) else master
    insert_needs_fixup = is_insert and target > total and not ends_with_lf and total > 0

    out = []
    emitted = False

    def emit(last_eol):
        nonlocal emitted
        if emitted:
            return
        emitted = True
        for i, s in enumerate(content):
            out.append((s, last_eol if i == len(content) - 1 else master))

    for idx, (s, e) in enumerate(lines, start=1):
        if idx == target:
            if is_insert:
                emit(master)
            else:
                emit(content_last_eol)
                continue
        elif not is_insert and target < idx <= target + span - 1:
            continue
        out.append((s, e))

    if is_insert and not emitted and target > total:
        if insert_needs_fixup:
            out.append(("", master))
        emit(master)

    return out, master


class OutOfRange(ModelError):
    """--strict 下越界即错误。"""


def do_delete(lines, has_bom, target, span, enc, eol_policy, bom_policy):
    return do_rewrite(lines, has_bom, "delete", target, span, [], enc, eol_policy, bom_policy)


def do_replace(lines, has_bom, target, content, enc, eol_policy, bom_policy):
    return do_rewrite(lines, has_bom, "replace", target, 1, content, enc, eol_policy, bom_policy)


def do_insert(lines, has_bom, target, content, enc, eol_policy, bom_policy):
    return do_rewrite(lines, has_bom, "insert", target, 1, content, enc, eol_policy, bom_policy)


class BomImpossible(ModelError):
    """append writes at EOF and therefore cannot touch the file head."""


def do_append(existing: bytes, payload: bytes, enc, eol_policy, bom_policy, new_lines=None):
    """Replicates editor.cpp::RunAppend over raw bytes.

    new_lines overrides the payload-derived line list so that "-t ''" (one empty
    line) stays distinguishable from "--from empty-file" (zero lines).
    """
    has_bom = existing.startswith(BOM)
    is_empty = len(existing) == 0

    # 非空文件上，--bom add/strip 无法在 EOF 处实现，必须报错而不是写坏文件
    if not is_empty:
        if bom_policy == "add" and not has_bom:
            raise BomImpossible("add BOM on non-empty append")
        if bom_policy == "strip" and has_bom:
            raise BomImpossible("strip BOM on non-empty append")

    lines = decode_lines(split_lines(existing, True), enc)
    master = dominant_eol(lines)
    if eol_policy == "crlf":
        master = "crlf"
    elif eol_policy == "lf":
        master = "lf"
    needs_fixup = len(existing) > 0 and not existing.endswith(b"\n")
    if new_lines is None:
        new_lines = [s for s, _ in decode_lines(split_lines(payload, True), enc)]
    else:
        new_lines = [(s, "") for s, _ in new_lines]

    head = existing
    if needs_fixup and new_lines:
        sep = b"\r\n" if master == "crlf" else b"\n"
        head = existing + sep
    body = []
    for s, _ in encode_lines(new_lines, enc):
        body.append(s)
        body.append(b"\r\n" if master == "crlf" else b"\n")
    # BOM 只在空文件上由 append 写入
    pre = BOM if (bom_policy == "add" and is_empty) else b""
    return pre + head + b"".join(body)
