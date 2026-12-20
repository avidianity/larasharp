# Contributing to Larasharp

Keep scaffolded applications independent of this repository and its maintainer tooling.
Use the SDK in [global.json](global.json) and central package versions.
Keep lockfiles current and preserve zero codeint budgets.

Follow the [delivery checks](docs/delivery.md) guide.
Reproduce defects first.
Add regression coverage, then run local verification before committing and before pushing.
Record framework outcomes in [the ledger](work/ledger.md) when updating tracked milestones.

## Package and module structure

Follow [the module layout rules](docs/modules.md) for every new or changed subsystem and application module.
Keep each `framework/<Module>/` subsystem a clean, acyclic NuGet package with zero circular dependencies.
Keep interfaces in `Contracts/`, backends in `Drivers/` and delivery implementations in `Transports/`.
Keep providers and managers at the subsystem root except for HTTP composition in `Http/Bootstrap/`.
Give each `app/Modules/<Name>/` one `<Name>Module.cs` provider and group its code by responsibility.
Keep installer templates, generator output, architecture tests and these rules in sync.
