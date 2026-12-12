#!/usr/bin/env python3
"""Does every Dependabot PR get a title the SAAS'y PR title check accepts?

Dependabot titles its PRs "Bump X from Y to Z" (or copies the commit style, as in
"build(deps): bump ..."), and tools/git/check-pr-title.sh accepts only "[Type] Subject". Without a
`commit-message: prefix:` on the entry that produces it, an update PR opens red on
"PR title convention" (#1125, #1126). A security alert in a directory with no entry at all gets the
default title too, so every manifest directory needs an entry.

No YAML library: CI runners and developer machines have plain python3 without PyYAML. The file uses
one simple shape (a top-level `updates:` list of `- package-ecosystem:` entries with `directory:`
and a nested `commit-message:` map), so it is read by indentation, and the parse fails loudly when
that shape changes.
"""

import pathlib
import re
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parents[2]
CONFIG = ROOT / ".github" / "dependabot.yml"
TITLE_CHECK = ROOT / "tools" / "git" / "check-pr-title.sh"

# Subjects Dependabot generates: a single bump and a grouped one.
SUBJECTS = (
    "Bump some-package from 1.0.0 to 1.0.1",
    "Bump the npm_and_yarn group across 2 directories with 3 updates",
)

failures = []


def check(name, ok, detail=""):
    print(("ok   " if ok else "FAIL ") + name)
    if not ok:
        failures.append(name)
        if detail:
            print("     " + detail.replace("\n", "\n     "))


def strip_comment(raw):
    # A "#" starts a comment only outside quotes and at the start or after whitespace, as in YAML,
    # so a quoted prefix such as "[Chore #1] " keeps its "#".
    quote = None
    for index, char in enumerate(raw):
        if quote:
            if char == quote:
                quote = None
        elif char in "\"'":
            quote = char
        elif char == "#" and (index == 0 or raw[index - 1].isspace()):
            return raw[:index].rstrip()
    return raw.rstrip()


def unquote(value):
    if len(value) >= 2 and value[0] == value[-1] and value[0] in "\"'":
        return value[1:-1]
    return value


def parse(text):
    entries, current, in_updates = [], None, False
    for raw in text.splitlines():
        line = strip_comment(raw)
        if not line.strip():
            continue
        if re.match(r"^updates:\s*$", line):
            in_updates = True
            continue
        # Any other top-level key ends the updates list, so its lines never land in the last entry.
        if re.match(r"^\S", line):
            in_updates, current = False, None
            continue
        if not in_updates:
            continue
        match = re.match(r"^  - package-ecosystem:\s*(\S+)\s*$", line)
        if match:
            current = {"ecosystem": unquote(match.group(1)), "directory": None, "prefix": None}
            entries.append(current)
            continue
        if current is None:
            continue
        match = re.match(r"^    directory:\s*(\S+)\s*$", line)
        if match:
            current["directory"] = unquote(match.group(1))
            continue
        if re.match(r"^    directories:", line):
            current["directory"] = "<directories>"
            continue
        # Take a quoted prefix verbatim: its trailing space is the point of the fix. An unquoted
        # value loses trailing whitespace in YAML, so strip it the same way.
        match = re.match(r'^      prefix:\s*(["\'])(.*)\1\s*$', line)
        if match:
            current["prefix"] = match.group(2)
            continue
        match = re.match(r"^      prefix:\s*(.*?)\s*$", line)
        if match:
            current["prefix"] = match.group(1)
    return entries


def github_title(prefix, subject):
    # GitHub inserts ": " between prefix and subject when the prefix ends in a letter, a number,
    # a closing parenthesis or a closing bracket: "[Chore]" gives "[Chore]: Bump x".
    separator = ": " if re.search(r"[0-9A-Za-z)\]]$", prefix) else ""
    return prefix + separator + subject


def title_passes(title):
    result = subprocess.run(["bash", str(TITLE_CHECK), title], capture_output=True, text=True)
    return result.returncode == 0


def manifest_directories():
    listed = subprocess.run(
        ["git", "-C", str(ROOT), "ls-files"], capture_output=True, text=True, check=True
    ).stdout.splitlines()
    wanted = set()
    for path in listed:
        if "/node_modules/" in f"/{path}":
            continue
        name = pathlib.PurePosixPath(path).name
        parent = pathlib.PurePosixPath(path).parent
        directory = "/" if str(parent) == "." else f"/{parent}"
        # .csproj directories are left out on purpose: see the NuGet check below.
        if name == "package.json":
            wanted.add(("npm", directory))
        elif name == "Gemfile":
            wanted.add(("bundler", directory))
        elif path.startswith(".github/workflows/"):
            wanted.add(("github-actions", "/"))
    return listed, wanted


entries = parse(CONFIG.read_text())
check("dependabot.yml parses into update entries", bool(entries), f"no entries found in {CONFIG}")

# The indentation parser is checked on the YAML shapes it must not misread.
sample = parse(
    "updates:\n"
    "  - package-ecosystem: \"npm\"\n"
    "    directory: \"/src\"  # quoted\n"
    "    commit-message:\n"
    "      prefix: \"[Chore #1] \"\n"
    "  - package-ecosystem: npm\n"
    "    directory: '/web'\n"
    "registries:\n"
    "    directory: /elsewhere\n"
)
check(
    "the parser unquotes values, keeps a quoted '#' and stops at the next top-level key",
    sample
    == [
        {"ecosystem": "npm", "directory": "/src", "prefix": "[Chore #1] "},
        {"ecosystem": "npm", "directory": "/web", "prefix": None},
    ],
    repr(sample),
)

# The model of GitHub's colon rule is asserted on its own, so a mistake in it fails loudly instead
# of agreeing with whatever the config says.
check(
    "the colon rule is modelled: a prefix ending in ] gets ': ' inserted",
    github_title("[Chore]", "Bump x") == "[Chore]: Bump x" and github_title("[Chore] ", "Bump x") == "[Chore] Bump x",
)
check(
    "a bare [Chore] prefix is refused by the title check",
    not title_passes(github_title("[Chore]", SUBJECTS[0])),
    "check-pr-title.sh accepted '[Chore]: Bump ...'; this suite no longer guards the trailing space",
)

missing_prefix = [f"{e['ecosystem']} {e['directory']}" for e in entries if not e["prefix"]]
check("every entry sets a commit-message prefix", not missing_prefix, "\n".join(missing_prefix))

refused = [
    f"{e['ecosystem']} {e['directory']}: {github_title(e['prefix'], subject)!r}"
    for e in entries
    if e["prefix"]
    for subject in SUBJECTS
    if not title_passes(github_title(e["prefix"], subject))
]
check("every generated title passes tools/git/check-pr-title.sh", not refused, "\n".join(refused))

multi = [e["ecosystem"] for e in entries if e["directory"] == "<directories>"]
check(
    "every entry names one directory",
    not multi,
    "use one entry per directory, so a security PR finds its prefix: " + ", ".join(multi),
)

# A nuget entry starts GitHub's "Automatic Dependency Submission (NuGet)" on every push. It restores
# every .csproj in the repository and fails on .github/boney-feature-flags/FeatureFlagsSmoke.csproj,
# which needs the private reviewed-boney feed, so each push gets a red check (seen on #1129). Lift
# this only together with a restore that succeeds there.
nuget = [e["directory"] for e in entries if e["ecosystem"] == "nuget"]
check(
    "no nuget entry (it starts a dependency submission that cannot restore the Boney smoke project)",
    not nuget,
    "remove: " + ", ".join(str(d) for d in nuget),
)

listed, wanted = manifest_directories()
configured = {(e["ecosystem"], e["directory"]) for e in entries}
uncovered = sorted(f"{ecosystem} {directory}" for ecosystem, directory in wanted - configured)
if not listed:
    check("every manifest directory has an entry", False, "git ls-files listed nothing, so no directory was checked")
else:
    check(
        "every manifest directory has an entry",
        not uncovered,
        "no entry, so their security PRs get the default title:\n" + "\n".join(uncovered),
    )

print(f"\n== {len(failures)} failed ==")
sys.exit(1 if failures else 0)
