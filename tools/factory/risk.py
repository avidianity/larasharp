"""Classify edits conservatively. Only isolated new facts qualify as additions."""

import difflib
import fnmatch
import re

CLOCK = r"\b(?:DateTime(?:Offset)?\.(?:UtcNow|Now|Today)|TimeProvider\.System|Environment\.TickCount(?:64)?|Stopwatch\.GetTimestamp)\b"
ENVIRONMENT = r"\b(?:Environment\.(?:GetEnvironmentVariables?|SetEnvironmentVariable)|DotEnv\.Load|AddEnvironmentVariables)\b"
SUPPRESSION = r"#\s*pragma\s+warning\s+disable|SuppressMessage|<NoWarn>|<WarningsNotAsErrors>"


def violations(path, text):
    source = re.sub(r"\s*\.\s*", ".", text)
    if path not in ("framework/Support/Clock.cs", "src/Larasharp.Platform/Core/Values.cs") and re.search(CLOCK, source):
        yield f"{path}: use the platform clock"
    if not path.startswith(("framework/Configuration/", "src/Larasharp.Platform/Core/config/")) and re.search(ENVIRONMENT, source):
        yield f"{path}: read environment through configuration"


def added_facts(before, after):
    old, new = before.splitlines(), after.splitlines()
    changes = difflib.SequenceMatcher(None, old, new, autojunk=False)
    additions = []
    for tag, _, _, start, end in changes.get_opcodes():
        if tag == "equal":
            continue
        if tag != "insert":
            return False
        block = "\n".join(new[start:end]).strip()
        if not re.fullmatch(r"\[Fact\]\s+public\s+(?:async\s+)?(?:Task|void)\s+\w+\(\)\s*\{[^{}#]+\}", block):
            return False
        additions.append(block)
    return bool(additions)


def classify(policy, changes, lost):
    reasons = ["reduced unit proof"] if lost else []
    elevated = []
    for path, before, after in changes:
        classify_path(policy, path, before, after, reasons, elevated)
    if reasons:
        return "critical", reasons
    return ("elevated", elevated) if elevated else ("routine", ["allowlisted prose"])


def approval(tier, base, head, decision):
    if tier != "critical":
        return "agent self-approval permitted"
    if decision == ("human", base, head):
        return "owner approved"
    return "human approval required"


def classify_path(policy, path, before, after, reasons, elevated):
    protected = any(fnmatch.fnmatchcase(path.lower(), rule.lower()) for rule in policy["protected"])
    if protected or re.search(SUPPRESSION, after):
        reasons.append(path)
    elif path.startswith("tests/") and not (path.endswith(".cs") and added_facts(before, after)):
        reasons.append(path)
    elif not any(fnmatch.fnmatchcase(path, rule) for rule in policy["routine"]):
        elevated.append(path)
