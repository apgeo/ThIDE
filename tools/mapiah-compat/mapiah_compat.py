#!/usr/bin/env python3
"""Mapiah compatibility check for ThIDE: notices a new Mapiah release, checks it against the newest
version already on compat/mapiah-compat.json, and proposes the list update as a pull request.

Run by .github/workflows/mapiah-compat.yml, and locally (see README.md next to this file):

    python3 tools/mapiah-compat/mapiah_compat.py run --work /tmp/mc --version 1.4.0 --dry-run

Commands, in the order the workflow runs them:
    plan       which release to check (the candidate) and against which tested one (the baseline)
    prepare    Mapiah checkouts at both tags, the input .th2 files, the ThIDE probe
    roundtrip  Mapiah reads and rewrites every input; ThIDE's parser reads both sides (per version)
    launch     both versions' Linux AppImage start with a file name relative to a folder with a space
    report     the verdict, the would-be compat file and the pull request text
    propose    commits the compat file to compat/mapiah-<version> and opens or updates the pull request
    run        plan + prepare + roundtrip (both) + launch + report [+ propose unless --dry-run]

Only counts, diagnostic codes and file names ever reach the report: never the contents of a file.
Python 3 standard library only.
"""

from __future__ import annotations

import argparse
import datetime as dt
import hashlib
import json
import os
import re
import shutil
import signal
import subprocess
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path

MAPIAH_REPO = "rsevero/mapiah"
MAPIAH_GIT = f"https://github.com/{MAPIAH_REPO}.git"
TOOL_DIR = Path(__file__).resolve().parent
THIDE_ROOT = TOOL_DIR.parent.parent
COMPAT_FILE = THIDE_ROOT / "compat" / "mapiah-compat.json"
DART_TEMPLATE = TOOL_DIR / "dart" / "thide_compat_roundtrip_test.dart"
PROBE_PROJECT = TOOL_DIR / "th2probe" / "Th2Probe.csproj"
BRANCH_PREFIX = "compat/mapiah-"
BOT_NAME = "github-actions[bot]"
BOT_EMAIL = "41898282+github-actions[bot]@users.noreply.github.com"
LAUNCH_SECONDS = 20
LAUNCH_FILE = "thide-compat-check.th2"
LAUNCH_FOLDER = "folder with space"
MAX_DIFF_ROWS = 60
VERSION_RE = re.compile(r"^v?(\d+)\.(\d+)\.(\d+)$")


# ---------------------------------------------------------------------------------------- helpers

def log(msg: str) -> None:
    print(msg, flush=True)


def die(msg: str) -> "None":
    print(f"::error::{msg}" if os.environ.get("GITHUB_ACTIONS") else f"error: {msg}", file=sys.stderr, flush=True)
    sys.exit(1)


def parse_version(text: str | None) -> tuple[int, int, int] | None:
    m = VERSION_RE.match((text or "").strip())
    return (int(m[1]), int(m[2]), int(m[3])) if m else None


def vstr(v: tuple[int, int, int]) -> str:
    return ".".join(map(str, v))


def read_json(path: Path):
    return json.loads(path.read_text(encoding="utf-8"))


def write_json(path: Path, data) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def run_cmd(cmd: list[str], cwd: Path | None = None, env: dict | None = None, check: bool = True,
            capture: bool = False) -> subprocess.CompletedProcess:
    log(f"$ {' '.join(cmd)}" + (f"   (in {cwd})" if cwd else ""))
    return subprocess.run(cmd, cwd=cwd, env=env, check=check, text=True,
                          stdout=subprocess.PIPE if capture else None,
                          stderr=subprocess.STDOUT if capture else None)


def github_get(url: str, raw: bool = False):
    """GET from the GitHub API (or raw.githubusercontent.com). Uses GH_TOKEN/GITHUB_TOKEN when set."""
    headers = {"User-Agent": "thide-mapiah-compat", "Accept": "application/vnd.github+json"}
    token = os.environ.get("GH_TOKEN") or os.environ.get("GITHUB_TOKEN")
    if token and url.startswith("https://api.github.com/"):
        headers["Authorization"] = f"Bearer {token}"
    req = urllib.request.Request(url, headers=headers)
    last = None
    for attempt in range(3):
        try:
            with urllib.request.urlopen(req, timeout=60) as resp:
                body = resp.read().decode("utf-8")
                return body if raw else json.loads(body)
        except urllib.error.HTTPError as e:
            if e.code == 404:
                return None
            last = e
        except urllib.error.URLError as e:
            last = e
        time.sleep(2 * (attempt + 1))
    die(f"GET {url} failed: {last}")


def gh_available() -> bool:
    return shutil.which("gh") is not None and bool(os.environ.get("GH_TOKEN") or os.environ.get("GITHUB_TOKEN")
                                                     or subprocess.run(["gh", "auth", "status"], capture_output=True).returncode == 0)


def gh_json(args: list[str]):
    out = subprocess.run(["gh", *args], check=True, text=True, capture_output=True).stdout
    return json.loads(out) if out.strip() else None


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def gh_output(**values) -> None:
    """Step outputs for the workflow (no-op outside GitHub Actions)."""
    path = os.environ.get("GITHUB_OUTPUT")
    if not path:
        return
    with open(path, "a", encoding="utf-8") as f:
        for k, v in values.items():
            f.write(f"{k}={v}\n")


# ------------------------------------------------------------------------------------------- plan

def release_info(rel: dict) -> dict:
    assets = []
    for a in rel.get("assets", []):
        digest = a.get("digest") or ""
        assets.append({
            "name": a["name"],
            "url": a["browser_download_url"],
            "size": a.get("size"),
            "sha256": digest.split(":", 1)[1].lower() if digest.startswith("sha256:") else None,
        })
    return {
        "version": vstr(parse_version(rel["tag_name"])),
        "tag": rel["tag_name"],
        "name": rel.get("name") or rel["tag_name"],
        "url": rel["html_url"],
        "published": (rel.get("published_at") or "")[:10],
        "assets": assets,
    }


def flutter_version_for(tag: str) -> str | None:
    """The Flutter version Mapiah's own Linux release workflow builds that tag with."""
    for wf in ("linux.yml", "build-linux.yml", "windows.yml", "macos.yml"):
        text = github_get(f"https://raw.githubusercontent.com/{MAPIAH_REPO}/{tag}/.github/workflows/{wf}", raw=True)
        if text:
            m = re.search(r"^\s*flutter-version:\s*['\"]?([0-9]+\.[0-9]+\.[0-9]+)", text, re.M)
            if m:
                return m[1]
    return None


def closed_prs_for(repo: str | None, branch: str) -> list[dict]:
    if not repo or not gh_available():
        return []
    try:
        return gh_json(["pr", "list", "--repo", repo, "--head", branch, "--state", "closed",
                        "--json", "number,url,mergedAt"]) or []
    except subprocess.CalledProcessError as e:
        log(f"warning: could not list pull requests for {branch}: {e}")
        return []


def cmd_plan(a) -> dict:
    work = Path(a.work).resolve()
    work.mkdir(parents=True, exist_ok=True)
    compat = read_json(Path(a.compat))
    listed = {}
    for e in compat.get("versions", []):
        v = parse_version(e.get("version"))
        if v:
            listed[v] = (e.get("status") or "").strip().lower()
    tested = sorted(v for v, s in listed.items() if s == "tested")

    rels = github_get(f"https://api.github.com/repos/{MAPIAH_REPO}/releases?per_page=50") or []
    releases = {}
    for r in rels:
        v = parse_version(r.get("tag_name"))
        if v and not r.get("draft") and not r.get("prerelease"):
            releases[v] = r

    plan = {"action": "none", "reason": "", "forced": False, "dry_run_only": False, "skipped": [],
            "candidate": None, "baseline": None, "repo": a.repo, "created": dt.date.today().isoformat()}

    if a.version:
        v = parse_version(a.version)
        if not v:
            die(f"not a version: {a.version}")
        if v not in releases:
            die(f"Mapiah {vstr(v)} has no published release")
        cand = v
        plan["forced"] = True
        if v in listed:
            # A forced run of a listed version is a test of this check: report only, never a pull request,
            # so a "needs a look" result can never turn a tested entry into an untested one.
            plan["dry_run_only"] = True
            plan["reason"] = f"{vstr(v)} is already listed as {listed[v] or 'no status'}: report only"
    else:
        newest_listed = max(listed) if listed else (0, 0, 0)
        new = sorted((v for v in releases if v not in listed and v > newest_listed), reverse=True)
        if not new:
            plan["reason"] = (f"no Mapiah release newer than {vstr(newest_listed)} (the newest version on the list); "
                              f"newest release is {vstr(max(releases))}" if releases else "no Mapiah releases found")
            return finish_plan(work, plan)
        cand = new[0]
        plan["skipped"] = [vstr(v) for v in new[1:]]
        closed = closed_prs_for(a.repo, BRANCH_PREFIX + vstr(cand))
        if closed:
            plan["reason"] = (f"{vstr(cand)} was proposed before and the pull request was closed "
                              f"({closed[0]['url']}); not proposing it again (run by hand with version={vstr(cand)} to force)")
            plan["candidate"] = release_info(releases[cand])
            return finish_plan(work, plan)

    older_tested = [t for t in tested if t < cand]
    if not older_tested:
        die(f"no tested version older than {vstr(cand)} on the list to compare with")
    base = older_tested[-1]
    if base not in releases:
        die(f"baseline {vstr(base)} has no published release")

    plan["candidate"] = release_info(releases[cand])
    plan["baseline"] = release_info(releases[base])
    for side in ("candidate", "baseline"):
        fv = flutter_version_for(plan[side]["tag"])
        if not fv:
            die(f"cannot find the Flutter version in Mapiah's workflows at {plan[side]['tag']}")
        plan[side]["flutter"] = fv
    plan["action"] = "check"
    if not plan["reason"]:
        plan["reason"] = f"checking {vstr(cand)} against {vstr(base)}"
    return finish_plan(work, plan)


def finish_plan(work: Path, plan: dict) -> dict:
    write_json(work / "plan.json", plan)
    log(f"plan: {plan['action']} - {plan['reason']}")
    if plan["skipped"]:
        log(f"plan: newer than the list but not checked (only the newest is): {', '.join(plan['skipped'])}")
    c, b = plan.get("candidate") or {}, plan.get("baseline") or {}
    gh_output(action=plan["action"], candidate=c.get("version", ""), baseline=b.get("version", ""),
              flutter_candidate=c.get("flutter", ""), flutter_baseline=b.get("flutter", ""),
              dry_run_only=str(plan["dry_run_only"]).lower())
    return plan


def load_plan(work: Path) -> dict:
    p = work / "plan.json"
    if not p.exists():
        die(f"{p} not found: run the plan command first")
    return read_json(p)


# ---------------------------------------------------------------------------------------- prepare

def mapiah_worktree(work: Path, version: str) -> Path:
    return work / f"mapiah-{version}"


def cmd_prepare(a) -> None:
    work = Path(a.work).resolve()
    plan = load_plan(work)
    if plan["action"] != "check":
        log("nothing to prepare")
        return
    src = work / "mapiah-src"
    if not (src / ".git").exists() and not (src / "HEAD").exists():
        run_cmd(["git", "clone", "--quiet", "--filter=blob:none", "--no-checkout", a.mapiah_git, str(src)])
    else:
        run_cmd(["git", "-C", str(src), "fetch", "--quiet", "--tags", "origin"])
    for side in ("baseline", "candidate"):
        info = plan[side]
        wt = mapiah_worktree(work, info["version"])
        if wt.exists():
            run_cmd(["git", "-C", str(src), "worktree", "remove", "--force", str(wt)], check=False)
            shutil.rmtree(wt, ignore_errors=True)
        run_cmd(["git", "-C", str(src), "worktree", "add", "--quiet", "--detach", str(wt), info["tag"]])

    # The ThIDE probe, built once, outside the solution.
    probe_dir = work / "probe"
    run_cmd(["dotnet", "build", str(PROBE_PROJECT), "-c", "Release", "-m:1", "-nologo", "-v", "q", "-o", str(probe_dir)])

    # Inputs, the same for both versions: every .th2 tracked in Mapiah at the candidate's tag (its test and
    # showcase files), every .th2 tracked in ThIDE, and the files ThIDE creates for a new scrap.
    inputs = work / "inputs"
    shutil.rmtree(inputs, ignore_errors=True)
    cand_wt = mapiah_worktree(work, plan["candidate"]["version"])
    counts = {}
    for name, root in (("mapiah", cand_wt), ("thide", THIDE_ROOT)):
        files = run_cmd(["git", "-C", str(root), "ls-files", "-z", "--", "*.th2", "*.TH2"], capture=True).stdout
        n = 0
        for rel in filter(None, files.split("\0")):
            dst = inputs / name / rel
            dst.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(root / rel, dst)
            n += 1
        counts[name] = n
    probe(work, "scaffolds", str(inputs / "thide-scaffolds"))
    counts["thide-scaffolds"] = len(list((inputs / "thide-scaffolds").glob("*.th2")))
    write_json(work / "inputs.json", counts)
    log(f"inputs: {counts}")


def probe(work: Path, *args: str) -> None:
    dll = work / "probe" / "Th2Probe.dll"
    if not dll.exists():
        die(f"{dll} not found: run the prepare command first")
    run_cmd(["dotnet", str(dll), *args])


# -------------------------------------------------------------------------------------- roundtrip

def cmd_roundtrip(a) -> None:
    """Mapiah reads and rewrites every input; then ThIDE's parser reads each original and its rewrite.

    A failure for the candidate is recorded (the report turns it into "needs a look"); a failure for the
    baseline means the check itself is broken and stops the run."""
    work = Path(a.work).resolve()
    plan = load_plan(work)
    if plan["action"] != "check":
        log("nothing to check")
        return
    info = plan[a.which]
    version = info["version"]
    status_path = work / f"roundtrip-{version}.status.json"
    status = {"version": version, "ok": False, "error": None, "flutter": None}
    try:
        flutter = a.flutter or os.environ.get("FLUTTER") or shutil.which("flutter")
        if not flutter:
            raise RuntimeError("flutter not found (put it on PATH or pass --flutter)")
        fv = run_cmd([flutter, "--version", "--machine"], capture=True, check=False).stdout
        m = re.search(r'"frameworkVersion":\s*"([^"]+)"', fv or "")
        status["flutter"] = m[1] if m else None
        if status["flutter"] and status["flutter"] != info.get("flutter"):
            log(f"warning: Mapiah {version} is built with Flutter {info.get('flutter')}, this is {status['flutter']}")
        wt = mapiah_worktree(work, version)
        test_file = wt / "test" / DART_TEMPLATE.name
        shutil.copyfile(DART_TEMPLATE, test_file)
        out_dir = work / f"out-{version}"
        shutil.rmtree(out_dir, ignore_errors=True)
        out_dir.mkdir(parents=True)
        result = work / f"mapiah-{version}.jsonl"
        result.unlink(missing_ok=True)
        env = dict(os.environ, THIDE_RT_IN=str(work / "inputs"), THIDE_RT_OUT=str(out_dir),
                   THIDE_RT_RESULT=str(result))
        run_cmd([flutter, "pub", "get"], cwd=wt, env=env)
        proc = run_cmd([flutter, "test", f"test/{DART_TEMPLATE.name}", "--reporter", "expanded"],
                       cwd=wt, env=env, check=False)
        if proc.returncode != 0 or not result.exists():
            raise RuntimeError(f"the Mapiah round trip test did not run (exit code {proc.returncode}); "
                               "Mapiah's parser or writer API may have changed: see the run log")
        probe(work, "compare", str(work / "inputs"), str(out_dir), str(work / f"thide-{version}.json"))
        status["ok"] = True
    except (RuntimeError, subprocess.CalledProcessError, OSError) as e:
        status["error"] = str(e)
        log(f"round trip of {version} failed: {e}")
    write_json(status_path, status)
    if not status["ok"] and a.which == "baseline":
        die(f"the round trip of the baseline ({version}) failed, so the check itself is broken: {status['error']}")


# ----------------------------------------------------------------------------------------- launch

def pick_asset(info: dict, suffix: str) -> dict | None:
    return next((x for x in info["assets"] if x["name"].endswith(suffix)), None)


def cmd_launch(a) -> None:
    """Starts both versions' Linux AppImage the way ThIDE starts Mapiah. Each passes when it is still running
    after LAUNCH_SECONDS with no error line about the file. Whether Mapiah lists the file among its recent
    files (proof it opened it; 1.4.0 and later) is recorded too: the report compares it with the baseline."""
    work = Path(a.work).resolve()
    plan = load_plan(work)
    if plan["action"] != "check":
        log("nothing to launch")
        return
    results = {side: launch_one(work, plan[side]) for side in ("baseline", "candidate")}
    write_json(work / "launch.json", results)


def launch_one(work: Path, info: dict) -> dict:
    res = {"version": info["version"], "ok": False, "opened": False, "steps": [], "error": None, "alive": None,
           "errorLines": 0}

    def step(text):
        res["steps"].append(text)
        log(f"launch {info['version']}: {text}")

    try:
        asset = pick_asset(info, ".AppImage")
        if not asset:
            raise RuntimeError("the release has no .AppImage")
        if not asset["sha256"]:
            raise RuntimeError(f"GitHub gives no digest for {asset['name']}")
        root = work / f"launch-{info['version']}"
        shutil.rmtree(root, ignore_errors=True)
        (root / "dl").mkdir(parents=True)
        image = root / "dl" / asset["name"]
        log(f"downloading {asset['url']}")
        with urllib.request.urlopen(urllib.request.Request(asset["url"], headers={"User-Agent": "thide-mapiah-compat"}),
                                    timeout=600) as resp, image.open("wb") as f:
            shutil.copyfileobj(resp, f, 1 << 20)
        actual = sha256_file(image)
        res["sha256"] = actual
        if actual != asset["sha256"]:
            raise RuntimeError(f"SHA-256 of {asset['name']} is {actual}, GitHub's digest is {asset['sha256']}")
        step(f"{asset['name']}: SHA-256 matches GitHub's digest")
        image.chmod(0o755)
        # --appimage-extract needs no FUSE (hosted runners have none).
        extract = root / "x"
        extract.mkdir()
        run_cmd([str(image), "--appimage-extract"], cwd=extract, capture=True)
        app_run = extract / "squashfs-root" / "AppRun"
        if not app_run.exists():
            raise RuntimeError("squashfs-root/AppRun missing after --appimage-extract")
        step("extracted with --appimage-extract")

        folder = root / LAUNCH_FOLDER
        folder.mkdir()
        probe(work, "scaffolds", str(root / "scaffolds"))
        shutil.copyfile(root / "scaffolds" / "scaffold_plain.th2", folder / LAUNCH_FILE)
        home = root / "home"
        home.mkdir()
        env = dict(os.environ, HOME=str(home), XDG_CONFIG_HOME=str(home / ".config"),
                   XDG_DATA_HOME=str(home / ".local/share"), XDG_STATE_HOME=str(home / ".local/state"),
                   XDG_CACHE_HOME=str(home / ".cache"))
        cmd = [str(app_run), LAUNCH_FILE]
        if not os.environ.get("MAPIAH_COMPAT_NO_XVFB"):
            if not shutil.which("xvfb-run"):
                raise RuntimeError("xvfb-run not found (install xvfb, or pass --no-xvfb to use $DISPLAY)")
            cmd = ["xvfb-run", "-a", "-s", "-screen 0 1280x800x24", *cmd]
        log_path = root / "mapiah-output.log"
        with log_path.open("w", encoding="utf-8", errors="replace") as logf:
            log(f"$ {' '.join(cmd)}   (in {folder})")
            # Own process group, so the kill below reaches exactly what this started and nothing else.
            proc = subprocess.Popen(cmd, cwd=folder, env=env, stdout=logf, stderr=subprocess.STDOUT,
                                    start_new_session=True)
            try:
                time.sleep(LAUNCH_SECONDS)
                res["alive"] = proc.poll() is None
                if not res["alive"]:
                    res["exitCode"] = proc.returncode
            finally:
                if proc.poll() is None:
                    try:
                        os.killpg(proc.pid, signal.SIGTERM)
                        proc.wait(timeout=10)
                    except (ProcessLookupError, subprocess.TimeoutExpired):
                        try:
                            os.killpg(proc.pid, signal.SIGKILL)
                        except ProcessLookupError:
                            pass
                        proc.wait(timeout=10)
        output = log_path.read_text(encoding="utf-8", errors="replace")
        bad = re.compile(r"error|exception|fail|cannot|can't|unable|not found|no such", re.I)
        about_file = [ln for ln in output.splitlines()
                      if bad.search(ln) and (LAUNCH_FILE in ln or LAUNCH_FOLDER in ln or ".th2" in ln)]
        res["errorLines"] = len(about_file)
        for ln in about_file[:10]:
            log(f"launch output: {ln[:300]}")
        # Mapiah prints nothing when it cannot open a file, but from 1.4.0 it adds the file it opened to its
        # recent files list (shared preferences, in the throw-away HOME) by absolute path: proof that it
        # resolved the relative name against the folder with a space and read the file.
        wanted = str((folder / LAUNCH_FILE).resolve())
        res["opened"] = any(w in p.read_text(encoding="utf-8", errors="replace")
                            for p in home.rglob("shared_preferences.json")
                            for w in (wanted, json.dumps(wanted, ensure_ascii=False)[1:-1]))
        if not res["alive"]:
            raise RuntimeError(f"Mapiah exited within {LAUNCH_SECONDS} s (exit code {res.get('exitCode')})")
        step(f"still running after {LAUNCH_SECONDS} s, started from \"{LAUNCH_FOLDER}\" with the relative name {LAUNCH_FILE}")
        if about_file:
            raise RuntimeError(f"{len(about_file)} error line(s) about the file in Mapiah's output (see the run log)")
        step("no error about the file in its output")
        step("the file is in its recent files list (it opened it)" if res["opened"]
             else "the file is not in its recent files list")
        res["ok"] = True
    except (RuntimeError, subprocess.CalledProcessError, OSError, urllib.error.URLError) as e:
        res["error"] = str(e)
        log(f"launch check of {info['version']} failed: {e}")
    return res


def launch_verdict(launch: dict) -> tuple[bool, str]:
    """Candidate launch result, judged against the baseline's."""
    c, b = launch.get("candidate") or {}, launch.get("baseline") or {}
    if not c.get("ok"):
        return False, f"failed: {c.get('error') or 'not run'}"
    if b.get("opened") and not c.get("opened"):
        return False, (f"{c['version']} did not list the file among its recent files, {b['version']} did: "
                       "it may not have opened it")
    if not b.get("ok"):
        return True, f"passed ({b.get('version')} itself failed here: {b.get('error')})"
    return True, "passed" + (", file opened (in its recent files)" if c.get("opened") else "")


# ----------------------------------------------------------------------------------------- report

def load_side(work: Path, version: str) -> dict:
    """Per-file records for one Mapiah version: Mapiah's read result plus ThIDE's view of the rewrite."""
    status_path = work / f"roundtrip-{version}.status.json"
    status = read_json(status_path) if status_path.exists() else {"ok": False, "error": "round trip not run"}
    side = {"status": status, "files": {}}
    if not status.get("ok"):
        return side
    mapiah = {}
    for line in (work / f"mapiah-{version}.jsonl").read_text(encoding="utf-8").splitlines():
        if line.strip():
            r = json.loads(line)
            mapiah[r["file"]] = r
    thide = read_json(work / f"thide-{version}.json")["files"]
    out_dir = work / f"out-{version}"
    for rel, t in thide.items():
        m = mapiah.get(rel, {"ok": False, "errors": None})
        out = out_dir / rel
        side["files"][rel] = {
            "read": bool(m.get("ok")),
            "exception": m.get("exception"),
            "original": t["original"],
            "rewrite": t["rewrite"],
            "newCodes": t["newCodes"],
            "hash": sha256_file(out) if out.exists() else None,
        }
    return side


def counts_text(c: dict | None) -> str:
    if not c:
        return "-"
    return f"s{c['scraps']} p{c['points']} l{c['lines']} a{c['areas']} v{c['vertices']}"


def describe(rec: dict | None) -> str:
    if rec is None:
        return "not checked"
    if not rec["read"]:
        return "refused by Mapiah" + (f" ({rec['exception']})" if rec.get("exception") else "")
    parts = [f"rewritten, {counts_text(rec['rewrite'])}"]
    if rec["rewrite"] != rec["original"]:
        parts.append(f"(original {counts_text(rec['original'])})")
    if rec["newCodes"]:
        parts.append("new: " + ", ".join(rec["newCodes"]))
    return " ".join(parts)


def key(rec: dict | None):
    """What the verdict compares between the two versions, per file."""
    if rec is None:
        return None
    return (rec["read"], json.dumps(rec["rewrite"], sort_keys=True), tuple(rec["newCodes"]))


def totals(side: dict) -> dict:
    files = side["files"].values()
    codes: dict[str, int] = {}
    for r in files:
        for c in r["newCodes"]:
            codes[c] = codes.get(c, 0) + 1
    return {
        "files": len(side["files"]),
        "read": sum(1 for r in files if r["read"]),
        "refused": sum(1 for r in files if not r["read"]),
        "countChanges": sum(1 for r in files if r["read"] and r["rewrite"] != r["original"]),
        "newDiagnostics": sum(codes.values()),
        "codes": dict(sorted(codes.items())),
    }


def codes_text(t: dict) -> str:
    if not t["newDiagnostics"]:
        return "0"
    return f"{t['newDiagnostics']} (" + ", ".join(f"{c} ×{n}" for c, n in t["codes"].items()) + ")"


def build_entry(plan: dict, passed: bool, tb: dict, tc: dict, today: str) -> dict:
    cand, base = plan["candidate"], plan["baseline"]
    if passed:
        notes = (f"Automatic check: round trip of {tc['files']} .th2 files with the same result as {base['version']} "
                 f"(Mapiah rewrote {tc['read']} and refused {tc['refused']}; ThIDE sees {tc['countChanges']} element-count "
                 f"changes and {tc['newDiagnostics']} new warnings, all as with {base['version']}) and a launch check "
                 f"from a folder with a space.")
    else:
        notes = (f"Automatic check found differences from {base['version']} (see its pull request). Not offered as "
                 f"tested until a person checks it and sets the status to tested.")
    hashes = {}
    for suffix in (".AppImage", ".exe", ".dmg"):
        for x in cand["assets"]:
            if x["name"].endswith(suffix) and x["sha256"]:
                hashes[x["name"]] = x["sha256"]
    return {"version": cand["version"], "status": "tested" if passed else "untested", "testedOn": today,
            "notes": notes, "sha256": hashes}


def proposed_compat(compat: dict, entry: dict, today: str) -> dict:
    new = dict(compat)
    versions = [e for e in compat.get("versions", []) if parse_version(e.get("version")) != parse_version(entry["version"])]
    versions.append(entry)
    versions.sort(key=lambda e: parse_version(e.get("version")) or (0, 0, 0), reverse=True)
    new["updated"] = today
    new["versions"] = versions
    return new


def validate_compat(data: dict) -> list[str]:
    """The checks ThIDE's reader and its repository test rely on."""
    problems = []
    seen = set()
    if not parse_version(data.get("minimumVersion")):
        problems.append("minimumVersion is not a version")
    for e in data.get("versions", []):
        v = parse_version(e.get("version"))
        if not v:
            problems.append(f"bad version {e.get('version')!r}")
            continue
        if v in seen:
            problems.append(f"{vstr(v)} listed twice")
        seen.add(v)
        if e.get("status") not in ("tested", "blocked", "untested"):
            problems.append(f"{vstr(v)}: unknown status {e.get('status')!r}")
        for name, h in (e.get("sha256") or {}).items():
            if not re.fullmatch(r"[0-9a-f]{64}", h or ""):
                problems.append(f"{vstr(v)}: bad sha256 for {name}")
    if not any(e.get("status") == "tested" for e in data.get("versions", [])):
        problems.append("no tested version")
    return problems


def cmd_report(a) -> dict | None:
    work = Path(a.work).resolve()
    plan = load_plan(work)
    if plan["action"] != "check":
        log(f"no report: {plan['reason']}")
        summary(f"### Mapiah compatibility check\n\nNothing to check: {plan['reason']}.\n")
        return None
    cand, base = plan["candidate"], plan["baseline"]
    today = dt.date.today().isoformat()
    sb, sc = load_side(work, base["version"]), load_side(work, cand["version"])
    launch = read_json(work / "launch.json") if (work / "launch.json").exists() else {}
    launch_ok, launch_text = launch_verdict(launch)
    inputs = read_json(work / "inputs.json") if (work / "inputs.json").exists() else {}

    problems = []
    if not sc["status"].get("ok"):
        problems.append(f"The round trip could not run for {cand['version']}: {sc['status'].get('error')}")
    if not launch_ok:
        problems.append(f"Launch check {launch_text}")
    diffs = []
    if sc["status"].get("ok"):
        for rel in sorted(set(sb["files"]) | set(sc["files"])):
            rb, rc = sb["files"].get(rel), sc["files"].get(rel)
            if key(rb) != key(rc):
                diffs.append((rel, describe(rb), describe(rc)))
        if diffs:
            problems.append(f"{len(diffs)} file(s) give a different result than with {base['version']}")
    passed = not problems
    tb = totals(sb)
    tc = totals(sc) if sc["status"].get("ok") else None
    rewritten_differently = None
    if tc:
        rewritten_differently = sum(1 for rel, r in sc["files"].items()
                                    if r["hash"] and sb["files"].get(rel, {}).get("hash") not in (None, r["hash"]))

    compat = read_json(Path(a.compat))
    entry = build_entry(plan, passed, tb, tc or tb, today) if tc else build_entry(plan, False, tb, tb, today)
    new_compat = proposed_compat(compat, entry, today)
    bad = validate_compat(new_compat)
    if bad:
        die("the proposed compat file is not valid: " + "; ".join(bad))
    write_json(work / "mapiah-compat.json", new_compat)

    verdict = {"version": cand["version"], "baseline": base["version"], "passed": passed, "problems": problems,
               "differences": [{"file": f, "baseline": x, "candidate": y} for f, x, y in diffs],
               "totals": {"baseline": tb, "candidate": tc}, "rewrittenDifferently": rewritten_differently,
               "launch": launch, "launchResult": launch_text, "inputs": inputs, "entry": entry, "skipped": plan["skipped"],
               "forced": plan["forced"], "dryRunOnly": plan["dry_run_only"]}
    write_json(work / "verdict.json", verdict)
    body = pr_body(plan, verdict)
    (work / "pr-body.md").write_text(body, encoding="utf-8")
    (work / "pr-title.txt").write_text(pr_title(verdict) + "\n", encoding="utf-8")
    summary(body)
    log(f"verdict: {'passed' if passed else 'needs a look'}")
    for p in problems:
        log(f"  - {p}")
    gh_output(verdict="passed" if passed else "needs-look")
    return verdict


def summary(text: str) -> None:
    path = os.environ.get("GITHUB_STEP_SUMMARY")
    if path:
        with open(path, "a", encoding="utf-8") as f:
            f.write(text + "\n")


def pr_title(v: dict) -> str:
    if v["passed"]:
        return f"compat: Mapiah {v['version']} passed the automatic check, add it as tested"
    return f"compat: Mapiah {v['version']} needs a look (automatic check found differences)"


def pr_body(plan: dict, v: dict) -> str:
    cand, base = plan["candidate"], plan["baseline"]
    tb, tc = v["totals"]["baseline"], v["totals"]["candidate"]
    inputs = v["inputs"]
    n_files = tb["files"]
    run_url = ""
    if os.environ.get("GITHUB_RUN_ID"):
        run_url = (f"{os.environ.get('GITHUB_SERVER_URL', 'https://github.com')}/{os.environ.get('GITHUB_REPOSITORY')}"
                   f"/actions/runs/{os.environ['GITHUB_RUN_ID']}")
    L = []
    L.append(f"Mapiah [{cand['tag']}]({cand['url']}) was published on {cand['published']}. This pull request was "
             f"opened by the weekly Mapiah compatibility check, which compared it with Mapiah {base['version']}, "
             f"the newest version already marked tested in `compat/mapiah-compat.json`.")
    L.append("")
    if v["passed"]:
        L.append(f"**Result: passed.** Every file gives the same result as with {base['version']}, and the AppImage "
                 f"starts. Merging adds {cand['version']} to the list as `tested`.")
    else:
        L.append(f"**Result: needs a look.** This pull request is a draft, and the entry it adds says "
                 f"`\"status\": \"untested\"`, so merging it as it is changes nothing for users.")
        L.append("")
        for p in v["problems"]:
            L.append(f"- {p}")
    L.append("")
    L.append("### What was checked")
    L.append("")
    L.append(f"1. **Round trip.** Mapiah {cand['version']} and {base['version']} each read the same {n_files} `.th2` "
             f"files with Mapiah's own parser and wrote them back the way Save does: Mapiah's test and showcase "
             f"files at {cand['tag']} ({inputs.get('mapiah', '?')}), the `.th2` files in this repository "
             f"({inputs.get('thide', '?')}) and the files ThIDE creates for a new scrap "
             f"({inputs.get('thide-scaffolds', '?')}).")
    L.append("2. **ThIDE's view.** ThIDE's `.th2` reader and parser read each original and each rewrite: element "
             "counts (scraps, points, lines, areas, line points) and the warnings and errors only the rewrite has. "
             f"The per-file results of the two versions are compared; any difference means \"needs a look\".")
    L.append(f"3. **Launch.** The Linux AppImage was downloaded, its SHA-256 checked against GitHub's digest, unpacked "
             f"with `--appimage-extract` and started under a virtual display from a folder whose name has a space, "
             f"with a file name relative to it, as ThIDE starts it, with an empty profile. It passes when Mapiah is "
             f"still running after {LAUNCH_SECONDS} s and printed no error about the file. Mapiah 1.4.0 and later "
             f"also list the file, by its absolute path, among their recent files, which shows it was opened; "
             f"the candidate must do so whenever {base['version']} does. Both versions are launched.")
    L.append("")
    L.append("### Numbers")
    L.append("")
    L.append(f"| | {base['version']} (tested) | {cand['version']} |")
    L.append("|---|---|---|")
    if tc:
        L.append(f"| Files Mapiah read and rewrote | {tb['read']} | {tc['read']} |")
        L.append(f"| Files Mapiah refused (mostly its deliberately invalid test files) | {tb['refused']} | {tc['refused']} |")
        L.append(f"| Rewrites with other element counts than the original (Mapiah's clean-up) | {tb['countChanges']} | {tc['countChanges']} |")
        L.append(f"| Warnings and errors only in the rewrite | {codes_text(tb)} | {codes_text(tc)} |")
        L.append(f"| Files with a different per-file result than {base['version']} | - | {len(v['differences'])} |")
        L.append(f"| Rewrites not byte-identical to {base['version']}'s (information only) | - | {v['rewrittenDifferently']} |")
    else:
        L.append(f"| Files Mapiah read and rewrote | {tb['read']} | round trip did not run |")
    lb = (v["launch"].get("baseline") or {})
    L.append(f"| Launch check | {'passed' if lb.get('ok') else 'failed'}{', file opened' if lb.get('opened') else ''} "
             f"| {v['launchResult']} |")
    L.append("")
    if v["differences"]:
        L.append(f"### Files with a different result than {base['version']}")
        L.append("")
        L.append("Counts are s(craps) p(oints) l(ines) a(reas) v(ertices of lines), as ThIDE's parser sees the rewrite.")
        L.append("")
        L.append(f"| File | {base['version']} | {cand['version']} |")
        L.append("|---|---|---|")
        for d in v["differences"][:MAX_DIFF_ROWS]:
            L.append(f"| `{d['file']}` | {d['baseline']} | {d['candidate']} |")
        if len(v["differences"]) > MAX_DIFF_ROWS:
            L.append(f"| … and {len(v['differences']) - MAX_DIFF_ROWS} more (all in `verdict.json` in the run's artifact) | | |")
        L.append("")
    L.append("### The release")
    L.append("")
    L.append(f"- Release page and notes: {cand['url']}")
    L.append(f"- Changelog: https://github.com/{MAPIAH_REPO}/blob/{cand['tag']}/CHANGELOG.md")
    L.append(f"- Changes since {base['version']}: https://github.com/{MAPIAH_REPO}/compare/{base['tag']}...{cand['tag']}")
    if v["skipped"]:
        L.append(f"- Also newer than the list, not checked (only the newest release is): {', '.join(v['skipped'])}")
    L.append("")
    L.append("SHA-256 recorded in the entry (GitHub's digests; the AppImage's was also checked by download):")
    L.append("")
    for name, h in v["entry"]["sha256"].items():
        L.append(f"- `{name}`: `{h}`")
    L.append("")
    L.append("### Approve or reject")
    L.append("")
    if v["passed"]:
        L.append(f"- **Approve: merge.** Every ThIDE install offers Mapiah {cand['version']} at its next Mapiah update "
                 "check (once a day, or *Check now*). Nothing else is needed.")
    else:
        L.append(f"- **Approve after a look:** check the differences above, then on this branch change the entry's "
                 f"`\"status\": \"untested\"` to `\"tested\"` (and its `notes`), mark the pull request ready and merge. "
                 f"Every ThIDE install then offers {cand['version']} at its next daily check.")
        L.append(f"- **Merging it unchanged** records that {cand['version']} was looked at and left untested: ThIDE "
                 "does not offer it as tested, and this check does not propose it again.")
    L.append(f"- **Reject: close this pull request.** This check does not propose {cand['version']} again (a later "
             f"release is checked as usual). To keep ThIDE from ever offering {cand['version']}, even to users who "
             "allow untested versions, add an entry with `\"status\": \"blocked\"` and the reason in `notes`.")
    L.append("")
    L.append("<sub>Opened by `.github/workflows/mapiah-compat.yml` (scripts in `tools/mapiah-compat/`). "
             "Pull requests opened with the workflow's own token do not start CI; see `tools/mapiah-compat/README.md`."
             + (f" Run: {run_url}" if run_url else "") + "</sub>")
    notify = os.environ.get("MAPIAH_COMPAT_NOTIFY", "").strip()
    if notify:
        L.append("")
        L.append("cc " + " ".join(n if n.startswith("@") else "@" + n for n in notify.split()))
    return "\n".join(L) + "\n"


# ---------------------------------------------------------------------------------------- propose

def git(*args: str, capture: bool = True, check: bool = True) -> str:
    return run_cmd(["git", "-C", str(THIDE_ROOT), *args], capture=capture, check=check).stdout or ""


def normalized(text: str | None, version: str) -> str | None:
    """The compat file without the dates that change every day, to tell a real change from a re-run."""
    if text is None:
        return None
    data = json.loads(text)
    data.pop("updated", None)
    for e in data.get("versions", []):
        if e.get("version") == version:
            e.pop("testedOn", None)
    return json.dumps(data, sort_keys=True)


def cmd_propose(a) -> None:
    work = Path(a.work).resolve()
    plan = load_plan(work)
    if plan["action"] != "check":
        log(f"nothing to propose: {plan['reason']}")
        return
    verdict = read_json(work / "verdict.json")
    version = verdict["version"]
    branch = BRANCH_PREFIX + version
    proposed = (work / "mapiah-compat.json").read_text(encoding="utf-8")
    if a.dry_run or plan["dry_run_only"]:
        why = "dry run" if a.dry_run else plan["reason"]
        log(f"{why}: no pull request. It would be on branch {branch}, titled:")
        log("  " + (work / "pr-title.txt").read_text(encoding="utf-8").strip())
        diff = subprocess.run(["diff", "-u", "--label", "main:compat/mapiah-compat.json", "--label",
                               f"{branch}:compat/mapiah-compat.json", str(Path(a.compat)), str(work / "mapiah-compat.json")],
                              text=True, capture_output=True).stdout
        log(diff)
        summary(f"### Dry run: the compat file the pull request would propose\n\n```diff\n{diff}```\n")
        return
    if not a.repo:
        die("--repo is needed to open a pull request")

    git("fetch", "--quiet", "origin", "main")
    remote_exists = bool(git("ls-remote", "--heads", "origin", branch).strip())
    open_prs = gh_json(["pr", "list", "--repo", a.repo, "--head", branch, "--state", "open",
                        "--json", "number,url,isDraft"]) or []
    foreign = []
    if remote_exists:
        git("fetch", "--quiet", "origin", f"+refs/heads/{branch}:refs/remotes/origin/{branch}")
        authors = git("log", "--format=%ae", f"origin/main..origin/{branch}").split()
        foreign = [x for x in authors if x != BOT_EMAIL]
    if foreign:
        # Somebody worked on the branch (e.g. set the status by hand): leave it and its pull request alone.
        log(f"{branch} has commits by someone other than this check; leaving the branch and pull request as they are")
        summary(f"`{branch}` has commits by someone else: left as it is.")
        return

    needs_push = True
    if remote_exists:
        current = subprocess.run(["git", "-C", str(THIDE_ROOT), "show", f"origin/{branch}:compat/mapiah-compat.json"],
                                 text=True, capture_output=True).stdout or None
        # Re-pushed only when the proposed file changed, e.g. because compat/mapiah-compat.json changed on main
        # or the result changed; a re-run with the same result pushes nothing (and notifies nobody).
        needs_push = normalized(current, version) != normalized(proposed, version)
    if needs_push:
        git("switch", "--quiet", "-C", branch, "origin/main", capture=False)
        COMPAT_FILE.write_text(proposed, encoding="utf-8")
        git("add", str(COMPAT_FILE))
        msg = (f"compat: Mapiah {version} " + ("tested by the automatic check" if verdict["passed"]
                                                else "listed as untested: the automatic check found differences"))
        git("-c", f"user.name={BOT_NAME}", "-c", f"user.email={BOT_EMAIL}", "commit", "--quiet", "-m", msg, capture=False)
        git("push", "--force", "origin", f"HEAD:refs/heads/{branch}", capture=False)
    else:
        log(f"{branch} already holds this proposal; not pushing")

    title = (work / "pr-title.txt").read_text(encoding="utf-8").strip()
    body = str(work / "pr-body.md")
    if open_prs:
        pr = open_prs[0]
        run_cmd(["gh", "pr", "edit", str(pr["number"]), "--repo", a.repo, "--title", title, "--body-file", body])
        if verdict["passed"] and pr["isDraft"]:
            run_cmd(["gh", "pr", "ready", str(pr["number"]), "--repo", a.repo])
        elif not verdict["passed"] and not pr["isDraft"]:
            run_cmd(["gh", "pr", "ready", "--undo", str(pr["number"]), "--repo", a.repo])
        log(f"updated {pr['url']}")
        summary(f"Updated {pr['url']}")
    else:
        cmd = ["gh", "pr", "create", "--repo", a.repo, "--base", "main", "--head", branch, "--title", title,
               "--body-file", body]
        if not verdict["passed"]:
            cmd.append("--draft")
        done = run_cmd(cmd, capture=True, check=False)
        if done.returncode != 0:
            # Usually the repository setting "Allow GitHub Actions to create and approve pull requests" is
            # off. The branch is pushed, so a person can open the pull request by hand.
            compare = f"https://github.com/{a.repo}/compare/main...{branch}?expand=1"
            log(done.stdout.strip())
            log(f"could not open the pull request; open it by hand: {compare}")
            summary(f"Could not open the pull request (`gh pr create`: {done.stdout.strip()[-300:]}). "
                    f"`{branch}` is pushed: [open it by hand]({compare}) with the title and body in the "
                    f"run's artifact (pr-title.txt, pr-body.md). See \"Repository settings\" in "
                    f"tools/mapiah-compat/README.md.")
            sys.exit(1)
        url = done.stdout.strip()
        log(f"opened {url}")
        summary(f"Opened {url}")


# -------------------------------------------------------------------------------------------- run

def cmd_run(a) -> None:
    plan = cmd_plan(a)
    if plan["action"] != "check":
        return
    cmd_prepare(a)
    for which in ("baseline", "candidate"):
        a.which = which
        cmd_roundtrip(a)
    cmd_launch(a)
    cmd_report(a)
    cmd_propose(a)


def main() -> None:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("command", choices=["plan", "prepare", "roundtrip", "launch", "report", "propose", "run"])
    p.add_argument("--work", required=True, help="work folder (clones, outputs, report)")
    p.add_argument("--version", default="", help="check this Mapiah version even if it is listed (report only then)")
    p.add_argument("--compat", default=str(COMPAT_FILE), help="the compat file to start from")
    p.add_argument("--repo", default=os.environ.get("GITHUB_REPOSITORY", ""),
                   help="owner/name of the ThIDE repository, for pull requests")
    p.add_argument("--which", choices=["baseline", "candidate"], help="roundtrip: which version")
    p.add_argument("--flutter", default="", help="roundtrip: the flutter executable (default: $FLUTTER or PATH)")
    p.add_argument("--mapiah-git", default=MAPIAH_GIT, help="prepare: where to clone Mapiah from")
    p.add_argument("--no-xvfb", action="store_true", help="launch: use $DISPLAY instead of xvfb-run")
    p.add_argument("--dry-run", action="store_true", help="propose/run: print the would-be change, open nothing")
    a = p.parse_args()
    if a.no_xvfb:
        os.environ["MAPIAH_COMPAT_NO_XVFB"] = "1"
    if a.command == "roundtrip" and not a.which:
        p.error("roundtrip needs --which")
    {"plan": cmd_plan, "prepare": cmd_prepare, "roundtrip": cmd_roundtrip, "launch": cmd_launch,
     "report": cmd_report, "propose": cmd_propose, "run": cmd_run}[a.command](a)


if __name__ == "__main__":
    main()
