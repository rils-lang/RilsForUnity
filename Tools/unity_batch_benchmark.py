#!/usr/bin/env python3
"""Real Unity Editor BatchMode end-to-end import + build scale benchmark.

Generates synthetic multi-crate Rils workspaces using `Tools/scale_benchmark.py`,
stages them into Unity (`Assets/_RilsBenchTmp`), runs `Unity.exe -batchmode`
invoking `Rils.Unity.Editor.RilsBatchModeBenchmark.RunFromCommandLine`, and records
real Unity AssetDatabase import time, topological multi-crate compile time, warm
no-op `.fp` cache hit time, single-file `LeafEdit` reimport + compile time,
body-only `CoreEdit` Early Cutoff time, and live Unity Editor RSS / Peak RSS.

Temporary benchmark crates are always deleted from `Assets/_RilsBenchTmp` after
each tier so the repository stays clean. Reports are saved under ignored
`Tools/.local/unity-batch-bench/`.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path
from typing import Any

TOOLS_DIR = Path(__file__).resolve().parent
PROJECT_DIR = TOOLS_DIR.parent
DEFAULT_OUT_DIR = TOOLS_DIR / ".local" / "unity-batch-bench"
ASSETS_BENCH_REL = "Assets/_RilsBenchTmp"

sys.path.insert(0, str(TOOLS_DIR))
import scale_benchmark as sb  # noqa: E402


def resolve_unity_exe(explicit: str | None) -> Path:
    if explicit:
        p = Path(explicit)
        if not p.is_file():
            raise FileNotFoundError(f"Unity executable not found: {p}")
        return p
    cfg_path = TOOLS_DIR / ".local" / "config.json"
    if cfg_path.is_file():
        cfg = json.loads(cfg_path.read_text(encoding="utf-8"))
        saved = cfg.get("unity_path") or cfg.get("unity_exe")
        if saved and Path(saved).is_file():
            return Path(saved)
    default_hub = Path(r"C:\Program Files\Unity\Hub\Editor\2022.3.62f3\Editor\Unity.exe")
    if default_hub.is_file():
        return default_hub
    raise FileNotFoundError("Could not locate Unity.exe; pass --unity <path>.")


def rewrite_builtin_dep_paths(staged_dir: Path, assets_bench_dir: Path) -> None:
    """Point every `[dependencies.rils_for_unity]` path to the relative path from `Assets/_RilsBenchTmp/<crate>`."""
    builtin_dir = sb.BUILTIN_RILS_CRATE.resolve()
    pattern = re.compile(
        r'(\[dependencies\.rils_for_unity\]\s*\n\s*path\s*=\s*")([^"]+)(")',
        re.MULTILINE,
    )
    for manifest in staged_dir.rglob("rils.toml"):
        rel_crate = manifest.parent.relative_to(staged_dir)
        final_crate_dir = (assets_bench_dir / rel_crate).resolve()
        new_rel = os.path.relpath(builtin_dir, final_crate_dir).replace("\\", "/")
        text = manifest.read_text(encoding="utf-8")
        updated, count = pattern.subn(rf"\g<1>{new_rel}\g<3>", text, count=1)
        if count != 1:
            raise RuntimeError(f"Failed to rewrite rils_for_unity dep path in {manifest}")
        manifest.write_text(updated, encoding="utf-8", newline="\n")


def run_tier(
    unity_exe: Path,
    tier_label: str,
    target_eloc: int,
    out_dir: Path,
    timeout_sec: float,
) -> dict[str, Any]:
    tier_dir = out_dir / tier_label
    staged_dir = tier_dir / "staged"
    if staged_dir.exists():
        shutil.rmtree(staged_dir)
    tier_dir.mkdir(parents=True, exist_ok=True)

    # Generate identical multi-crate synthetic workspace as `scale_benchmark.py`.
    plan = sb.generate_workspace(tier_label, target_eloc, "multi", staged_dir)
    assets_bench_dir = (PROJECT_DIR / ASSETS_BENCH_REL).resolve()
    rewrite_builtin_dep_paths(staged_dir, assets_bench_dir)

    leaf_rel = Path(plan.leaf_edit_file).resolve().relative_to(staged_dir.resolve())
    core_rel = Path(plan.core_edit_file).resolve().relative_to(staged_dir.resolve())
    leaf_target = assets_bench_dir / leaf_rel
    core_target = assets_bench_dir / core_rel

    meta = plan.leaf_edit_meta
    leaf1_src = sb._render_feature_module(
        meta["feat_idx"],
        meta["mod_idx"],
        meta["core_import"],
        meta["sys_call_import"],
        meta["sys_call_fn"],
        edit_salt=77,
    )
    leaf2_src = sb._render_feature_module(
        meta["feat_idx"],
        meta["mod_idx"],
        meta["core_import"],
        meta["sys_call_import"],
        meta["sys_call_fn"],
        edit_salt=154,
    )
    core_body_src = sb._render_core_base_file(edit_salt=0, body_salt=123)

    cfg_path = tier_dir / "bench_config.json"
    res_path = tier_dir / "bench_result.json"
    log_path = tier_dir / "unity.log"
    if res_path.exists():
        res_path.unlink()

    cfg_payload = {
        "tierLabel": tier_label,
        "stagedDir": str(staged_dir.resolve()),
        "assetsBenchRelDir": ASSETS_BENCH_REL,
        "leafEditTargetFullPath": str(leaf_target),
        "leafEdit1Source": leaf1_src,
        "leafEdit2Source": leaf2_src,
        "coreEditTargetFullPath": str(core_target),
        "coreEditBodySource": core_body_src,
    }
    cfg_path.write_text(json.dumps(cfg_payload, indent=2), encoding="utf-8")

    cmd = [
        str(unity_exe),
        "-batchmode",
        "-nographics",
        "-quit",
        "-projectPath",
        str(PROJECT_DIR),
        "-executeMethod",
        "Rils.Unity.Editor.RilsBatchModeBenchmark.RunFromCommandLine",
        "-rilsBenchConfig",
        str(cfg_path.resolve()),
        "-rilsBenchOut",
        str(res_path.resolve()),
        "-logFile",
        str(log_path.resolve()),
    ]

    print(
        f"[unity-bench] Running {tier_label} multi "
        f"({len(plan.crates)} crates, {plan.total_files} files, {plan.total_eloc:,} eLOC)..."
    )
    proc = subprocess.run(cmd, cwd=PROJECT_DIR, timeout=timeout_sec)

    # Belt-and-suspenders cleanup if Unity crashed before finally ran.
    if assets_bench_dir.exists():
        shutil.rmtree(assets_bench_dir, ignore_errors=True)
    meta_file = Path(str(assets_bench_dir) + ".meta")
    if meta_file.exists():
        meta_file.unlink(missing_ok=True)
    if staged_dir.exists():
        shutil.rmtree(staged_dir, ignore_errors=True)

    if proc.returncode != 0 or not res_path.is_file():
        tail = ""
        if log_path.is_file():
            lines = log_path.read_text(encoding="utf-8", errors="replace").splitlines()
            tail = "\n".join(lines[-40:])
        raise RuntimeError(
            f"Unity BatchMode benchmark failed for {tier_label} (exit={proc.returncode}).\n{tail}"
        )

    result = json.loads(res_path.read_text(encoding="utf-8"))
    result["crateCount"] = len(plan.crates)
    result["fileCount"] = plan.total_files
    result["totalEloc"] = plan.total_eloc
    result["sourceBytes"] = plan.total_source_bytes
    return result


def fmt_ms(ms: float) -> str:
    if ms >= 1000.0:
        return f"{ms / 1000.0:.2f} s"
    return f"{ms:.1f} ms"


def write_report(results: list[dict[str, Any]], out_dir: Path) -> Path:
    lines = [
        "# RilsForUnity Unity BatchMode End-to-End Benchmark",
        "",
        "| Tier | Crates | Files | eLOC | Cold Import | Cold Build | Warm No-Op | LeafEdit #1 (Import + Build) | LeafEdit #2 Warm (Import + Build) | CoreEdit Body EC (Import + Build) | Unity Baseline RSS | Peak RSS | Post-Cold / Reclaim RSS | Workers (Cold -> Leaf -> Reclaim) |",
        "| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |",
    ]
    for r in results:
        lines.append(
            f"| {r['tierLabel']} multi | {r['crateCount']} | {r['fileCount']:,} | {r['totalEloc']:,} | "
            f"{fmt_ms(r['coldImportMs'])} | {fmt_ms(r['coldBuildMs'])} | {fmt_ms(r['warmNoopMs'])} | "
            f"{fmt_ms(r['leaf1ReimportMs'])} + {fmt_ms(r['leaf1BuildMs'])} | "
            f"{fmt_ms(r['leaf2ReimportMs'])} + {fmt_ms(r['leaf2BuildMs'])} | "
            f"{fmt_ms(r['coreBodyReimportMs'])} + {fmt_ms(r['coreBodyBuildMs'])} | "
            f"{r['baselineWsMb']:.0f} MB | {max(r['peakAfterColdMb'], r['peakAfterCoreBodyMb']):.0f} MB | "
            f"{r['wsAfterColdMb']:.0f} MB / {r['wsAfterReclaimMb']:.0f} MB | "
            f"{r['activeWorkersAfterCold']} -> {r['activeWorkersAfterLeaf2']} -> {r['activeWorkersAfterReclaim']} |"
        )
    lines.append("")
    report_path = out_dir / "report.md"
    report_path.write_text("\n".join(lines), encoding="utf-8", newline="\n")
    (out_dir / "results.json").write_text(json.dumps(results, indent=2), encoding="utf-8")
    return report_path


def main() -> int:
    parser = argparse.ArgumentParser(description="Run real Unity BatchMode end-to-end Rils scale benchmark.")
    parser.add_argument("--tiers", default="10w,20w", help="Comma-separated eLOC tiers (default: 10w,20w)")
    parser.add_argument("--unity", default=None, help="Path to Unity.exe (defaults to Tools/.local/config.json)")
    parser.add_argument("--output-dir", default=str(DEFAULT_OUT_DIR), help="Output directory for results and logs")
    parser.add_argument("--timeout", type=float, default=600.0, help="Per-tier timeout in seconds")
    args = parser.parse_args()

    unity_exe = resolve_unity_exe(args.unity)
    out_dir = Path(args.output_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    tiers = sb.parse_tiers(args.tiers)

    results: list[dict[str, Any]] = []
    for label, target_eloc in tiers:
        res = run_tier(unity_exe, label, target_eloc, out_dir, args.timeout)
        results.append(res)
        print(
            f"[unity-bench] {label} DONE: import={fmt_ms(res['coldImportMs'])}, "
            f"coldBuild={fmt_ms(res['coldBuildMs'])}, warmNoop={fmt_ms(res['warmNoopMs'])}, "
            f"leaf2={fmt_ms(res['leaf2ReimportMs'])}+{fmt_ms(res['leaf2BuildMs'])}, "
            f"coreBody={fmt_ms(res['coreBodyReimportMs'])}+{fmt_ms(res['coreBodyBuildMs'])}, "
            f"peakRSS={max(res['peakAfterColdMb'], res['peakAfterCoreBodyMb']):.0f} MB, "
            f"reclaimRSS={res['wsAfterReclaimMb']:.0f} MB"
        )

    report_path = write_report(results, out_dir)
    print("\n" + report_path.read_text(encoding="utf-8"))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
