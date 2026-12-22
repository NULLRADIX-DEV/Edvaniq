# Tells whether the latest rollout of a commit was green, run by the workflow "Tag stand".
import json
import pathlib
import re
import sys

TIMESTAMP = re.compile(r"^\ufeff?\d{4}-\d\d-\d\dT\S+Z ")


def lines_of(log):
    for line in log.read_text(encoding="utf-8", errors="replace").splitlines():
        yield TIMESTAMP.sub("", line).rstrip()


def refusal(commit, jobs, logs):
    for job in sorted(jobs, key=lambda job: job["started_at"] or "9999", reverse=True):
        if job["status"] != "completed":
            return "a deploy is still running or waiting, try again when it is done"
        # never got as far as the server
        if job["deploy"] in (None, "skipped"):
            continue
        log = logs / f"{job['id']}.txt"
        if not log.is_file():
            return f"the log of the deploy from {job['started_at']} can't be read, roll the commit out again"

        environment = None
        released = []
        passed = set()
        warned = False
        for line in lines_of(log):
            if found := re.fullmatch(r"\s+DEPLOY_ENVIRONMENT: (\S+)", line):
                environment = found[1]
            elif found := re.fullmatch(r"Deployed ([0-9a-f]{40})", line):
                released.append(found[1])
            elif line == "Walkthrough passed" and released:
                passed.add(released[-1])
            elif re.match(r"(##\[warning\]|::warning::)Smoke account", line):
                warned = True

        if environment not in (None, "production") or commit not in released:
            continue
        if job["conclusion"] != "success":
            return f"its latest deploy from {job['started_at']} is red"
        if environment is None or commit not in passed:
            return f"its latest deploy from {job['started_at']} has no passed walkthrough"
        if warned:
            return f"its latest deploy from {job['started_at']} left a smoke account behind"
        print(f"Proven by the deploy from {job['started_at']}")
        return None
    return "it was never rolled out"


def main():
    commit, folder = sys.argv[1], pathlib.Path(sys.argv[2])
    jobs = [json.loads(line) for line in (folder / "jobs.jsonl").read_text(encoding="utf-8").splitlines() if line]
    if problem := refusal(commit, jobs, folder / "logs"):
        sys.exit(f"::error::No tag for {commit}: {problem}")


main()
