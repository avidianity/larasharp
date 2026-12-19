"""Check the Factory ledger format without running anything named in a row."""

import re


MILESTONES = ("ID", "Outcome", "Done when", "Status", "Check")
UNITS = ("Unit", "Milestone", "Status", "Gaps", "Check", "Note")
OPEN_MILESTONES = {"open", "active", "blocked", "later"}
RESOLVED_UNITS = {"verified", "removed", "n/a"}
CHECK_ID = r"[a-z][a-z0-9_-]*"
MILESTONE_ID = r"M[1-9][0-9]*"
NOTE_ID = r"N[1-9][0-9]*"


def parse_table(text, columns, source):
    lines = text.strip().splitlines()
    if len(lines) < 4 or not lines[0].startswith("# ") or lines[1].strip():
        raise ValueError(f"{source}: expected a title, blank line and table")
    rows = []
    for number, line in enumerate(lines[2:], 3):
        location = f"{source}:{number}"
        stripped = line.strip()
        cells = tuple(cell.strip() for cell in stripped.split("|")[1:-1])
        if not re.fullmatch(r"\|.*\|", stripped) or len(cells) != len(columns) or not all(cells):
            raise ValueError(f"{location}: expected {len(columns)} cells, use '-' for absent values")
        validate_row(number, location, cells, columns, rows)
    return rows


def parse_notes(text, source="notes.md"):
    notes = {}
    current_id = None
    body_lines = []
    fence = None

    def finish():
        if current_id is None:
            return
        if current_id in notes:
            raise ValueError(f"{source}: duplicate note {current_id}")
        if not any(line.strip() for line in body_lines[1:]):
            raise ValueError(f"{source}: empty note {current_id}")
        notes[current_id] = "\n".join(body_lines)

    for line in text.splitlines():
        if fence:
            if re.fullmatch(r" {0,3}" + re.escape(fence) + re.escape(fence[0]) + r"*[ \t]*", line):
                fence = None
            continue
        opening = re.match(r" {0,3}(`{3,}|~{3,})", line)
        if opening:
            fence = opening.group(1)
            continue
        if line.startswith("## "):
            finish()
            heading = line[3:]
            match = re.fullmatch(rf"({NOTE_ID}) \S.*", heading)
            if not match:
                raise ValueError(f"{source}: expected a numbered note with title at {heading!r}")
            current_id = match.group(1)
            body_lines = [line]
        elif current_id is not None:
            body_lines.append(line)

    if fence is not None:
        raise ValueError(f"{source}: unclosed code fence")
    finish()
    return notes


def parse_check_cell(cell, passed, location="check"):
    if passed:
        match = re.fullmatch(rf"PASS ({CHECK_ID}): \S.*", cell)
        if not match:
            raise ValueError(
                f"{location}: record a passing check as 'PASS <check-id>: <observed result>'"
            )
        return match.group(1)
    match = re.fullmatch(rf"({CHECK_ID})", cell)
    if not match:
        raise ValueError(f"{location}: record a pending check as a lowercase check ID, got {cell!r}")
    return match.group(1)


def validate_files(files, source):
    for required in ("ledger.md", "done.md", "notes.md"):
        if required not in files:
            raise ValueError(f"{source}: missing {required}")


def parse_ledger_files(files, source="work"):
    validate_files(files, source)
    notes = parse_notes(files["notes.md"], f"{source}/notes.md")
    milestones = {}
    members = {}

    for filename, statuses in (("ledger.md", OPEN_MILESTONES), ("done.md", {"done"})):
        for location, row in parse_table(files[filename], MILESTONES, f"{source}/{filename}"):
            add_milestone(location, row, statuses, milestones, members)
    unit_files = sorted(
        name for name in files if name.startswith("units/") and name.endswith(".md")
    )
    if not unit_files:
        raise ValueError(f"{source}: expected at least one units/*.md table")

    units = {}
    for filename in unit_files:
        for location, row in parse_table(files[filename], UNITS, f"{source}/{filename}"):
            add_unit(location, row, units, milestones, notes, members)
    validate_completion(members, milestones)
    return milestones, units, notes


def validate_row(number, location, cells, columns, rows):
    if number == 3:
        if cells != columns:
            raise ValueError(f"{location}: expected columns {', '.join(columns)}")
    elif number == 4:
        if not all(re.fullmatch(r"-{3,}", cell) for cell in cells):
            raise ValueError(f"{location}: invalid table separator")
    else:
        rows.append((location, cells))


def add_milestone(location, row, statuses, milestones, members):
    key, outcome, condition, status, proof = row
    if not re.fullmatch(MILESTONE_ID, key) or key in milestones:
        raise ValueError(f"{location}: invalid or duplicate milestone {key}")
    if status not in statuses:
        raise ValueError(f"{location}: check status {status!r} for {key}")
    if "-" in (outcome, condition, proof):
        raise ValueError(f"{location}: {key} needs an outcome, completion condition and check")
    parse_check_cell(proof, status == "done", location)
    milestones[key] = row
    members[key] = set()


def validate_status(status, gaps, proof, note, location):
    if status in {"todo", "partial"}:
        if gaps == "-" or proof == "-":
            raise ValueError(f"{location}: {status} needs a gap and check")
        parse_check_cell(proof, False, location)
    elif status == "verified":
        if gaps != "-":
            raise ValueError(f"{location}: verified units must have no gaps")
        parse_check_cell(proof, True, location)
    elif status in {"removed", "n/a"}:
        if note == "-" or gaps != "-" or proof != "-":
            raise ValueError(f"{location}: {status} needs a note and no gaps or check")
    else:
        raise ValueError(f"{location}: unknown unit status {status}")


def add_unit(location, row, units, milestones, notes, members):
    unit, key, status, gaps, proof, note = row
    if unit == "-" or unit in units:
        raise ValueError(f"{location}: missing or duplicate unit {unit}")
    if key not in milestones:
        raise ValueError(f"{location}: unknown milestone {key}")
    if note != "-" and note not in notes:
        raise ValueError(f"{location}: unknown note {note}")
    validate_status(status, gaps, proof, note, location)
    units[unit] = row
    members[key].add(status)


def validate_completion(members, milestones):
    for key, statuses in members.items():
        if not statuses:
            raise ValueError(f"{key}: milestone has no units")
        if milestones[key][3] == "done" and (statuses - RESOLVED_UNITS or "verified" not in statuses):
            raise ValueError(f"{key}: done needs a verified unit and no unresolved units")
