"""THIRD-PARTY-NOTICES.txt for our wgpu-native build: every crate compiled into the Windows DLL (normal dependencies
for the target -- no build tools), each with its license expression and its own license files, as MIT, Apache-2.0,
BSD, Zlib and ISC ask of anything shipping the binary.

    python third_party_notices.py <wgpu-native checkout> <out file>
"""
import json
import os
import subprocess
import sys

TARGET = "x86_64-pc-windows-msvc"
LICENSE_PREFIXES = ("license", "licence", "copying", "notice", "copyright", "unlicense")


def main():
    source, out = sys.argv[1], sys.argv[2]
    tree = subprocess.run(["cargo", "tree", "-e", "normal", "--target", TARGET, "--prefix", "none", "-f", "{p}"],
                          cwd=source, capture_output=True, text=True, encoding="utf-8", check=True).stdout
    wanted = set()
    for line in tree.splitlines():
        parts = line.replace("(*)", "").split()
        if len(parts) >= 2:
            wanted.add((parts[0], parts[1].lstrip("v")))
    metadata = json.loads(subprocess.run(["cargo", "metadata", "--format-version", "1", "--filter-platform", TARGET],
                                         cwd=source, capture_output=True, text=True, encoding="utf-8", check=True).stdout)
    sections = []
    for package in sorted(metadata["packages"], key=lambda p: (p["name"], p["version"])):
        if (package["name"], package["version"]) not in wanted:
            continue
        folder = os.path.dirname(package["manifest_path"])
        texts = []
        for name in sorted(os.listdir(folder)):
            if name.lower().startswith(LICENSE_PREFIXES) and os.path.isfile(os.path.join(folder, name)):
                with open(os.path.join(folder, name), encoding="utf-8", errors="replace") as f:
                    texts.append(f"--- {name} ---\n{f.read().strip()}\n")
        if package.get("license_file"):
            path = os.path.join(folder, package["license_file"])
            if os.path.isfile(path) and not any(os.path.basename(path) in t for t in texts):
                with open(path, encoding="utf-8", errors="replace") as f:
                    texts.append(f"--- {package['license_file']} ---\n{f.read().strip()}\n")
        header = f"{package['name']} {package['version']} -- {package.get('license') or 'see license file'}"
        if package.get("repository"):
            header += f"\n{package['repository']}"
        if not texts:
            texts.append("(No license file in the published crate; the license expression above applies.)\n")
        sections.append(header + "\n\n" + "\n".join(texts))
    with open(out, "w", encoding="utf-8", newline="\n") as f:
        f.write("wgpu-native as built by ManaRenderer (Tools/Native/build-wgpu.ps1) contains the following crates.\n")
        f.write("Each is used under the license shown; where a choice is offered (MIT OR Apache-2.0), MIT applies.\n\n")
        f.write(("\n" + "=" * 100 + "\n\n").join(sections))
        # The full texts, for the crates above that name a license without shipping a copy of it.
        for name in ("LICENSE.MIT", "LICENSE.APACHE"):
            path = os.path.join(source, name)
            if os.path.isfile(path):
                with open(path, encoding="utf-8") as text:
                    f.write("\n" + "=" * 100 + f"\n\nStandard license text ({name}):\n\n" + text.read().strip() + "\n")
    print(f"{out}: {len(sections)} crates")


if __name__ == "__main__":
    main()
