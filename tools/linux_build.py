#!/usr/bin/env python3
"""Build Parso and the Pango solution on Linux, and stage run folders for automated checks.

The repo is copied into a work folder first (default /tmp/lmm-build, or $LMM_BUILD_DIR),
so bin/, obj/ and packages/ never appear in the repo. Later builds only copy changed files
and reuse bin/obj there.

  linux_build.py build                  # Parso and Pango
  linux_build.py build parso            # or: pango
  linux_build.py stage parso /tmp/lmm-run/parso
  linux_build.py stage exit /tmp/lmm-run/exit --set PaymentServiceEnabled=true
  linux_build.py stage entry /tmp/lmm-run/entry --cloud http://127.0.0.1:8099/

Pango is built with the .NET 8 SDK's MSBuild against the .NET Framework 4.8 reference
assemblies (NuGet). The output checks that the code compiles and runs under Mono; it is not
the deployable build: resources are stored preserialized, which needs four extra DLLs that a
Windows build does not ship, and the AMP project gets the Newtonsoft.Json 13.0.3 its HintPath
names, which hides the HintPath trap that only a Windows build shows.

Staging copies a build output and edits only the copy's settings:
  entry/exit: HardwareMode and (Exit) PaymentProcessor LinuxController, LinuxControllerHost
              127.0.0.1:1994, no alert mail, LiteDB file <role>.db in the run folder, PangoUrl
              the local cloud stub (tools/pango_cloud_stub.py) unless --cloud keep.
  parso:      listens on 127.0.0.1, every TestingMode simulator on, no Picob clock set,
              templates from the app folder.
--set KEY=VALUE overrides or adds an appSetting (entry/exit) or a ':'-separated key (parso).

Requires: dotnet-sdk-8.0 (and mono-complete, libgdiplus to run Pango), access to nuget.org.
"""

import argparse
import io
import json
import os
import re
import shutil
import subprocess
import sys
import urllib.request
import xml.etree.ElementTree as ET
import zipfile

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PROJECTS = ["PangoAppQR-develop", "Parso-main"]
SKIP_DIRS = {"bin", "obj", "packages", ".vs", ".git"}
KEEP_FILES = {"Directory.Build.props"}

TOOL_PACKAGES = {
    "refasm": ("Microsoft.NETFramework.ReferenceAssemblies.net48", "1.0.3"),
    "webtargets": ("MSBuild.Microsoft.VisualStudio.Web.targets", "14.0.0.3"),
    "resext": ("System.Resources.Extensions", "4.6.0"),
}
# AA.PangoApp.Payments.AMP's HintPath names 13.0.3 while its packages.config lists 13.0.1
EXTRA_PANGO_PACKAGES = [("Newtonsoft.Json", "13.0.3")]
# Needed at run time by System.Resources.Extensions (preserialized resources)
RUNTIME_PACKAGES = [
    ("System.Memory", "4.5.4", "lib/net461/System.Memory.dll"),
    ("System.Buffers", "4.5.1", "lib/net461/System.Buffers.dll"),
    ("System.Runtime.CompilerServices.Unsafe", "4.5.3", "lib/net461/System.Runtime.CompilerServices.Unsafe.dll"),
    ("System.Numerics.Vectors", "4.5.0", "lib/net46/System.Numerics.Vectors.dll"),
]

PROPS = """<Project>
  <PropertyGroup>
    <GenerateResourceUsePreserializedResources>true</GenerateResourceUsePreserializedResources>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="System.Resources.Extensions">
      <HintPath>{dll}</HintPath>
    </Reference>
  </ItemGroup>
</Project>
"""


def work_dir(args):
    return os.path.abspath(args.work or os.environ.get("LMM_BUILD_DIR") or "/tmp/lmm-build")


def sync_tree(src, dst):
    """Copy changed files from src to dst and delete files that src no longer has.
    bin/, obj/ and packages/ in dst are left alone."""
    copied = removed = 0
    for root, dirs, files in os.walk(src):
        dirs[:] = [d for d in dirs if d not in SKIP_DIRS]
        rel = os.path.relpath(root, src)
        troot = os.path.join(dst, rel)
        os.makedirs(troot, exist_ok=True)
        for f in files:
            s, t = os.path.join(root, f), os.path.join(troot, f)
            st = os.stat(s)
            if os.path.exists(t):
                tt = os.stat(t)
                if tt.st_size == st.st_size and int(tt.st_mtime) == int(st.st_mtime):
                    continue
            shutil.copy2(s, t)
            copied += 1
    for root, dirs, files in os.walk(dst):
        dirs[:] = [d for d in dirs if d not in SKIP_DIRS]
        rel = os.path.relpath(root, dst)
        sroot = os.path.join(src, rel)
        if not os.path.isdir(sroot):
            shutil.rmtree(root)
            removed += 1
            dirs[:] = []
            continue
        for f in files:
            if f not in KEEP_FILES and not os.path.exists(os.path.join(sroot, f)):
                os.remove(os.path.join(root, f))
                removed += 1
    return copied, removed


def nuget_version(ver):
    parts = ver.split(".")
    while len(parts) > 3 and parts[-1] == "0":
        parts.pop()
    while len(parts) < 3:
        parts.append("0")
    return ".".join(parts).lower()


def fetch_package(pid, ver, dest):
    """Download a package from nuget.org and extract it into dest (skipped if dest exists)."""
    if os.path.isdir(dest):
        return True
    nver = nuget_version(ver)
    url = "https://api.nuget.org/v3-flatcontainer/%s/%s/%s.%s.nupkg" % (pid.lower(), nver, pid.lower(), nver)
    try:
        data = urllib.request.urlopen(url, timeout=120).read()
    except Exception as e:
        print("FAILED to download %s %s: %s" % (pid, ver, e))
        return False
    tmp = dest + ".partial"
    shutil.rmtree(tmp, ignore_errors=True)
    zipfile.ZipFile(io.BytesIO(data)).extractall(tmp)
    os.rename(tmp, dest)
    return True


def run(cmd, cwd):
    print("+ " + " ".join(cmd), flush=True)
    return subprocess.call(cmd, cwd=cwd)


def build_parso(work):
    sln = os.path.join(work, "src", "Parso-main", "Parso", "Parso.sln")
    rc = run(["dotnet", "build", sln, "-c", "Debug", "-v:m", "-nologo"], os.path.dirname(sln))
    print("Parso output: " + parso_output(work))
    return rc


def build_pango(work):
    pango = os.path.join(work, "src", "PangoAppQR-develop")
    cache = os.path.join(work, "cache")
    os.makedirs(cache, exist_ok=True)

    tools = {}
    for key, (pid, ver) in TOOL_PACKAGES.items():
        tools[key] = os.path.join(cache, "%s.%s" % (pid, ver))
        if not fetch_package(pid, ver, tools[key]):
            return 1

    wanted = set(EXTRA_PANGO_PACKAGES)
    for name in os.listdir(pango):
        cfg = os.path.join(pango, name, "packages.config")
        if os.path.isfile(cfg):
            for p in ET.parse(cfg).getroot().findall("package"):
                wanted.add((p.get("id"), p.get("version")))
    packages = os.path.join(pango, "packages")
    os.makedirs(packages, exist_ok=True)
    failed = [p for p in sorted(wanted) if not fetch_package(p[0], p[1], os.path.join(packages, "%s.%s" % p))]
    if failed:
        return 1

    # AMP references ..\..\..\AMP\LibAMP1.2.0\AMPSerialAdapter.dll, outside the solution folder
    amp = os.path.join(work, "AMP", "LibAMP1.2.0")
    os.makedirs(amp, exist_ok=True)
    for f in ("AMPSerialAdapter.dll", "AMPSerialAdapter.dll.config"):
        shutil.copy2(os.path.join(pango, "libs", f), amp)

    resext = os.path.join(tools["resext"], "lib", "netstandard2.0", "System.Resources.Extensions.dll")
    props = os.path.join(pango, "Directory.Build.props")
    content = PROPS.format(dll=resext)
    if not os.path.isfile(props) or open(props).read() != content:
        with open(props, "w") as fh:
            fh.write(content)

    flags = [
        "-p:Configuration=Debug",
        "-p:TargetFrameworkRootPath=" + os.path.join(tools["refasm"], "build"),
        "-p:GenerateResourceMSBuildArchitecture=CurrentArchitecture",
        "-p:GenerateResourceMSBuildRuntime=CurrentRuntime",
        "-p:VSToolsPath=" + os.path.join(tools["webtargets"], "tools", "VSToolsPath"),
        "-p:GenerateManifests=false",
        "-p:SignManifests=false",
        "-v:m",
        "-nologo",
    ]
    # Exit references the AMP output as a loose DLL, so AMP goes first
    rc = run(["dotnet", "msbuild", "AA.PangoApp.Payments.AMP/AA.PangoApp.Payments.AMP.csproj"] + flags, pango)
    if rc == 0:
        rc = run(["dotnet", "msbuild", "AA.Pango.App.sln"] + flags, pango)
    if rc != 0:
        return rc

    for pid, ver, rel in RUNTIME_PACKAGES:
        pdir = os.path.join(cache, "%s.%s" % (pid, ver))
        if not fetch_package(pid, ver, pdir):
            return 1
        for role in ("entry", "exit"):
            shutil.copy2(os.path.join(pdir, rel), pango_output(work, role))
    print("Entry output: " + pango_output(work, "entry"))
    print("Exit output:  " + pango_output(work, "exit"))
    return 0


def parso_output(work):
    return os.path.join(work, "src", "Parso-main", "Parso", "Parso", "bin", "Debug", "net8.0")


def pango_output(work, role):
    folder = "AA.Pango.App" if role == "entry" else "AA.Pango.App.Exit"
    return os.path.join(work, "src", "PangoAppQR-develop", folder, "bin", "Debug")


def cmd_build(args):
    work = work_dir(args)
    targets = ["parso", "pango"] if args.target == "all" else [args.target]
    for project in PROJECTS:
        if ("parso" if project == "Parso-main" else "pango") in targets:
            c, r = sync_tree(os.path.join(REPO, project), os.path.join(work, "src", project))
            print("%s: %d files copied, %d removed in %s" % (project, c, r, os.path.join(work, "src")))
    rc = 0
    if "parso" in targets:
        rc = build_parso(work) or rc
    if "pango" in targets:
        rc = build_pango(work) or rc
    print("BUILD " + ("FAILED" if rc else "OK"))
    return rc


def xml_escape(v):
    return v.replace("&", "&amp;").replace('"', "&quot;").replace("<", "&lt;").replace(">", "&gt;")


def set_app_setting(text, key, value):
    pattern = re.compile(r'(<add\s+key="%s"\s+value=")[^"]*(")' % re.escape(key))
    if pattern.search(text):
        return pattern.sub(lambda m: m.group(1) + xml_escape(value) + m.group(2), text, count=1)
    return text.replace("</appSettings>", '\t<add key="%s" value="%s" />\n  </appSettings>' % (key, xml_escape(value)), 1)


def set_connection_string(text, name, value):
    pattern = re.compile(r'(<add\s+name="%s"\s+connectionString=")[^"]*(")' % re.escape(name))
    return pattern.sub(lambda m: m.group(1) + xml_escape(value) + m.group(2), text, count=1)


def set_json(d, path, value):
    keys = path.split(":")
    for k in keys[:-1]:
        d = d.setdefault(k, {})
    old = d.get(keys[-1])
    if isinstance(old, int) and not isinstance(old, bool):
        value = int(value)
    d[keys[-1]] = value


def parse_sets(items):
    out = []
    for item in items or []:
        if "=" not in item:
            sys.exit("--set needs KEY=VALUE: " + item)
        out.append(tuple(item.split("=", 1)))
    return out


def cmd_stage(args):
    work = work_dir(args)
    src = parso_output(work) if args.role == "parso" else pango_output(work, args.role)
    if not os.path.isdir(src):
        sys.exit("No build output at %s; run 'build' first." % src)
    dest = os.path.abspath(args.dest)
    if args.clean:
        shutil.rmtree(dest, ignore_errors=True)
    shutil.copytree(src, dest, dirs_exist_ok=True)

    if args.role == "parso":
        path = os.path.join(dest, "appsettings.json")
        with open(path, encoding="utf-8-sig") as fh:
            cfg = json.load(fh)
        settings = [
            ("AppSettings:ListenAddress", "127.0.0.1"),
            ("AppSettings:Picob:AutoSetTimeEnabled", "FALSE"),
            ("AppSettings:TestingMode:EnablePrinterTest", "TRUE"),
            ("AppSettings:TestingMode:EnablePicobTest", "TRUE"),
            ("AppSettings:TestingMode:EnablePaymentTest", "TRUE"),
            ("AppSettings:PrintingTemplatesAbsoluteLocation", "PrintingTemplates"),
        ]
        for k, v in settings + parse_sets(args.set):
            set_json(cfg, k, v)
        with open(path, "w", encoding="utf-8") as fh:
            json.dump(cfg, fh, indent=2)
        print("Staged Parso in %s\nRun: cd %s && dotnet TREA.dll" % (dest, dest))
        return 0

    path = os.path.join(dest, "AA.Pango.App.exe.config")
    with open(path, encoding="utf-8-sig") as fh:
        text = fh.read()
    settings = [
        ("HardwareMode", "LinuxController"),
        ("LinuxControllerHost", "127.0.0.1"),
        ("LinuxControllerPort", "1994"),
        ("EmailRecipients", ""),
    ]
    if args.role == "exit":
        settings += [("PaymentProcessor", "LinuxController"), ("UseFakePos", "false")]
    if args.cloud != "keep":
        # the stub needs no real token, and the committed one stays out of its log
        settings += [("PangoUrl", args.cloud), ("PangoToken", "stub")]
    for k, v in settings + parse_sets(args.set):
        text = set_app_setting(text, k, v)
    text = set_connection_string(text, "LiteDB", "Filename=%s.db;Connection=shared;" % args.role)
    with open(path, "w", encoding="utf-8") as fh:
        fh.write(text)
    print("Staged %s in %s" % (args.role, dest))
    print("Run: cd %s && DISPLAY=:99 MONO_WINFORMS_XIM_STYLE=disabled mono AA.Pango.App.exe" % dest)
    return 0


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--work", help="work folder (default $LMM_BUILD_DIR or /tmp/lmm-build)")
    sub = ap.add_subparsers(dest="cmd", required=True)
    b = sub.add_parser("build", help="copy the repo into the work folder and build")
    b.add_argument("target", nargs="?", default="all", choices=["all", "parso", "pango"])
    s = sub.add_parser("stage", help="copy a build output into a run folder with local test settings")
    s.add_argument("role", choices=["parso", "entry", "exit"])
    s.add_argument("dest")
    s.add_argument("--set", action="append", metavar="KEY=VALUE")
    s.add_argument("--cloud", default="http://127.0.0.1:8099/",
                   help="PangoUrl for entry/exit (default the local stub; 'keep' leaves the committed URL and token)")
    s.add_argument("--clean", action="store_true", help="empty the run folder first (drops its LiteDB file)")
    args = ap.parse_args()
    return cmd_build(args) if args.cmd == "build" else cmd_stage(args)


if __name__ == "__main__":
    sys.exit(main())
