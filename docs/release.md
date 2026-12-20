# Check a release

Run these commands from the repository root with the pinned .NET SDK and Git.
Fetch full history and all tags before deriving a version.
Use a trusted checkout with no deployment credentials.
The patch command runs code from the selected revision.

```sh
dotnet restore tools/release --locked-mode
dotnet run --no-restore --project tools/release -- self-test
dotnet run --no-restore --project tools/release -- version
```

The version starts at the highest reachable canonical tag such as `v1.2.3`, or at `v0.0.0` without tags.
A tagged tip keeps its version.
A breaking header such as `fix!:` or a `BREAKING CHANGE:` footer increments the major version.
Otherwise a `feat:` or `feat(scope):` commit increments the minor version.
Other changes increment the patch version.
Only the largest increment applies.

## Build a local image

Use Docker with Linux containers on Linux, macOS or Windows.
Choose a lowercase local repository name and a clean checkout.

```sh
dotnet run --no-restore --project tools/release -- image sample-api
docker run --rm --mount type=bind,source=/absolute/path/to/.env,target=/app/.env,readonly --cpus 1 --memory 256m -p 127.0.0.1:8080:8080 sample-api:v1.2.3 serve
```

Replace the example image reference with the printed name.
Use the absolute path to a private configuration file readable by the container's `app` user.
Mount it read-only at `/app/.env` with mode `0600` or `0400`.
Mount persistent storage at `/app/storage` if local files must survive container replacement.
The command checks for an existing local tag before building and runs the host's command list.
Serialize builds on a shared daemon because the local check cannot prevent concurrent writes.
The image defaults to `serve` and accepts other registered host commands as arguments.
Inspect the application version header on any HTTP response, including a 404.
The Docker context admits project sources, lock files, build settings and English resources.
Keep credentials out of those files and supply runtime configuration separately.
CI builds locally after all three operating systems pass.
It never publishes or deploys.

## Patch a supported line

Update the local `main` branch first.
Review the fix for compatibility and additive migrations.
Use the latest tag on the target major and minor line.

```sh
dotnet run --no-restore --project tools/release -- release:patch abc1234 --from=v1.2.3
```

Replace `abc1234` with a nonbreaking `fix:` commit reachable from local `main`.
The command cherry-picks the fix into a temporary detached worktree.
It restores locked dependencies, builds the old solution and runs its test executable.
After cleanup it creates the local tag `v1.2.4` only on success.
It never moves an existing tag, checks out another branch in your workspace or pushes.

Published applications include the contract snapshot and the non-secret environment example.
Run commands from the publish directory and supply a private `.env` at runtime.
The published CLI supports `contract:check` and omits source generators, `env:init` and `contract:generate`.
Run those commands from the project checkout.
