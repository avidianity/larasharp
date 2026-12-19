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
