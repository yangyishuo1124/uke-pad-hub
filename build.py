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


def build_pen_helpers(compiler: Path, out_dir: Path, env: dict[str, str]) -> Path:
    destination = out_dir / "pen-helpers"
    destination.mkdir(exist_ok=True)
    sources = ROOT / "src/pen-helpers"
    flags = [str(compiler), "/nologo", "/utf-8", "/W4", "/WX", "/O2", "/MT",
             "/I" + str(ROOT / "src/driver")]
    bridge = [*flags, "/TC", "/std:c11", "/D_CRT_SECURE_NO_WARNINGS", "/DUNICODE", "/D_UNICODE",
              str(sources / "bridge/UkePenBridge.c"), "/Fe:" + str(destination / "UkePenBridge.exe"),
              "/link", "hid.lib", "setupapi.lib", "cfgmgr32.lib", "user32.lib", "advapi32.lib", "ole32.lib"]
    radio = [*flags, "/std:c++20", "/EHsc", str(sources / "pro-radio/UkePenProRadio.cpp"),
             "/Fe:" + str(destination / "UkePenProRadio.exe"), "/link", "windowsapp.lib", "runtimeobject.lib",
             "ole32.lib", "oleaut32.lib", "advapi32.lib", "user32.lib", "mincore.lib"]
    pair_source = sources / "autopair"
    pairing = [*flags, "/std:c++20", "/EHsc", "/D_CRT_SECURE_NO_WARNINGS", "/I" + str(pair_source / "portable"),
               str(pair_source / "src/UkePenAutoPair.cpp"), str(pair_source / "portable/autopair_core.cpp"),
               "/Fe:" + str(destination / "UkePenAutoPair.exe"), "/link", "windowsapp.lib", "runtimeobject.lib",
               "ole32.lib", "oleaut32.lib", "advapi32.lib", "user32.lib", "mincore.lib", "hid.lib",
               "setupapi.lib", "cfgmgr32.lib"]
    for command in (bridge, radio, pairing):
        subprocess.run(command, cwd=destination, env=env, check=True)
    return destination


def build_hub(vc: Path, arch: str, out_dir: Path, env: dict[str, str], compile_only: bool) -> None:
    compiler = vc / f"bin/Hostx64/{arch}/cl.exe"
    bridge = out_dir / "UkeHardware.dll"
    sources = [ROOT / "winui/HardwareBridge.cpp", ROOT / "src/telemetry.cpp"]
    flags = [str(compiler), "/nologo", "/std:c++20", "/utf-8", "/W4", "/WX", "/O2", "/MT", "/EHsc"]
    if compile_only:
        for source in sources:
            subprocess.run([*flags, "/c", str(source), "/Fo:" + str(out_dir / source.with_suffix(".obj").name)],
                           cwd=out_dir, env=env, check=True)
        return
    subprocess.run([*flags, "/LD", *(str(source) for source in sources), "/Fe:" + str(bridge), "/link",
                    "advapi32.lib", "ole32.lib", "oleaut32.lib", "runtimeobject.lib", "mincore.lib"],
                   cwd=out_dir, env=env, check=True)
    helpers = build_pen_helpers(compiler, out_dir, env)
    dotnet = os.environ.get("UKE_DOTNET") or "dotnet"
    platform = "ARM64" if arch == "arm64" else "x64"
    subprocess.run([dotnet, "publish", str(ROOT / "winui/UkePadHub.csproj"), "-c", "Release",
                    f"-p:Platform={platform}", f"-p:HardwareBridgePath={bridge}", f"-p:PenHelpersPath={helpers}",
                    "-o", str(out_dir / "hub")], cwd=ROOT, check=True)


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
