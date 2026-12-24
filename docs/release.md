# Publishing releases

Larasharp publishes 38 modular `Larasharp.*` library packages (with `.snupkg` symbols and SourceLink) and the `Larasharp.Installer` global .NET CLI tool to NuGet.org.

## One-time NuGet.org Trusted Publishing setup

1. Sign in to NuGet.org and open **Trusted Publishing** from your profile menu.
2. Add a policy for repository `avidianity/larasharp`, workflow `release.yml`, and package prefix `Larasharp.*`.
3. Optionally override the default NuGet.org username (`avidianity`) by setting repository variable `NUGET_USER` in GitHub Settings -> Secrets and variables -> Actions -> Variables.

No static NuGet API key secret is needed.
GitHub Actions exchanges a short-lived OIDC token via `NuGet/login@v1` immediately before pushing packages.

## Cut a release

Ensure `main` is green and clean, then create and push a SemVer tag:

```sh
git tag -s v0.3.0 -m "Release v0.3.0"
git push origin v0.3.0
```

`.github/workflows/release.yml` automatically:

1. Runs the complete `.github/workflows/ci.yml` gate (checks, cross-platform tests, full integration suite, >90% per-module coverage and installer E2E).
2. Packs all 38 library packages and `Larasharp.Installer` at the tag version (`0.3.0`) and runs the installer end-to-end smoke test against the exact release artifacts.
3. Authenticates to NuGet.org using OIDC Trusted Publishing and pushes all `.nupkg` and `.snupkg` packages with `--skip-duplicate`.
4. Computes `SHA256SUMS.txt` and publishes a GitHub Release with all package artifacts and auto-generated release notes.

You can also run a dry-run verification via `workflow_dispatch` with `publish_nuget=false`.
