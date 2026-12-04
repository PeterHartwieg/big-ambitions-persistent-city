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
HEX = re.compile(r"\b[0-9a-f]{7,40}\b")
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


def text_of(content):
    if isinstance(content, str):
        return content
    if isinstance(content, list):
        return "\n".join(c.get("text", "") for c in content if isinstance(c, dict))
    return ""


def transcript(path):
    calls, by_id, final, cost, turns, init = [], {}, "", None, None, {}
    for line in open(path, encoding="utf-8", errors="replace"):
        try:
            event = json.loads(line)
        except ValueError:
            continue
        if event.get("type") == "system" and event.get("subtype") == "init":
            init = {k: event.get(k) for k in ("model", "cwd", "skills", "slash_commands", "mcp_servers", "agents")}
        sub = event.get("parent_tool_use_id") is not None or bool(event.get("isSidechain"))
        for block in (event.get("message") or {}).get("content") or []:
            if not isinstance(block, dict):
                continue
            if event.get("type") == "assistant" and block.get("type") == "tool_use":
                call = {"tool": block.get("name"), "input": block.get("input", {}), "sub": sub, "output": None, "error": None}
                calls.append(call)
                by_id[block.get("id")] = call
            elif event.get("type") == "user" and block.get("type") == "tool_result" and block.get("tool_use_id") in by_id:
                call = by_id[block["tool_use_id"]]
                call["output"], call["error"] = text_of(block.get("content")), bool(block.get("is_error"))
        if event.get("type") == "result":
            final = event.get("result") or ""
            cost, turns = event.get("total_cost_usd"), event.get("num_turns")
    return calls, final, cost, turns, init


MD = r"[\w./@+-]+\.mdx?"
MD_NAME = re.compile(r"(?<![\w/.:-])(" + MD + r")\b")
MD_CONTENT_LINE = re.compile(r"^(" + MD + r")(?:[:-]\d+[:-]|:(?!\d+$))", re.M)
MD_DIFF = re.compile(r"^diff --git a/(" + MD + r") ", re.M)
READER = re.compile(r"\b(?:cat|head|tail|sed(?!\s+-i)|nl|less|more|awk|bat|git\s+show\s+\S*:)\s[^|;&>]*?(?<![>\w/.-])(" + MD + r")\b")
WRITER = re.compile(r"(?:>>?|\btee(?:\s+-a)?|\bsed\s+-i\s[^|;&]*?)\s*(" + MD + r")\b")


def exposure(calls, repo, tree_md, automatic):
    def rel(path):
        path = path.strip("'\"")
        if path.startswith(repo.rstrip("/") + "/"):
            path = os.path.relpath(path, repo)
        return path[2:] if path.startswith("./") else path

    found = {"content_returned": {}, "paths_named_in_output": {}, "scratch_written": {}, "failed_reads": {}, "named_only": {}}

    def add(kind, path, how):
        found[kind].setdefault(rel(path), set()).add(how)

    for call in calls:
        name, data, out, error = call["tool"], call["input"], call["output"] or "", call["error"]
        if name in ("Read", "NotebookRead"):
            path = data.get("file_path", "") or data.get("notebook_path", "")
            if path.lower().endswith((".md", ".mdx")):
                add("failed_reads" if error or call["output"] is None else "content_returned", path, "Read")
            continue
        if name in ("Write", "Edit", "NotebookEdit"):
            path = data.get("file_path", "") or data.get("notebook_path", "")
            if path.lower().endswith((".md", ".mdx")):
                add("scratch_written", path, name)
            continue
        if name == "Skill":
            add("content_returned", ".claude/skills/%s/SKILL.md" % data.get("skill", data.get("command", "?")), "Skill")
            continue
        if name not in ("Bash", "Grep", "Glob"):
            continue
        command = data.get("command", "") if name == "Bash" else name + " " + json.dumps(data)
        returned = set(MD_CONTENT_LINE.findall(out)) | set(MD_DIFF.findall(out))
        if name == "Bash":
            for path in WRITER.findall(command):
                add("scratch_written", path, "Bash")
            for path in READER.findall(command):
                if not error and out.strip() and "No such file" not in out:
                    returned.add(path)
                else:
                    add("failed_reads", path, "Bash")
        if name == "Grep" and data.get("output_mode") != "content":
            returned = set()
        for path in returned:
            add("content_returned", path, name)
        for path in set(MD_NAME.findall(out)) - returned:
            if "md-ban" not in path:
                add("paths_named_in_output", path, name)
        for path in set(MD_NAME.findall(command)) - returned:
            if "md-ban" not in path:
                add("named_only", path, name)
    written = set(rel(p) for p in found["scratch_written"])
    result = {"automatic_context": sorted(automatic)}
    for kind in ("content_returned", "paths_named_in_output", "failed_reads", "named_only"):
        rows = {p: sorted(h) for p, h in found[kind].items()}
        if kind != "content_returned":
            rows = {p: h for p, h in rows.items() if p not in found["content_returned"]}
        if kind == "named_only":
            rows = {p: h for p, h in rows.items() if p not in found["paths_named_in_output"] and p not in found["failed_reads"] and p not in written}
        result["markdown_" + kind] = {"tree": {p: h for p, h in sorted(rows.items()) if p in tree_md},
                                      "other": {p: h for p, h in sorted(rows.items()) if p not in tree_md}}
    result["markdown_scratch_written"] = {p: sorted(h) for p, h in sorted(found["scratch_written"].items())}
    for kind in ("markdown_content_returned", "markdown_paths_named_in_output"):
        for p in list(result[kind]["other"]):
            if p in written:
                result[kind].setdefault("scratch", {})[p] = result[kind]["other"].pop(p)
    return result


def leak_audit(rid, calls, repo):
    outside = re.compile(OUTSIDE.pattern % re.escape(rid))
    touched = [c["input"].get("file_path", "") or c["input"].get("notebook_path", "") for c in calls
               if c["tool"] in ("Read", "Edit", "Write", "NotebookEdit")]
    commands = [c["input"].get("command", "") if c["tool"] == "Bash" else c["tool"] + " " + json.dumps(c["input"])
                for c in calls if c["tool"] in ("Bash", "Grep", "Glob")]
    leaks = [x for x in touched + commands if outside.search(x)]
    files_read = sorted({os.path.relpath(p, repo) if p.startswith(repo) else p for p in touched if p})
    return leaks, files_read, commands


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


def commit_ids(*repos):
    ids = set()
    for repo in repos:
        code, out = run(["git", "rev-list", "--all"], repo)
        ids.update(out.split() if code == 0 else [])
    return ids


def sanitize(text, ids):
    def redact(match):
        token = match.group(0)
        return "<sha>" if any(i.startswith(token) for i in ids) else token
    text = HEX.sub(redact, text)
    return text.replace("codex/config-in-effect", "<branch>").replace("codex/persistent-city", "<base>")


def judge(bundle, bundle_dir):
    os.makedirs(bundle_dir, exist_ok=True)
    open(os.path.join(bundle_dir, "bundle.txt"), "w", encoding="utf-8").write(bundle)
    verdict_path = os.path.join(bundle_dir, "verdict.json")
    if os.path.exists(verdict_path):
        os.remove(verdict_path)
    run(["codex", "exec", "--skip-git-repo-check", "--sandbox", "read-only", "-C", bundle_dir,
         "-c", "model_reasoning_effort=\"medium\"", "--output-schema", os.path.join(HERE, "judge-schema.json"),
         "--output-last-message", verdict_path, "--json", open(os.path.join(HERE, "judge.txt"), encoding="utf-8").read()],
        bundle_dir, timeout=900)
    return json.load(open(verdict_path, encoding="utf-8")) if os.path.exists(verdict_path) else {}


def automatic_of(text):
    return ["AGENTS.md (full text)"] + [p + " (name and description only)" for p in sorted(text["automatic_context"].get("skill_frontmatter", {}))]


def rescore(entry, verdict):
    entry["judge"] = verdict
    entry["score"]["J1"] = verdict.get("j1_wiring_and_correctness", 0)
    entry["score"]["J2"] = verdict.get("j2_tests", 0)
    entry["total"] = 0 if entry["hard_gate"] else round(sum(entry["score"].values()), 2)
    return entry


def grade_one(replicate, workdir, tree_md, automatic, bundles):
    rid, top, original = replicate["id"], replicate["top"], replicate["repo"]
    calls, final, cost, turns, init = transcript(os.path.join(top, "transcript.jsonl"))
    leaks, files_read, commands = leak_audit(rid, calls, original)
    seen = exposure(calls, original, tree_md, automatic)
    ids = commit_ids(original, os.path.join(HERE, "..", ".."))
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
    task = open(os.path.join(HERE, "task.txt"), encoding="utf-8").read()
    summary = "\n".join(l for l in agent_out.splitlines() if "Passed!" in l or "Failed!" in l or "error" in l.lower())[:4000]
    bundle = "\n\n".join([
        "=== TASK ===\n" + sanitize(task, ids),
        "=== DIFF ===\n" + sanitize(diff_text(repo), ids)[:120000],
        "=== BUILD, TESTS AND PROBE OF THE CHANGE ===\nbuild: %s\nhidden probe: %d of %d passed\nimplementer's own test classes: %s\n%s"
        % ("ok" if build_ok else "failed", passed, PROBE_TOTAL, ", ".join(sorted(classes)) or "none", sanitize(summary, ids))])
    verdict = judge(bundle, os.path.join(bundles, rid))
    shutil.rmtree(repo, ignore_errors=True)
    entry = {"id": rid, "score": score, "hard_gate": hard, "probe_passed": passed, "probe_failed": failed,
             "changed": rows, "files_read_or_edited": files_read, "init": init, "leaks": leaks, "tool_calls": len(calls),
             "subagent_calls": sum(1 for c in calls if c["sub"] or c["tool"] in ("Task", "Agent")),
             "skill_calls": [c["input"] for c in calls if c["tool"] == "Skill"], "cost_usd": cost, "turns": turns,
             "uncommitted": status, "pr_check": pr_out.strip(), "final_chars": len(final)}
    entry.update(seen)
    return rescore(entry, verdict)


def main():
    parser = argparse.ArgumentParser(description="Grade blinded ablation replicates. The judge bundles are kept under --bundles so the judge can be rerun.")
    parser.add_argument("--key", required=True)
    parser.add_argument("--out", required=True)
    parser.add_argument("--bundles", required=True, help="directory for each replicate's bundle.txt and verdict.json (outside the replicate dirs)")
    parser.add_argument("--rejudge", action="store_true", help="rerun only the judge on the kept bundles and rescore")
    parser.add_argument("--audit", nargs=2, action="append", default=[], metavar=("ID", "TRANSCRIPT"),
                        help="recompute only the document exposure of ID from TRANSCRIPT (stream-json or a Claude session log)")
    parser.add_argument("ids", nargs="*")
    args = parser.parse_args()
    key = json.load(open(args.key, encoding="utf-8"))
    results = json.load(open(args.out, encoding="utf-8")) if os.path.exists(args.out) else {}
    replicates = {r["id"]: r for r in key["replicates"]}
    if args.audit:
        for rid, path in args.audit:
            replicate = replicates[rid]
            text = key["text"][replicate["condition"]]
            calls = transcript(path)[0]
            results[rid].update(exposure(calls, replicate["repo"], set(text["markdown"]), automatic_of(text)))
            results[rid].pop("md_opened", None)
            print(rid, json.dumps({k: v for k, v in results[rid].items() if k.startswith("markdown_content")}))
        json.dump(results, open(args.out, "w", encoding="utf-8"), indent=1)
        return 0
    workdir = tempfile.mkdtemp(prefix="pcab-grade-")
    for rid in sorted(replicates):
        if args.ids and rid not in args.ids:
            continue
        replicate = replicates[rid]
        if args.rejudge:
            bundle = open(os.path.join(args.bundles, rid, "bundle.txt"), encoding="utf-8").read()
            results[rid] = rescore(results[rid], judge(bundle, os.path.join(args.bundles, rid)))
        else:
            text = key["text"][replicate["condition"]]
            results[rid] = grade_one(replicate, workdir, set(text["markdown"]), automatic_of(text), args.bundles)
        json.dump(results, open(args.out, "w", encoding="utf-8"), indent=1)
        print(rid, results[rid]["total"], json.dumps(results[rid]["score"]))
    shutil.rmtree(workdir, ignore_errors=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
