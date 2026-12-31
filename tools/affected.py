"""Select the tests that a change can affect. A path that no rule knows selects every test."""

from dataclasses import dataclass, field
from functools import cache, cached_property
from pathlib import Path
import re
import subprocess
import xml.etree.ElementTree as ElementTree

ROOT = Path(__file__).resolve().parents[1]
SUITES = ("Unit", "Feature", "Integration")
BUILD_FILES = (".csproj", ".props", ".targets", "packages.lock.json")
DOCUMENTATION = re.compile(r"(docs|\.github/ISSUE_TEMPLATE)/.+|AGENTS\.md|LICENSE|README\.md|SECURITY\.md")
# The self-tests that read a document. The C# tests that read one need no entry, see Repository.readers.
DOCUMENT_CHECKS = dict.fromkeys(("docs/cells.md", "docs/cells-guide.md", "docs/modules.md", "docs/tenancy.md"), "tools/test_guide.py")
# A test folder belongs to the module of the same name and its drivers, and to the application when it uses it.
# These folders have another owner.
OWNERS = {
    "Concurrency": ("Bootstrap",),
    "PackageAuthor": ("Broadcasting", "Cache.Database", "Database.Sqlite", "Notifications", "Queue.Database", "Tenancy"),
}
APPLICATION = "App"
CODE_CHECK = "tools/test_affected.py"
SERVICES = {
    "postgres": ("TEST_DATABASE_URL", "DRIVER_POSTGRES"),
    "redis": ("DRIVER_REDIS",),
    "azure": ("DRIVER_AZURE",),
}


@dataclass
class Selection:
    """The selected test folders, such as Unit/Queue, each with its reason."""

    folders: dict = field(default_factory=dict)
    everything: str | None = None
    checks: list = field(default_factory=list)
    runs_code: bool = False


class Repository:
    """The modules, their dependencies and the test folders of a checkout."""

    def __init__(self, root=ROOT):
        projects = {path.parent.name: path for path in root.glob("framework/*/*.csproj")}
        projects["Installer"] = root / "installer/Larasharp.Installer.csproj"
        self.modules = {name: path.parent for name, path in projects.items()}
        projects[APPLICATION] = root / "app/Larasharp.App.csproj"
        self.root = root
        self.references = {name: _references(path) for name, path in projects.items()}
        self.sources = _test_sources(root)
        self.words = {name: set(re.findall(r"\w+", source)) for name, source in self.sources.items()}
        self.folders = [name for name in self.sources if not name.startswith("Support/")]
        # The test folders whose code each test folder uses directly.
        self.uses = {name: _mentions(source) & self.sources.keys() for name, source in self.sources.items()}
        self.starters = {name for name, source in self.sources.items() if re.search(r"\bLarasharp\.App\b", source)}

    def dependents(self, module):
        """Return the module and every module that depends on it, directly or through others."""
        found, waiting = {module}, [module]
        while waiting:
            current = waiting.pop()
            new = {name for name, references in self.references.items() if current in references} - found
            found |= new
            waiting.extend(new)
        return found

    def owners(self, folder):
        """Return the modules that the folder tests. The test code that it uses counts as its own, because much of it starts applications."""
        name = folder.split("/")[1]
        found = {module for module in self.modules if module == name or module.startswith(name + ".")}
        if self.used([folder]) & self.starters:
            found.add(APPLICATION)
        return found | set(OWNERS.get(name, ()))

    @cache
    def namers(self, module):
        """Return the test folders that import a namespace of the module and mention a name that it declares.

        The test code that a folder uses counts as its own.
        """
        source = _source(self.modules[module])
        namespaces = "|".join(sorted(map(re.escape, set(re.findall(r"^namespace ([\w.]+)", source, re.M)))))
        if not namespaces:
            return []
        declared = {path.name.split(".")[0] for path in _code(self.modules[module])}
        declared |= set(re.findall(r"(\w+)(?:<[^>()]*>)?\(\s*this\s", source))
        imports = re.compile(rf"\b(?:{namespaces})\b")
        found = {name for name, source in self.sources.items()
                 if declared & self.words[name] and imports.search(source)}
        return [folder for folder in self.folders if self.used([folder]) & found]

    def readers(self, path):
        """Return the C# files under tests that mention the name of a file, because their tests can read it."""
        name = re.compile(rf"(?<![\w.-]){re.escape(path.rpartition('/')[2])}(?![\w-])")
        return [test for test, source in self.test_files.items() if name.search(source)]

    @cached_property
    def test_files(self):
        """The source of every C# file under tests, also of those outside a test folder."""
        return {path.relative_to(self.root).as_posix(): path.read_text(encoding="utf-8-sig") for path in _code(self.root / "tests")}

    def importers(self, folder):
        """Return the test folders that use the code of another test folder."""
        return [other for other in self.folders if other != folder and folder in self.uses[other]]

    def used(self, folders):
        """Return the folders and the test folders whose code they use, directly or through others."""
        found, waiting = set(folders), list(folders)
        while waiting:
            new = self.uses[waiting.pop()] - found
            found |= new
            waiting.extend(new)
        return found

    def services(self, folders):
        """Return the services that the integration tests among the folders, or the test code that they use, name."""
        found = self.used([folder for folder in folders if folder.startswith("Integration/")])
        text = "\n".join(self.sources[name] for name in found)
        return [service for service, variables in SERVICES.items() if any(name in text for name in variables)]


def _references(project):
    return {Path(item.get("Include").replace("\\", "/")).parent.name
            for item in ElementTree.parse(project).iter("ProjectReference")}


def _test_sources(root):
    return {
        f"{suite}/{folder.name}": _source(folder)
        for suite in (*SUITES, "Support")
        for folder in sorted((root / "tests" / suite).iterdir())
        if folder.is_dir() and folder.name not in ("bin", "obj")
    }


def _mentions(source):
    """Return the test folders, such as Unit/Queue, whose namespace the source names."""
    suites = "|".join((*SUITES, "Support"))
    return {"/".join(names) for names in re.findall(rf"\bLarasharp\.Tests\.({suites})\.(\w+)", source)}


def _code(folder):
    return [path for path in sorted(folder.rglob("*.cs")) if not {"bin", "obj"} & set(path.relative_to(folder).parts)]


def _source(folder):
    return "\n".join(path.read_text(encoding="utf-8-sig") for path in _code(folder))


def _git(root, *args):
    return subprocess.check_output(["git", *args], cwd=root, text=True, encoding="utf-8", stderr=subprocess.DEVNULL)


def changed_files(base, root=ROOT):
    """Return the files that differ from the merge base, with uncommitted and untracked files, or None without a merge base."""
    try:
        start = _git(root, "merge-base", base, "HEAD").strip()
    except subprocess.CalledProcessError:
        return None
    # Without rename detection, a moved file also reports its old path.
    difference = ("diff", "--name-only", "--no-renames", "-z", start)
    found = (_git(root, *difference), _git(root, *difference[:1], "--cached", *difference[1:]),
             _git(root, "ls-files", "--others", "--exclude-standard", "-z"))
    return sorted({name for output in found for name in output.split("\0") if name})


def _test_area(parts, path, repository):
    if parts[:2] == ["tests", "Architecture"]:
        return "architecture", path
    if len(parts) > 3 and "/".join(parts[1:3]) in repository.folders:
        return "tests", "/".join(parts[1:3])
    return "everything", path


def area(path, repository):
    """Return what a path belongs to: documentation, architecture, a module, a test folder, or everything."""
    if DOCUMENTATION.fullmatch(path):
        return "documentation", path
    parts = path.split("/")
    if path.endswith(BUILD_FILES):
        return "everything", path
    if parts[0] == "installer":
        return "module", "Installer"
    if parts[0] == "framework" and len(parts) > 2 and parts[1] in repository.modules:
        return "module", parts[1]
    if parts[0] == "tests":
        return _test_area(parts, path, repository)
    return "everything", path


def _reader_areas(paths, repository):
    """Return the areas of the tests that can read a changed file, each with that file."""
    return {area(reader, repository): path for path in sorted(paths) if not path.endswith(".cs") for reader in repository.readers(path)}


def select(paths, repository):
    """Return the tests for the changed paths. None stands for an unknown change."""
    if paths is None:
        return Selection(everything="the base has no common commit", runs_code=True)
    read = _reader_areas(paths, repository)
    areas = sorted({area(path, repository) for path in paths} | read.keys())
    selection = Selection(
        everything=next((f"{name} can affect every test" for kind, name in areas if kind == "everything"), None),
        checks=sorted({DOCUMENT_CHECKS[path] for path in DOCUMENT_CHECKS.keys() & set(paths)}),
        runs_code=any(kind != "documentation" for kind, _ in areas))
    if selection.runs_code:
        # A test in a wrong namespace matches no filter, and this self-test finds it.
        selection.checks.append(CODE_CHECK)
    if selection.runs_code and not selection.everything:
        _add_folders(selection, areas, read, repository)
    return selection


def _add_folders(selection, areas, read, repository):
    selection.folders.update(
        (folder, "no rule knows this folder") for folder in repository.folders if not repository.owners(folder))
    for kind, name in areas:
        if kind == "module":
            _add_module(selection, name, repository)
        elif kind == "tests":
            reason = f"reads {read[kind, name]}" if (kind, name) in read else "its files changed"
            _add_test_folder(selection, name, reason, repository)


def _add_test_folder(selection, name, reason, repository):
    selection.folders.setdefault(name, reason)
    for folder in repository.importers(name):
        selection.folders.setdefault(folder, f"uses the test code of {name}")


def _add_module(selection, module, repository):
    affected = repository.dependents(module)
    for folder in repository.folders:
        owners = repository.owners(folder)
        if module in owners:
            selection.folders.setdefault(folder, f"tests {module}")
        elif owners & affected:
            selection.folders.setdefault(folder, f"tests a module that depends on {module}")
    for folder in repository.namers(module):
        selection.folders.setdefault(folder, f"names {module}")
    # The application is left out, because the folders that use it are its own.
    for dependent in sorted(affected - {module, APPLICATION}):
        for folder in repository.namers(dependent):
            selection.folders.setdefault(folder, f"names a module that depends on {module}")


def describe(selection, repository):
    """Return the selection and its reasons as lines of text."""
    if selection.everything:
        return [f"Every test runs: {selection.everything}."]
    readers = [f"{name} runs: it reads a changed document." for name in selection.checks if name != CODE_CHECK]
    if not selection.runs_code:
        return ["No test suite runs: no code changed.", *readers]
    lines = [*readers, f"{CODE_CHECK} runs: it checks that the filters find every test.", f"Architecture and {len(selection.folders)} of {len(repository.folders)} test folders run:"]
    reasons = {}
    for folder in repository.folders:
        if folder in selection.folders:
            reasons.setdefault(selection.folders[folder], []).append(folder)
    lines += [f"  {reason}: {', '.join(folders)}" for reason, folders in reasons.items()]
    if len(selection.folders) * 4 > len(repository.folders) * 3:
        lines.append("This is most of the suite, because most modules depend on the changed ones.")
    return lines


def filters(suite, selection, repository):
    """Return the xUnit filters of a suite: an empty list for all its tests, or None for no test."""
    folders = {folder for folder in repository.folders if folder.startswith(suite + "/")}
    chosen = sorted(folders & selection.folders.keys())
    if selection.everything or len(chosen) == len(folders):
        return []
    # The few unit tests outside a folder cover several modules and always run.
    patterns = ["Larasharp.Tests.Unit"] if suite == "Unit" else []
    for folder in chosen:
        name = f"Larasharp.Tests.{folder.replace('/', '.')}"
        patterns += [name, name + ".*"]
    return _namespaces(patterns) or None


def _namespaces(patterns):
    return [argument for pattern in patterns for argument in ("-namespace", pattern)]
