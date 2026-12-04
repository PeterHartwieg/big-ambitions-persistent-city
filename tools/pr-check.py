import argparse
import os
import re
import subprocess
import sys

BASE = "origin/codex/persistent-city"
CLOSING = re.compile(r"\b(?:close[sd]?|fix(?:e[sd])?|resolve[sd]?)\s*:?\s+#\d+", re.I)
IN_GAME = ("Runtime/", "Compatibility/", "config/")
SIMULATION = ("Core/", "Persistence/")
NO_EFFECT = re.compile(r"\bno in-game effect:[^\S\n]*(\S+(?:[^\S\n]+\S+){5,})", re.I)
HEADING = re.compile(r"^\s*(?:#+\s*|\*\*)?In-game checks\b", re.I | re.M)
ITEM = re.compile(r"^\s*(\d+)[.)]\s+", re.M)
NEXT_HEADING = re.compile(r"^\s*(?:#+\s|\*\*[^*]+\*\*\s*$)", re.M)
PARTS = (("setup", re.compile(r"\bset\s?up\b", re.I)), ("steps", re.compile(r"\bsteps?\b", re.I)),
         ("expected", re.compile(r"\bexpect(?:ed)?\b", re.I)))


def git(root, *args):
    result = subprocess.run(["git", *args], cwd=root, capture_output=True, text=True)
    if result.returncode != 0:
        sys.exit("pr check: git " + args[0] + " failed: " + result.stderr.strip())
    return result.stdout


def branch(root, base):
    merge_base = git(root, "merge-base", base, "HEAD").strip()
    paths = set(git(root, "diff", "--name-only", merge_base).split("\n"))
    paths.update(git(root, "ls-files", "--others", "--exclude-standard").split("\n"))
    messages = [m for m in git(root, "log", "--format=%H%n%B%x00", merge_base + "..HEAD").split("\0") if m.strip()]
    return sorted(p for p in paths if p), messages


def closing(text, where):
    return ["%s: write \"Refs #N\", not \"%s\"" % (where, m.group(0)) for m in CLOSING.finditer(text)]


def in_game_section(body):
    heading = HEADING.search(body)
    if not heading:
        return None
    rest = body[heading.end():]
    end = NEXT_HEADING.search(rest, rest.find("\n") + 1 if "\n" in rest else len(rest))
    return rest[:end.start()] if end else rest


def body_failures(body, paths):
    failures = closing(body, "PR description")
    section = in_game_section(body)
    behaviour = [p for p in paths if p.startswith(IN_GAME)]
    simulation = [p for p in paths if p.startswith(SIMULATION) and p.endswith(".cs")]
    if section is None:
        if behaviour or simulation:
            failures.append("PR description: changes to %s need an \"In-game checks\" section of numbered checks with setup, steps and expected result%s"
                            % (", ".join((behaviour + simulation)[:3]), "" if behaviour else ", or \"No in-game effect: <why>\""))
        return failures
    items = list(ITEM.finditer(section))
    if not items:
        if behaviour or not (NO_EFFECT.search(section) or (not simulation and re.search(r"\bnone\b", section, re.I))):
            failures.append("PR description: \"In-game checks\" has no numbered checks"
                            + ("" if behaviour or not simulation else " and no \"No in-game effect: <why>\" explanation"))
        return failures
    for i, item in enumerate(items):
        text = section[item.start():items[i + 1].start() if i + 1 < len(items) else len(section)]
        missing = [name for name, pattern in PARTS if not pattern.search(text)]
        if missing:
            failures.append("PR description: in-game check %s lacks %s" % (item.group(1), ", ".join(missing)))
    return failures


def main():
    parser = argparse.ArgumentParser(prog="pr-check.py", description="Check the branch's commit messages and, if given, its PR description.")
    parser.add_argument("body", nargs="?", help="file with the PR description, or - for stdin")
    parser.add_argument("--base", default=BASE)
    parser.add_argument("--root", default=os.path.abspath(os.path.join(os.path.dirname(__file__), "..")))
    args = parser.parse_args()
    paths, messages = branch(args.root, args.base)
    failures = []
    for message in messages:
        sha, _, text = message.strip().partition("\n")
        failures.extend(closing(text, "commit " + sha[:8]))
    if args.body:
        body = sys.stdin.read() if args.body == "-" else open(args.body, encoding="utf-8").read()
        failures.extend(body_failures(body, paths))
    for failure in failures:
        print("pr check: " + failure)
    if failures:
        return 1
    print("pr check: %d commits%s pass" % (len(messages), " and the PR description" if args.body else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main())
