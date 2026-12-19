"""Mechanical baseline translation for the Host/Platform project rename only."""


RENAMES = {
    "Larasharp.Host": "Larasharp.App", "Larasharp.Platform": "Larasharp.Framework",
    "larasharp.host": "larasharp.app", "larasharp.platform": "larasharp.framework",
    "Validation.Generic;": "Validation;", ".Http.Pagination;": ".Pagination;",
    "new DriverSelection(": "new Larasharp.Framework.Testing.DriverSelection(",
    "CacheBackend": "ICacheDriver", "StorageBackend": "IFilesystemDriver",
    "Page.Of(": "PageFactory.Of(", "JobTransaction": "DatabaseTransaction",
    "new Dispatch": "new DispatchOptions", "Api.Create(": "Application.Create(", "TestApplication.Create(": "TestApi.Create(",
    "ApiSetup": "ApplicationBuilderOptions", "Messages messages": "MessageCatalog messages",
    "Idempotency.": "IdempotencyMiddleware.", "Throttling.": "ThrottleMiddleware.",
    "GetFromJsonAsync<Health>": "GetFromJsonAsync<HealthResponse>",
    "Actions/ReadItemHandler.cs": "Actions/ReadItemAction.cs",
    "Http/Requests/ReadItemRequest": "Http/V1/Requests/ReadItemRequest",
    "Http/Requests/ReadItemValidator": "Http/V1/Validators/ReadItemValidator",
    "Http/V1/ReadItem.cs": "Http/V1/Endpoints/ReadItemEndpoint.cs",
    "tests/Feature/Demo/": "tests/Feature/Modules/Demo/",
    '"tests", "Feature", "Demo"': '"tests", "Feature", "Modules", "Demo"',
}


def translate(text):
    for old, new in RENAMES.items():
        text = text.replace(old, new)
    return text


def migrate_baseline(root):
    paths = [root / "Larasharp.slnx", root / "tests/Larasharp.Tests.csproj"]
    paths.extend(root / folder / "packages.lock.json" for folder in ("app", "framework", "tests"))
    paths.extend(path for path in (root / "tests").rglob("*.cs")
                 if not {"obj", "bin"} & set(path.parts))
    for path in paths:
        path.write_text(translate(path.read_text(encoding="utf-8")), encoding="utf-8")
    for name in ("Cache", "Filesystem"):
        with (root / "tests/Larasharp.Tests.csproj").open("r+", encoding="utf-8") as project:
            text = project.read().replace("</Project>",
                f'<ItemGroup><Using Include="Larasharp.Framework.{name}.Drivers" /></ItemGroup></Project>')
            project.seek(0)
            project.write(text)
