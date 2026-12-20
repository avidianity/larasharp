# Contributing to Larasharp

Keep the generated application independent of this repository and its delivery tools.
Use the SDK in [global.json](global.json) and central package versions.
Keep lockfiles current and preserve zero codeint budgets.

Follow the [delivery recipes](docs/delivery.md) and [risk policy](tools/factory/policy.json).
Reproduce defects first.
Add regression coverage, then run the gate before committing and before pushing.
Record framework outcomes in [the ledger](work/ledger.md).
Routine maintenance needs no milestone.

Use the accepted base gate for merge decisions.
A green run cannot authorize critical work.
Leave critical merges to the owner unless an authenticated decision covers both exact revisions.
Never treat a commit author, checkbox or candidate file as approval.

## Module structure

Follow [the module layout rules](docs/modules.md) for every new or changed subsystem and application module.
Keep interfaces in `Contracts/`, backends in `Drivers/` and delivery implementations in `Transports/`.
Keep providers and managers at the subsystem root except for HTTP composition in `Http/Bootstrap/`.
Give each `app/Modules/<Name>/` one `<Name>Module.cs` provider and group its code by responsibility.
Keep generator output, architecture tests and these rules in sync.
