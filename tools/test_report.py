"""Summarize xUnit v3 XML test results and report the slowest tests."""

import argparse
from contextlib import redirect_stdout
from io import StringIO
import os
from pathlib import Path
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET

DEFAULT_TOP = 20


def format_duration(seconds):
    if seconds >= 1.0:
        return f"{seconds:.3f}s"
    return f"{seconds * 1000:.1f}ms"


def parse_reports(xml_paths):
    totals = {"total": 0, "passed": 0, "failed": 0, "skipped": 0, "errors": 0, "not_run": 0}
    elapsed = 0.0
    tests = []
    for xml_path in xml_paths:
        root = ET.parse(xml_path).getroot()
        for assembly in root.findall(".//assembly"):
            totals["total"] += int(assembly.attrib.get("total", "0"))
            totals["passed"] += int(assembly.attrib.get("passed", "0"))
            totals["failed"] += int(assembly.attrib.get("failed", "0"))
            totals["skipped"] += int(assembly.attrib.get("skipped", "0"))
            totals["errors"] += int(assembly.attrib.get("errors", "0"))
            totals["not_run"] += int(assembly.attrib.get("not-run", "0"))
            elapsed += float(assembly.attrib.get("time", "0"))
            for item in assembly.findall(".//test"):
                tests.append((
                    float(item.attrib.get("time", "0")),
                    item.attrib.get("name", "unknown"),
                    item.attrib.get("result", ""),
                ))
    tests.sort(key=lambda entry: (-entry[0], entry[1]))
    return {**totals, "time": elapsed, "tests": tests}


def parse_report(xml_path):
    return parse_reports([xml_path])


def _summary_line(summary):
    return (
        f"Total: {summary['total']}, Passed: {summary['passed']}, Failed: {summary['failed']}, "
        f"Skipped: {summary['skipped']}, Errors: {summary['errors']}, "
        f"Not Run: {summary['not_run']}, Time: {format_duration(summary['time'])}"
    )


def render_text(summary, top=DEFAULT_TOP, title=None):
    heading = f"Test summary ({title})" if title else "Test summary"
    lines = [f"{heading}: {_summary_line(summary)}"]
    slowest = summary["tests"][:top]
    if slowest:
        lines.append(f"Top {len(slowest)} slowest tests:")
        for index, (duration, name, result) in enumerate(slowest, start=1):
            suffix = f" [{result}]" if result and result != "Pass" else ""
            lines.append(f"  {index:2d}. {format_duration(duration):>8}  {name}{suffix}")
    return "\n".join(lines)


def render_markdown(summary, top=DEFAULT_TOP, title=None):
    heading = f"## Test summary ({title})" if title else "## Test summary"
    lines = [heading, "", _summary_line(summary), ""]
    slowest = summary["tests"][:top]
    if slowest:
        lines.extend([
            f"### Top {len(slowest)} slowest tests",
            "",
            "| # | Duration | Test | Result |",
            "| ---: | ---: | --- | --- |",
        ])
        for index, (duration, name, result) in enumerate(slowest, start=1):
            escaped = name.replace("|", "\\|")
            lines.append(f"| {index} | {format_duration(duration)} | `{escaped}` | {result or 'Pass'} |")
    return "\n".join(lines) + "\n"


def parse_args(argv):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("xml_paths", nargs="+", type=Path, help="Path(s) to xUnit v3 XML result file(s)")
    parser.add_argument("--top", type=int, default=DEFAULT_TOP, help="Number of slowest tests to list")
    parser.add_argument("--markdown", action="store_true", help="Print Markdown output to stdout")
    parser.add_argument("--title", help="Optional heading label (for example, OS name)")
    parser.add_argument("--github-summary", action="store_true", help="Append Markdown to GITHUB_STEP_SUMMARY")
    parser.add_argument("--allow-missing", action="store_true", help="Exit cleanly if an XML file does not exist")
    return parser.parse_args(argv)


def _resolve_report_paths(args):
    existing = [path for path in args.xml_paths if path.is_file()]
    missing = [path for path in args.xml_paths if not path.is_file()]
    if missing and not args.allow_missing:
        sys.exit(f"No xUnit XML report found at {missing[0]}")
    if not existing:
        print(f"No xUnit XML report found at {', '.join(str(path) for path in missing)}")
    return existing


def _write_summary(summary, args):
    if args.markdown:
        print(render_markdown(summary, top=args.top, title=args.title), end="")
    else:
        print(render_text(summary, top=args.top, title=args.title))
    summary_file = os.environ.get("GITHUB_STEP_SUMMARY") if args.github_summary else None
    if summary_file:
        with Path(summary_file).open("a", encoding="utf-8") as handle:
            handle.write("\n" + render_markdown(summary, top=args.top, title=args.title))


def main(argv=None):
    args_list = sys.argv[1:] if argv is None else list(argv)
    if not args_list:
        unittest.main(argv=[sys.argv[0]])
        return
    args = parse_args(args_list)
    existing = _resolve_report_paths(args)
    if existing:
        _write_summary(parse_reports(existing), args)


class TestReportTests(unittest.TestCase):
    SAMPLE_XML = """<assemblies schema-version="3">
      <assembly total="3" passed="2" failed="1" skipped="0" errors="0" not-run="0" time="1.650">
        <collection name="Sample">
          <test name="Tests.FastTest" result="Pass" time="0.012" />
          <test name="Tests.SlowestTest" result="Pass" time="1.250" />
          <test name="Tests.BrokenTest" result="Fail" time="0.388" />
        </collection>
      </assembly>
    </assemblies>"""

    SECOND_XML = """<assemblies schema-version="3">
      <assembly total="2" passed="2" failed="0" skipped="0" errors="0" not-run="0" time="2.100">
        <collection name="Feature">
          <test name="Feature.VerySlowTest" result="Pass" time="2.000" />
          <test name="Feature.QuickTest" result="Pass" time="0.100" />
        </collection>
      </assembly>
    </assemblies>"""

    def test_parses_summary_and_sorts_slowest_tests_first(self):
        with tempfile.TemporaryDirectory() as folder:
            xml_path = Path(folder) / "results.xml"
            xml_path.write_text(self.SAMPLE_XML, encoding="utf-8")
            summary = parse_report(xml_path)

        self.assertEqual(3, summary["total"])
        self.assertEqual(2, summary["passed"])
        self.assertEqual(1, summary["failed"])
        self.assertEqual(0, summary["skipped"])
        self.assertAlmostEqual(1.65, summary["time"])
        self.assertEqual(
            ["Tests.SlowestTest", "Tests.BrokenTest", "Tests.FastTest"],
            [name for _, name, _ in summary["tests"]],
        )

    def test_merges_multiple_reports_into_one_summary(self):
        with tempfile.TemporaryDirectory() as folder:
            first = Path(folder) / "unit.xml"
            second = Path(folder) / "feature.xml"
            missing = Path(folder) / "missing.xml"
            first.write_text(self.SAMPLE_XML, encoding="utf-8")
            second.write_text(self.SECOND_XML, encoding="utf-8")

            summary = parse_reports([first, second])
            self.assertEqual(5, summary["total"])
            self.assertEqual(4, summary["passed"])
            self.assertEqual(1, summary["failed"])
            self.assertAlmostEqual(3.75, summary["time"])
            self.assertEqual(
                ["Feature.VerySlowTest", "Tests.SlowestTest", "Tests.BrokenTest", "Feature.QuickTest", "Tests.FastTest"],
                [name for _, name, _ in summary["tests"]],
            )

            stdout = StringIO()
            with redirect_stdout(stdout):
                main([str(first), str(second), str(missing), "--top", "2", "--allow-missing"])
            output = stdout.getvalue()
            self.assertIn("Total: 5, Passed: 4, Failed: 1", output)
            self.assertIn("Feature.VerySlowTest", output)
            self.assertIn("Tests.SlowestTest", output)

    def test_renders_text_and_markdown_and_appends_github_summary(self):
        with tempfile.TemporaryDirectory() as folder:
            xml_path = Path(folder) / "results.xml"
            summary_path = Path(folder) / "summary.md"
            xml_path.write_text(self.SAMPLE_XML, encoding="utf-8")

            stdout = StringIO()
            old = os.environ.get("GITHUB_STEP_SUMMARY")
            os.environ["GITHUB_STEP_SUMMARY"] = str(summary_path)
            try:
                with redirect_stdout(stdout):
                    main([str(xml_path), "--top", "2", "--title", "ubuntu-latest", "--github-summary"])
            finally:
                if old is None:
                    os.environ.pop("GITHUB_STEP_SUMMARY", None)
                else:
                    os.environ["GITHUB_STEP_SUMMARY"] = old

            text = stdout.getvalue()
            markdown = summary_path.read_text(encoding="utf-8")

        self.assertIn("Test summary (ubuntu-latest): Total: 3, Passed: 2, Failed: 1", text)
        self.assertIn("1.250s  Tests.SlowestTest", text)
        self.assertIn("388.0ms  Tests.BrokenTest [Fail]", text)
        self.assertNotIn("Tests.FastTest", text)
        self.assertIn("## Test summary (ubuntu-latest)", markdown)
        self.assertIn("| 1 | 1.250s | `Tests.SlowestTest` | Pass |", markdown)

    def test_handles_missing_xml_based_on_allow_missing_flag(self):
        missing = Path(tempfile.gettempdir()) / "definitely-missing-larasharp-xunit.xml"
        stdout = StringIO()
        with redirect_stdout(stdout):
            main([str(missing), "--allow-missing"])
        self.assertIn("No xUnit XML report found", stdout.getvalue())
        with self.assertRaisesRegex(SystemExit, "No xUnit XML report found"):
            main([str(missing)])


if __name__ == "__main__":
    main()
