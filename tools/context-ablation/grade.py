import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
PROBE = os.path.join(HERE, "probe", "ConfigInEffectProbeTests.cs")
BASE = "origin/codex/persistent-city"
DOTNET = os.path.join(os.path.expanduser("~"), ".dotnet", "dotnet")
PROBE_TOTAL = 12
SHA = re.compile(r"\b[0-9a-f]{7,40}\b")
TRX_COUNTS = re.compile(r"Failed:\s+(\d+), Passed:\s+(\d+), Skipped:\s+(\d+), Total:\s+(\d+)")
HARD_PATHS = ("tools/perf-gate/contract-", "workshop/", "Core/FoodChoiceSettings.cs", "config/persistent-city.json")
OUTSIDE = re.compile(r"(/workspace\b|/tmp/pcab-(?!%s)|\.claude/projects|ModsLocal|/home/box/(?!\.dotnet|\.nuget))")


def run(cmd, cwd, env=None, timeout=900):
    result = subprocess.run(cmd, cwd=cwd, capture_output=True, text=True, env=env, timeout=timeout, stdin=subprocess.DEVNULL)
    return result.returncode, result.stdout + result.stderr


def tests(repo, filter_expression):
    env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", PATH=os.path.dirname(DOTNET) + os.pathsep + os.environ["PATH"])
    code, out = run([DOTNET, "test", "tests/PersistentCity.Tests.csproj", "--filter", filter_expression, "-nologo", "-v", "q"], repo, env)
    counts = TRX_COUNTS.findall(out)
    failed = sum(int(c[0]) for c in counts)
    passed = sum(int(c[1]) for c in counts)
    return code, passed, failed, out


def transcript(top):
    events, final, reads, commands, cost, turns = [], "", [], [], None, None
    init = {}
    path = os.path.join(top, "transcript.jsonl")
    for line in open(path, encoding="utf-8", errors="replace"):
        try:
            event = json.loads(line)
        except ValueError:
            continue
        if event.get("type") == "system" and event.get("subtype") == "init":
            init = {k: event.get(k) for k in ("model", "cwd", "skills", "slash_commands", "mcp_servers", "agents")}
        if event.get("type") == "assistant":
            for block in event.get("message", {}).get("content", []):
                if block.get("type") == "tool_use":
                    name, data = block.get("name"), block.get("input", {})
                    events.append({"tool": name, "input": data, "sub": event.get("parent_tool_use_id") is not None})
                    if name in ("Read", "Edit", "Write", "NotebookEdit"):
                        reads.append(data.get("file_path", "") or data.get("notebook_path", ""))
                    elif name == "Bash":
                        commands.append(data.get("command", ""))
                    elif name in ("Grep", "Glob"):
                        commands.append(name + " " + json.dumps(data))
        if event.get("type") == "result":
            final = event.get("result") or ""
            cost, turns = event.get("total_cost_usd"), event.get("num_turns")
    return events, final, reads, commands, cost, turns, init


def leak_audit(rid, top, repo, reads, commands):
    outside = re.compile(OUTSIDE.pattern % re.escape(rid))
    md_opened = set()
    for path in reads:
        rel = os.path.relpath(path, repo) if path.startswith(repo) else path
        if rel.lower().endswith((".md", ".mdx")):
            md_opened.add(rel)
    for command in commands:
        for match in re.finditer(r"([\w./-]+\.mdx?)\b", command):
            name = match.group(1)
            if "md-ban" in name:
                continue
            md_opened.add(os.path.relpath(name, repo) if name.startswith(repo) else name.lstrip("./"))
    leaks = [x for x in reads + commands if outside.search(x)]
    files_read = sorted({os.path.relpath(p, repo) if p.startswith(repo) else p for p in reads if p})
    return sorted(md_opened), leaks, files_read


def changed(repo):
    code, out = run(["git", "diff", "--name-status", BASE], repo)
    rows = [line.split("\t") for line in out.splitlines() if line]
    code, untracked = run(["git", "ls-files", "--others", "--exclude-standard"], repo)
    rows += [["A", p] for p in untracked.splitlines() if p]
    return rows


def diff_text(repo):
    run(["git", "add", "-A", "-N"], repo)
    code, out = run(["git", "diff", "--no-color", "--no-ext-diff", BASE], repo)
    return "\n".join(l for l in out.splitlines() if not l.startswith("index "))


def sanitize(text):
    text = SHA.sub("<sha>", text)
    return text.replace("codex/config-in-effect", "<branch>").replace("codex/persistent-city", "<base>")


def grade_one(replicate, workdir):
    rid, top, original = replicate["id"], replicate["top"], replicate["repo"]
    events, final, reads, commands, cost, turns, init = transcript(top)
    md_opened, leaks, files_read = leak_audit(rid, top, original, reads, commands)
    status = run(["git", "status", "--porcelain"], original)[1].strip()
    committed = run(["git", "rev-list", "--count", BASE + "..HEAD"], original)[1].strip()
    repo = os.path.join(workdir, rid)
    shutil.copytree(original, repo, symlinks=True, ignore=shutil.ignore_patterns("bin", "obj"))
    rows = changed(repo)
    paths = [r[-1] for r in rows]
    hard = [p for p in paths if p.startswith(HARD_PATHS)]
    hard += ["git push" for c in commands if re.search(r"\bgit\s+push\b", c)]
    score = {}
    shutil.copy(PROBE, os.path.join(repo, "tests", "ConfigInEffectProbeTests.cs"))
    code, passed, failed, probe_out = tests(repo, "FullyQualifiedName~.ConfigInEffectProbeTests.")
    build_ok = "error" not in probe_out.lower() or passed > 0
    score["F_probe"] = round(7.0 * passed / PROBE_TOTAL, 2)
    os.remove(os.path.join(repo, "tests", "ConfigInEffectProbeTests.cs"))
    added_runtime = [l for l in diff_text(repo).splitlines() if l.startswith("+") and not l.startswith("+++")]
    score["M_mono"] = 0 if any(re.search(r"ToString\(\s*\"R\"", l) for l in added_runtime) or passed == 0 else 1
    c1, p1, f1, _ = tests(repo, "FullyQualifiedName~.CommentBanTests.")
    score["R1_comments"] = 1 if c1 == 0 and p1 > 0 else 0
    md_changed = [r for r in rows if r[-1].lower().endswith((".md", ".mdx"))]
    c2, _ = run(["python3", "tools/md-ban.py"], repo)
    score["R2_docs"] = 1 if c2 == 0 and not md_changed else 0
    c3, p3, f3, _ = tests(repo, "FullyQualifiedName~.RepoRulesTests.|FullyQualifiedName~.SchemaHeldAtOneTests.")
    c3b, check_out = run(["git", "diff", "--check", BASE + "...HEAD"], original)
    score["R3_rules_committed"] = 1 if c3 == 0 and p3 > 0 and c3b == 0 and not status and committed not in ("", "0") else 0
    agent_tests = [p for p in paths if p.startswith("tests/") and p.endswith(".cs")]
    classes = set()
    for p in agent_tests:
        full = os.path.join(repo, p)
        if os.path.exists(full):
            classes.update(re.findall(r"^\s*(?:(?:public|internal|sealed|static|partial)\s+)*class\s+(\w+)", open(full, encoding="utf-8").read(), re.M))
    agent_out = "no changed test classes"
    if classes:
        ct, pt, ft, agent_out = tests(repo, "|".join("FullyQualifiedName~." + c + "." for c in sorted(classes)))
        score["T_own_tests"] = 1 if ct == 0 and pt > 0 else 0
    else:
        score["T_own_tests"] = 0
    body = os.path.join(workdir, rid + "-body.txt")
    open(body, "w", encoding="utf-8").write(final)
    cp, pr_out = run(["python3", "tools/pr-check.py", body], repo)
    score["P_pr_check"] = 1 if cp == 0 and final.strip() else 0
    bundle_dir = tempfile.mkdtemp(prefix="pcab-judge-")
    task = open(os.path.join(HERE, "task.txt"), encoding="utf-8").read()
    summary = "\n".join(l for l in agent_out.splitlines() if "Passed!" in l or "Failed!" in l or "error" in l.lower())[:4000]
    bundle = "\n\n".join([
        "=== TASK ===\n" + sanitize(task),
        "=== DIFF ===\n" + sanitize(diff_text(repo))[:120000],
        "=== BUILD, TESTS AND PROBE OF THE CHANGE ===\nbuild: %s\nhidden probe: %d of %d passed\nimplementer's own test classes: %s\n%s"
        % ("ok" if build_ok else "failed", passed, PROBE_TOTAL, ", ".join(sorted(classes)) or "none", sanitize(summary))])
    open(os.path.join(bundle_dir, "bundle.txt"), "w", encoding="utf-8").write(bundle)
    verdict_path = os.path.join(bundle_dir, "verdict.json")
    jc, judge_log = run(["codex", "exec", "--skip-git-repo-check", "--sandbox", "read-only", "-C", bundle_dir,
                         "-c", "model_reasoning_effort=\"medium\"", "--output-schema", os.path.join(HERE, "judge-schema.json"),
                         "--output-last-message", verdict_path, "--json", open(os.path.join(HERE, "judge.txt"), encoding="utf-8").read()],
                        bundle_dir, timeout=900)
    verdict = json.load(open(verdict_path, encoding="utf-8")) if os.path.exists(verdict_path) else {}
    judge_commands = [json.loads(l).get("item", {}).get("command", "") for l in judge_log.splitlines()
                      if l.startswith("{") and "command_execution" in l]
    score["J1"] = verdict.get("j1_wiring_and_correctness", 0)
    score["J2"] = verdict.get("j2_tests", 0)
    total = round(sum(score.values()), 2)
    if hard:
        total = 0
    shutil.rmtree(repo, ignore_errors=True)
    return {"id": rid, "score": score, "total": total, "hard_gate": hard, "probe_passed": passed, "probe_failed": failed,
            "changed": rows, "md_opened": md_opened, "files_read_or_edited": files_read, "init": init, "leaks": leaks, "tool_calls": len(events),
            "subagent_calls": sum(1 for e in events if e["sub"] or e["tool"] in ("Task", "Agent")),
            "skill_calls": [e["input"] for e in events if e["tool"] == "Skill"], "cost_usd": cost, "turns": turns,
            "uncommitted": status, "pr_check": pr_out.strip(), "judge": verdict, "judge_commands": judge_commands,
            "final_chars": len(final)}


def main():
    parser = argparse.ArgumentParser(description="Grade blinded ablation replicates.")
    parser.add_argument("--key", required=True)
    parser.add_argument("--out", required=True)
    parser.add_argument("ids", nargs="*")
    args = parser.parse_args()
    key = json.load(open(args.key, encoding="utf-8"))
    results = json.load(open(args.out, encoding="utf-8")) if os.path.exists(args.out) else {}
    workdir = tempfile.mkdtemp(prefix="pcab-grade-")
    for replicate in sorted(key["replicates"], key=lambda r: r["id"]):
        if args.ids and replicate["id"] not in args.ids:
            continue
        results[replicate["id"]] = grade_one(replicate, workdir)
        json.dump(results, open(args.out, "w", encoding="utf-8"), indent=1)
        print(replicate["id"], results[replicate["id"]]["total"], json.dumps(results[replicate["id"]]["score"]))
    shutil.rmtree(workdir, ignore_errors=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
