#!/usr/bin/env python3
"""Large-scale compile, load, and package-size benchmark suite for RilsForUnity.

Generates deterministic, realistic synthetic Rils workspaces across configurable
effective-LOC (eLOC) tiers in both:
  - `multi`: realistic 3-layer multi-crate DAG (Core -> Shared Systems -> Feature Crates)
  - `single`: extreme monolithic single-crate baseline

Executes each benchmark phase in an isolated worker subprocess calling the exact
same `rils_capi.dll` + merged Unity host manifest (`host.rilshm`) used by
RilsForUnity, ensuring clean process-level Peak RSS measurements and timeout
protection.

Generated workspaces, caches, and reports are stored under `Tools/.local/scale-bench/`
(ignored by Git).
"""

from __future__ import annotations

import argparse
import csv
import ctypes
import hashlib
import json
import math
import os
import platform
import queue
import re
import shutil
import struct
import subprocess
import sys
import threading
import time
import zlib
from dataclasses import asdict, dataclass, field
from datetime import datetime
from pathlib import Path
from typing import Any


TOOLS_DIR = Path(__file__).resolve().parent
PROJECT_DIR = TOOLS_DIR.parent
DEFAULT_OUTPUT_DIR = TOOLS_DIR / ".local" / "scale-bench"
DEFAULT_TIERS = "1w,5w,10w,20w,45w,70w,100w"
BUILTIN_RILS_CRATE = (
    PROJECT_DIR
    / "Packages"
    / "com.rils-lang.rils-for-unity"
    / "Runtime"
    / "Rils"
)
PACKAGE_DLL = (
    PROJECT_DIR
    / "Packages"
    / "com.rils-lang.rils-for-unity"
    / "Runtime"
    / "Rils.CSharp"
    / "Internal"
    / "x86_64"
    / "rils_capi.dll"
)
LOCAL_FALLBACK_DLL = TOOLS_DIR / ".local" / "rils-bin" / "rils_capi.dll"
DEFAULT_HOST_MANIFEST = PROJECT_DIR / "Library" / "RilsBuild" / "host.rilshm"

# Match RilsEditorCompilerSession.WorkerStackBytes (8 MB on Windows)
WORKER_STACK_BYTES = 8 * 1024 * 1024

# Target effective lines of code per generated `.rils` file (~200 total lines, ~7 KB)
TARGET_ELOC_PER_FILE = 150


# ---------------------------------------------------------------------------
# Process memory measurement (Windows psapi.dll)
# ---------------------------------------------------------------------------

class _ProcessMemoryCounters(ctypes.Structure):
    _fields_ = [
        ("cb", ctypes.c_uint32),
        ("PageFaultCount", ctypes.c_uint32),
        ("PeakWorkingSetSize", ctypes.c_size_t),
        ("WorkingSetSize", ctypes.c_size_t),
        ("QuotaPeakPagedPoolUsage", ctypes.c_size_t),
        ("QuotaPagedPoolUsage", ctypes.c_size_t),
        ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t),
        ("QuotaNonPagedPoolUsage", ctypes.c_size_t),
        ("PagefileUsage", ctypes.c_size_t),
        ("PeakPagefileUsage", ctypes.c_size_t),
    ]


def get_process_memory_mb() -> tuple[float, float]:
    """Return `(current_working_set_mb, peak_working_set_mb)` for this process."""
    if os.name == "nt":
        k32 = ctypes.WinDLL("kernel32", use_last_error=True)
        psapi = ctypes.WinDLL("psapi", use_last_error=True)
        k32.GetCurrentProcess.argtypes = []
        k32.GetCurrentProcess.restype = ctypes.c_void_p
        psapi.GetProcessMemoryInfo.argtypes = [
            ctypes.c_void_p,
            ctypes.POINTER(_ProcessMemoryCounters),
            ctypes.c_uint32,
        ]
        psapi.GetProcessMemoryInfo.restype = ctypes.c_int

        counters = _ProcessMemoryCounters()
        counters.cb = ctypes.sizeof(_ProcessMemoryCounters)
        handle = k32.GetCurrentProcess()
        ok = psapi.GetProcessMemoryInfo(handle, ctypes.byref(counters), counters.cb)
        if ok:
            return (
                counters.WorkingSetSize / (1024.0 * 1024.0),
                counters.PeakWorkingSetSize / (1024.0 * 1024.0),
            )
    return (0.0, 0.0)


# ---------------------------------------------------------------------------
# Direct `rils_capi.dll` ctypes binding
# ---------------------------------------------------------------------------

class NativeSlice(ctypes.Structure):
    _fields_ = [
        ("data", ctypes.c_void_p),
        ("length", ctypes.c_size_t),
    ]


class NativePassOptions(ctypes.Structure):
    _fields_ = [
        ("generic_policy", ctypes.c_uint8),
        ("enable_inline", ctypes.c_uint8),
        ("defer_host_link_validation", ctypes.c_uint8),
        ("disable_host_read_opt", ctypes.c_uint8),
        ("disable_host_const_arg_opt", ctypes.c_uint8),
        ("disable_host_call_fusion", ctypes.c_uint8),
        ("reserved3", ctypes.c_uint8),
        ("reserved4", ctypes.c_uint8),
    ]


class NativeHostParameter(ctypes.Structure):
    _fields_ = [
        ("logical_type", NativeSlice),
        ("transport_tag", ctypes.c_uint32),
        ("reserved", ctypes.c_uint32),
    ]


RILS_VALUE_F32 = 14
RILS_VALUE_HOST_HANDLE = 17
GENERIC_PREFER_TYPE_ERASED = 0
GENERIC_FORCE_MONOMORPHIZED = 1


def _pin_bytes(data: bytes) -> tuple[Any, NativeSlice]:
    """Create a NUL-safe pinned C buffer and NativeSlice for arbitrary bytes."""
    if not data:
        return None, NativeSlice(None, 0)
    buf = ctypes.create_string_buffer(data, len(data))
    return buf, NativeSlice(ctypes.addressof(buf), len(data))


class NativeValue(ctypes.Structure):
    _fields_ = [
        ("tag", ctypes.c_uint32),
        ("reserved", ctypes.c_uint32),
        ("low", ctypes.c_uint64),
        ("high", ctypes.c_uint64),
    ]


HOST_DISPATCHER_CFUNC = ctypes.CFUNCTYPE(
    ctypes.c_int32,
    ctypes.c_void_p,
    ctypes.c_uint64,
    ctypes.POINTER(NativeValue),
    ctypes.c_size_t,
    ctypes.POINTER(NativeValue),
    ctypes.POINTER(NativeSlice),
)


@HOST_DISPATCHER_CFUNC
def _noop_host_dispatcher(_ud, _fn_id, _args, _arg_count, out_val, _out_err) -> int:
    if out_val:
        out_val.contents.tag = 0
        out_val.contents.reserved = 0
        out_val.contents.low = 0
        out_val.contents.high = 0
    return 0


class RilsNativeError(RuntimeError):
    pass


class RilsCapi:
    """Thin ctypes binding to `rils_capi.dll` matching `NativeMethods.g.cs`."""

    def __init__(self, dll_path: Path) -> None:
        self.dll_path = dll_path
        lib = ctypes.CDLL(str(dll_path))
        self.lib = lib

        u64 = ctypes.c_uint64
        u32 = ctypes.c_uint32
        i32 = ctypes.c_int32
        sz = ctypes.c_size_t
        vp = ctypes.c_void_p

        def bind(name: str, argtypes: list[Any], restype: Any) -> Any:
            fn = getattr(lib, name)
            fn.argtypes = argtypes
            fn.restype = restype
            return fn

        self.abi_version = bind("rils_abi_version", [], u32)
        self.runtime_create = bind("rils_runtime_create", [], u64)
        self.runtime_destroy = bind("rils_runtime_destroy", [u64], i32)
        self.runtime_set_pass_options = bind(
            "rils_runtime_set_pass_options",
            [u64, ctypes.POINTER(NativePassOptions)],
            i32,
        )
        self.runtime_allow_standard_library = bind(
            "rils_runtime_allow_standard_library", [u64], i32
        )
        self.runtime_allow_capability = bind(
            "rils_runtime_allow_capability", [u64, NativeSlice], i32
        )
        self.runtime_register_host_manifest = bind(
            "rils_runtime_register_host_manifest", [u64, NativeSlice], i32
        )
        self.runtime_set_host_dispatcher = bind(
            "rils_runtime_set_host_dispatcher",
            [u64, HOST_DISPATCHER_CFUNC, vp],
            i32,
        )
        self.runtime_freeze_host_registry = bind(
            "rils_runtime_freeze_host_registry", [u64], i32
        )

        self.module_compile_dynamic_crate_cached = bind(
            "rils_module_compile_dynamic_crate_cached",
            [u64, NativeSlice, NativeSlice, ctypes.POINTER(u64)],
            i32,
        )
        self.module_load_bytecode = bind(
            "rils_module_load_bytecode",
            [u64, NativeSlice, ctypes.POINTER(u64)],
            i32,
        )
        self.module_validate_host = bind(
            "rils_module_validate_host", [u64, u64], i32
        )
        self.module_bytecode_size = bind(
            "rils_module_bytecode_size", [u64, u64, ctypes.POINTER(sz)], i32
        )
        self.module_write_bytecode = bind(
            "rils_module_write_bytecode",
            [u64, u64, vp, sz, ctypes.POINTER(sz)],
            i32,
        )
        self.module_stripped_bytecode_size = bind(
            "rils_module_stripped_bytecode_size",
            [u64, u64, ctypes.POINTER(sz)],
            i32,
        )
        self.module_write_stripped_bytecode = bind(
            "rils_module_write_stripped_bytecode",
            [u64, u64, vp, sz, ctypes.POINTER(sz)],
            i32,
        )
        self.module_trait_implementation_count = bind(
            "rils_module_trait_implementation_count",
            [u64, u64, NativeSlice, NativeSlice, ctypes.POINTER(sz)],
            i32,
        )
        self.module_trait_implementation_name_size = bind(
            "rils_module_trait_implementation_name_size",
            [u64, u64, NativeSlice, NativeSlice, sz, ctypes.POINTER(sz)],
            i32,
        )
        self.module_write_trait_implementation_name = bind(
            "rils_module_write_trait_implementation_name",
            [u64, u64, NativeSlice, NativeSlice, sz, vp, sz, ctypes.POINTER(sz)],
            i32,
        )
        self.module_destroy = bind("rils_module_destroy", [u64, u64], i32)

        self.instance_create_session = bind(
            "rils_instance_create_session", [u64, ctypes.POINTER(u64)], i32
        )
        self.instance_load_module = bind(
            "rils_instance_load_module",
            [u64, u64, u64, ctypes.POINTER(u32)],
            i32,
        )
        self.instance_destroy = bind("rils_instance_destroy", [u64, u64], i32)

        self.script_value_create_default = bind(
            "rils_script_value_create_default",
            [u64, u64, NativeSlice, ctypes.POINTER(u64)],
            i32,
        )
        self.script_value_destroy = bind(
            "rils_script_value_destroy", [u64, u64], i32
        )
        self.trait_method_resolve = bind(
            "rils_trait_method_resolve",
            [
                u64,
                u64,
                NativeSlice,
                NativeSlice,
                NativeSlice,
                ctypes.POINTER(NativeHostParameter),
                sz,
                ctypes.POINTER(u64),
            ],
            i32,
        )

        self.last_error_code = bind("rils_last_error_code", [], i32)
        self.last_error_message = bind("rils_last_error_message", [], NativeSlice)
        self.last_error_source_name = bind(
            "rils_last_error_source_name", [], NativeSlice
        )

    def _read_slice_str(self, sl: NativeSlice) -> str:
        if not sl.data or sl.length == 0:
            return ""
        return ctypes.string_at(sl.data, sl.length).decode("utf-8", errors="replace")

    def check(self, status: int, context: str = "") -> None:
        if status == 0:
            return
        msg = self._read_slice_str(self.last_error_message())
        src = self._read_slice_str(self.last_error_source_name())
        prefix = f"[{context}] " if context else ""
        src_part = f" ({src})" if src else ""
        raise RilsNativeError(f"{prefix}status={status}{src_part}: {msg}")


class RilsNativeRuntime:
    """Thread-pinned RilsRuntime configured with the merged Unity host manifest."""

    def __init__(
        self,
        capi: RilsCapi,
        host_manifest: bytes,
        capabilities: list[str],
        generic_policy: int = GENERIC_PREFER_TYPE_ERASED,
        enable_inline: bool = True,
        defer_host_link_validation: bool = True,
    ) -> None:
        self.capi = capi
        self.handle = capi.runtime_create()
        if not self.handle:
            raise RilsNativeError("rils_runtime_create returned 0")
        try:
            capi.check(capi.runtime_allow_standard_library(self.handle), "allow_std")
            if host_manifest:
                buf, sl = _pin_bytes(host_manifest)
                capi.check(
                    capi.runtime_register_host_manifest(self.handle, sl),
                    "register_host_manifest",
                )
                del buf
                for cap in capabilities:
                    cbuf, csl = _pin_bytes(cap.encode("utf-8"))
                    capi.check(
                        capi.runtime_allow_capability(self.handle, csl),
                        f"allow_cap:{cap}",
                    )
                    del cbuf
                capi.check(
                    capi.runtime_set_host_dispatcher(
                        self.handle, _noop_host_dispatcher, None
                    ),
                    "set_host_dispatcher",
                )
                capi.check(
                    capi.runtime_freeze_host_registry(self.handle),
                    "freeze_host_registry",
                )
            opts = NativePassOptions(
                generic_policy=generic_policy,
                enable_inline=1 if enable_inline else 0,
                defer_host_link_validation=1 if defer_host_link_validation else 0,
            )
            capi.check(
                capi.runtime_set_pass_options(self.handle, ctypes.byref(opts)),
                "set_pass_options",
            )
        except Exception:
            capi.runtime_destroy(self.handle)
            self.handle = 0
            raise

    def close(self) -> None:
        if self.handle:
            self.capi.runtime_destroy(self.handle)
            self.handle = 0

    def compile_dynamic_crate_cached(self, entry_path: Path, cache_dir: Path | None) -> int:
        pbuf, psl = _pin_bytes(str(entry_path.resolve()).encode("utf-8"))
        cbuf, csl = _pin_bytes(
            str(cache_dir.resolve()).encode("utf-8") if cache_dir else b""
        )
        out_mod = ctypes.c_uint64(0)
        self.capi.check(
            self.capi.module_compile_dynamic_crate_cached(
                self.handle, psl, csl, ctypes.byref(out_mod)
            ),
            f"compile:{entry_path.name}",
        )
        del pbuf, cbuf
        return int(out_mod.value)

    def get_bytecode(self, mod: int, stripped: bool = False) -> bytes:
        size = ctypes.c_size_t(0)
        if stripped:
            self.capi.check(
                self.capi.module_stripped_bytecode_size(
                    self.handle, mod, ctypes.byref(size)
                ),
                "stripped_size",
            )
        else:
            self.capi.check(
                self.capi.module_bytecode_size(self.handle, mod, ctypes.byref(size)),
                "bytecode_size",
            )
        n = int(size.value)
        buf = ctypes.create_string_buffer(n)
        written = ctypes.c_size_t(0)
        if stripped:
            self.capi.check(
                self.capi.module_write_stripped_bytecode(
                    self.handle,
                    mod,
                    ctypes.addressof(buf),
                    n,
                    ctypes.byref(written),
                ),
                "write_stripped",
            )
        else:
            self.capi.check(
                self.capi.module_write_bytecode(
                    self.handle,
                    mod,
                    ctypes.addressof(buf),
                    n,
                    ctypes.byref(written),
                ),
                "write_bytecode",
            )
        return buf.raw[: int(written.value)]

    def get_trait_implementations(self, mod: int, trait_name: str) -> list[str]:
        tbuf, tsl = _pin_bytes(trait_name.encode("utf-8"))
        sbuf, ssl = _pin_bytes(b"")
        count = ctypes.c_size_t(0)
        self.capi.check(
            self.capi.module_trait_implementation_count(
                self.handle, mod, tsl, ssl, ctypes.byref(count)
            ),
            "trait_impl_count",
        )
        names: list[str] = []
        for idx in range(int(count.value)):
            sz = ctypes.c_size_t(0)
            self.capi.check(
                self.capi.module_trait_implementation_name_size(
                    self.handle, mod, tsl, ssl, idx, ctypes.byref(sz)
                ),
                "trait_impl_name_size",
            )
            n = int(sz.value)
            nbuf = ctypes.create_string_buffer(n)
            written = ctypes.c_size_t(0)
            self.capi.check(
                self.capi.module_write_trait_implementation_name(
                    self.handle,
                    mod,
                    tsl,
                    ssl,
                    idx,
                    ctypes.addressof(nbuf),
                    n,
                    ctypes.byref(written),
                ),
                "trait_impl_name_write",
            )
            names.append(nbuf.raw[: int(written.value)].decode("utf-8"))
        del tbuf, sbuf
        return names

    def destroy_module(self, mod: int) -> None:
        self.capi.check(self.capi.module_destroy(self.handle, mod), "module_destroy")

    def load_bytecode(self, data: bytes) -> int:
        buf, sl = _pin_bytes(data)
        out_mod = ctypes.c_uint64(0)
        self.capi.check(
            self.capi.module_load_bytecode(self.handle, sl, ctypes.byref(out_mod)),
            "load_bytecode",
        )
        del buf
        return int(out_mod.value)

    def validate_host(self, mod: int) -> None:
        self.capi.check(
            self.capi.module_validate_host(self.handle, mod), "validate_host"
        )

    def create_session(self) -> int:
        out_inst = ctypes.c_uint64(0)
        self.capi.check(
            self.capi.instance_create_session(self.handle, ctypes.byref(out_inst)),
            "create_session",
        )
        return int(out_inst.value)

    def load_module(self, inst: int, mod: int) -> bool:
        loaded = ctypes.c_uint32(0)
        self.capi.check(
            self.capi.instance_load_module(
                self.handle, inst, mod, ctypes.byref(loaded)
            ),
            "load_module",
        )
        return bool(loaded.value)

    def destroy_instance(self, inst: int) -> None:
        self.capi.check(
            self.capi.instance_destroy(self.handle, inst), "instance_destroy"
        )

    def create_default_script_value(self, inst: int, target: str) -> int:
        buf, sl = _pin_bytes(target.encode("utf-8"))
        out_val = ctypes.c_uint64(0)
        self.capi.check(
            self.capi.script_value_create_default(
                self.handle, inst, sl, ctypes.byref(out_val)
            ),
            f"create_default:{target}",
        )
        del buf
        return int(out_val.value)

    def destroy_script_value(self, val: int) -> None:
        self.capi.check(
            self.capi.script_value_destroy(self.handle, val), "script_value_destroy"
        )

    def resolve_update_method(self, inst: int, target: str) -> int:
        tbuf, tsl = _pin_bytes(target.encode("utf-8"))
        trbuf, trsl = _pin_bytes(b"RilsBehaviour")
        mbuf, msl = _pin_bytes(b"update")
        gbuf, gsl = _pin_bytes(b"unity_engine::GameObject")
        fbuf, fsl = _pin_bytes(b"")
        params = (NativeHostParameter * 2)(
            NativeHostParameter(gsl, RILS_VALUE_HOST_HANDLE, 0),
            NativeHostParameter(fsl, RILS_VALUE_F32, 0),
        )
        out_method = ctypes.c_uint64(0)
        status = self.capi.trait_method_resolve(
            self.handle,
            inst,
            tsl,
            trsl,
            msl,
            params,
            2,
            ctypes.byref(out_method),
        )
        del tbuf, trbuf, mbuf, gbuf, fbuf
        return int(out_method.value) if status == 0 else 0


# ---------------------------------------------------------------------------
# Sharded worker pool (mirrors RilsEditorCompilerSession)
# ---------------------------------------------------------------------------

class CompilerWorkerPool:
    """Thread-pinned worker shards with 8 MB Windows stacks and warm in-memory caches."""

    def __init__(
        self,
        capi: RilsCapi,
        host_manifest: bytes,
        capabilities: list[str],
        num_workers: int,
        generic_policy: int = GENERIC_PREFER_TYPE_ERASED,
        recycle_per_crate: bool = False,
    ) -> None:
        self.capi = capi
        self.host_manifest = host_manifest
        self.capabilities = capabilities
        self.num_workers = max(1, num_workers)
        self.generic_policy = generic_policy
        self.recycle_per_crate = recycle_per_crate
        self._shard_by_key: dict[str, int] = {}
        self._next_shard = 0
        self._queues: list[queue.Queue[Any]] = []
        self._threads: list[threading.Thread] = []

        prev_stack = threading.stack_size(WORKER_STACK_BYTES)
        try:
            for idx in range(self.num_workers):
                q: queue.Queue[Any] = queue.Queue()
                t = threading.Thread(
                    target=self._worker_loop,
                    args=(idx, q),
                    name=f"RilsBenchWorker-{idx}",
                    daemon=True,
                )
                t.start()
                self._queues.append(q)
                self._threads.append(t)
        finally:
            threading.stack_size(prev_stack)

    def _worker_loop(self, _idx: int, q: queue.Queue[Any]) -> None:
        rt: RilsNativeRuntime | None = None
        try:
            while True:
                item = q.get()
                if item is None:
                    break
                entry_path, cache_dir, capture_bytes, done_ev, result_box = item
                t0 = time.perf_counter()
                try:
                    if rt is None:
                        rt = RilsNativeRuntime(
                            self.capi,
                            self.host_manifest,
                            self.capabilities,
                            generic_policy=self.generic_policy,
                        )
                    mod = rt.compile_dynamic_crate_cached(entry_path, cache_dir)
                    try:
                        editor_bytes = rt.get_bytecode(mod, stripped=False) if capture_bytes else b""
                        player_bytes = rt.get_bytecode(mod, stripped=True) if capture_bytes else b""
                        behaviours = rt.get_trait_implementations(mod, "RilsBehaviour") if capture_bytes else []
                    finally:
                        rt.destroy_module(mod)
                    result_box["ok"] = True
                    result_box["editor_bytes"] = editor_bytes
                    result_box["player_bytes"] = player_bytes
                    result_box["behaviours"] = behaviours
                    result_box["ms"] = (time.perf_counter() - t0) * 1000.0
                    if self.recycle_per_crate and rt is not None:
                        rt.close()
                        rt = None
                except Exception as exc:
                    result_box["ok"] = False
                    result_box["error"] = str(exc)
                    result_box["ms"] = (time.perf_counter() - t0) * 1000.0
                    if self.recycle_per_crate and rt is not None:
                        rt.close()
                        rt = None
                finally:
                    done_ev.set()
        finally:
            if rt is not None:
                rt.close()

    def _pick_shard(self, key: str) -> int:
        shard = self._shard_by_key.get(key)
        if shard is None:
            shard = self._next_shard % self.num_workers
            self._next_shard += 1
            self._shard_by_key[key] = shard
        return shard

    def compile_batch(
        self,
        jobs: list[tuple[str, Path]],
        cache_dir: Path | None,
        capture_bytes: bool = True,
    ) -> dict[str, dict[str, Any]]:
        """Compile a batch of `(crate_name, entry_path)` in parallel across deterministic shards."""
        pending: list[tuple[str, threading.Event, dict[str, Any]]] = []
        for crate_name, entry_path in jobs:
            shard = self._pick_shard(crate_name)
            ev = threading.Event()
            box: dict[str, Any] = {}
            self._queues[shard].put((entry_path, cache_dir, capture_bytes, ev, box))
            pending.append((crate_name, ev, box))

        out: dict[str, dict[str, Any]] = {}
        for crate_name, ev, box in pending:
            ev.wait()
            if not box.get("ok"):
                raise RuntimeError(
                    f"Compilation failed for crate '{crate_name}': {box.get('error')}"
                )
            out[crate_name] = box
        return out

    def close(self) -> None:
        for q in self._queues:
            q.put(None)
        for t in self._threads:
            t.join(timeout=10.0)


# ---------------------------------------------------------------------------
# Chunk-deduplicated Deflate archive (mirrors RilsArtifactArchive `.rilspak`)
# ---------------------------------------------------------------------------

CHUNK_SIZE = 4096  # Matches RilsArtifactArchive ~4 KB average chunk size


def pack_rilspak(
    entries: list[tuple[str, bytes]],
    out_path: Path,
) -> dict[str, Any]:
    """Write a chunk-deduplicated Deflate `.rilspak` archive and return stats."""
    t0 = time.perf_counter()
    chunk_index_by_hash: dict[bytes, int] = {}
    unique_chunks: list[tuple[int, bool, bytes]] = []  # (raw_len, is_compressed, payload)
    entry_records: list[tuple[str, int, list[int]]] = []

    raw_bytes = 0
    dedup_uncompressed_bytes = 0
    total_chunk_refs = 0

    for key, data in entries:
        raw_bytes += len(data)
        mv = memoryview(data)
        refs: list[int] = []
        for offset in range(0, len(data), CHUNK_SIZE):
            chunk = mv[offset : offset + CHUNK_SIZE]
            digest = hashlib.sha256(chunk).digest()
            idx = chunk_index_by_hash.get(digest)
            if idx is None:
                cobj = zlib.compressobj(level=6, method=zlib.DEFLATED, wbits=-15)
                compressed = cobj.compress(chunk) + cobj.flush()
                if len(compressed) < len(chunk):
                    stored = (len(chunk), True, compressed)
                else:
                    stored = (len(chunk), False, bytes(chunk))
                idx = len(unique_chunks)
                chunk_index_by_hash[digest] = idx
                unique_chunks.append(stored)
                dedup_uncompressed_bytes += len(chunk)
            refs.append(idx)
            total_chunk_refs += 1
        entry_records.append((key, len(data), refs))

    # Serialize binary archive matching RilsArtifactArchive structure
    out_path.parent.mkdir(parents=True, exist_ok=True)
    with out_path.open("wb") as fp:
        fp.write(b"RILSPK01")
        fp.write(struct.pack("<II", len(unique_chunks), len(entry_records)))
        for raw_len, is_comp, payload in unique_chunks:
            fp.write(struct.pack("<IBI", raw_len, 1 if is_comp else 0, len(payload)))
            fp.write(payload)
        for key, total_len, refs in entry_records:
            kb = key.encode("utf-8")
            fp.write(struct.pack("<HII", len(kb), total_len, len(refs)))
            fp.write(kb)
            if refs:
                fp.write(struct.pack(f"<{len(refs)}I", *refs))

    pack_ms = (time.perf_counter() - t0) * 1000.0
    archive_bytes = out_path.stat().st_size

    # Also measure whole-stream Deflate (lower bound when shipped inside compressed APK/IPA)
    c_whole = zlib.compressobj(level=6, method=zlib.DEFLATED, wbits=-15)
    whole_chunks = [c_whole.compress(data) for _, data in entries]
    whole_chunks.append(c_whole.flush())
    whole_deflate_bytes = sum(len(c) for c in whole_chunks)

    return {
        "entry_count": len(entries),
        "raw_bytes": raw_bytes,
        "dedup_uncompressed_bytes": dedup_uncompressed_bytes,
        "unique_chunks": len(unique_chunks),
        "total_chunk_refs": total_chunk_refs,
        "archive_bytes": archive_bytes,
        "whole_deflate_bytes": whole_deflate_bytes,
        "pack_ms": pack_ms,
    }


def unpack_rilspak(
    archive_path: Path,
    selected_keys: set[str] | None = None,
) -> dict[str, bytes]:
    """Read and lazily inflate all or selected entries from a `.rilspak` archive."""
    blob = archive_path.read_bytes()
    mv = memoryview(blob)
    if bytes(mv[:8]) != b"RILSPK01":
        raise RuntimeError(f"Invalid rilspak header: {archive_path}")
    pos = 8
    chunk_count, entry_count = struct.unpack_from("<II", mv, pos)
    pos += 8

    chunk_meta: list[tuple[int, bool, int, int]] = []
    for _ in range(chunk_count):
        raw_len, is_comp, payload_len = struct.unpack_from("<IBI", mv, pos)
        pos += 9
        chunk_meta.append((raw_len, bool(is_comp), pos, payload_len))
        pos += payload_len

    entries_meta: list[tuple[str, int, tuple[int, ...]]] = []
    for _ in range(entry_count):
        key_len, total_len, ref_count = struct.unpack_from("<HII", mv, pos)
        pos += 10
        key = bytes(mv[pos : pos + key_len]).decode("utf-8")
        pos += key_len
        refs = struct.unpack_from(f"<{ref_count}I", mv, pos) if ref_count else ()
        pos += 4 * ref_count
        if selected_keys is None or key in selected_keys:
            entries_meta.append((key, total_len, refs))

    inflated_cache: dict[int, bytes] = {}
    result: dict[str, bytes] = {}
    for key, _total_len, refs in entries_meta:
        parts: list[bytes] = []
        for idx in refs:
            raw = inflated_cache.get(idx)
            if raw is None:
                _rlen, is_comp, offset, plen = chunk_meta[idx]
                payload = mv[offset : offset + plen]
                raw = zlib.decompress(payload, -15) if is_comp else bytes(payload)
                inflated_cache[idx] = raw
            parts.append(raw)
        result[key] = b"".join(parts)
    return result


# ---------------------------------------------------------------------------
# Realistic Synthetic Rils Workspace Generator
# ---------------------------------------------------------------------------

def count_loc(text: str) -> tuple[int, int]:
    """Return `(total_lines, effective_loc)` excluding blank lines and `//` comments."""
    total = 0
    eloc = 0
    for line in text.splitlines():
        total += 1
        stripped = line.strip()
        if not stripped or stripped.startswith("//"):
            continue
        eloc += 1
    return total, eloc


def _rel_path(from_manifest: Path, to_dir: Path) -> str:
    rel = os.path.relpath(to_dir.resolve(), from_manifest.parent.resolve())
    return rel.replace("\\", "/")


def _write_rils_toml(
    manifest_path: Path,
    crate_name: str,
    deps: list[tuple[str, Path, bool]],
) -> None:
    lines = [
        "[project]",
        f'name = "{crate_name}"',
        'src = ["src"]',
        "",
    ]
    for dep_name, dep_dir, prelude in deps:
        rel = _rel_path(manifest_path, dep_dir)
        lines.append(f"[dependencies.{dep_name}]")
        lines.append(f'path = "{rel}"')
        if prelude:
            lines.append("prelude = true")
        lines.append("")
    manifest_path.parent.mkdir(parents=True, exist_ok=True)
    manifest_path.write_text("\n".join(lines), encoding="utf-8", newline="\n")


def _render_core_base_file(edit_salt: int = 0, body_salt: int = 0) -> str:
    """Core types, events, traits, and generic utilities (~150 eLOC)."""
    return f"""// Auto-generated benchmark core foundation module.
use unity_engine::{{GameObject, Vector2, Vector3}};

pub const CORE_MAGIC_SALT: i32 = {1000 + edit_salt};
pub const CORE_MAX_STACKS: i32 = 32;
pub const CORE_EPSILON: f32 = 0.0005;

#[derive(Default, Clone)]
#[unity(serializable)]
pub struct StatBlock {{
    pub max_hp: i32,
    pub attack: i32,
    pub defense: i32,
    pub crit_rate: f32,
    pub move_speed: f32,
    pub tag: string,
}}

#[derive(Default, Clone)]
#[unity(serializable)]
pub struct RewardEntry {{
    pub item_id: i32,
    pub count: i32,
    pub rarity: i32,
    pub weight: f32,
}}

#[derive(Default, Clone)]
pub enum ElementKind {{
    #[default]
    Physical,
    Fire {{ burn_dps: f32 }},
    Frost {{ slow_ratio: f32, duration: f32 }},
    Storm {{ chain_count: i32, bonus_dmg: i32 }},
}}

#[derive(Default, Clone)]
#[unity(event)]
pub struct BenchPulseEvent {{
    pub wave_id: i32,
    pub intensity: f32,
    pub label: string,
    pub origin: Vector3,
    pub source: Option<GameObject>,
}}

#[derive(Default, Clone)]
#[unity(event)]
pub struct BenchCombatEvent {{
    pub attacker_id: i32,
    pub defender_id: i32,
    pub raw_damage: i32,
    pub is_crit: bool,
    pub element: ElementKind,
}}

pub trait ScoreEvaluator {{
    fn eval_score(&self, base_value: i32, scale: f32) -> i32;
    fn category_tag(&self) -> string;
}}

pub fn clamp_i32(value: i32, low: i32, high: i32) -> i32 {{
    if value < low {{
        low
    }} else if value > high {{
        high
    }} else {{
        value
    }}
}}

pub fn clamp_f32(value: f32, low: f32, high: f32) -> f32 {{
    if value < low {{
        low
    }} else if value > high {{
        high
    }} else {{
        value
    }}
}}

pub fn lerp_f32(a: f32, b: f32, t: f32) -> f32 {{
    let u = clamp_f32(t, 0.0, 1.0);
    a + (b - a) * u
}}

pub fn select_generic<T>(pick_first: bool, first: T, second: T) -> T {{
    if pick_first {{
        first
    }} else {{
        second
    }}
}}

pub fn apply_step_fn(value: i32, step: fn(i32) -> i32) -> i32 {{
    let next = step(value);
    if next < 0 {{
        0
    }} else {{
        next
    }}
}}

pub fn compute_element_bonus(element: &ElementKind, base: i32) -> i32 {{
    match element {{
        ElementKind::Physical => base + {4 + body_salt},
        ElementKind::Fire {{ burn_dps }} => {{
            let extra = if *burn_dps > 5.0 {{ 18 }} else {{ 9 }};
            base + extra + 8
        }}
        ElementKind::Frost {{ slow_ratio, duration }} => {{
            let factor = if (*slow_ratio * *duration) > 0.5 {{ 16 }} else {{ 8 }};
            base + factor + 6
        }}
        ElementKind::Storm {{ chain_count, bonus_dmg }} => {{
            base + (*chain_count * 5) + *bonus_dmg
        }}
    }}
}}

pub fn evaluate_stat_power(stat: &StatBlock, level: i32) -> i32 {{
    let lvl = clamp_i32(level, 1, 200);
    let hp_score = stat.max_hp / 5;
    let atk_score = stat.attack * 3;
    let def_score = stat.defense * 2;
    let crit_bonus = if stat.crit_rate > 0.2 {{ 36 }} else {{ 18 }};
    let speed_bonus = if stat.move_speed > 5.5 {{ 24 }} else {{ 12 }};
    let mut total = hp_score + atk_score + def_score + crit_bonus + speed_bonus + CORE_MAGIC_SALT;
    if lvl > 50 {{
        total += (lvl - 50) * 7;
    }} else {{
        total += lvl * 4;
    }}
    total
}}

pub fn blend_position(a: Vector3, b: Vector3, t: f32) -> Vector3 {{
    let u = clamp_f32(t, 0.0, 1.0);
    Vector3::lerp(a, b, u)
}}

pub fn project_plane(v: Vector3, scale: f32) -> Vector2 {{
    Vector2::new(v.x() * scale, v.z() * scale)
}}

pub fn roll_reward_table(seed: i32, entries: &Vec<RewardEntry>) -> i32 {{
    let mut acc = seed + CORE_MAGIC_SALT;
    let mut idx: usize = 0;
    let count = entries.len();
    while idx < count {{
        let item = &entries[idx];
        let weight_pts = if item.weight > 1.0 {{ 14 }} else {{ 6 }};
        if item.rarity >= 3 {{
            acc += item.count * item.rarity * 4 + weight_pts;
        }} else {{
            acc += item.count * 2 + weight_pts;
        }}
        idx += 1;
    }}
    acc
}}

pub fn build_default_stat(id: i32, label: string) -> StatBlock {{
    let crit: f32 = if id % 2 == 0 {{ 0.24 }} else {{ 0.14 }};
    let speed: f32 = if id % 3 == 0 {{ 5.8 }} else {{ 5.1 }};
    StatBlock {{
        max_hp: 1000 + id * 17,
        attack: 80 + (id % 25) * 3,
        defense: 40 + (id % 19) * 2,
        crit_rate: crit,
        move_speed: speed,
        tag: label,
    }}
}}
"""


def _render_core_extra_module(mod_idx: int, core_root_prefix: str) -> str:
    """Additional core utility/table module (~150 eLOC)."""
    k = mod_idx
    return f"""// Auto-generated benchmark core table/helper module #{k}.
use unity_engine::Vector3;
use {core_root_prefix}::{{
    ElementKind, RewardEntry, ScoreEvaluator, StatBlock,
    blend_position, clamp_f32, clamp_i32, compute_element_bonus,
    evaluate_stat_power, select_generic,
}};

#[derive(Default, Clone)]
pub struct CoreProfile{k} {{
    pub profile_id: i32,
    pub tier: i32,
    pub scaling: f32,
    pub stat: StatBlock,
    pub anchor: Vector3,
    pub rewards: Vec<RewardEntry>,
}}

#[derive(Default, Clone)]
pub enum CoreRule{k} {{
    #[default]
    Flat,
    Linear {{ slope: f32, intercept: i32 }},
    Stepped {{ threshold: i32, low_bonus: i32, high_bonus: i32 }},
    Bounded {{ min_val: i32, max_val: i32, weight: f32 }},
}}

impl CoreProfile{k} {{
    pub fn make_seeded(seed: i32) -> CoreProfile{k} {{
        let mut rewards = Vec::new();
        let mut i = 0;
        let mut w: f32 = 0.5;
        while i < 4 {{
            rewards.push(RewardEntry {{
                item_id: {k * 100} + i + seed,
                count: 1 + (i % 3),
                rarity: 1 + ((seed + i) % 5),
                weight: w,
            }});
            w += 0.35;
            i += 1;
        }}
        CoreProfile{k} {{
            profile_id: {k},
            tier: 1 + (seed % 8),
            scaling: {1.0 + (k % 9) * 0.08:.2f}_f32,
            stat: StatBlock {{
                max_hp: 900 + {k % 113} * 11 + seed,
                attack: 65 + {k % 37} * 2,
                defense: 32 + {k % 29},
                crit_rate: {0.08 + (k % 12) * 0.01:.2f}_f32,
                move_speed: {4.8 + (k % 6) * 0.2:.2f}_f32,
                tag: "core_p_{k}".to_string(),
            }},
            anchor: Vector3::new({float(k % 20):.1f}_f32, 0.5_f32, {float(k % 17):.1f}_f32),
            rewards: rewards,
        }}
    }}

    pub fn apply_rule(&self, rule: &CoreRule{k}, input: i32) -> i32 {{
        match rule {{
            CoreRule{k}::Flat => input + self.tier * 3,
            CoreRule{k}::Linear {{ slope, intercept }} => {{
                let mult = if (*slope * self.scaling) > 1.2 {{ 3 }} else {{ 2 }};
                input * mult + *intercept
            }}
            CoreRule{k}::Stepped {{ threshold, low_bonus, high_bonus }} => {{
                if input >= *threshold {{
                    input + *high_bonus + self.tier * 4
                }} else {{
                    input + *low_bonus + self.tier
                }}
            }}
            CoreRule{k}::Bounded {{ min_val, max_val, weight }} => {{
                let raw = if *weight > 1.0 {{ input + 35 }} else {{ input + 15 }};
                clamp_i32(raw, *min_val, *max_val)
            }}
        }}
    }}

    pub fn simulate_curve(&mut self, steps: i32, dt: f32) -> i32 {{
        let mut score = evaluate_stat_power(&self.stat, self.tier * 5);
        let target = Vector3::new(12.0, 1.5, -6.0);
        let mut i = 0;
        let mut t: f32 = 0.0;
        let mut burn: f32 = 4.5;
        let clamped_steps = clamp_i32(steps, 1, 16);
        while i < clamped_steps {{
            self.anchor = blend_position(self.anchor, target, clamp_f32(t, 0.0, 1.0));
            let elem = if i % 3 == 0 {{
                ElementKind::Fire {{ burn_dps: burn }}
            }} else if i % 3 == 1 {{
                ElementKind::Frost {{ slow_ratio: 0.25_f32, duration: 2.0_f32 }}
            }} else {{
                ElementKind::Storm {{ chain_count: 2 + (i % 3), bonus_dmg: 14 }}
            }};
            score += compute_element_bonus(&elem, 10 + i * 2);
            t += dt;
            burn += 1.0;
            i += 1;
        }}
        let pick = select_generic(score > 1500, score, score + 100);
        pick
    }}
}}

impl ScoreEvaluator for CoreProfile{k} {{
    fn eval_score(&self, base_value: i32, scale: f32) -> i32 {{
        let power = evaluate_stat_power(&self.stat, self.tier * 4);
        let scaled = if (scale * self.scaling) > 1.25 {{ base_value + 60 }} else {{ base_value + 25 }};
        let mut bonus = 0;
        let mut i: usize = 0;
        let n = self.rewards.len();
        while i < n {{
            let r = &self.rewards[i];
            bonus += r.count * r.rarity * 3;
            i += 1;
        }}
        power + scaled + bonus
    }}

    fn category_tag(&self) -> string {{
        "core_profile_{k}".to_string()
    }}
}}

pub fn core_compute_{k}(seed: i32, factor: f32) -> i32 {{
    let mut prof = CoreProfile{k}::make_seeded(seed);
    let r1 = CoreRule{k}::Linear {{ slope: factor, intercept: {k % 41} + 7 }};
    let r2 = CoreRule{k}::Stepped {{ threshold: 500, low_bonus: 25, high_bonus: 95 }};
    let s1 = prof.apply_rule(&r1, seed + 120);
    let s2 = prof.apply_rule(&r2, s1);
    let s3 = prof.simulate_curve(3, 0.16);
    let ev = prof.eval_score(s2, factor);
    if ev > s3 {{
        ev - (s3 / 4)
    }} else {{
        s3 + (ev / 5)
    }}
}}
"""


def _render_sys_module(
    sys_idx: int,
    mod_idx: int,
    core_import: str,
    prev_mod_call: str | None,
) -> str:
    """Shared gameplay system module (~150 eLOC)."""
    uid = f"s{sys_idx}_{mod_idx}"
    cid = f"S{sys_idx}M{mod_idx}"
    prev_use = f"use crate::{prev_mod_call} as prev_sys;\n" if prev_mod_call else ""
    prev_expr = f"prev_sys::sys_step_{sys_idx}_{mod_idx - 1}(seed + 1, dt)" if prev_mod_call else "seed * 3 + 11"

    return f"""// Auto-generated shared gameplay system module {uid}.
use unity_engine::Vector3;
use {core_import}::{{
    ElementKind, RewardEntry, ScoreEvaluator, StatBlock,
    apply_step_fn, blend_position, build_default_stat, clamp_f32, clamp_i32,
    compute_element_bonus, evaluate_stat_power, lerp_f32, roll_reward_table,
}};
{prev_use}
#[derive(Default, Clone)]
#[unity(serializable)]
pub struct SysConfig{cid} {{
    pub base_rate: f32,
    pub max_wave: i32,
    pub combo_cap: i32,
    pub decay_speed: f32,
    pub label: string,
}}

#[derive(Default, Clone)]
pub enum SysPhase{cid} {{
    #[default]
    Idle,
    Preparing {{ countdown: f32, tag: string }},
    Running {{ wave: i32, pressure: f32, focus: Vector3 }},
    Settling {{ final_score: i32 }},
}}

#[derive(Default, Clone)]
pub struct SysService{cid} {{
    pub config: SysConfig{cid},
    pub phase: SysPhase{cid},
    pub owner_stat: StatBlock,
    pub history: Vec<i32>,
    pub drops: Vec<RewardEntry>,
    pub cursor: Vector3,
    pub checksum: i32,
}}

fn bump_step_{uid}(x: i32) -> i32 {{
    x * 2 + {(mod_idx % 13) + 3}
}}

impl SysService{cid} {{
    pub fn new_configured(seed: i32) -> SysService{cid} {{
        let mut drops = Vec::new();
        let mut i = 0;
        let mut wt: f32 = 0.75;
        while i < 3 {{
            drops.push(RewardEntry {{
                item_id: {(sys_idx * 1000 + mod_idx * 10)} + i,
                count: 2 + (i % 4),
                rarity: 1 + ((seed + i) % 4),
                weight: wt,
            }});
            wt += 0.25;
            i += 1;
        }}
        let mut hist = Vec::new();
        hist.push(seed);
        hist.push(seed + 17);
        SysService{cid} {{
            config: SysConfig{cid} {{
                base_rate: {1.15 + (mod_idx % 8) * 0.05:.2f}_f32,
                max_wave: 6 + ({mod_idx % 5}),
                combo_cap: 12 + ({sys_idx % 7}),
                decay_speed: 0.45_f32,
                label: "sys_{uid}".to_string(),
            }},
            phase: SysPhase{cid}::Preparing {{
                countdown: 1.5_f32,
                tag: "prep_{uid}".to_string(),
            }},
            owner_stat: build_default_stat(seed + {mod_idx}, "owner_{uid}".to_string()),
            history: hist,
            drops: drops,
            cursor: Vector3::new({float(mod_idx % 15):.1f}_f32, 0.0_f32, {float(sys_idx % 9):.1f}_f32),
            checksum: 0,
        }}
    }}

    pub fn advance(&mut self, wave: i32, dt: f32) -> i32 {{
        let clamped_dt = clamp_f32(dt, 0.001, 0.25);
        let target_x: f32 = if wave % 2 == 0 {{ 4.5 }} else {{ -3.0 }};
        let next_pos = blend_position(
            self.cursor,
            Vector3::new(target_x, 0.5, -2.4),
            clamped_dt * 2.0,
        );
        self.cursor = next_pos;

        let delta = match &self.phase {{
            SysPhase{cid}::Idle => 12,
            SysPhase{cid}::Preparing {{ countdown, tag }} => {{
                let left = *countdown - clamped_dt;
                let tag_bonus = if tag.len() > 4 {{ 18 }} else {{ 7 }};
                if left <= 0.0 {{
                    tag_bonus + 40
                }} else {{
                    tag_bonus + 10
                }}
            }}
            SysPhase{cid}::Running {{ wave: cur_w, pressure, focus }} => {{
                let f = *focus;
                let p_pts = if *pressure > 1.1 {{ 30 }} else {{ 15 }};
                let f_pts = if (f.x() + f.z()) > 0.0 {{ 14 }} else {{ 6 }};
                (*cur_w * 9) + p_pts + f_pts
            }}
            SysPhase{cid}::Settling {{ final_score }} => *final_score / 4,
        }};

        let rate = lerp_f32(1.0, self.config.base_rate, clamped_dt * 3.0);
        let elem = ElementKind::Storm {{
            chain_count: clamp_i32(wave, 1, 6),
            bonus_dmg: delta,
        }};
        let power = evaluate_stat_power(&self.owner_stat, wave + 10);
        let elem_val = compute_element_bonus(&elem, (power / 8));
        let stepped = apply_step_fn(elem_val, bump_step_{uid});
        let rate_bonus = if rate > 1.1 {{ 25 }} else {{ 10 }};
        let total = stepped + rate_bonus + roll_reward_table(wave, &self.drops);

        if wave >= self.config.max_wave {{
            self.phase = SysPhase{cid}::Settling {{ final_score: total }};
        }} else {{
            self.phase = SysPhase{cid}::Running {{
                wave: wave + 1,
                pressure: rate + 0.2,
                focus: self.cursor,
            }};
        }}
        self.history.push(total);
        self.checksum = self.checksum + (total % 997);
        total
    }}
}}

impl ScoreEvaluator for SysService{cid} {{
    fn eval_score(&self, base_value: i32, scale: f32) -> i32 {{
        let mut sum = base_value + self.checksum;
        let mut i: usize = 0;
        let n = self.history.len();
        while i < n {{
            sum += self.history[i] % 313;
            i += 1;
        }}
        if scale > 1.0 {{ sum + 12 }} else {{ sum }}
    }}

    fn category_tag(&self) -> string {{
        self.config.label.clone()
    }}
}}

pub fn sys_step_{sys_idx}_{mod_idx}(seed: i32, dt: f32) -> i32 {{
    let mut svc = SysService{cid}::new_configured(seed);
    let a = svc.advance(1 + (seed % 5), dt);
    let b = svc.advance(2 + (seed % 5), dt);
    let upstream = {prev_expr};
    svc.eval_score(a + b + upstream, 1.05)
}}
"""


def _render_feature_module(
    feat_idx: int,
    mod_idx: int,
    core_import: str,
    sys_call_import: str,
    sys_call_fn: str,
    edit_salt: int = 0,
) -> str:
    """Realistic gameplay feature module with RilsBehaviour + OnEvent (~150 eLOC)."""
    uid = f"f{feat_idx}_{mod_idx}"
    cid = f"Feat{feat_idx}Mod{mod_idx}"
    salt_expr = 100 + edit_salt

    return f"""// Auto-generated feature behaviour module {uid}.
use rils_for_unity::events;
use unity_engine::{{GameObject, Vector3}};
use {core_import}::{{
    BenchCombatEvent, BenchPulseEvent, ElementKind, RewardEntry, ScoreEvaluator,
    StatBlock, apply_step_fn, blend_position, build_default_stat, clamp_f32,
    clamp_i32, compute_element_bonus, evaluate_stat_power, project_plane,
    roll_reward_table, select_generic,
}};
use {sys_call_import} as shared_sys;

pub const FEAT_SALT_{uid}: i32 = {salt_expr};

#[derive(Default, Clone)]
#[unity(serializable)]
pub struct {cid}Config {{
    pub tick_interval: f32,
    pub max_stacks: i32,
    pub difficulty: i32,
    pub damage_scale: f32,
    pub name: string,
    pub anchor: Vector3,
}}

#[derive(Default, Clone)]
pub enum {cid}State {{
    #[default]
    Standby,
    Charging {{ elapsed: f32, charge_tag: string }},
    Engaged {{ stacks: i32, energy: f32, target_pos: Vector3 }},
    Recovering {{ cooldown: f32, last_score: i32 }},
}}

#[derive(Default, Clone)]
#[unity(serializable)]
pub struct {cid}Behaviour {{
    pub config: {cid}Config,
    pub total_score: i32,
    pub wave_counter: i32,
    pub active_flag: bool,
    state: {cid}State,
    stats: StatBlock,
    samples: Vec<i32>,
    rewards: Vec<RewardEntry>,
    cached_host: Option<GameObject>,
}}

fn adjust_metric_{uid}(v: i32) -> i32 {{
    v + {(mod_idx % 19) + 5} + FEAT_SALT_{uid}
}}

impl {cid}Behaviour {{
    pub fn evaluate_wave(&mut self, wave: i32, dt: f32) -> i32 {{
        let clamped_dt = clamp_f32(dt, 0.004, 0.1);
        let sys_pts = shared_sys::{sys_call_fn}(wave + {mod_idx}, clamped_dt);
        let base_power = evaluate_stat_power(&self.stats, wave + self.config.difficulty);

        let phase_pts = match &self.state {{
            {cid}State::Standby => 15,
            {cid}State::Charging {{ elapsed, charge_tag }} => {{
                let bonus = if charge_tag.len() > 3 {{ 22 }} else {{ 9 }};
                let time_pts = if *elapsed > 0.2 {{ 24 }} else {{ 12 }};
                time_pts + bonus
            }}
            {cid}State::Engaged {{ stacks, energy, target_pos }} => {{
                let p2 = project_plane(*target_pos, 1.5);
                let dist_pts = if (p2.x() + p2.y()) > 0.0 {{ 18 }} else {{ 8 }};
                let energy_pts = if *energy > 10.0 {{ 32 }} else {{ 16 }};
                (*stacks * 11) + energy_pts + dist_pts
            }}
            {cid}State::Recovering {{ cooldown, last_score }} => {{
                let cd_pts = if *cooldown > 0.5 {{ 14 }} else {{ 7 }};
                (*last_score / 6) + cd_pts
            }}
        }};

        let elem = if wave % 2 == 0 {{
            ElementKind::Fire {{ burn_dps: 6.5_f32 }}
        }} else {{
            ElementKind::Frost {{ slow_ratio: 0.3_f32, duration: 2.5_f32 }}
        }};
        let elem_pts = compute_element_bonus(&elem, base_power / 10);
        let reward_pts = roll_reward_table(wave, &self.rewards);
        let raw = apply_step_fn(sys_pts + phase_pts + elem_pts, adjust_metric_{uid});
        let combined = select_generic(self.active_flag, raw + reward_pts, raw);
        let clamped = clamp_i32(combined, 0, 1000000);

        self.samples.push(clamped);
        if self.samples.len() > 8 {{
            self.samples.clear();
            self.samples.push(clamped);
        }}
        self.total_score += clamped % 4096;
        self.wave_counter += 1;
        clamped
    }}

    pub fn transition_state(&mut self, dt: f32) {{
        let target_x: f32 = if self.wave_counter % 2 == 0 {{ 3.75 }} else {{ -2.25 }};
        let next_pos = blend_position(
            self.config.anchor,
            Vector3::new(target_x, 1.0, -2.5),
            clamp_f32(dt * 4.0, 0.0, 1.0),
        );
        self.config.anchor = next_pos;

        if self.wave_counter % 4 == 0 {{
            self.state = {cid}State::Charging {{
                elapsed: dt * 2.0,
                charge_tag: "chg_{uid}".to_string(),
            }};
        }} else if self.wave_counter % 4 == 1 || self.wave_counter % 4 == 2 {{
            self.state = {cid}State::Engaged {{
                stacks: clamp_i32(self.wave_counter, 1, self.config.max_stacks + 4),
                energy: 12.5 + (dt * 10.0),
                target_pos: next_pos,
            }};
        }} else {{
            self.state = {cid}State::Recovering {{
                cooldown: 0.85_f32,
                last_score: self.total_score,
            }};
        }}
    }}
}}

impl ScoreEvaluator for {cid}Behaviour {{
    fn eval_score(&self, base_value: i32, scale: f32) -> i32 {{
        let mut acc = base_value + self.total_score;
        let mut i: usize = 0;
        let n = self.samples.len();
        while i < n {{
            acc += self.samples[i] % 257;
            i += 1;
        }}
        if scale > 1.0 {{ acc + 18 }} else {{ acc }}
    }}

    fn category_tag(&self) -> string {{
        "feat_{uid}".to_string()
    }}
}}

impl RilsBehaviour for {cid}Behaviour {{
    fn awake(&mut self, host: GameObject) {{
        self.cached_host = Some(host);
        self.active_flag = true;
        self.stats = build_default_stat({feat_idx * 100 + mod_idx}, "unit_{uid}".to_string());
        self.rewards.push(RewardEntry {{
            item_id: {feat_idx * 1000 + mod_idx},
            count: 2,
            rarity: 3,
            weight: 1.25_f32,
        }});
        events::subscribe::<BenchPulseEvent>(host);
    }}

    fn start(&mut self, _host: GameObject) {{
        self.config.tick_interval = 0.25;
        self.config.max_stacks = 8;
        self.config.difficulty = 3 + ({mod_idx % 5});
        self.config.damage_scale = 1.2;
        self.evaluate_wave(1, 0.016);
    }}

    fn update(&mut self, _host: GameObject, dt: f32) {{
        if !self.active_flag {{
            return;
        }}
        self.transition_state(dt);
        let next_wave = self.wave_counter + 1;
        let score = self.evaluate_wave(next_wave, dt);
        if score > 2000 && (self.wave_counter % 16 == 0) {{
            events::broadcast(BenchCombatEvent {{
                attacker_id: {feat_idx * 100 + mod_idx},
                defender_id: self.wave_counter,
                raw_damage: score % 500,
                is_crit: (score % 2) == 0,
                element: ElementKind::Physical,
            }});
        }}
    }}
}}

impl OnEvent<BenchPulseEvent> for {cid}Behaviour {{
    fn on_event(&mut self, _host: GameObject, ev: &BenchPulseEvent) {{
        let bonus = self.eval_score(ev.wave_id * 10, ev.intensity + 1.0);
        self.total_score += bonus % 1024;
        self.config.anchor = blend_position(self.config.anchor, ev.origin, 0.25);
    }}
}}
"""


@dataclass
class CrateSpec:
    name: str
    layer: int  # 0=core, 1=sys, 2=feature
    manifest_path: str
    entry_path: str
    deps: list[str]
    file_count: int
    total_lines: int
    eloc: int
    source_bytes: int


@dataclass
class WorkspacePlan:
    tier_label: str
    target_eloc: int
    topology: str
    root_dir: str
    crates: list[CrateSpec]
    leaf_edit_crate: str
    leaf_edit_file: str
    leaf_edit_meta: dict[str, Any]
    core_edit_crate: str
    core_edit_file: str
    total_files: int
    total_lines: int
    total_eloc: int
    total_source_bytes: int


def _write_module_tree(
    src_dir: Path,
    mod_files: list[tuple[str, str]],
    group_size: int = 25,
) -> tuple[list[str], int, int, int]:
    """Write modules under grouped sub-directories (`src/g_XX/m_YYY.rils`) and return root mod decls."""
    # Group into subdirectories of at most `group_size` files so NTFS directories stay fast.
    total_lines = 0
    total_eloc = 0
    total_bytes = 0
    root_decls: list[str] = []

    groups: list[list[tuple[str, str]]] = [
        mod_files[i : i + group_size] for i in range(0, len(mod_files), group_size)
    ]
    for g_idx, group in enumerate(groups):
        g_name = f"g_{g_idx:03d}"
        g_dir = src_dir / g_name
        g_dir.mkdir(parents=True, exist_ok=True)
        g_mod_lines: list[str] = []
        for mod_name, content in group:
            fpath = g_dir / f"{mod_name}.rils"
            fpath.write_text(content, encoding="utf-8", newline="\n")
            tl, el = count_loc(content)
            total_lines += tl
            total_eloc += el
            total_bytes += len(content.encode("utf-8"))
            g_mod_lines.append(f"pub mod {mod_name};")
        g_index_path = src_dir / f"{g_name}.rils"
        g_index_text = "\n".join(g_mod_lines) + "\n"
        g_index_path.write_text(g_index_text, encoding="utf-8", newline="\n")
        tl, el = count_loc(g_index_text)
        total_lines += tl
        total_eloc += el
        total_bytes += len(g_index_text.encode("utf-8"))
        root_decls.append(f"pub mod {g_name};")

    return root_decls, total_lines, total_eloc, total_bytes


def generate_workspace(
    tier_label: str,
    target_eloc: int,
    topology: str,
    workspace_dir: Path,
) -> WorkspacePlan:
    """Generate either a `multi` or `single` crate Rils workspace targeting `target_eloc`."""
    if workspace_dir.exists():
        shutil.rmtree(workspace_dir)
    workspace_dir.mkdir(parents=True, exist_ok=True)

    total_files_target = max(12, round(target_eloc / TARGET_ELOC_PER_FILE))

    if topology == "single":
        return _generate_single_crate(
            tier_label, target_eloc, total_files_target, workspace_dir
        )
    if topology == "multi":
        return _generate_multi_crate(
            tier_label, target_eloc, total_files_target, workspace_dir
        )
    raise ValueError(f"Unsupported topology: {topology}")


def _generate_single_crate(
    tier_label: str,
    target_eloc: int,
    total_files_target: int,
    workspace_dir: Path,
) -> WorkspacePlan:
    crate_name = "bench_mono"
    crate_dir = workspace_dir / crate_name
    src_dir = crate_dir / "src"
    src_dir.mkdir(parents=True, exist_ok=True)

    manifest_path = crate_dir / "rils.toml"
    _write_rils_toml(
        manifest_path,
        crate_name,
        [("rils_for_unity", BUILTIN_RILS_CRATE, True)],
    )

    core_count = max(2, round(total_files_target * 0.10))
    sys_count = max(2, round(total_files_target * 0.20))
    feat_count = max(4, total_files_target - core_count - sys_count)

    # Core base module at crate::core_base
    core_base_path = src_dir / "core_base.rils"
    core_base_src = _render_core_base_file(edit_salt=0)
    core_base_path.write_text(core_base_src, encoding="utf-8", newline="\n")
    tl0, el0 = count_loc(core_base_src)
    total_lines = tl0
    total_eloc = el0
    total_bytes = len(core_base_src.encode("utf-8"))
    file_count = 1

    # Core extra modules
    mod_files: list[tuple[str, str]] = []
    for i in range(1, core_count):
        mod_files.append((f"core_m_{i:04d}", _render_core_extra_module(i, "crate::core_base")))
        file_count += 1

    # Sys modules
    sys_refs: list[tuple[str, str]] = []
    for i in range(sys_count):
        mname = f"sys_m_{i:04d}"
        mod_files.append(
            (mname, _render_sys_module(0, i, "crate::core_base", None))
        )
        # Compute which group index this file lands in (`core_count - 1 + i`)
        flat_idx = (core_count - 1) + i
        g_idx = flat_idx // 25
        sys_refs.append((f"crate::g_{g_idx:03d}::{mname}", f"sys_step_0_{i}"))
        file_count += 1

    # Feature modules
    leaf_mod_name = ""
    leaf_group_idx = 0
    leaf_meta: dict[str, Any] = {}
    for i in range(feat_count):
        mname = f"feat_m_{i:04d}"
        sys_import, sys_fn = sys_refs[i % len(sys_refs)]
        mod_files.append(
            (
                mname,
                _render_feature_module(
                    0,
                    i,
                    "crate::core_base",
                    sys_import,
                    sys_fn,
                    edit_salt=0,
                ),
            )
        )
        if i == feat_count - 1:
            flat_idx = (core_count - 1) + sys_count + i
            leaf_group_idx = flat_idx // 25
            leaf_mod_name = mname
            leaf_meta = {
                "feat_idx": 0,
                "mod_idx": i,
                "core_import": "crate::core_base",
                "sys_call_import": sys_import,
                "sys_call_fn": sys_fn,
            }
        file_count += 1

    root_decls, g_tl, g_el, g_bytes = _write_module_tree(src_dir, mod_files, group_size=25)
    total_lines += g_tl
    total_eloc += g_el
    total_bytes += g_bytes

    lib_lines = ["pub mod core_base;"] + root_decls + [""]
    lib_text = "\n".join(lib_lines)
    lib_path = src_dir / "lib.rils"
    lib_path.write_text(lib_text, encoding="utf-8", newline="\n")
    tl, el = count_loc(lib_text)
    total_lines += tl
    total_eloc += el
    total_bytes += len(lib_text.encode("utf-8"))
    file_count += 1 + len(root_decls)

    leaf_file = src_dir / f"g_{leaf_group_idx:03d}" / f"{leaf_mod_name}.rils"
    crate_spec = CrateSpec(
        name=crate_name,
        layer=2,
        manifest_path=str(manifest_path),
        entry_path=str(lib_path),
        deps=["rils_for_unity"],
        file_count=file_count,
        total_lines=total_lines,
        eloc=total_eloc,
        source_bytes=total_bytes,
    )
    return WorkspacePlan(
        tier_label=tier_label,
        target_eloc=target_eloc,
        topology="single",
        root_dir=str(workspace_dir),
        crates=[crate_spec],
        leaf_edit_crate=crate_name,
        leaf_edit_file=str(leaf_file),
        leaf_edit_meta=leaf_meta,
        core_edit_crate=crate_name,
        core_edit_file=str(core_base_path),
        total_files=file_count,
        total_lines=total_lines,
        total_eloc=total_eloc,
        total_source_bytes=total_bytes,
    )


def _generate_multi_crate(
    tier_label: str,
    target_eloc: int,
    total_files_target: int,
    workspace_dir: Path,
) -> WorkspacePlan:
    # Layer file budgets: ~10% Core, ~20% Shared Systems, ~70% Business Features
    core_files_total = max(4, round(total_files_target * 0.10))
    sys_files_total = max(4, round(total_files_target * 0.20))
    feat_files_total = max(6, total_files_target - core_files_total - sys_files_total)

    # Keep individual crates in a realistic ~1w..2w eLOC range (~65..130 files)
    # Layer 0: 1 core foundation crate (`bench_core`) + optional extra core util crates
    core_base_files = min(core_files_total, 80)
    core_extra_crates = max(0, math.ceil((core_files_total - core_base_files) / 100.0))

    # Layer 1: shared system crates (~20% total, capped around ~100 files ~= 1.5w eLOC each)
    sys_crate_count = max(2, math.ceil(sys_files_total / 100.0))

    # Layer 2: N business feature crates (~100 files ~= 1.5w eLOC per crate, min 2)
    feat_crate_count = max(2, math.ceil(feat_files_total / 100.0))

    crates: list[CrateSpec] = []
    crate_dirs: dict[str, Path] = {}

    # ---- Layer 0a: bench_core ----
    core_name = "bench_core"
    core_dir = workspace_dir / core_name
    core_src = core_dir / "src"
    core_src.mkdir(parents=True, exist_ok=True)
    crate_dirs[core_name] = core_dir
    core_manifest = core_dir / "rils.toml"
    _write_rils_toml(
        core_manifest,
        core_name,
        [("rils_for_unity", BUILTIN_RILS_CRATE, True)],
    )

    core_base_path = core_src / "core_base.rils"
    core_base_src = _render_core_base_file(edit_salt=0)
    core_base_path.write_text(core_base_src, encoding="utf-8", newline="\n")
    c_tl, c_el = count_loc(core_base_src)
    c_bytes = len(core_base_src.encode("utf-8"))
    c_files = 1

    core_mods: list[tuple[str, str]] = []
    for i in range(1, core_base_files):
        core_mods.append((f"core_m_{i:04d}", _render_core_extra_module(i, "crate::core_base")))
        c_files += 1
    c_decls, g_tl, g_el, g_bytes = _write_module_tree(core_src, core_mods, group_size=25)
    c_tl += g_tl
    c_el += g_el
    c_bytes += g_bytes

    core_lib_text = "\n".join(["pub mod core_base;"] + c_decls + [""])
    core_lib_path = core_src / "lib.rils"
    core_lib_path.write_text(core_lib_text, encoding="utf-8", newline="\n")
    tl, el = count_loc(core_lib_text)
    c_tl += tl
    c_el += el
    c_bytes += len(core_lib_text.encode("utf-8"))
    c_files += 1 + len(c_decls)

    crates.append(
        CrateSpec(
            name=core_name,
            layer=0,
            manifest_path=str(core_manifest),
            entry_path=str(core_lib_path),
            deps=["rils_for_unity"],
            file_count=c_files,
            total_lines=c_tl,
            eloc=c_el,
            source_bytes=c_bytes,
        )
    )

    # ---- Layer 0b: optional extra core utility crates (for 70w / 100w tiers) ----
    rem_core = core_files_total - core_base_files
    for e_idx in range(core_extra_crates):
        n_files = math.ceil(rem_core / (core_extra_crates - e_idx))
        rem_core -= n_files
        ec_name = f"bench_core_ext_{e_idx}"
        ec_dir = workspace_dir / ec_name
        ec_src = ec_dir / "src"
        ec_src.mkdir(parents=True, exist_ok=True)
        crate_dirs[ec_name] = ec_dir
        ec_manifest = ec_dir / "rils.toml"
        _write_rils_toml(
            ec_manifest,
            ec_name,
            [
                ("rils_for_unity", BUILTIN_RILS_CRATE, True),
                (core_name, core_dir, False),
            ],
        )
        ec_mods: list[tuple[str, str]] = []
        for i in range(n_files):
            ec_mods.append(
                (f"cext_m_{i:04d}", _render_core_extra_module(e_idx * 1000 + i + 1, f"{core_name}::core_base"))
            )
        decls, g_tl, g_el, g_bytes = _write_module_tree(ec_src, ec_mods, group_size=25)
        lib_text = "\n".join(decls + [""])
        lib_path = ec_src / "lib.rils"
        lib_path.write_text(lib_text, encoding="utf-8", newline="\n")
        tl, el = count_loc(lib_text)
        crates.append(
            CrateSpec(
                name=ec_name,
                layer=1,  # Depends on bench_core
                manifest_path=str(ec_manifest),
                entry_path=str(lib_path),
                deps=["rils_for_unity", core_name],
                file_count=n_files + 1 + len(decls),
                total_lines=g_tl + tl,
                eloc=g_el + el,
                source_bytes=g_bytes + len(lib_text.encode("utf-8")),
            )
        )

    # ---- Layer 1: Shared Gameplay Systems ----
    sys_exports: list[tuple[str, str, str]] = []  # (crate_name, module_path, fn_name)
    rem_sys = sys_files_total
    for s_idx in range(sys_crate_count):
        n_files = max(2, math.ceil(rem_sys / (sys_crate_count - s_idx)))
        rem_sys -= n_files
        s_name = f"bench_sys_{s_idx}"
        s_dir = workspace_dir / s_name
        s_src = s_dir / "src"
        s_src.mkdir(parents=True, exist_ok=True)
        crate_dirs[s_name] = s_dir
        s_manifest = s_dir / "rils.toml"
        _write_rils_toml(
            s_manifest,
            s_name,
            [
                ("rils_for_unity", BUILTIN_RILS_CRATE, True),
                (core_name, core_dir, False),
            ],
        )
        s_mods: list[tuple[str, str]] = []
        for i in range(n_files):
            mname = f"sys_m_{i:04d}"
            s_mods.append(
                (mname, _render_sys_module(s_idx, i, f"{core_name}::core_base", None))
            )
        decls, g_tl, g_el, g_bytes = _write_module_tree(s_src, s_mods, group_size=25)
        lib_text = "\n".join(decls + [""])
        lib_path = s_src / "lib.rils"
        lib_path.write_text(lib_text, encoding="utf-8", newline="\n")
        tl, el = count_loc(lib_text)
        crates.append(
            CrateSpec(
                name=s_name,
                layer=1,
                manifest_path=str(s_manifest),
                entry_path=str(lib_path),
                deps=["rils_for_unity", core_name],
                file_count=n_files + 1 + len(decls),
                total_lines=g_tl + tl,
                eloc=g_el + el,
                source_bytes=g_bytes + len(lib_text.encode("utf-8")),
            )
        )
        # Export a few representative modules from this sys crate for feature crates
        for sample_i in range(min(n_files, 5)):
            g_idx = sample_i // 25
            sys_exports.append(
                (s_name, f"{s_name}::g_{g_idx:03d}::sys_m_{sample_i:04d}", f"sys_step_{s_idx}_{sample_i}")
            )

    # ---- Layer 2: Business Feature Crates ----
    rem_feat = feat_files_total
    leaf_edit_crate = ""
    leaf_edit_file = ""
    leaf_edit_meta: dict[str, Any] = {}

    for f_idx in range(feat_crate_count):
        n_files = max(2, math.ceil(rem_feat / (feat_crate_count - f_idx)))
        rem_feat -= n_files
        f_name = f"bench_feat_{f_idx:02d}"
        f_dir = workspace_dir / f_name
        f_src = f_dir / "src"
        f_src.mkdir(parents=True, exist_ok=True)
        crate_dirs[f_name] = f_dir

        # Each feature crate depends on bench_core + 2 shared system crates (realistic fan-in)
        s_dep_a = f"bench_sys_{f_idx % sys_crate_count}"
        s_dep_b = f"bench_sys_{(f_idx + 1) % sys_crate_count}"
        dep_specs: list[tuple[str, Path, bool]] = [
            ("rils_for_unity", BUILTIN_RILS_CRATE, True),
            (core_name, core_dir, False),
            (s_dep_a, crate_dirs[s_dep_a], False),
        ]
        dep_names = ["rils_for_unity", core_name, s_dep_a]
        if s_dep_b != s_dep_a:
            dep_specs.append((s_dep_b, crate_dirs[s_dep_b], False))
            dep_names.append(s_dep_b)

        f_manifest = f_dir / "rils.toml"
        _write_rils_toml(f_manifest, f_name, dep_specs)

        allowed_sys_exports = [e for e in sys_exports if e[0] in (s_dep_a, s_dep_b)]
        f_mods: list[tuple[str, str]] = []
        for i in range(n_files):
            mname = f"feat_m_{i:04d}"
            _sc, sys_mod_path, sys_fn = allowed_sys_exports[i % len(allowed_sys_exports)]
            f_mods.append(
                (
                    mname,
                    _render_feature_module(
                        f_idx,
                        i,
                        f"{core_name}::core_base",
                        sys_mod_path,
                        sys_fn,
                        edit_salt=0,
                    ),
                )
            )
            if f_idx == feat_crate_count - 1 and i == n_files - 1:
                g_idx = i // 25
                leaf_edit_crate = f_name
                leaf_edit_file = str(f_src / f"g_{g_idx:03d}" / f"{mname}.rils")
                leaf_edit_meta = {
                    "feat_idx": f_idx,
                    "mod_idx": i,
                    "core_import": f"{core_name}::core_base",
                    "sys_call_import": sys_mod_path,
                    "sys_call_fn": sys_fn,
                }

        decls, g_tl, g_el, g_bytes = _write_module_tree(f_src, f_mods, group_size=25)
        lib_text = "\n".join(decls + [""])
        lib_path = f_src / "lib.rils"
        lib_path.write_text(lib_text, encoding="utf-8", newline="\n")
        tl, el = count_loc(lib_text)
        crates.append(
            CrateSpec(
                name=f_name,
                layer=2,
                manifest_path=str(f_manifest),
                entry_path=str(lib_path),
                deps=dep_names,
                file_count=n_files + 1 + len(decls),
                total_lines=g_tl + tl,
                eloc=g_el + el,
                source_bytes=g_bytes + len(lib_text.encode("utf-8")),
            )
        )

    return WorkspacePlan(
        tier_label=tier_label,
        target_eloc=target_eloc,
        topology="multi",
        root_dir=str(workspace_dir),
        crates=crates,
        leaf_edit_crate=leaf_edit_crate,
        leaf_edit_file=leaf_edit_file,
        leaf_edit_meta=leaf_edit_meta,
        core_edit_crate=core_name,
        core_edit_file=str(core_base_path),
        total_files=sum(c.file_count for c in crates),
        total_lines=sum(c.total_lines for c in crates),
        total_eloc=sum(c.eloc for c in crates),
        total_source_bytes=sum(c.source_bytes for c in crates),
    )


# ---------------------------------------------------------------------------
# Host manifest & DLL discovery
# ---------------------------------------------------------------------------

def resolve_dll_path() -> Path:
    if PACKAGE_DLL.is_file():
        return PACKAGE_DLL
    if LOCAL_FALLBACK_DLL.is_file():
        return LOCAL_FALLBACK_DLL
    raise FileNotFoundError(
        f"rils_capi.dll not found at {PACKAGE_DLL} or {LOCAL_FALLBACK_DLL}"
    )


def load_host_manifest() -> tuple[bytes, list[str]]:
    if not DEFAULT_HOST_MANIFEST.is_file():
        raise FileNotFoundError(
            f"Merged Unity host manifest not found at {DEFAULT_HOST_MANIFEST}. "
            "Build once in Unity Editor (or run Rils/Build All Entry Crates) to generate it."
        )
    data = DEFAULT_HOST_MANIFEST.read_bytes()
    caps = sorted(
        set(m.decode("ascii") for m in re.findall(rb"unity\.[a-z0-9_.]+", data))
    )
    return data, caps


# ---------------------------------------------------------------------------
# Isolated worker subprocess phases
# ---------------------------------------------------------------------------

def _compile_plan_layered(
    pool: CompilerWorkerPool,
    plan: WorkspacePlan,
    cache_dir: Path | None,
    capture_bytes: bool,
    only_crates: set[str] | None = None,
) -> tuple[float, dict[str, dict[str, Any]]]:
    """Compile builtin `rils_for_unity` + plan crates layer by layer (0 -> 1 -> 2)."""
    t0 = time.perf_counter()
    all_results: dict[str, dict[str, Any]] = {}

    if only_crates is None or "rils_for_unity" in only_crates:
        builtin_entry = BUILTIN_RILS_CRATE / "src" / "lib.rils"
        res = pool.compile_batch(
            [("rils_for_unity", builtin_entry)],
            cache_dir=cache_dir,
            capture_bytes=capture_bytes,
        )
        all_results.update(res)

    for layer in (0, 1, 2):
        jobs = [
            (c.name, Path(c.entry_path))
            for c in plan.crates
            if c.layer == layer and (only_crates is None or c.name in only_crates)
        ]
        if not jobs:
            continue
        res = pool.compile_batch(jobs, cache_dir=cache_dir, capture_bytes=capture_bytes)
        all_results.update(res)

    elapsed_ms = (time.perf_counter() - t0) * 1000.0
    return elapsed_ms, all_results


def _load_plan(plan_json_path: str) -> WorkspacePlan:
    plan_dict = json.loads(Path(plan_json_path).read_text(encoding="utf-8"))
    return WorkspacePlan(
        **{
            **plan_dict,
            "crates": [CrateSpec(**c) for c in plan_dict["crates"]],
        }
    )


def _worker_compile_cold(args: argparse.Namespace) -> dict[str, Any]:
    plan = _load_plan(args.plan_json)
    dll_path = resolve_dll_path()
    capi = RilsCapi(dll_path)
    manifest, caps = load_host_manifest()

    cache_dir = Path(plan.root_dir) / ".rils_cache"
    artifacts_dir = Path(plan.root_dir) / ".artifacts"
    if cache_dir.exists():
        shutil.rmtree(cache_dir)
    if artifacts_dir.exists():
        shutil.rmtree(artifacts_dir)
    cache_dir.mkdir(parents=True, exist_ok=True)
    artifacts_dir.mkdir(parents=True, exist_ok=True)

    # Recycle worker runtimes per crate during multi-crate cold builds so Peak RSS stays
    # bounded by `workers * single_crate_memory` even at 45w..100w eLOC (while `.rils_cache`
    # on disk still shares compiled dependency crates across workers).
    pool = CompilerWorkerPool(
        capi,
        manifest,
        caps,
        num_workers=args.workers,
        generic_policy=GENERIC_PREFER_TYPE_ERASED,
        recycle_per_crate=(plan.topology == "multi" and not args.no_recycle_cold),
    )
    try:
        cold_ms, compiled = _compile_plan_layered(
            pool, plan, cache_dir=cache_dir, capture_bytes=True
        )
        _, cold_peak_rss_mb = get_process_memory_mb()

        editor_total_bytes = 0
        player_total_bytes = 0
        pack_entries: list[tuple[str, bytes]] = []
        sample_behaviours: list[tuple[str, str]] = []
        per_crate_cap = max(3, math.ceil(50 / max(1, len(plan.crates))))
        for cname, info in compiled.items():
            eb = info["editor_bytes"]
            pb = info["player_bytes"]
            if cname != "rils_for_unity":
                editor_total_bytes += len(eb)
                player_total_bytes += len(pb)
            key = f"{cname}.rilsbc"
            (artifacts_dir / key).write_bytes(pb)
            pack_entries.append((key, pb))
            for bname in info["behaviours"][:per_crate_cap]:
                if len(sample_behaviours) < 50:
                    sample_behaviours.append((cname, bname))

        pack_stats = pack_rilspak(pack_entries, artifacts_dir / "rils_bundle.rilspak")
        (artifacts_dir / "samples.json").write_text(
            json.dumps(sample_behaviours, indent=2), encoding="utf-8"
        )
        return {
            "abi_version": int(capi.abi_version()),
            "cold_ms": cold_ms,
            "cold_peak_rss_mb": cold_peak_rss_mb,
            "editor_rilsbc_bytes": editor_total_bytes,
            "player_rilsbc_bytes": player_total_bytes,
            "rilspak_bytes": pack_stats["archive_bytes"],
            "rilspak_unique_chunks": pack_stats["unique_chunks"],
            "rilspak_total_chunks": pack_stats["total_chunk_refs"],
            "whole_deflate_bytes": pack_stats["whole_deflate_bytes"],
            "pack_ms": pack_stats["pack_ms"],
        }
    finally:
        pool.close()


def _worker_compile_leaf_edit(args: argparse.Namespace) -> dict[str, Any]:
    plan = _load_plan(args.plan_json)
    dll_path = resolve_dll_path()
    capi = RilsCapi(dll_path)
    manifest, caps = load_host_manifest()
    cache_dir = Path(plan.root_dir) / ".rils_cache"
    meta = plan.leaf_edit_meta
    leaf_path = Path(plan.leaf_edit_file)

    pool = CompilerWorkerPool(
        capi,
        manifest,
        caps,
        num_workers=1,
        generic_policy=GENERIC_PREFER_TYPE_ERASED,
        recycle_per_crate=False,
    )
    try:
        # Prime the single worker's in-memory session for the target crate from disk cache.
        _compile_plan_layered(
            pool,
            plan,
            cache_dir=cache_dir,
            capture_bytes=False,
            only_crates={plan.leaf_edit_crate},
        )
        leaf_path.write_text(
            _render_feature_module(
                meta["feat_idx"],
                meta["mod_idx"],
                meta["core_import"],
                meta["sys_call_import"],
                meta["sys_call_fn"],
                edit_salt=77,
            ),
            encoding="utf-8",
            newline="\n",
        )
        leaf_edit_ms, _ = _compile_plan_layered(
            pool,
            plan,
            cache_dir=cache_dir,
            capture_bytes=True,
            only_crates={plan.leaf_edit_crate},
        )
        _, peak_rss_mb = get_process_memory_mb()
        return {
            "leaf_edit_ms": leaf_edit_ms,
            "leaf_edit_peak_rss_mb": peak_rss_mb,
        }
    finally:
        leaf_path.write_text(
            _render_feature_module(
                meta["feat_idx"],
                meta["mod_idx"],
                meta["core_import"],
                meta["sys_call_import"],
                meta["sys_call_fn"],
                edit_salt=0,
            ),
            encoding="utf-8",
            newline="\n",
        )
        pool.close()


def _worker_compile_core_edit(args: argparse.Namespace) -> dict[str, Any]:
    plan = _load_plan(args.plan_json)
    dll_path = resolve_dll_path()
    capi = RilsCapi(dll_path)
    manifest, caps = load_host_manifest()
    cache_dir = Path(plan.root_dir) / ".rils_cache"
    core_path = Path(plan.core_edit_file)

    # 1. Body-only core edit (Early-Cutoff: public ABI / const unchanged)
    core_body_cascade_ms = None
    if plan.topology == "multi":
        pool_body = CompilerWorkerPool(
            capi,
            manifest,
            caps,
            num_workers=1,
            generic_policy=GENERIC_PREFER_TYPE_ERASED,
            recycle_per_crate=False,
        )
        try:
            _compile_plan_layered(
                pool_body,
                plan,
                cache_dir=cache_dir,
                capture_bytes=False,
                only_crates={plan.core_edit_crate},
            )
            core_path.write_text(
                _render_core_base_file(edit_salt=0, body_salt=77),
                encoding="utf-8",
                newline="\n",
            )
            body_core_ms, _ = _compile_plan_layered(
                pool_body,
                plan,
                cache_dir=cache_dir,
                capture_bytes=True,
                only_crates={plan.core_edit_crate},
            )
        finally:
            pool_body.close()

        dependent_crates = {
            c.name for c in plan.crates if c.name != plan.core_edit_crate
        }
        pool_body_dep = CompilerWorkerPool(
            capi,
            manifest,
            caps,
            num_workers=args.workers,
            generic_policy=GENERIC_PREFER_TYPE_ERASED,
            recycle_per_crate=not args.no_recycle_cold,
        )
        try:
            body_rest_ms, _ = _compile_plan_layered(
                pool_body_dep,
                plan,
                cache_dir=cache_dir,
                capture_bytes=True,
                only_crates=dependent_crates,
            )
        finally:
            pool_body_dep.close()
        core_body_cascade_ms = body_core_ms + body_rest_ms
        core_path.write_text(
            _render_core_base_file(edit_salt=0, body_salt=0),
            encoding="utf-8",
            newline="\n",
        )

    # 2. ABI/const core edit (worst-case full downstream cascade)
    pool_core = CompilerWorkerPool(
        capi,
        manifest,
        caps,
        num_workers=1,
        generic_policy=GENERIC_PREFER_TYPE_ERASED,
        recycle_per_crate=False,
    )
    try:
        _compile_plan_layered(
            pool_core,
            plan,
            cache_dir=cache_dir,
            capture_bytes=False,
            only_crates={plan.core_edit_crate},
        )
        core_path.write_text(
            _render_core_base_file(edit_salt=99), encoding="utf-8", newline="\n"
        )
        core_only_ms, _ = _compile_plan_layered(
            pool_core,
            plan,
            cache_dir=cache_dir,
            capture_bytes=True,
            only_crates={plan.core_edit_crate},
        )
    finally:
        pool_core.close()

    try:
        if plan.topology == "multi":
            dependent_crates = {
                c.name for c in plan.crates if c.name != plan.core_edit_crate
            }
            pool_dep = CompilerWorkerPool(
                capi,
                manifest,
                caps,
                num_workers=args.workers,
                generic_policy=GENERIC_PREFER_TYPE_ERASED,
                recycle_per_crate=not args.no_recycle_cold,
            )
            try:
                cascade_rest_ms, _ = _compile_plan_layered(
                    pool_dep,
                    plan,
                    cache_dir=cache_dir,
                    capture_bytes=True,
                    only_crates=dependent_crates,
                )
            finally:
                pool_dep.close()
            core_cascade_ms = core_only_ms + cascade_rest_ms
        else:
            core_cascade_ms = core_only_ms

        _, peak_rss_mb = get_process_memory_mb()
        return {
            "core_edit_only_ms": core_only_ms,
            "core_edit_cascade_ms": core_cascade_ms,
            "core_body_cascade_ms": core_body_cascade_ms,
            "core_edit_peak_rss_mb": peak_rss_mb,
        }
    finally:
        core_path.write_text(
            _render_core_base_file(edit_salt=0), encoding="utf-8", newline="\n"
        )


def _worker_compile_warm_disk(args: argparse.Namespace) -> dict[str, Any]:
    plan = _load_plan(args.plan_json)
    dll_path = resolve_dll_path()
    capi = RilsCapi(dll_path)
    manifest, caps = load_host_manifest()
    cache_dir = Path(plan.root_dir) / ".rils_cache"

    pool = CompilerWorkerPool(
        capi,
        manifest,
        caps,
        num_workers=args.workers,
        generic_policy=GENERIC_PREFER_TYPE_ERASED,
        recycle_per_crate=(plan.topology == "multi" and not args.no_recycle_cold),
    )
    try:
        warm_ms, _ = _compile_plan_layered(
            pool, plan, cache_dir=cache_dir, capture_bytes=True
        )
        _, peak_rss_mb = get_process_memory_mb()
        return {
            "warm_disk_ms": warm_ms,
            "warm_disk_peak_rss_mb": peak_rss_mb,
        }
    finally:
        pool.close()


def _worker_runtime_load(args: argparse.Namespace) -> dict[str, Any]:
    plan_dict = json.loads(Path(args.plan_json).read_text(encoding="utf-8"))
    plan = WorkspacePlan(
        **{
            **plan_dict,
            "crates": [CrateSpec(**c) for c in plan_dict["crates"]],
        }
    )
    artifacts_dir = Path(plan.root_dir) / ".artifacts"
    archive_path = artifacts_dir / "rils_bundle.rilspak"
    samples: list[list[str]] = json.loads(
        (artifacts_dir / "samples.json").read_text(encoding="utf-8")
    )

    # Determine topological crate load order
    ordered_crates = ["rils_for_unity"]
    if args.lazy_fraction < 1.0 and plan.topology == "multi":
        # First-screen subset: Core (Layer 0) + Shared Systems (Layer 1) + first N% of Feature crates
        feat_crates = [c.name for c in plan.crates if c.layer == 2]
        keep_feat_count = max(1, math.ceil(len(feat_crates) * args.lazy_fraction))
        keep_feats = set(feat_crates[:keep_feat_count])
        for layer in (0, 1, 2):
            for c in plan.crates:
                if c.layer != layer:
                    continue
                if layer == 2 and c.name not in keep_feats:
                    continue
                ordered_crates.append(c.name)
    else:
        for layer in (0, 1, 2):
            for c in plan.crates:
                if c.layer == layer:
                    ordered_crates.append(c.name)

    selected_keys = {f"{c}.rilsbc" for c in ordered_crates}
    dll_path = resolve_dll_path()
    capi = RilsCapi(dll_path)
    manifest, caps = load_host_manifest()

    rss_before_mb, _ = get_process_memory_mb()

    # Phase 1: Unpack from `.rilspak`
    t0 = time.perf_counter()
    blobs = unpack_rilspak(archive_path, selected_keys=selected_keys)
    unpack_ms = (time.perf_counter() - t0) * 1000.0

    # Phase 2 & 3: Stream crate-by-crate (LoadBytecode + ValidateHost -> LoadModule -> DestroyModule)
    # matching Unity's `RilsUnityRuntime::LoadCrateRecursive` so temporary `.rilsbc` buffers and
    # unlinked `BytecodeModule`s are released immediately after linking each crate.
    rt = RilsNativeRuntime(capi, manifest, caps)
    rss_after_host_mb, _ = get_process_memory_mb()
    session = 0
    created_vals: list[int] = []
    try:
        t_link_start = time.perf_counter()
        session = rt.create_session()
        link_session_ms = (time.perf_counter() - t_link_start) * 1000.0
        load_validate_ms = 0.0

        for cname in ordered_crates:
            data = blobs.pop(f"{cname}.rilsbc")
            t1 = time.perf_counter()
            mod = rt.load_bytecode(data)
            rt.validate_host(mod)
            load_validate_ms += (time.perf_counter() - t1) * 1000.0
            del data

            t2 = time.perf_counter()
            try:
                rt.load_module(session, mod)
            finally:
                rt.destroy_module(mod)
            link_session_ms += (time.perf_counter() - t2) * 1000.0

        blobs.clear()

        # Phase 4: Instantiate sample behaviours + resolve RilsBehaviour::update handles
        loaded_set = set(ordered_crates)
        eligible = [bname for cname, bname in samples if cname in loaded_set][:50]
        t3 = time.perf_counter()
        resolved_count = 0
        for bname in eligible:
            val = rt.create_default_script_value(session, bname)
            created_vals.append(val)
            m = rt.resolve_update_method(session, bname)
            if m != 0:
                resolved_count += 1
        instantiate_ms = (time.perf_counter() - t3) * 1000.0

        rss_after_mb, peak_rss_mb = get_process_memory_mb()
        return {
            "loaded_crate_count": len(ordered_crates) - 1,  # exclude rils_for_unity
            "unpack_ms": unpack_ms,
            "load_validate_ms": load_validate_ms,
            "link_session_ms": link_session_ms,
            "instantiate_ms": instantiate_ms,
            "instantiated_behaviours": len(eligible),
            "resolved_update_hooks": resolved_count,
            "total_load_ms": unpack_ms + load_validate_ms + link_session_ms,
            "rss_before_mb": rss_before_mb,
            "rss_after_host_mb": rss_after_host_mb,
            "rss_after_mb": rss_after_mb,
            "rss_delta_mb": max(0.0, rss_after_mb - rss_before_mb),
            "rss_scripts_only_mb": max(0.0, rss_after_mb - rss_after_host_mb),
            "peak_rss_mb": peak_rss_mb,
        }
    finally:
        for val in created_vals:
            rt.destroy_script_value(val)
        if session:
            rt.destroy_instance(session)
        rt.close()


# ---------------------------------------------------------------------------
# Orchestrator & Report Generator
# ---------------------------------------------------------------------------

def parse_tiers(spec: str) -> list[tuple[str, int]]:
    tiers: list[tuple[str, int]] = []
    for raw in spec.split(","):
        token = raw.strip().lower()
        if not token:
            continue
        if token.endswith("w"):
            val = int(float(token[:-1]) * 10_000)
            label = token
        elif token.endswith("k"):
            val = int(float(token[:-1]) * 1_000)
            label = token
        else:
            val = int(token)
            label = f"{val // 10_000}w" if val % 10_000 == 0 else str(val)
        tiers.append((label, val))
    return tiers


def _run_worker_phase(
    phase: str,
    plan_json: Path,
    workers: int,
    timeout_sec: float,
    lazy_fraction: float = 1.0,
    no_recycle_cold: bool = False,
) -> dict[str, Any]:
    cmd = [
        sys.executable,
        str(Path(__file__).resolve()),
        "--_worker",
        phase,
        "--plan-json",
        str(plan_json),
        "--workers",
        str(workers),
        "--lazy-fraction",
        str(lazy_fraction),
    ]
    if no_recycle_cold:
        cmd.append("--no-recycle-cold")
    try:
        proc = subprocess.run(
            cmd,
            cwd=PROJECT_DIR,
            capture_output=True,
            text=True,
            timeout=timeout_sec,
            check=False,
        )
    except subprocess.TimeoutExpired:
        return {"status": "TIMEOUT", "error": f"Exceeded {timeout_sec:.0f}s timeout"}

    if proc.returncode != 0:
        err = (proc.stderr or proc.stdout or "").strip()
        tail = "\n".join(err.splitlines()[-8:])
        return {"status": "ERROR", "error": f"rc={proc.returncode}: {tail}"}

    # Parse last JSON line emitted by worker
    for line in reversed(proc.stdout.splitlines()):
        line = line.strip()
        if line.startswith("{") and line.endswith("}"):
            payload = json.loads(line)
            payload["status"] = "OK"
            return payload
    return {"status": "ERROR", "error": "Worker returned no JSON result"}


def _fmt_ms(val: float | None) -> str:
    if val is None:
        return "-"
    if val >= 1000.0:
        return f"{val / 1000.0:.2f} s"
    return f"{val:.1f} ms"


def _fmt_mb(byte_val: int | None) -> str:
    if byte_val is None:
        return "-"
    return f"{byte_val / (1024.0 * 1024.0):.2f}"


def write_reports(
    records: list[dict[str, Any]],
    output_dir: Path,
    workers: int,
    timeout_sec: float,
) -> tuple[Path, Path, Path]:
    output_dir.mkdir(parents=True, exist_ok=True)
    json_path = output_dir / "results.json"
    csv_path = output_dir / "results.csv"
    md_path = output_dir / "report.md"

    json_path.write_text(
        json.dumps(records, indent=2, ensure_ascii=False) + "\n", encoding="utf-8"
    )

    csv_fields = [
        "tier",
        "topology",
        "status",
        "crates",
        "files",
        "total_lines",
        "eloc",
        "source_bytes",
        "cold_ms",
        "cold_ms_per_10k_eloc",
        "warm_disk_ms",
        "leaf_edit_ms",
        "core_edit_only_ms",
        "core_body_cascade_ms",
        "core_edit_cascade_ms",
        "cold_peak_rss_mb",
        "editor_rilsbc_bytes",
        "player_rilsbc_bytes",
        "rilspak_bytes",
        "whole_deflate_bytes",
        "pack_ms",
        "unpack_all_ms",
        "load_validate_all_ms",
        "link_session_all_ms",
        "total_load_all_ms",
        "instantiate_ms",
        "runtime_rss_delta_mb",
        "runtime_scripts_only_mb",
        "runtime_peak_rss_mb",
        "lazy15_crates",
        "lazy15_total_load_ms",
        "lazy15_rss_delta_mb",
        "lazy15_scripts_only_mb",
        "error",
    ]
    with csv_path.open("w", encoding="utf-8", newline="") as fp:
        writer = csv.DictWriter(fp, fieldnames=csv_fields, extrasaction="ignore")
        writer.writeheader()
        for r in records:
            writer.writerow(r)

    # Markdown report
    now_str = datetime.now().strftime("%Y-%m-%d %H:%M:%S")
    abi_ver = next((r.get("abi_version") for r in records if r.get("abi_version")), "?")
    lines: list[str] = [
        "# RilsForUnity Large-Scale Benchmark Report",
        "",
        f"- **Generated**: {now_str}",
        f"- **Host**: `{platform.platform()}` | Logical CPUs: `{os.cpu_count()}` | Compiler Worker Shards: `{workers}` | Phase Timeout: `{timeout_sec:.0f}s`",
        f"- **Native Engine**: `{resolve_dll_path().name}` (ABI v{abi_ver}) + merged Unity `host.rilshm`",
        "",
        "## 1. Compile Performance",
        "",
        "| Tier | Topology | Crates | Files | eLOC | Cold Build | Linearity (ms/1w) | Warm Disk | Leaf Edit | Core Edit (1 crate) | Core Body (EC) | Core ABI Cascade | Peak RSS (MB) |",
        "|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|",
    ]
    for r in records:
        if r["status"] != "OK":
            lines.append(
                f"| {r['tier']} | {r['topology']} | {r['crates']} | {r['files']} | {r['eloc']:,} "
                f"| **{r['status']}** | - | - | - | - | - | - | - |"
            )
            continue
        lines.append(
            f"| {r['tier']} | {r['topology']} | {r['crates']} | {r['files']:,} | {r['eloc']:,} "
            f"| {_fmt_ms(r['cold_ms'])} | {r['cold_ms_per_10k_eloc']:.1f} "
            f"| {_fmt_ms(r['warm_disk_ms'])} | {_fmt_ms(r['leaf_edit_ms'])} "
            f"| {_fmt_ms(r['core_edit_only_ms'])} | {_fmt_ms(r.get('core_body_cascade_ms'))} | {_fmt_ms(r['core_edit_cascade_ms'])} "
            f"| {r['cold_peak_rss_mb']:.1f} |"
        )

    lines.extend(
        [
            "",
            "## 2. Runtime Load & Memory Footprint (Player Stripped `.rilspak`)",
            "",
            "| Tier | Topology | Unpack (100%) | Load+Validate | Dynamic Link | Total Load (100%) | Instantiate (50) | VM RSS Total / Scripts (MB) | Lazy 15% Load | Lazy 15% Scripts RSS (MB) |",
            "|---|---|---:|---:|---:|---:|---:|---:|---:|---:|",
        ]
    )
    for r in records:
        if r["status"] != "OK":
            lines.append(f"| {r['tier']} | {r['topology']} | **{r['status']}** | - | - | - | - | - | - | - |")
            continue
        lazy_load = _fmt_ms(r.get("lazy15_total_load_ms"))
        lazy_rss = (
            f"{r['lazy15_scripts_only_mb']:.1f}"
            if r.get("lazy15_scripts_only_mb") is not None
            else "-"
        )
        scripts_rss = r.get("runtime_scripts_only_mb", 0.0)
        lines.append(
            f"| {r['tier']} | {r['topology']} | {_fmt_ms(r['unpack_all_ms'])} "
            f"| {_fmt_ms(r['load_validate_all_ms'])} | {_fmt_ms(r['link_session_all_ms'])} "
            f"| **{_fmt_ms(r['total_load_all_ms'])}** | {_fmt_ms(r['instantiate_ms'])} "
            f"| {r['runtime_rss_delta_mb']:.1f} / {scripts_rss:.1f} | {lazy_load} | {lazy_rss} |"
        )

    lines.extend(
        [
            "",
            "## 3. Package & Bytecode Size",
            "",
            "| Tier | Topology | Source (MB) | Editor `.rilsbc` (MB) | Player Stripped (MB) | `.rilspak` Chunked (MB) | Whole Deflate (MB) | Player / Source | `.rilspak` / Source | Pack Time |",
            "|---|---|---:|---:|---:|---:|---:|---:|---:|---:|",
        ]
    )
    for r in records:
        if r["status"] != "OK":
            lines.append(f"| {r['tier']} | {r['topology']} | {_fmt_mb(r['source_bytes'])} | **{r['status']}** | - | - | - | - | - | - |")
            continue
        src = max(1, r["source_bytes"])
        p_ratio = 100.0 * r["player_rilsbc_bytes"] / src
        pak_ratio = 100.0 * r["rilspak_bytes"] / src
        lines.append(
            f"| {r['tier']} | {r['topology']} | {_fmt_mb(r['source_bytes'])} "
            f"| {_fmt_mb(r['editor_rilsbc_bytes'])} | {_fmt_mb(r['player_rilsbc_bytes'])} "
            f"| **{_fmt_mb(r['rilspak_bytes'])}** | {_fmt_mb(r['whole_deflate_bytes'])} "
            f"| {p_ratio:.1f}% | {pak_ratio:.1f}% | {_fmt_ms(r['pack_ms'])} |"
        )

    # Multi vs Single speedup table
    by_tier: dict[str, dict[str, dict[str, Any]]] = {}
    for r in records:
        by_tier.setdefault(r["tier"], {})[r["topology"]] = r

    speedup_rows: list[str] = []
    for tier, pair in by_tier.items():
        m = pair.get("multi")
        s = pair.get("single")
        if m and s and m["status"] == "OK" and s["status"] == "OK":
            cold_x = s["cold_ms"] / max(0.001, m["cold_ms"])
            leaf_x = (
                f"{s['leaf_edit_ms'] / max(0.001, m['leaf_edit_ms']):.2f}x"
                if (s.get("leaf_edit_ms") and m.get("leaf_edit_ms"))
                else "-"
            )
            lazy_x = (
                f"{s['total_load_all_ms'] / max(0.001, m['lazy15_total_load_ms']):.2f}x"
                if m.get("lazy15_total_load_ms")
                else "-"
            )
            speedup_rows.append(
                f"| {tier} | {cold_x:.2f}x | {leaf_x} | {lazy_x} |"
            )

    if speedup_rows:
        lines.extend(
            [
                "",
                "## 4. Multi-Crate vs Single-Crate Speedup",
                "",
                "| Tier | Cold Compile Speedup | Leaf Edit Speedup | Startup Load Speedup (Lazy 15% vs Mono 100%) |",
                "|---|---:|---:|---:|",
            ]
            + speedup_rows
        )

    md_path.write_text("\n".join(lines) + "\n", encoding="utf-8")
    return md_path, csv_path, json_path


def run_benchmark(args: argparse.Namespace) -> int:
    tiers = parse_tiers(args.tiers)
    topologies = [t.strip().lower() for t in args.topologies.split(",") if t.strip()]
    output_dir = Path(args.output_dir).resolve()
    output_dir.mkdir(parents=True, exist_ok=True)
    workers = args.workers or max(2, min(8, (os.cpu_count() or 4) // 2))

    # Validate prerequisites up front
    dll_path = resolve_dll_path()
    load_host_manifest()
    print(
        f"[ScaleBench] DLL={dll_path.name} | Workers={workers} | "
        f"Tiers={[t[0] for t in tiers]} | Topologies={topologies} | Timeout={args.timeout:.0f}s",
        flush=True,
    )

    records: list[dict[str, Any]] = []
    existing_by_key: dict[tuple[str, str], dict[str, Any]] = {}
    if args.resume and (output_dir / "results.json").is_file():
        for prev in json.loads((output_dir / "results.json").read_text(encoding="utf-8")):
            existing_by_key[(prev["tier"], prev["topology"])] = prev
    tripped_topologies: set[str] = set()

    for tier_label, target_eloc in tiers:
        for topo in topologies:
            if args.resume and (tier_label, topo) in existing_by_key:
                prev_rec = existing_by_key[(tier_label, topo)]
                if prev_rec.get("status") == "OK":
                    print(f"\n=== Tier {tier_label} | topology={topo} [RESUMED OK] ===", flush=True)
                    records.append(prev_rec)
                    continue
                if topo == "single" and prev_rec.get("status") in ("TIMEOUT", "SKIPPED_BREAKER"):
                    print(f"\n=== Tier {tier_label} | topology={topo} [RESUMED {prev_rec['status']}] ===", flush=True)
                    records.append(prev_rec)
                    tripped_topologies.add("single")
                    continue

            print(f"\n=== Tier {tier_label} ({target_eloc:,} eLOC) | topology={topo} ===", flush=True)
            if topo in tripped_topologies:
                print(f"  [SKIP] Circuit breaker tripped on earlier tier for '{topo}'.", flush=True)
                records.append(
                    {
                        "tier": tier_label,
                        "topology": topo,
                        "status": "SKIPPED_BREAKER",
                        "crates": 0,
                        "files": 0,
                        "total_lines": 0,
                        "eloc": target_eloc,
                        "source_bytes": 0,
                        "error": "Skipped due to earlier tier timeout/failure",
                    }
                )
                continue

            ws_dir = output_dir / "workspaces" / f"{tier_label}_{topo}"
            t_gen = time.perf_counter()
            plan = generate_workspace(tier_label, target_eloc, topo, ws_dir)
            gen_ms = (time.perf_counter() - t_gen) * 1000.0
            plan_json = ws_dir / "plan.json"
            plan_json.write_text(json.dumps(asdict(plan), indent=2), encoding="utf-8")
            print(
                f"  Generated {len(plan.crates)} crate(s), {plan.total_files:,} files, "
                f"{plan.total_eloc:,} eLOC ({plan.total_lines:,} total lines, "
                f"{plan.total_source_bytes / (1024*1024):.2f} MB) in {gen_ms:.0f} ms",
                flush=True,
            )

            rec: dict[str, Any] = {
                "tier": tier_label,
                "topology": topo,
                "status": "OK",
                "crates": len(plan.crates),
                "files": plan.total_files,
                "total_lines": plan.total_lines,
                "eloc": plan.total_eloc,
                "source_bytes": plan.total_source_bytes,
                "error": "",
            }

            try:
                # Phase 1: Pure cold compile + package `.rilspak`
                p1 = _run_worker_phase(
                    "compile_cold",
                    plan_json,
                    workers,
                    args.timeout,
                    no_recycle_cold=args.no_recycle_cold,
                )
                if p1["status"] != "OK":
                    rec["status"] = p1["status"]
                    rec["error"] = p1.get("error", "")
                    print(f"  [FAIL] compile_cold: {rec['status']} - {rec['error']}", flush=True)
                    if topo == "single" and p1["status"] == "TIMEOUT":
                        tripped_topologies.add("single")
                    records.append(rec)
                    write_reports(records, output_dir, workers, args.timeout)
                    continue

                rec.update(p1)
                rec["cold_ms_per_10k_eloc"] = (
                    p1["cold_ms"] / max(1.0, plan.total_eloc / 10_000.0)
                )
                print(
                    f"  ColdCompile: {_fmt_ms(p1['cold_ms'])} "
                    f"({rec['cold_ms_per_10k_eloc']:.1f} ms/1w) | "
                    f"peak_rss={p1['cold_peak_rss_mb']:.1f} MB",
                    flush=True,
                )
                print(
                    f"  Size: src={_fmt_mb(plan.total_source_bytes)} MB | "
                    f"editor={_fmt_mb(p1['editor_rilsbc_bytes'])} MB | "
                    f"player={_fmt_mb(p1['player_rilsbc_bytes'])} MB | "
                    f"rilspak={_fmt_mb(p1['rilspak_bytes'])} MB | "
                    f"deflate={_fmt_mb(p1['whole_deflate_bytes'])} MB",
                    flush=True,
                )

                # Phase 2: Warm disk cache build (fresh process, untouched clean sources)
                p2 = _run_worker_phase(
                    "compile_warm_disk",
                    plan_json,
                    workers,
                    args.timeout,
                    no_recycle_cold=args.no_recycle_cold,
                )
                if p2["status"] == "OK":
                    rec["warm_disk_ms"] = p2["warm_disk_ms"]
                    rec["warm_disk_peak_rss_mb"] = p2["warm_disk_peak_rss_mb"]
                    print(
                        f"  WarmDisk: {_fmt_ms(p2['warm_disk_ms'])} "
                        f"(peak_rss={p2['warm_disk_peak_rss_mb']:.1f} MB)",
                        flush=True,
                    )
                else:
                    rec["warm_disk_ms"] = None
                    print(f"  [WARN] warm_disk: {p2['status']} - {p2.get('error')}", flush=True)

                # Phase 3: Leaf edit incremental compile (1 warm shard on target crate)
                p_leaf = _run_worker_phase(
                    "compile_leaf_edit", plan_json, 1, args.timeout
                )
                if p_leaf["status"] == "OK":
                    rec["leaf_edit_ms"] = p_leaf["leaf_edit_ms"]
                    print(
                        f"  LeafEdit: {_fmt_ms(p_leaf['leaf_edit_ms'])} "
                        f"(peak_rss={p_leaf['leaf_edit_peak_rss_mb']:.1f} MB)",
                        flush=True,
                    )
                else:
                    rec["leaf_edit_ms"] = None
                    print(f"  [WARN] leaf_edit: {p_leaf['status']} - {p_leaf.get('error')}", flush=True)

                # Phase 4: Core edit incremental compile (+ cascade for multi)
                if args.skip_core_cascade:
                    rec["core_edit_only_ms"] = None
                    rec["core_body_cascade_ms"] = None
                    rec["core_edit_cascade_ms"] = None
                else:
                    p_core = _run_worker_phase(
                        "compile_core_edit",
                        plan_json,
                        workers,
                        args.timeout,
                        no_recycle_cold=args.no_recycle_cold,
                    )
                    if p_core["status"] == "OK":
                        rec["core_edit_only_ms"] = p_core["core_edit_only_ms"]
                        rec["core_body_cascade_ms"] = p_core.get("core_body_cascade_ms")
                        rec["core_edit_cascade_ms"] = p_core["core_edit_cascade_ms"]
                        print(
                            f"  CoreEdit: 1-crate={_fmt_ms(p_core['core_edit_only_ms'])} | "
                            f"body_ec={_fmt_ms(p_core.get('core_body_cascade_ms'))} | "
                            f"abi_cascade={_fmt_ms(p_core['core_edit_cascade_ms'])}",
                            flush=True,
                        )
                    else:
                        rec["core_edit_only_ms"] = None
                        rec["core_body_cascade_ms"] = None
                        rec["core_edit_cascade_ms"] = None
                        print(f"  [WARN] core_edit: {p_core['status']} - {p_core.get('error')}", flush=True)

                # Phase 5: Full runtime load (fresh process, 100%)
                p3 = _run_worker_phase(
                    "runtime_load", plan_json, workers, args.timeout, lazy_fraction=1.0
                )
                if p3["status"] == "OK":
                    rec["unpack_all_ms"] = p3["unpack_ms"]
                    rec["load_validate_all_ms"] = p3["load_validate_ms"]
                    rec["link_session_all_ms"] = p3["link_session_ms"]
                    rec["total_load_all_ms"] = p3["total_load_ms"]
                    rec["instantiate_ms"] = p3["instantiate_ms"]
                    rec["runtime_rss_delta_mb"] = p3["rss_delta_mb"]
                    rec["runtime_scripts_only_mb"] = p3["rss_scripts_only_mb"]
                    rec["runtime_peak_rss_mb"] = p3["peak_rss_mb"]
                    print(
                        f"  Load 100%: total={_fmt_ms(p3['total_load_ms'])} "
                        f"(unpack={_fmt_ms(p3['unpack_ms'])}, "
                        f"load+val={_fmt_ms(p3['load_validate_ms'])}, "
                        f"link={_fmt_ms(p3['link_session_ms'])}) | "
                        f"inst({p3['instantiated_behaviours']})={_fmt_ms(p3['instantiate_ms'])} | "
                        f"rss_total={p3['rss_delta_mb']:.1f} MB (scripts={p3['rss_scripts_only_mb']:.1f} MB)",
                        flush=True,
                    )
                else:
                    rec["status"] = p3["status"]
                    rec["error"] = p3.get("error", "")
                    print(f"  [FAIL] runtime_load: {p3['status']} - {p3.get('error')}", flush=True)

                # Phase 6: Lazy 15% startup load (multi-crate only)
                if topo == "multi" and rec["status"] == "OK":
                    p4 = _run_worker_phase(
                        "runtime_load",
                        plan_json,
                        workers,
                        args.timeout,
                        lazy_fraction=0.15,
                    )
                    if p4["status"] == "OK":
                        rec["lazy15_crates"] = p4["loaded_crate_count"]
                        rec["lazy15_total_load_ms"] = p4["total_load_ms"]
                        rec["lazy15_rss_delta_mb"] = p4["rss_delta_mb"]
                        rec["lazy15_scripts_only_mb"] = p4["rss_scripts_only_mb"]
                        print(
                            f"  Load Lazy 15% ({p4['loaded_crate_count']} crates): "
                            f"total={_fmt_ms(p4['total_load_ms'])} | "
                            f"rss_total={p4['rss_delta_mb']:.1f} MB (scripts={p4['rss_scripts_only_mb']:.1f} MB)",
                            flush=True,
                        )

                records.append(rec)
                write_reports(records, output_dir, workers, args.timeout)
            finally:
                if not args.keep_generated and ws_dir.exists():
                    shutil.rmtree(ws_dir, ignore_errors=True)

    md_path, csv_path, json_path = write_reports(records, output_dir, workers, args.timeout)
    print(f"\n[ScaleBench] Done! Reports written to:")
    print(f"  Markdown: {md_path}")
    print(f"  CSV:      {csv_path}")
    print(f"  JSON:     {json_path}")
    return 0


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--tiers",
        default=DEFAULT_TIERS,
        help=f"Comma-separated eLOC tiers (default: {DEFAULT_TIERS})",
    )
    parser.add_argument(
        "--topologies",
        default="multi,single",
        help="Comma-separated topologies to test: multi,single (default: multi,single)",
    )
    parser.add_argument(
        "--workers",
        type=int,
        default=0,
        help="Compiler worker shards for multi-crate builds (default: clamp(cpu/2, 2..8))",
    )
    parser.add_argument(
        "--timeout",
        type=float,
        default=300.0,
        help="Per-phase timeout in seconds (default: 300)",
    )
    parser.add_argument(
        "--output-dir",
        default=str(DEFAULT_OUTPUT_DIR),
        help=f"Output directory for workspaces and reports (default: {DEFAULT_OUTPUT_DIR})",
    )
    parser.add_argument(
        "--keep-generated",
        action="store_true",
        help="Keep generated synthetic workspaces and caches after each tier finishes",
    )
    parser.add_argument(
        "--resume",
        action="store_true",
        help="Resume from existing results.json in --output-dir, skipping OK entries",
    )
    parser.add_argument(
        "--no-recycle-cold",
        action="store_true",
        help="Disable per-crate worker runtime recycling during multi-crate cold builds (matches current persistent RilsEditorCompilerSession memory behavior)",
    )
    parser.add_argument(
        "--skip-core-cascade",
        action="store_true",
        help="Skip the full core-edit cascade rebuild phase for faster compile/load regression runs",
    )
    # Internal worker arguments
    parser.add_argument("--_worker", dest="worker_phase", default=None, help=argparse.SUPPRESS)
    parser.add_argument("--plan-json", default=None, help=argparse.SUPPRESS)
    parser.add_argument("--lazy-fraction", type=float, default=1.0, help=argparse.SUPPRESS)
    return parser


def main(argv: list[str] | None = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)
    if args.worker_phase:
        if args.worker_phase == "compile_cold":
            res = _worker_compile_cold(args)
        elif args.worker_phase == "compile_warm_disk":
            res = _worker_compile_warm_disk(args)
        elif args.worker_phase == "compile_leaf_edit":
            res = _worker_compile_leaf_edit(args)
        elif args.worker_phase == "compile_core_edit":
            res = _worker_compile_core_edit(args)
        elif args.worker_phase == "runtime_load":
            res = _worker_runtime_load(args)
        else:
            raise ValueError(f"Unknown worker phase: {args.worker_phase}")
        print(json.dumps(res, ensure_ascii=False))
        return 0
    return run_benchmark(args)


if __name__ == "__main__":
    raise SystemExit(main())
