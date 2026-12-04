import argparse
import os
import re
import shutil
import subprocess
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
PROJECT = "tests/PersistentCity.Tests.csproj"
RULES = ("CommentBanTests", "MarkdownBanTests", "PrCheckTests", "RepoRulesTests", "SchemaHeldAtOneTests")
DESCRIPTION = ("Run the unit test classes declared in test files this branch changed (commits since the merge base with --base, "
               "plus uncommitted and untracked files), always together with the repo-rule classes " + ", ".join(RULES) + ". "
               "The full suite runs once before merge; never wait for other test runs.")
NAMESPACE = re.compile(r"^\s*namespace\s+[\w.]+", re.M)
CLASS = re.compile(r"^\s*(?:(?:public|internal|private|protected|sealed|static|abstract|partial)\s+)*class\s+(\w+)", re.M)


def git(*args):
    return subprocess.run(["git", *args], cwd=ROOT, capture_output=True, text=True, check=True).stdout


def changed_test_files(base):
    merge_base = git("merge-base", base, "HEAD").strip()
    names = set(git("diff", "--name-only", merge_base).split())
    names.update(git("ls-files", "--others", "--exclude-standard").split())
    return sorted(n for n in names
                  if n.startswith("tests/") and n.endswith(".cs") and os.path.isfile(os.path.join(ROOT, n)))


def filter_terms(files):
    terms = set()
    for name in files:
        with open(os.path.join(ROOT, name), encoding="utf-8-sig") as handle:
            text = handle.read()
        dot = "." if NAMESPACE.search(text) else ""
        terms.update(f"FullyQualifiedName~{dot}{c}." for c in CLASS.findall(text))
    return sorted(terms)


def dotnet():
    for local in (os.path.join(os.environ.get("LOCALAPPDATA", ""), "Microsoft", "dotnet", "dotnet.exe"),
                  os.path.join(os.path.expanduser("~"), ".dotnet", "dotnet")):
        if os.path.isfile(local) and not shutil.which("dotnet"):
            return local
    return "dotnet"


def main():
    parser = argparse.ArgumentParser(prog="test-focused.py", description=DESCRIPTION)
    parser.add_argument("--base", default="origin/codex/persistent-city")
    parser.add_argument("--list", action="store_true", help="print the filter and exit")
    args = parser.parse_args()

    files = changed_test_files(args.base)
    terms = sorted(set(filter_terms(files)) | {f"FullyQualifiedName~.{c}." for c in RULES})
    expression = "|".join(terms)
    print(f"test-focused: {len(terms)} classes from {len(files)} changed test files and the repo rules")
    if args.list:
        print(expression)
        return 0
    return subprocess.run([dotnet(), "test", PROJECT, "--filter", expression], cwd=ROOT).returncode


if __name__ == "__main__":
    sys.exit(main())
