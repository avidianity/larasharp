# Security policy

## Supported versions

Larasharp is before version 1.0.
Only the latest release on NuGet gets security fixes, so update to it before you report a problem.

## Report a vulnerability

Do not open a public issue, discussion or pull request for a vulnerability.
Report it privately with [this GitHub form](https://github.com/avidianity/larasharp/security/advisories/new).
Only you and the maintainers can read the report.

Please include:

- the package and version, for example `Larasharp.Authentication.Jwt` 0.4.0
- what an attacker can do, and what access they need first
- the smallest code, request or configuration that shows the problem
- a fix or workaround, if you know one

Remove real passwords, tokens and personal data from the report.

## What happens next

The maintainers answer in the private report and may ask for more details there.
A confirmed vulnerability gets a fix in a new release and a public advisory, which credits you unless you prefer otherwise.
Please keep the details private until that release is out.

## What to report here

Report a problem in the code of Larasharp: the framework packages, the installer and the application that the installer creates.

- Report a vulnerability in a dependency to its own maintainers.
  Tell us as well when Larasharp uses the dependency in an unsafe way or holds back its fix.
- A weakness in your own application code is not a vulnerability of Larasharp, unless a default or a guide of Larasharp led to it.
