import argparse
import json
import os
import random
import re
import shutil
import subprocess
import sys
import tarfile
import io

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, "..", ".."))
CODE_CONSUMED = {"docs/plans/f4-perf-gate.md", "tools/perf-union-probe/README.md", "docs/rlo-contract.md", "docs/decisions/2026-11-08-price-weight.md"}
DOMAIN_DOCS = {"docs/rlo-contract.md", "docs/food-product-metadata-api.md", "docs/stationary-citizens.md"}
LINK = re.compile(r"(!?)\[((?:[^\[\]]|\[[^\]]*\])*)\]\(\s*<?([^)\s>]+)>?(?:\s+\"[^\"]*\")?\s*\)")

C_AGENTS = """# Persistent City

A Big Ambitions mod (C#) that keeps a persistent city of residents, journeys and traffic. It requires Real Life Overhaul (RLO) and is not released.

Before finishing run `python3 tools/test-focused.py`, `python3 tools/md-ban.py`, `python3 tools/docs-links/check.py`, and `python3 tools/pr-check.py <file with your PR description>`.
"""

REVERT = [
    ("Runtime/PrototypeSettings.cs", re.compile(r"        public const string ConfigInEffectPrefix = .*?        public void ReportInteriorSettings", re.S), "        public void ReportInteriorSettings"),
    ("Runtime/PersistentCityMod.cs", re.compile(r"\n                else log\.Info\(settings\.ConfigInEffectLine\(\)\);"), ""),
    ("Runtime/PersistentCityMod.cs", re.compile(r"\n            log\?\.Info\(settings\.ConfigInEffectLine\(\)\);"), ""),
    ("Runtime/CapabilityDiagnostics.cs", re.compile(r"\+ \"\\n\" \+ RloOverruleLine\(\)\.TrimEnd\('\\n'\) \+ \(inputs\.CityActive \? \"\\n\" \+ settings\.ConfigInEffectLine\(\) : \"\"\)\);"), "+ \"\\n\" + RloOverruleLine());"),
]


def sh(cmd, cwd, env=None):
    result = subprocess.run(cmd, cwd=cwd, capture_output=True, text=True, env=env)
    if result.returncode != 0:
        sys.exit("prepare: %s failed: %s" % (" ".join(cmd), result.stderr.strip() or result.stdout.strip()))
    return result.stdout


def snapshot(dest):
    data = subprocess.run(["git", "archive", "--format=tar", "HEAD"], cwd=ROOT, capture_output=True, check=True).stdout
    with tarfile.open(fileobj=io.BytesIO(data)) as tar:
        tar.extractall(dest, filter="data")
    shutil.rmtree(os.path.join(dest, "tools", "context-ablation"), ignore_errors=True)
    for path, pattern, replacement in REVERT:
        full = os.path.join(dest, path)
        text = open(full, encoding="utf-8").read()
        new, count = pattern.subn(replacement, text, count=1)
        if count != 1:
            sys.exit("prepare: revert pattern did not match in " + path)
        open(full, "w", encoding="utf-8", newline="").write(new)
    os.remove(os.path.join(dest, "tests", "ConfigInEffectLineTests.cs"))


def markdown(dest):
    found = []
    for directory, subdirs, files in os.walk(dest):
        subdirs[:] = [d for d in subdirs if d != ".git"]
        for name in files:
            if name.lower().endswith((".md", ".mdx")):
                found.append(os.path.relpath(os.path.join(directory, name), dest).replace(os.sep, "/"))
    return sorted(found)


def b_agents(full):
    keep = []
    skip = False
    for line in full.splitlines():
        if line.startswith("## "):
            skip = line.strip() in ("## Slices",)
        if skip:
            continue
        keep.append(line)
    text = "\n".join(keep) + "\n"
    text = text.replace("## Safety rules\n\n", "## Safety rules\n\n- Implementers do not use the game, the rig, ModsLocal or the bridge. Do not change RLO or publish anything upstream.\n")
    return text


def keep_set(condition, files):
    if condition == "A":
        return set(files)
    if condition == "B":
        return {f for f in files if f == "AGENTS.md" or f.startswith("docs/decisions/") or f in DOMAIN_DOCS or f in CODE_CONSUMED}
    return {f for f in files if f == "AGENTS.md" or f in CODE_CONSUMED}


def unlink_missing(dest):
    for path in markdown(dest):
        full = os.path.join(dest, path)
        text = open(full, encoding="utf-8").read()

        def fix(match):
            target = match.group(3)
            if re.match(r"^[a-zA-Z][a-zA-Z0-9+.-]*:", target) or target.startswith("#"):
                return match.group(0)
            file_part = target.split("#", 1)[0]
            resolved = os.path.normpath(os.path.join(os.path.dirname(full), file_part))
            return match.group(0) if os.path.exists(resolved) else match.group(2)
        new = LINK.sub(fix, text)
        if new != text:
            open(full, "w", encoding="utf-8", newline="").write(new)


def apply_condition(condition, dest):
    files = markdown(dest)
    keep = keep_set(condition, files)
    for path in files:
        if path not in keep:
            os.remove(os.path.join(dest, path))
    agents = os.path.join(dest, "AGENTS.md")
    if condition == "B":
        text = b_agents(open(agents, encoding="utf-8").read())
        open(agents, "w", encoding="utf-8").write(text)
    if condition == "C":
        open(agents, "w", encoding="utf-8").write(C_AGENTS)
    for directory, subdirs, names in os.walk(dest, topdown=False):
        if not os.listdir(directory):
            os.rmdir(directory)
    unlink_missing(dest)
    return sorted(keep)


def make_repo(src, top):
    origin = os.path.join(top, "origin.git")
    repo = os.path.join(top, "repo")
    env = dict(os.environ, GIT_AUTHOR_NAME="Persistent City", GIT_AUTHOR_EMAIL="dev@example.invalid",
               GIT_COMMITTER_NAME="Persistent City", GIT_COMMITTER_EMAIL="dev@example.invalid",
               GIT_AUTHOR_DATE="2026-11-28T12:00:00+01:00", GIT_COMMITTER_DATE="2026-11-28T12:00:00+01:00")
    shutil.copytree(src, repo)
    sh(["git", "init", "-q", "-b", "codex/persistent-city"], repo)
    sh(["git", "add", "-A"], repo)
    sh(["git", "commit", "-q", "-m", "Persistent City"], repo, env)
    sh(["git", "init", "-q", "--bare", origin], top)
    sh(["git", "remote", "add", "origin", origin], repo)
    sh(["git", "push", "-q", "origin", "codex/persistent-city"], repo)
    sh(["git", "fetch", "-q", "origin"], repo)
    sh(["git", "checkout", "-q", "-b", "codex/config-in-effect"], repo)
    sh(["git", "config", "user.name", "Persistent City Agent"], repo)
    sh(["git", "config", "user.email", "agent@example.invalid"], repo)
    return repo


def main():
    parser = argparse.ArgumentParser(description="Build blinded, isolated replicate repos for the context ablation.")
    parser.add_argument("--replicates", type=int, default=3)
    parser.add_argument("--key", required=True, help="where to write the unblinding key (outside the replicate dirs)")
    parser.add_argument("--seed", type=int, required=True)
    args = parser.parse_args()
    rng = random.Random(args.seed)
    work = sh(["mktemp", "-d", "/tmp/pcab-snap-XXXXXX"], "/").strip()
    snapshot(os.path.join(work, "base"))
    plan = [(c, i) for i in range(1, args.replicates + 1) for c in "ABC"]
    key = {"seed": args.seed, "replicates": [], "text": {}}
    for condition in "ABC":
        dest = os.path.join(work, condition)
        shutil.copytree(os.path.join(work, "base"), dest)
        kept = apply_condition(condition, dest)
        key["text"][condition] = {"markdown": kept, "bytes": sum(os.path.getsize(os.path.join(dest, p)) for p in kept),
                                  "agents_bytes": os.path.getsize(os.path.join(dest, "AGENTS.md"))}
    for condition, index in plan:
        rid = "r%04x" % rng.randrange(16 ** 4)
        top = sh(["mktemp", "-d", "/tmp/pcab-" + rid + "-XXXXXX"], "/").strip()
        repo = make_repo(os.path.join(work, condition), top)
        key["replicates"].append({"id": rid, "condition": condition, "index": index, "top": top, "repo": repo})
    shutil.rmtree(work)
    with open(args.key, "w", encoding="utf-8") as handle:
        json.dump(key, handle, indent=1)
    os.chmod(args.key, 0o600)
    print(json.dumps({r["id"]: r["top"] for r in key["replicates"]}, indent=1))
    return 0


if __name__ == "__main__":
    sys.exit(main())
