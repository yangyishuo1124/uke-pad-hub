#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
"""Build native ARM64 (or x64 compile-check) UkePadHub control center for Xiaomi Pad 7 (uke) WoA."""
from __future__ import annotations

import argparse
import os
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parent
DEFAULT_SDK_VERSION = ".".join(("10", "0", "26100", "0"))


def find_msvc() -> Path:
    env = os.environ.get("UKE_MSVC_DIR", "").strip()
    if env and Path(env).is_dir():
        return Path(env).resolve()
    vswhere = (
        Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)"))
        / "Microsoft Visual Studio"
        / "Installer"
        / "vswhere.exe"
    )
    if vswhere.is_file():
        res = subprocess.run(
            [str(vswhere), "-latest", "-products", "*", "-property", "installationPath"],
            capture_output=True,
            text=True,
            check=False,
        )
        inst = res.stdout.strip()
        if inst:
            msvc_root = Path(inst) / "VC" / "Tools" / "MSVC"
            if msvc_root.is_dir():
                vers = sorted((p for p in msvc_root.iterdir() if p.is_dir()), reverse=True)
                if vers:
                    return vers[0].resolve()
    raise SystemExit("MSVC toolset not found; set UKE_MSVC_DIR to your VC\\Tools\\MSVC\\<version> directory.")


def find_sdk() -> tuple[Path, str]:
    sdk = Path(os.environ.get("UKE_SDK_DIR", r"C:\Program Files (x86)\Windows Kits\10")).resolve()
    inc_root = sdk / "Include"
    if not inc_root.is_dir():
        raise SystemExit(f"Windows SDK Include directory not found under {sdk}")
    vers = sorted([p.name for p in inc_root.iterdir() if p.is_dir() and p.name.startswith("10.0.")], reverse=True)
    if not vers:
        raise SystemExit(f"No 10.0.* Windows SDK version found under {inc_root}")
    chosen = DEFAULT_SDK_VERSION if DEFAULT_SDK_VERSION in vers else vers[0]
    return sdk, chosen


def compile_pen_modules(compiler: Path, out_dir: Path, env: dict[str, str]) -> list[str]:
    sources = ROOT / "src/pen-helpers"
    pairing = sources / "autopair/portable"
    flags = [str(compiler), "/nologo", "/c", "/utf-8", "/W4", "/WX", "/O2", "/MT",
             "/D_CRT_SECURE_NO_WARNINGS", "/I" + str(ROOT / "src/driver"), "/I" + str(pairing)]
    objects = []
    for source in (sources / "bridge/UkePenBridge.c", sources / "pro-radio/UkePenProRadio.cpp",
                   sources / "autopair/src/UkePenAutoPair.cpp", pairing / "autopair_core.cpp"):
        language = ["/TC", "/std:c11", "/DUNICODE", "/D_UNICODE"] if source.suffix == ".c" else ["/std:c++20", "/EHsc"]
        obj = str(out_dir / (source.stem + ".obj"))
        subprocess.run([*flags, *language, str(source), "/Fo:" + obj], cwd=out_dir, env=env, check=True)
        objects.append(obj)
    return objects


def build_hub(vc: Path, arch: str, out_dir: Path, env: dict[str, str], compile_only: bool) -> None:
    compiler = vc / f"bin/Hostx64/{arch}/cl.exe"
    bridge = out_dir / "UkeHardware.dll"
    sources = [ROOT / "winui/HardwareBridge.cpp", ROOT / "src/telemetry.cpp"]
    flags = [str(compiler), "/nologo", "/std:c++20", "/utf-8", "/W4", "/WX", "/O2", "/MT", "/EHsc"]
    modules = compile_pen_modules(compiler, out_dir, env)
    if compile_only:
        for source in sources:
            subprocess.run([*flags, "/c", str(source), "/Fo:" + str(out_dir / source.with_suffix(".obj").name)],
                           cwd=out_dir, env=env, check=True)
        return
    subprocess.run([*flags, "/LD", *modules, *(str(source) for source in sources), "/Fe:" + str(bridge), "/link",
                    "advapi32.lib", "ole32.lib", "oleaut32.lib", "runtimeobject.lib", "mincore.lib",
                    "windowsapp.lib", "hid.lib", "setupapi.lib", "cfgmgr32.lib", "user32.lib"],
                   cwd=out_dir, env=env, check=True)
    dotnet = os.environ.get("UKE_DOTNET") or "dotnet"
    platform = "ARM64" if arch == "arm64" else "x64"
    subprocess.run([dotnet, "publish", str(ROOT / "winui/UkePadHub.csproj"), "-c", "Release",
                    f"-p:Platform={platform}", f"-p:HardwareBridgePath={bridge}",
                    "-o", str(out_dir / "integrated")], cwd=ROOT, check=True)


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--arch", choices=("arm64", "x64"), default="arm64", help="Target architecture (default: arm64)")
    ap.add_argument("--compile-only", action="store_true", help="Compile objects only (/c) for static analysis / CI")
    args = ap.parse_args()

    vc = find_msvc()
    sdk, sdk_ver = find_sdk()
    out_dir = ROOT / "out" / args.arch
    out_dir.mkdir(parents=True, exist_ok=True)

    env = os.environ.copy()
    env["PATH"] = os.pathsep.join([
        str(vc / f"bin/Hostx64/{args.arch}"),
        str(vc / "bin/Hostx64/x64"),
        env.get("PATH", ""),
    ])
    env["INCLUDE"] = os.pathsep.join([
        str(vc / "include"),
        str(sdk / f"Include/{sdk_ver}/um"),
        str(sdk / f"Include/{sdk_ver}/shared"),
        str(sdk / f"Include/{sdk_ver}/ucrt"),
        str(sdk / f"Include/{sdk_ver}/winrt"),
        str(sdk / f"Include/{sdk_ver}/cppwinrt"),
    ])
    env["LIB"] = os.pathsep.join([
        str(vc / f"lib/{args.arch}"),
        str(sdk / f"Lib/{sdk_ver}/um/{args.arch}"),
        str(sdk / f"Lib/{sdk_ver}/ucrt/{args.arch}"),
    ])

    build_hub(vc, args.arch, out_dir, env, args.compile_only)


if __name__ == "__main__":
    main()
