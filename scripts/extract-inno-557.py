#!/usr/bin/env python3
"""Deterministic, installation-free extractor for Inno Setup 5.5.7 (Unicode) installers.

Reads Header0 / Header1 and LZMA1 zlb\\x1a data chunks directly, reverses the
65536-byte block-aware x86 E8/E9 CallInstructionOptimized filter (flags & 0x10),
and verifies SHA-1 on every extracted file.
"""

from __future__ import annotations

import argparse
import hashlib
import lzma
import os
from pathlib import Path
import struct
import sys


SIGNATURE = b"Inno Setup Setup Data (5.5.7) (u)"
OFFSET_TABLE_TAG = b"rDlPtS"
HEADER_LOC_STRUCT = struct.Struct("<IIIQQQ20sQIIH")  # 74 bytes
ENTRY_TAIL_STRUCT = struct.Struct("<iiqh")          # 18 bytes


def read_inno_block(data: bytes, offset: int) -> tuple[bytes, int]:
    """Read and decompress an Inno Setup 5.5.7 CRC-chunked header block."""
    if offset + 9 > len(data):
        raise ValueError(f"Truncated header block header at offset {offset}.")

    _crc, stored_size, is_compressed = struct.unpack_from("<IIB", data, offset)
    raw_end = offset + 9 + stored_size
    if raw_end > len(data):
        raise ValueError(f"Truncated header block payload at offset {offset} (size={stored_size}).")

    raw = data[offset + 9 : raw_end]
    chunks = bytearray()
    pos = 0
    while pos < len(raw):
        if pos + 4 > len(raw):
            raise ValueError(f"Truncated header chunk CRC at offset {offset + 9 + pos}.")
        chunk = raw[pos + 4 : pos + 4 + 4096]
        chunks.extend(chunk)
        pos += 4 + len(chunk)

    payload = bytes(chunks)
    if is_compressed:
        if len(payload) < 5:
            raise ValueError("Compressed Inno header block is smaller than 5-byte LZMA properties.")
        props = payload[:5]
        filters = [lzma._decode_filter_properties(lzma.FILTER_LZMA1, props)]
        payload = lzma.LZMADecompressor(lzma.FORMAT_RAW, filters=filters).decompress(payload[5:])

    return payload, raw_end


def read_utf16_len_string(buf: bytes, offset: int) -> tuple[str, int]:
    """Read an Inno Setup Unicode (uint32 byte_len + UTF-16LE bytes) string."""
    if offset + 4 > len(buf):
        raise ValueError(f"Unexpected end of Header0 reading string length at {offset}.")
    byte_len = struct.unpack_from("<I", buf, offset)[0]
    end = offset + 4 + byte_len
    if byte_len > len(buf) or end > len(buf):
        raise ValueError(f"Invalid Header0 string byte_len={byte_len} at {offset}.")
    text = buf[offset + 4 : end].decode("utf-16le")
    return text, end


def find_first_file_entry_offset(h0: bytes) -> int:
    """Locate the first TSetupFileEntry (empty SourceFilename + {app}\\...) dynamically."""
    app_prefix = "{app}\\".encode("utf-16le")
    search_start = min(10000, len(h0))
    pos = search_start
    while True:
        idx = h0.find(app_prefix, pos)
        if idx == -1:
            raise ValueError("Could not locate first '{app}\\' TSetupFileEntry in Header0.")
        if idx >= 8:
            src_len, dest_len = struct.unpack_from("<II", h0, idx - 8)
            if src_len == 0 and len(app_prefix) <= dest_len <= 1024 and dest_len % 2 == 0:
                return idx - 8
        pos = idx + 2


def parse_file_entries(h0: bytes) -> list[tuple[str, int]]:
    """Parse TSetupFileEntry records from Header0 -> [(DestName, LocationEntry), ...]."""
    p = find_first_file_entry_offset(h0)
    entries: list[tuple[str, int]] = []

    while p + 40 <= len(h0):
        src_name, p1 = read_utf16_len_string(h0, p)
        if src_name != "":
            break

        dest_name, cur = read_utf16_len_string(h0, p1)
        if not dest_name.startswith("{"):
            break

        # InstallFontName, StrongAssemblyName, Components, Tasks, Languages, Check, AfterInstall, BeforeInstall
        for _ in range(8):
            _, cur = read_utf16_len_string(h0, cur)

        # MinVersion (10 bytes) + OnlyBelowVersion (10 bytes) = 20 bytes
        version_end = cur + 20
        if version_end + ENTRY_TAIL_STRUCT.size + 5 > len(h0):
            break

        loc_idx, _attrs, _ext_size, _perm_idx = ENTRY_TAIL_STRUCT.unpack_from(h0, version_end)
        # 5 remaining tail bytes: Options set (4B) + FileType (1B)
        p = version_end + ENTRY_TAIL_STRUCT.size + 5
        entries.append((dest_name, loc_idx))

    if not entries:
        raise ValueError("No TSetupFileEntry records parsed from Header0.")

    return entries


def decode_call_instructions_inno557(buf: bytes) -> bytes:
    """Reverse Inno Setup 5.3.9+ / 5.5.7 65536-byte block-aware x86 E8/E9 filter."""
    size = len(buf)
    if size < 5:
        return buf

    out = bytearray(buf)
    pos_base = 0
    while pos_base < size:
        block_end = min(pos_base + 65536, size)
        i = pos_base
        limit = block_end - 4
        while i < limit:
            op = out[i]
            if op == 0xE8 or op == 0xE9:
                i += 1
                if out[i + 3] == 0x00 or out[i + 3] == 0xFF:
                    addr = (i + 4) & 0x00FFFFFF
                    rel = out[i] | (out[i + 1] << 8) | (out[i + 2] << 16)
                    rel = (rel - addr) & 0xFFFFFFFF
                    if rel & 0x00800000:
                        out[i + 3] = (~out[i + 3]) & 0xFF
                    out[i] = rel & 0xFF
                    out[i + 1] = (rel >> 8) & 0xFF
                    out[i + 2] = (rel >> 16) & 0xFF
                i += 4
            else:
                i += 1
        pos_base = block_end
    return bytes(out)


def find_data_base(data: bytes) -> int:
    """Locate SetupLdr offset table (rDlPtS) and return offset1 (zlb\\x1a data base)."""
    tp = data.find(OFFSET_TABLE_TAG)
    if tp == -1 or tp + 40 > len(data):
        raise ValueError("Could not locate Inno Setup SetupLdr offset table (rDlPtS).")
    _id, _ver, _total_size, _offset_exe, _uncomp_size, _crc, _offset0, offset1 = struct.unpack_from("<12sIIIIIII", data, tp)
    if data[offset1 : offset1 + 4] != b"zlb\x1a":
        raise ValueError(f"Expected zlb\\x1a stream at offset1={offset1}, found {data[offset1:offset1+4]!r}.")
    return offset1


def extract_installer(installer_path: Path, output_dir: Path) -> tuple[int, int]:
    data = installer_path.read_bytes()

    sig_pos = data.rfind(SIGNATURE)
    if sig_pos == -1:
        raise ValueError(f"Unsupported installer: signature {SIGNATURE!r} not found.")

    data_base = find_data_base(data)
    h0, h1_offset = read_inno_block(data, sig_pos + 64)
    h1, _ = read_inno_block(data, h1_offset)

    if len(h1) % HEADER_LOC_STRUCT.size != 0:
        raise ValueError(f"Unexpected Header1 size {len(h1)} (not divisible by {HEADER_LOC_STRUCT.size}).")

    locations = [
        HEADER_LOC_STRUCT.unpack_from(h1, idx * HEADER_LOC_STRUCT.size)
        for idx in range(len(h1) // HEADER_LOC_STRUCT.size)
    ]
    file_entries = parse_file_entries(h0)

    output_dir.mkdir(parents=True, exist_ok=True)
    resolved_root = output_dir.resolve()

    chunk_cache: dict[tuple[int, int], bytes] = {}
    extracted_count = 0
    verified_locs: set[int] = set()

    for dest_name, loc_idx in file_entries:
        if loc_idx < 0 or loc_idx >= len(locations):
            continue
        if not dest_name.startswith("{app}\\"):
            continue

        rel_str = dest_name[len("{app}\\") :]
        rel_parts = [part for part in rel_str.replace("/", "\\").split("\\") if part]
        if not rel_parts or any(part in (".", "..") for part in rel_parts):
            raise ValueError(f"Unsafe relative output path in installer: {dest_name!r}")

        target_path = (resolved_root.joinpath(*rel_parts)).resolve()
        if not target_path.is_relative_to(resolved_root):
            raise ValueError(f"Path traversal detected for {dest_name!r} -> {target_path}")

        _first_s, _last_s, start_off, chunk_sub_off, orig_size, comp_size, sha1_exp, _ts, _vms, _vls, flags = locations[loc_idx]

        cache_key = (start_off, comp_size)
        raw_chunk = chunk_cache.get(cache_key)
        if raw_chunk is None:
            zoff = data_base + start_off
            if data[zoff : zoff + 4] != b"zlb\x1a":
                raise ValueError(f"Missing zlb\\x1a magic for LocationEntry {loc_idx} at {zoff}.")
            chunk = data[zoff + 4 : zoff + 4 + comp_size]
            if len(chunk) < 5:
                raise ValueError(f"Truncated LZMA chunk for LocationEntry {loc_idx}.")
            filters = [lzma._decode_filter_properties(lzma.FILTER_LZMA1, chunk[:5])]
            raw_chunk = lzma.LZMADecompressor(lzma.FORMAT_RAW, filters=filters).decompress(chunk[5:])
            chunk_cache.clear()
            chunk_cache[cache_key] = raw_chunk

        file_bytes = raw_chunk[chunk_sub_off : chunk_sub_off + orig_size]
        if len(file_bytes) != orig_size:
            raise ValueError(
                f"Decompressed size mismatch for {dest_name}: expected {orig_size}, got {len(file_bytes)}."
            )

        if flags & 0x10:
            file_bytes = decode_call_instructions_inno557(file_bytes)

        actual_sha1 = hashlib.sha1(file_bytes).digest()
        if actual_sha1 != sha1_exp:
            raise ValueError(
                f"SHA-1 mismatch for {dest_name} (loc={loc_idx}): "
                f"expected {sha1_exp.hex()}, actual {actual_sha1.hex()}."
            )

        target_path.parent.mkdir(parents=True, exist_ok=True)
        target_path.write_bytes(file_bytes)
        extracted_count += 1
        verified_locs.add(loc_idx)

    return extracted_count, len(verified_locs)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Extract and SHA-1 verify Inno Setup 5.5.7 Unicode installer.")
    parser.add_argument("--installer", required=True, type=Path, help="Path to setup .exe")
    parser.add_argument("--output", required=True, type=Path, help="Destination directory")
    args = parser.parse_args(argv)

    if not args.installer.is_file():
        print(f"ERROR: Installer file not found: '{args.installer}'", file=sys.stderr)
        return 1

    try:
        extracted_count, unique_locs = extract_installer(args.installer, args.output)
    except Exception as exc:
        print(f"ERROR: Inno extraction failed: {exc}", file=sys.stderr)
        return 1

    print(f"Extracted {extracted_count} file entries ({unique_locs} unique location records), all SHA-1 verified.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
