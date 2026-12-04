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


def launch(key, ids, model, cap):
    task = open(os.path.join(HERE, "task.txt"), encoding="utf-8").read()
    started = {}
    for replicate in key["replicates"]:
        if replicate["id"] not in ids:
            continue
        top = replicate["top"]
        out = open(os.path.join(top, "transcript.jsonl"), "w", encoding="utf-8")
        err = open(os.path.join(top, "stderr.txt"), "w", encoding="utf-8")
        cmd = ["timeout", str(cap), "claude", "-p", task, "--model", model, "--output-format", "stream-json", "--verbose",
               "--strict-mcp-config", "--setting-sources", "project", "--settings", SETTINGS,
               "--dangerously-skip-permissions", "--disallowedTools", "WebFetch", "WebSearch"]
        process = subprocess.Popen(cmd, cwd=replicate["repo"], stdout=out, stderr=err, stdin=subprocess.DEVNULL,
                                   env=environment(top), start_new_session=True)
        started[replicate["id"]] = {"pid": process.pid, "start": time.time()}
    return started


def alive(pid):
    try:
        os.kill(pid, 0)
    except ProcessLookupError:
        return False
    try:
        with open("/proc/%d/stat" % pid) as handle:
            return handle.read().split()[2] != "Z"
    except FileNotFoundError:
        return False


def main():
    parser = argparse.ArgumentParser(description="Launch and wait for ablation replicates.")
    parser.add_argument("--key", required=True)
    parser.add_argument("--state", required=True)
    sub = parser.add_subparsers(dest="command", required=True)
    start = sub.add_parser("launch")
    start.add_argument("ids", nargs="+")
    start.add_argument("--model", default="opus")
    start.add_argument("--cap", type=int, default=1800)
    wait = sub.add_parser("wait")
    wait.add_argument("--seconds", type=int, default=560)
    sub.add_parser("stop")
    args = parser.parse_args()
    key = json.load(open(args.key, encoding="utf-8"))
    state = json.load(open(args.state, encoding="utf-8")) if os.path.exists(args.state) else {}
    if args.command == "launch":
        state.update(launch(key, set(args.ids), args.model, args.cap))
        json.dump(state, open(args.state, "w", encoding="utf-8"), indent=1)
    elif args.command == "stop":
        for rid, entry in state.items():
            if alive(entry["pid"]):
                os.killpg(entry["pid"], signal.SIGTERM)
                print("stopped", rid)
    else:
        deadline = time.time() + args.seconds
        while time.time() < deadline and any(alive(e["pid"]) for e in state.values() if "end" not in e):
            time.sleep(3)
        for rid, entry in state.items():
            if "end" not in entry and not alive(entry["pid"]):
                entry["end"] = time.time()
        json.dump(state, open(args.state, "w", encoding="utf-8"), indent=1)
    for rid, entry in sorted(state.items()):
        print(rid, "done %.0fs" % (entry["end"] - entry["start"]) if "end" in entry else "running %.0fs" % (time.time() - entry["start"]))
    return 0


if __name__ == "__main__":
    sys.exit(main())
