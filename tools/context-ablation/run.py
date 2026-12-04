import argparse
import json
import os
import signal
import subprocess
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
SETTINGS = json.dumps({"enabledPlugins": {"frontend-design@claude-plugins-official": False}})


def environment(top):
    env = {k: v for k, v in os.environ.items() if not k.startswith(("GH_", "GITHUB_", "CLAUDE", "ANTHROPIC_"))}
    gh = os.path.join(top, "gh-empty")
    os.makedirs(gh, exist_ok=True)
    env.update(GH_CONFIG_DIR=gh, GH_TOKEN="invalid", DOTNET_CLI_TELEMETRY_OPTOUT="1",
               PATH=os.path.join(os.path.expanduser("~"), ".dotnet") + os.pathsep + os.environ.get("PATH", ""))
    return env


def start(replicate, task, model):
    top = replicate["top"]
    out = open(os.path.join(top, "transcript.jsonl"), "w", encoding="utf-8")
    err = open(os.path.join(top, "stderr.txt"), "w", encoding="utf-8")
    cmd = ["claude", "-p", task, "--model", model, "--output-format", "stream-json", "--verbose",
           "--strict-mcp-config", "--setting-sources", "project", "--settings", SETTINGS,
           "--dangerously-skip-permissions", "--disallowedTools", "WebFetch", "WebSearch"]
    process = subprocess.Popen(cmd, cwd=replicate["repo"], stdout=out, stderr=err, stdin=subprocess.DEVNULL,
                               env=environment(top), start_new_session=True)
    out.close()
    err.close()
    return process


def group_alive(pgid):
    try:
        os.killpg(pgid, 0)
    except ProcessLookupError:
        return False
    except PermissionError:
        return True
    return True


def stop(process, grace=10):
    for sig in (signal.SIGTERM, signal.SIGKILL):
        if process.poll() is not None and not group_alive(process.pid):
            return True
        try:
            os.killpg(process.pid, sig)
        except ProcessLookupError:
            pass
        deadline = time.time() + grace
        while time.time() < deadline:
            if process.poll() is not None and not group_alive(process.pid):
                return True
            time.sleep(0.2)
    return process.poll() is not None and not group_alive(process.pid)


def run_batch(replicates, task, model, cap):
    children, ends, capped, survivors = {}, {}, set(), set()

    def interrupted(signum, frame):
        raise KeyboardInterrupt

    def reap():
        for rid, (process, _) in children.items():
            if rid not in ends and process.poll() is not None:
                ends[rid] = time.time()
        return len(ends) < len(children)

    previous = signal.signal(signal.SIGTERM, interrupted)
    try:
        for replicate in replicates:
            children[replicate["id"]] = (start(replicate, task, model), time.time())
        deadline = time.time() + cap
        while reap() and time.time() < deadline:
            time.sleep(3)
    finally:
        reap()
        for rid, (process, _) in children.items():
            if rid not in ends:
                capped.add(rid)
                if not stop(process):
                    survivors.add(rid)
                ends[rid] = time.time()
            elif not stop(process):
                survivors.add(rid)
        signal.signal(signal.SIGTERM, previous)
    return {rid: {"start": began, "end": ends[rid], "returncode": process.returncode, "capped": rid in capped,
                  "group_survived": rid in survivors}
            for rid, (process, began) in children.items()}


def main():
    parser = argparse.ArgumentParser(description="Run one concurrent batch of ablation replicates in the foreground and wait for all of them.")
    parser.add_argument("--key", required=True)
    parser.add_argument("--state", required=True, help="JSON file the batch's start, end and exit codes are appended to")
    parser.add_argument("--model", default="opus")
    parser.add_argument("--cap", type=int, default=1800, help="seconds before the batch's remaining replicates are stopped")
    parser.add_argument("ids", nargs="+")
    args = parser.parse_args()
    key = json.load(open(args.key, encoding="utf-8"))
    task = open(os.path.join(HERE, "task.txt"), encoding="utf-8").read()
    replicates = [r for r in key["replicates"] if r["id"] in set(args.ids)]
    missing = set(args.ids) - {r["id"] for r in replicates}
    if missing:
        sys.exit("run: unknown replicate ids " + ", ".join(sorted(missing)))
    state = json.load(open(args.state, encoding="utf-8")) if os.path.exists(args.state) else {}
    batch = run_batch(replicates, task, args.model, args.cap)
    state.update(batch)
    json.dump(state, open(args.state, "w", encoding="utf-8"), indent=1)
    for rid, entry in sorted(state.items()):
        print(rid, "%.0fs" % (entry["end"] - entry["start"]), "exit", entry.get("returncode"),
              "PROCESS GROUP STILL RUNNING" if entry.get("group_survived") else "")
    return 1 if any(entry["group_survived"] for entry in batch.values()) else 0


if __name__ == "__main__":
    sys.exit(main())
