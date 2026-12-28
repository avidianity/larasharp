"""Unit tests for the NativeAOT and IL trimming verification tool."""

from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import aot_starter
import verify_aot


class VerifyAotTests(unittest.TestCase):
    def test_parse_warnings_groups_deduplicates_and_filters_third_party(self):
        repo = Path("/repo/larasharp")
        sample = "\n".join([
            "/repo/larasharp/framework/Pagination/CursorCodec.cs(81,16): warning IL2026: "
            "Using member 'JsonSerializer.Deserialize'. [/repo/larasharp/framework/Pagination/Larasharp.Pagination.csproj]",
            "/repo/larasharp/framework/Pagination/CursorCodec.cs(81,9): Trim analysis warning IL2026: "
            "Larasharp.Framework.Pagination.CursorCodec.Deserialize(): Using member 'JsonSerializer.Deserialize'. "
            "[/tmp/aot/app/AotSmoke.csproj]",
            "/repo/larasharp/framework/Pagination/CursorCodec.cs(81,16): warning IL3050: "
            "Using member 'JsonSerializer.Deserialize'. [/repo/larasharp/framework/Pagination/Larasharp.Pagination.csproj]",
            "/repo/larasharp/framework/Pagination/CursorCodec.cs(81): AOT analysis warning IL3050: "
            "Larasharp.Framework.Pagination.CursorCodec.Deserialize(): Using member 'JsonSerializer.Deserialize'. "
            "[/tmp/aot/app/AotSmoke.csproj]",
            "/repo/larasharp/framework/Authentication.Jwt/JwtJsonCodec.cs(11,9): Aot analysis warning IL3050: "
            "Requires dynamic code. [/tmp/aot/app/AotSmoke.csproj]",
            "ILC : Trim analysis warning IL2026: ThirdParty.Lib.Helper.Run(): Reflection call. [/tmp/aot/app/AotSmoke.csproj]",
            "CSC : warning CS0168: Unused variable [/repo/larasharp/framework/Support/Larasharp.Support.csproj]",
        ])

        grouped, third_party = verify_aot.parse_warnings(sample, repo_root=repo)

        self.assertEqual(1, third_party)
        self.assertEqual(["Larasharp.Authentication.Jwt", "Larasharp.Pagination"], sorted(grouped))
        self.assertEqual(2, len(grouped["Larasharp.Pagination"]))
        self.assertEqual({"IL2026", "IL3050"}, {item.code for item in grouped["Larasharp.Pagination"]})
        self.assertEqual("framework/Pagination/CursorCodec.cs:81", grouped["Larasharp.Pagination"][0].location)
        self.assertEqual(1, len(grouped["Larasharp.Authentication.Jwt"]))
        self.assertEqual("IL3050", grouped["Larasharp.Authentication.Jwt"][0].code)

    def test_parse_warnings_deduplicates_deterministic_ci_paths_with_local_paths(self):
        repo = Path("/repo/larasharp")
        sample = "\n".join([
            "/repo/larasharp/framework/Context/ContextValues.cs(37,16): warning IL2026: "
            "Using member 'JsonSerializer.SerializeToElement'. [/repo/larasharp/framework/Context/Larasharp.Context.csproj]",
            "/_/framework/Context/ContextValues.cs(37): Trim analysis warning IL2026: "
            "Larasharp.Framework.Context.ContextValues.Serialize(Object): Using member 'JsonSerializer.SerializeToElement'. "
            "[/tmp/aot/app/AotSmoke.csproj]",
            "/repo/larasharp/framework/Pagination/CursorCodec.cs(81,16): warning IL3050: "
            "Using member 'JsonSerializer.Deserialize'. [/repo/larasharp/framework/Pagination/Larasharp.Pagination.csproj]",
            "/_/framework/Pagination/CursorCodec.cs(81): AOT analysis warning IL3050: "
            "Larasharp.Framework.Pagination.CursorCodec.Deserialize(): Using member 'JsonSerializer.Deserialize'. "
            "[/tmp/aot/app/AotSmoke.csproj]",
            "/_1/framework/Pagination/CursorCodec.cs(81): Aot analysis warning IL3050: "
            "Larasharp.Framework.Pagination.CursorCodec.Deserialize(): Using member 'JsonSerializer.Deserialize'. "
            "[/tmp/aot/app/AotSmoke.csproj]",
        ])

        grouped, third_party = verify_aot.parse_warnings(sample, repo_root=repo)

        self.assertEqual(0, third_party)
        self.assertEqual(["Larasharp.Context", "Larasharp.Pagination"], sorted(grouped))
        self.assertEqual(1, len(grouped["Larasharp.Context"]))
        self.assertEqual("framework/Context/ContextValues.cs:37", grouped["Larasharp.Context"][0].location)
        self.assertEqual(1, len(grouped["Larasharp.Pagination"]))
        self.assertEqual("framework/Pagination/CursorCodec.cs:81", grouped["Larasharp.Pagination"][0].location)

    def test_attribute_project_falls_back_to_namespace_and_ignores_external(self):
        self.assertEqual(
            "Larasharp.Encryption",
            verify_aot.attribute_project("ILC :", "Larasharp.Framework.Encryption.Encrypter.Encrypt()", "AotSmoke.csproj"),
        )
        self.assertIsNone(
            verify_aot.attribute_project("ILC :", "System.Text.Json.JsonSerializer.Serialize()", "AotSmoke.csproj"),
        )

    def test_evaluate_warnings_enforces_zero_on_clean_modules_and_ceilings_on_tracked(self):
        warning = verify_aot.AotWarning("Larasharp.Support", "IL2026", "framework/Support/Str.cs:10", "Trim warning", "raw")
        failures = verify_aot.evaluate_warnings({"Larasharp.Support": [warning]})
        self.assertEqual(1, len(failures))
        self.assertIn("Larasharp.Support: 1 IL2xxx/IL3xxx warning(s) exceeds ceiling 0", failures[0])

        within = {
            "Larasharp.Pagination": [
                verify_aot.AotWarning("Larasharp.Pagination", "IL2026", f"CursorCodec.cs:{i}", "msg", "raw")
                for i in range(4)
            ],
        }
        self.assertEqual([], verify_aot.evaluate_warnings(within))

        over = {
            "Larasharp.Pagination": [
                verify_aot.AotWarning("Larasharp.Pagination", "IL2026", f"CursorCodec.cs:{i}", "msg", "raw")
                for i in range(5)
            ],
        }
        over_failures = verify_aot.evaluate_warnings(over)
        self.assertEqual(1, len(over_failures))
        self.assertIn("exceeds ceiling 4", over_failures[0])

        unknown = {
            "Larasharp.BrandNew": [
                verify_aot.AotWarning("Larasharp.BrandNew", "IL3050", "New.cs:5", "AOT warning", "raw"),
            ],
        }
        unknown_failures = verify_aot.evaluate_warnings(unknown)
        self.assertEqual(1, len(unknown_failures))
        self.assertIn("Larasharp.BrandNew: 1 IL2xxx/IL3xxx warning(s) exceeds ceiling 0", unknown_failures[0])

    def test_build_publish_command_supports_trimmed_and_native_aot_modes(self):
        scratch = Path("/tmp/scratch")
        trimmed = verify_aot.build_publish_command(scratch / "app/AotSmoke.csproj", scratch / "out", scratch, native_aot=False)
        self.assertIn("-p:PublishTrimmed=true", trimmed)
        self.assertIn("-p:EnableTrimAnalyzer=true", trimmed)
        self.assertIn("-p:EnableAotAnalyzer=true", trimmed)
        self.assertIn("-p:UseArtifactsOutput=true", trimmed)
        self.assertNotIn("-p:PublishAot=true", trimmed)

        native = verify_aot.build_publish_command(scratch / "app/AotSmoke.csproj", scratch / "out", scratch, native_aot=True)
        self.assertNotIn("-p:PublishAot=true", native)
        self.assertNotIn("-p:PublishTrimmed=true", native)

    def test_execute_smoke_binary_validates_exit_code_and_marker(self):
        with tempfile.TemporaryDirectory() as folder:
            out_dir = Path(folder)
            binary = out_dir / ("AotSmoke.exe" if verify_aot.os.name == "nt" else "AotSmoke")
            binary.write_text("", encoding="utf-8")

            ok = subprocess.CompletedProcess([str(binary)], 0, stdout="AOT_SMOKE_OK\n", stderr="")
            with patch.object(verify_aot.subprocess, "run", return_value=ok):
                self.assertGreaterEqual(verify_aot.execute_smoke_binary(out_dir), 0.0)

            bad_marker = subprocess.CompletedProcess([str(binary)], 0, stdout="unexpected\n", stderr="")
            with patch.object(verify_aot.subprocess, "run", return_value=bad_marker):
                with self.assertRaisesRegex(SystemExit, "AOT_SMOKE_OK"):
                    verify_aot.execute_smoke_binary(out_dir)

            crashed = subprocess.CompletedProcess([str(binary)], 134, stdout="", stderr="boom")
            with patch.object(verify_aot.subprocess, "run", return_value=crashed):
                with self.assertRaisesRegex(SystemExit, "exit 134"):
                    verify_aot.execute_smoke_binary(out_dir)

    def test_starter_runs_each_command_and_reports_a_removed_constructor(self):
        with tempfile.TemporaryDirectory() as folder:
            out_dir = Path(folder)
            with self.assertRaisesRegex(SystemExit, "starter not found"):
                aot_starter.run_commands(out_dir)
            aot_starter.executable(out_dir).write_text("", encoding="utf-8")
            (out_dir / ".env.example").write_text("APP_NAME=Larasharp\nDB_HOST=localhost\n", encoding="utf-8")

            answers = [subprocess.CompletedProcess([], 0, stdout=expected, stderr="") for _, expected in aot_starter.COMMANDS]
            with patch.object(aot_starter.subprocess, "run", side_effect=answers) as run:
                self.assertGreaterEqual(aot_starter.run_commands(out_dir), 0.0)
            self.assertEqual([list(command) for command, _ in aot_starter.COMMANDS], [call.args[0][1:] for call in run.call_args_list])
            self.assertEqual(
                "APP_NAME=Larasharp\nDB_CONNECTION=sqlite\nDB_DATABASE=smoke.sqlite\n", (out_dir / ".env").read_text(encoding="utf-8"))
            self.assertEqual(0o600, (out_dir / ".env").stat().st_mode & 0o777)

            crashed = subprocess.CompletedProcess([], 134, stdout="", stderr="MissingMethodException")
            silent = subprocess.CompletedProcess([], 0, stdout="", stderr="")
            for answer, message in ((crashed, "'list' failed .exit 134"), (silent, "expected 'oauth:keys'")):
                with patch.object(aot_starter.subprocess, "run", return_value=answer):
                    with self.assertRaisesRegex(SystemExit, message):
                        aot_starter.run_commands(out_dir)

    def test_starter_installs_a_package_without_changing_its_project(self):
        with tempfile.TemporaryDirectory() as folder:
            properties = aot_starter.publish_properties(Path("/repo"), Path(folder))
            targets = Path(folder, "package.targets")
            self.assertIn(f"-p:CustomAfterMicrosoftCommonTargets={targets}", properties)
            self.assertIn("/repo/framework/OAuth/Larasharp.OAuth.csproj", targets.read_text(encoding="utf-8"))
            self.assertIn(properties[0], verify_aot.build_publish_command(Path("a.csproj"), Path("out"), Path("s"), properties=properties))

    def test_native_starter_limits_publish_aot_to_the_application(self):
        with tempfile.TemporaryDirectory() as folder:
            scratch = Path(folder)
            properties = aot_starter.publish_properties(Path("/repo"), scratch, native_aot=True)
            props = scratch / "starter.props"
            self.assertIn(f"-p:CustomBeforeMicrosoftCommonProps={props}", properties)
            self.assertIn("'$(MSBuildProjectName)' == 'Larasharp.App'", props.read_text(encoding="utf-8"))
            self.assertIn("<PublishAot>true</PublishAot>", props.read_text(encoding="utf-8"))
            self.assertIn("probe:starter", (scratch / "StarterCommand.cs").read_text(encoding="utf-8"))

    def test_starter_rejects_new_publish_warnings_in_both_modes(self):
        warning = "Host.cs(1,2): warning IL2026: Unsafe call [Larasharp.App.csproj]\n"
        with (
            tempfile.TemporaryDirectory() as folder,
            patch.object(verify_aot, "publish_smoke_app", return_value=(warning * 500, 1)),
            patch.object(aot_starter, "run_commands", return_value=1),
            patch.object(aot_starter, "check_request"),
        ):
            for native in (True, False):
                with self.assertRaisesRegex(SystemExit, "starter.*500"):
                    verify_aot.verify_starter(Path(folder), native_aot=native)

    def test_publish_smoke_app_reports_timeout_and_failure(self):
        scratch = Path("/tmp/scratch")
        expired = subprocess.TimeoutExpired(cmd=["dotnet", "publish"], timeout=180)
        with patch.object(verify_aot.subprocess, "run", side_effect=expired):
            with self.assertRaisesRegex(SystemExit, "timed out after 180s"):
                verify_aot.publish_smoke_app(scratch / "app/AotSmoke.csproj", scratch / "out", scratch)

        failed = subprocess.CompletedProcess(["dotnet", "publish"], 1, stdout="error CS1001", stderr="")
        with patch.object(verify_aot.subprocess, "run", return_value=failed):
            with self.assertRaisesRegex(SystemExit, "publish failed"):
                verify_aot.publish_smoke_app(scratch / "app/AotSmoke.csproj", scratch / "out", scratch)

    def test_render_csproj_includes_all_core_modules(self):
        csproj = verify_aot.render_csproj(Path("/repo"))
        for project in (verify_aot.ROOT / "framework").glob("*/*.csproj"):
            self.assertEqual(1, csproj.count(project.name))
        self.assertEqual(len(verify_aot.ANALYZERS), csproj.count('OutputItemType="Analyzer"'))
        self.assertNotIn("<PublishAot>true</PublishAot>", csproj)

        aot_csproj = verify_aot.render_csproj(Path("/repo"), native_aot=True)
        self.assertIn("<PublishAot>true</PublishAot>", aot_csproj)


if __name__ == "__main__":
    unittest.main()
