"""Version check for Node, PostgreSQL and .NET (weekly job, 26 Dec).

The npm and NuGet scans only look at packages. Node stayed on 24.19.0 for four
months and three security releases went by; that job never went red for Node.

The versions are read from the files in the repo: a separate list would go
stale too. It fails only when a newer release has security fixes (or support
has ended); a job that went red on every release would become an alarm nobody
reads. An unreachable source is a failure as well: "couldn't check" is not the
same as "clean".
Run from the repository root: python3 scripts/version-check.py
"""
import json
import os
import re
import sys
import time
import urllib.request
from datetime import date, datetime, timedelta, timezone
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8")


def fetch(url: str):
    request = urllib.request.Request(url, headers={"User-Agent": "version-check"})
    token = os.environ.get("GITHUB_TOKEN")
    if token and url.startswith("https://api.github.com/"):
        request.add_header("Authorization", f"Bearer {token}")
    for left in (2, 1, 0):
        try:
            with urllib.request.urlopen(request, timeout=20) as response:
                return json.load(response)
        except OSError:
            if not left:
                raise
            time.sleep(5)


def pinned_version(file: str, pattern: str) -> str:
    found = set(re.findall(pattern, Path(file).read_text(encoding="utf-8"), re.MULTILINE))
    if len(found) != 1:
        raise ValueError(f"no single pinned version in {file}: {sorted(found)}")
    return found.pop()


def numbers(version: str) -> tuple[int, ...]:
    return tuple(int(part) for part in version.lstrip("v").split("."))


# Each check returns (our version, what to do); None or empty when there is nothing to do.
def node():
    ours = pinned_version("frontend/Dockerfile", r"^FROM node:(\d+\.\d+\.\d+)-slim")
    major = f"v{numbers(ours)[0]}"
    if date.today().isoformat() > fetch("https://raw.githubusercontent.com/nodejs/Release/main/schedule.json")[major]["end"]:
        return ours, f"Node {major} is no longer supported"
    missed = [r for r in fetch("https://nodejs.org/dist/index.json")
              if r["security"] and r["version"].startswith(f"{major}.") and numbers(r["version"]) > numbers(ours)]
    return ours, missed and f"{len(missed)} security releases missed, latest {missed[0]['version']} ({missed[0]['date']})"


def postgres():
    ours = pinned_version("docker-compose.yml", r"^\s*image: postgres:(\d+\.\d+)\s*$")
    major, minor = numbers(ours)
    latest = next(v for v in fetch("https://www.postgresql.org/versions.json") if v["major"] == str(major))
    if not latest["supported"]:
        return ours, f"PostgreSQL {major} is no longer supported"
    return ours, int(latest["latestMinor"]) > minor and f"latest is {major}.{latest['latestMinor']} ({latest['relDate']})"


# Every deploy pulls the .NET image (tag 10.0) again. What matters is not a
# version here but whether the last deploy is older than the security release.
def dotnet():
    channel = pinned_version("backend/Dockerfile", r"^FROM mcr\.microsoft\.com/dotnet/aspnet:(\d+\.\d+) AS")
    releases = fetch(f"https://builds.dotnet.microsoft.com/dotnet/release-metadata/{channel}/releases.json")
    if releases["support-phase"] == "eol":
        return channel, f".NET {channel} is no longer supported"
    repo = os.environ.get("GITHUB_REPOSITORY", "alparslanakbas/wheyproof")
    runs = fetch(f"https://api.github.com/repos/{repo}/actions/workflows/deploy.yml/runs?status=success&per_page=1")
    deployed = datetime.fromisoformat(runs["workflow_runs"][0]["run_started_at"])
    latest = next(r for r in releases["releases"] if r["security"])
    # The images follow within hours of the release, so only a deploy from the next day on counts.
    out = datetime.fromisoformat(latest["release-date"]).replace(tzinfo=timezone.utc) + timedelta(days=1)
    return f"{channel} (last deploy {deployed:%Y-%m-%d})", deployed < out and (
        f"{latest['release-version']} ({latest['release-date']}) came out after the last deploy; deploy again")


failed = False
for name, check in (("Node", node), ("PostgreSQL", postgres), (".NET", dotnet)):
    try:
        ours, todo = check()
        text = f"{name} {ours}: {todo or 'up to date'}"
    except Exception as e:  # the source may have changed or be down; still look at the others
        todo, text = True, f"{name}: COULDN'T CHECK, {type(e).__name__}: {e}"
    failed |= bool(todo)
    # GitHub shows "::error::" lines on the summary page of the run.
    print(f"::error::{text}" if todo and os.environ.get("GITHUB_ACTIONS") else text)
sys.exit(1 if failed else 0)
