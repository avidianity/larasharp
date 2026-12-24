"""Verify IL trimming and NativeAOT compatibility across core Larasharp modules."""

import argparse
from collections import defaultdict
from dataclasses import dataclass
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time

ROOT = Path(__file__).resolve().parents[1]
PUBLISH_TIMEOUT = 180
RUN_TIMEOUT = 30
SMOKE_MARKER = "AOT_SMOKE_OK"

CORE_MODULES = (
    "Support", "Foundation", "Configuration", "Encryption", "Hashing",
    "Context", "Process", "Pagination", "Authentication", "Authentication.Jwt",
    "Authorization", "Cache", "Database", "Database.Sqlite", "Filesystem", "Logging",
)

ZERO_WARNING_MODULES = frozenset({
    "Larasharp.Support", "Larasharp.Configuration", "Larasharp.Hashing",
    "Larasharp.Process", "Larasharp.Authentication", "Larasharp.Authentication.Jwt",
    "Larasharp.Database", "Larasharp.Database.Sqlite", "Larasharp.Filesystem",
})

KNOWN_WARNING_CEILINGS = {
    "Larasharp.Authorization": 6,
    "Larasharp.Cache": 13,
    "Larasharp.Context": 4,
    "Larasharp.Encryption": 4,
    "Larasharp.Events": 2,
    "Larasharp.Foundation": 4,
    "Larasharp.Http": 23,
    "Larasharp.Logging": 4,
    "Larasharp.Pagination": 4,
    "Larasharp.Queue": 10,
}

WARNING_RE = re.compile(
    r"^(?P<prefix>.*?)\b(?:(?:Trim|Aot|AOT)\s+analysis\s+)?warning\s+"
    r"(?P<code>IL[23]\d{3}):\s*(?P<message>.*?)(?:\s+\[(?P<project>[^\]]+)\])?\s*$"
)
LOCATION_RE = re.compile(r"^(?P<path>.+?)\((?P<line>\d+)(?:,\d+)*\)\s*:\s*$")
DETERMINISTIC_PREFIX_RE = re.compile(r"^/_\d*/")
FRAMEWORK_PATH_RE = re.compile(r"(?:^|[\\/])framework[\\/](?P<module>[^\\/]+)[\\/]")
FRAMEWORK_NS_RE = re.compile(r"\bLarasharp\.Framework\.(?P<module>[A-Za-z0-9_]+)\b")


@dataclass(frozen=True)
class AotWarning:
    project: str
    code: str
    location: str
    message: str
    raw: str


def parse_args(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--native-aot", action="store_true", help="Publish with PublishAot=true")
    parser.add_argument("--timeout", type=int, default=PUBLISH_TIMEOUT, help="Publish timeout in seconds")
    return parser.parse_args(argv)


def render_csproj(repo_root=ROOT, modules=CORE_MODULES, native_aot=False):
    root = Path(repo_root).resolve()
    refs = "\n".join(
        f'    <ProjectReference Include="{root / "framework" / module / f"Larasharp.{module}.csproj"}" />'
        for module in modules
    )
    aot_prop = "    <PublishAot>true</PublishAot>\n" if native_aot else ""
    return (
        '<Project Sdk="Microsoft.NET.Sdk">\n'
        "  <PropertyGroup>\n"
        "    <OutputType>Exe</OutputType>\n"
        "    <TargetFramework>net11.0</TargetFramework>\n"
        "    <Nullable>enable</Nullable>\n"
        "    <ImplicitUsings>enable</ImplicitUsings>\n"
        "    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>\n"
        f"{aot_prop}"
        "  </PropertyGroup>\n"
        f"  <ItemGroup>\n{refs}\n  </ItemGroup>\n"
        "</Project>\n"
    )


def render_program():
    return """using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Context;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Encryption;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Filesystem.Drivers;
using Larasharp.Framework.Hashing;
using Larasharp.Framework.Http;
using Larasharp.Framework.Pagination;
using Larasharp.Framework.Process;
using Larasharp.Framework.Support;

static void Assert(bool ok, string msg) { if (!ok) throw new InvalidOperationException(msg); }

var clock = new Clock(); clock.Freeze(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
var tU = clock.NewUlidId<AotTag>(); var tE = clock.NewId<AotTag>(); var tL = new LegacyId<AotTag>(7);
Assert(JsonSerializer.Deserialize(JsonSerializer.Serialize(tU, AotJson.Default.UlidIdAotTag), AotJson.Default.UlidIdAotTag) == tU && JsonSerializer.Serialize(new UlidId<AotTag>(Ulid.MaxValue), AotJson.Default.UlidIdAotTag) == '"' + Ulid.MaxValue.ToString() + '"', "AOT UlidId failed");
Assert(JsonSerializer.Deserialize(JsonSerializer.Serialize(tE, AotJson.Default.EntityIdAotTag), AotJson.Default.EntityIdAotTag) == tE && JsonSerializer.Deserialize(JsonSerializer.Serialize(tL, AotJson.Default.LegacyIdAotTag), AotJson.Default.LegacyIdAotTag) == tL, "AOT TypedId failed");
var d = JsonSerializer.Deserialize("{\\\"U1\\\":\\\"01aryz6s41tsv4rrffq69g5fav\\\",\\\"U2\\\":\\\"7zzzzzzzzzzzzzzzzzzzzzzzzz\\\",\\\"E1\\\":\\\"0195c8e0-5c4a-7f2a-8b1d-4f6a9c3e2b10\\\",\\\"E2\\\":\\\"0195c8e0-5c4a-7f2a-8b1d-4f6a9c3e2b11\\\",\\\"L1\\\":11,\\\"L2\\\":22,\\\"UMap\\\":{\\\"01aryz6s41tsv4rrffq69g5fav\\\":\\\"a\\\"},\\\"EMap\\\":{\\\"0195c8e0-5c4a-7f2a-8b1d-4f6a9c3e2b10\\\":\\\"b\\\"},\\\"LMap\\\":{\\\"33\\\":\\\"c\\\"}}", AotJson.Default.DeserDto)!;
Assert(d.U1.ToString() == "01aryz6s41tsv4rrffq69g5fav" && d.U2.ToString() == "7zzzzzzzzzzzzzzzzzzzzzzzzz" && d.E1.Value.Version == 7 && d.E2.Value.Version == 7 && d.L1.Value == 11 && d.L2.Value == 22 && d.UMap.Count == 1 && d.EMap.Count == 1 && d.LMap.Count == 1, "AOT deserialize-only TypedId failed");
Assert(Str.Limit("hello world", 5) == "hello..." && Str.Mask("secret@example.com", '*', 2, 4) == "se****@example.com", "Str failed");
Assert(await new Timebox(clock).CallAsync((_, _) => Task.FromResult(42), TimeSpan.Zero) == 42, "Timebox failed");

var encKey = Encrypter.GenerateKey();
var encrypter = new Encrypter(encKey);
Assert(encrypter.DecryptString(encrypter.EncryptString("hello-aot")) == "hello-aot", "Encrypter failed");

var hasher = new HashManager();
var bcryptHash = hasher.Driver("bcrypt").Make("secret-pw");
Assert(hasher.Driver("bcrypt").Check("secret-pw", bcryptHash), "Bcrypt failed");
var argonHash = hasher.Driver("argon2id").Make("secret-pw");
Assert(hasher.Driver("argon2id").Check("secret-pw", argonHash), "Argon2id failed");

var jwtKey = JwtSigningKey.FromSymmetric(new Secret("0123456789abcdef0123456789abcdef"), "k1");
var jwt = new JwtTokenService(new JwtOptions { Algorithm = JwtAlgorithm.HS256, SigningKey = jwtKey, Issuer = "smoke", Audience = "smoke" }, clock);
var token = jwt.CreateToken(new Dictionary<string, object?> { ["sub"] = "u-1" });
Assert(jwt.Validate(token).Subject == "u-1", "JWT validate failed");

var ctx = new ContextRepository();
ctx.Add("trace", "t-1").AddHidden("secret", "h-1");
var restored = new ContextRepository();
restored.Hydrate(ctx.Dehydrate());
Assert(restored.Get<string>("trace") == "t-1" && restored.GetHidden<string>("secret") == "h-1", "Context failed");

var messages = MessageCatalog.Load(AppContext.BaseDirectory);
static void CheckCursor<T>(T value, MessageCatalog messages)
{
    var decoded = PageQuery.Create(10, PageQuery.Encode(value, backward: false)).GetKey<T>(messages);
    Assert(EqualityComparer<T>.Default.Equals(decoded, value), $"Cursor mismatch for {typeof(T).Name}");
}
CheckCursor("alpha", messages);
CheckCursor(42, messages);
CheckCursor<int?>(99, messages);
CheckCursor(9876543210L, messages);
CheckCursor(Guid.Parse("11111111-2222-3333-4444-555555555555"), messages);
CheckCursor(Ulid.Parse("01arz3ndektsv4rrffq69g5fav"), messages);
CheckCursor(new DateTimeOffset(2026, 6, 15, 12, 30, 0, TimeSpan.Zero), messages);

using var arrayCache = new ArrayCache(clock);
var cacheStore = new CacheStore(arrayCache, "smoke", () => clock.Now());
await cacheStore.PutAsync("k", "v", TimeSpan.FromMinutes(5));
Assert(await cacheStore.GetAsync("k") == "v", "Cache failed");

var disk = new StorageDisk(new MemoryStorage(), new Uri("https://files.example.test/"), encKey, () => clock.Now());
using (var stream = new MemoryStream(Encoding.UTF8.GetBytes("payload")))
    await disk.PutAsync("a/b.txt", stream, Visibility.Public);
Assert(await disk.ExistsAsync("a/b.txt"), "Storage failed");

var (exe, argv) = OperatingSystem.IsWindows() ? ("cmd", new[] { "/c", "echo", "ok" }) : ("/bin/echo", new[] { "ok" });
Assert((await new ProcessFactory(new SystemProcessRunner()).RunAsync(exe, argv)) is { Successful: true, Output: var o } && o.Contains("ok", StringComparison.Ordinal), "Process failed");

var sqliteDriver = new SqliteDatabaseDriver();
var sqliteOptions = new DatabaseConnectionOptions("aot", "sqlite", "", 0, ":memory:", "", new Secret(""));
await using (var sqliteDb = new DatabaseConnection("aot", sqliteDriver, sqliteDriver.CreateDataSource(sqliteOptions)))
{
    await sqliteDb.ExecuteAsync(SqlQuery.Raw("CREATE TABLE aot_items (id TEXT PRIMARY KEY, ulid_id TEXT NOT NULL, created_at TEXT NOT NULL, kind INTEGER NOT NULL);"));
    var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
    var ulid = Ulid.New();
    var stamp = new DateTimeOffset(2026, 6, 15, 12, 30, 0, TimeSpan.FromHours(8));
    await sqliteDb.ExecuteAsync($"INSERT INTO aot_items (id, ulid_id, created_at, kind) VALUES ({id}, {ulid}, {stamp}, {DayOfWeek.Monday})");
    Assert(await sqliteDb.ScalarAsync<Guid>($"SELECT id FROM aot_items WHERE id = {id}") == id, "SQLite Guid failed");
    Assert(await sqliteDb.ScalarAsync<Ulid>($"SELECT ulid_id FROM aot_items WHERE ulid_id = {ulid}") == ulid, "SQLite Ulid failed");
    Assert(await sqliteDb.ScalarAsync<DateTimeOffset>($"SELECT created_at FROM aot_items WHERE id = {id}") == stamp, "SQLite DateTimeOffset failed");
    Assert(await sqliteDb.ScalarAsync<DayOfWeek>($"SELECT kind FROM aot_items WHERE id = {id}") == DayOfWeek.Monday, "SQLite Enum failed");
}
Console.WriteLine("AOT_SMOKE_OK");
readonly struct AotTag; sealed class DeserClassTag; readonly struct DeserStructTag;
sealed record DeserDto(UlidId<DeserClassTag> U1, UlidId<DeserStructTag> U2, EntityId<DeserClassTag> E1, EntityId<DeserStructTag> E2, LegacyId<DeserClassTag> L1, LegacyId<DeserStructTag> L2, Dictionary<UlidId<DeserStructTag>, string> UMap, Dictionary<EntityId<DeserClassTag>, string> EMap, Dictionary<LegacyId<DeserStructTag>, string> LMap);
[JsonSerializable(typeof(UlidId<AotTag>)), JsonSerializable(typeof(EntityId<AotTag>)), JsonSerializable(typeof(LegacyId<AotTag>)), JsonSerializable(typeof(DeserDto))]
sealed partial class AotJson : JsonSerializerContext;
"""


def normalize_location(prefix, repo_root=ROOT):
    match = LOCATION_RE.match(prefix.strip())
    if not match:
        return prefix.strip().rstrip(":").strip()
    raw_path = match.group("path").replace("\\", "/")
    root_prefix = str(Path(repo_root).resolve()).replace("\\", "/").rstrip("/") + "/"
    rel_path = raw_path[len(root_prefix):] if raw_path.startswith(root_prefix) else raw_path
    rel_path = DETERMINISTIC_PREFIX_RE.sub("", rel_path)
    return f"{rel_path}:{match.group('line')}"


def attribute_project(prefix, message, project_tag):
    if project_tag:
        stem = Path(project_tag.replace("\\", "/")).stem
        if stem.startswith("Larasharp."):
            return stem
    path_match = FRAMEWORK_PATH_RE.search(prefix)
    if path_match:
        return f"Larasharp.{path_match.group('module')}"
    ns_match = FRAMEWORK_NS_RE.search(message)
    return f"Larasharp.{ns_match.group('module')}" if ns_match else None


def parse_warnings(output, repo_root=ROOT):
    grouped = defaultdict(list)
    seen = set()
    third_party = 0

    for line in output.splitlines():
        match = WARNING_RE.match(line.strip())
        if not match:
            continue
        prefix, code, message = match.group("prefix"), match.group("code"), match.group("message").strip()
        project = attribute_project(prefix, message, match.group("project"))
        if project is None:
            third_party += 1
            continue
        location = normalize_location(prefix, repo_root)
        key = (project, location, code)
        if key not in seen:
            seen.add(key)
            grouped[project].append(AotWarning(project, code, location, message, line.strip()))

    return dict(sorted(grouped.items())), third_party


def evaluate_warnings(warnings_by_project, zero_modules=ZERO_WARNING_MODULES, ceilings=KNOWN_WARNING_CEILINGS):
    failures = []
    for project in sorted(warnings_by_project):
        items = warnings_by_project[project]
        ceiling = 0 if project in zero_modules else ceilings.get(project, 0)
        if len(items) > ceiling:
            samples = "\n".join(f"    [{item.code}] {item.location}: {item.message[:140]}" for item in items[:5])
            failures.append(f"{project}: {len(items)} IL2xxx/IL3xxx warning(s) exceeds ceiling {ceiling}\n{samples}")
    return failures


def format_report(warnings_by_project, third_party_count, publish_seconds, run_seconds, native_aot=False):
    mode = "NativeAOT" if native_aot else "Trimmed+Analyzers"
    total = sum(len(items) for items in warnings_by_project.values())
    clean = sorted(m for m in ZERO_WARNING_MODULES if not warnings_by_project.get(m))
    lines = [
        f"AOT/Trim smoke ({mode}): publish {publish_seconds:.2f}s, run {run_seconds:.2f}s, "
        f"{total} Larasharp IL2xxx/IL3xxx warning(s), {third_party_count} third-party warning(s).",
        f"  Zero-warning core modules ({len(clean)}/{len(ZERO_WARNING_MODULES)}): {', '.join(clean)}",
    ]
    for project in sorted(warnings_by_project):
        items = warnings_by_project[project]
        ceiling = 0 if project in ZERO_WARNING_MODULES else KNOWN_WARNING_CEILINGS.get(project, 0)
        codes = ", ".join(sorted({item.code for item in items}))
        lines.append(f"  {project}: {len(items)}/{ceiling} ({codes})")
    return "\n".join(lines)


def build_publish_command(app_csproj, out_dir, scratch, native_aot=False):
    command = [
        "dotnet", "publish", str(app_csproj), "-c", "Release", "-o", str(out_dir),
        "-p:TreatWarningsAsErrors=false", "-p:RestorePackagesWithLockFile=false",
        f"-p:NuGetLockFilePath={scratch / 'unused.packages.lock.json'}",
        "-p:UseArtifactsOutput=true", f"-p:ArtifactsPath={scratch / 'artifacts'}",
    ]
    if not native_aot:
        command.extend([
            "-p:PublishTrimmed=true", "-p:SelfContained=true",
            "-p:EnableTrimAnalyzer=true", "-p:EnableAotAnalyzer=true",
        ])
    return command


def publish_smoke_app(app_csproj, out_dir, scratch, native_aot=False, timeout=PUBLISH_TIMEOUT):
    env = os.environ.copy()
    env.update({"DOTNET_CLI_TELEMETRY_OPTOUT": "1", "MSBUILDDISABLENODEREUSE": "1", "DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER": "1"})
    started = time.monotonic()
    try:
        result = subprocess.run(
            build_publish_command(app_csproj, out_dir, scratch, native_aot=native_aot),
            capture_output=True, text=True, timeout=timeout, env=env,
        )
    except subprocess.TimeoutExpired:
        sys.exit(f"AOT/Trim publish timed out after {timeout}s.")
    output = result.stdout + "\n" + result.stderr
    if result.returncode != 0:
        sys.exit(f"AOT/Trim publish failed (exit {result.returncode}):\n" + "\n".join(output.splitlines()[-40:]))
    return output, time.monotonic() - started


def execute_smoke_binary(out_dir, timeout=RUN_TIMEOUT):
    binary = out_dir / ("AotSmoke.exe" if os.name == "nt" else "AotSmoke")
    if not binary.is_file():
        sys.exit(f"Published smoke binary not found: {binary}")
    started = time.monotonic()
    try:
        result = subprocess.run([str(binary)], capture_output=True, text=True, timeout=timeout)
    except subprocess.TimeoutExpired:
        sys.exit(f"AOT/Trim smoke binary timed out after {timeout}s.")
    if result.returncode != 0:
        sys.exit(f"AOT/Trim smoke binary failed (exit {result.returncode}):\nstdout: {result.stdout}\nstderr: {result.stderr}")
    if SMOKE_MARKER not in result.stdout.splitlines():
        sys.exit(f"AOT/Trim smoke binary did not emit {SMOKE_MARKER!r}; got: {result.stdout!r}")
    return time.monotonic() - started


def main(argv=None):
    args = parse_args(argv)
    with tempfile.TemporaryDirectory(prefix="larasharp-aot-", ignore_cleanup_errors=True) as directory:
        scratch = Path(directory).resolve()
        app_dir, out_dir = scratch / "app", scratch / "out"
        app_dir.mkdir()
        app_csproj = app_dir / "AotSmoke.csproj"
        app_csproj.write_text(render_csproj(ROOT, native_aot=args.native_aot), encoding="utf-8")
        (app_dir / "Program.cs").write_text(render_program(), encoding="utf-8")
        output, publish_seconds = publish_smoke_app(app_csproj, out_dir, scratch, native_aot=args.native_aot, timeout=args.timeout)
        warnings_by_project, third_party_count = parse_warnings(output, ROOT)
        run_seconds = execute_smoke_binary(out_dir)

    print(format_report(warnings_by_project, third_party_count, publish_seconds, run_seconds, args.native_aot))
    failures = evaluate_warnings(warnings_by_project)
    if failures:
        sys.exit("AOT/Trim warning regressions detected:\n" + "\n".join(failures))


if __name__ == "__main__":
    main()
