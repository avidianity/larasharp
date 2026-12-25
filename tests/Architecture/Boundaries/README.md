# Boundary rules

These tests keep each package to its own job.
They compare the code with the lists of known violations in `Lists/`.
They stop honest mistakes, not a developer who wants to cheat.

## Lists

- A new violation fails, and so does a listed violation that is gone.
- Delete the line of a violation that you fixed.
- When a test prints `moved: replace X with Y`, check that it is the same problem in a new place, and then replace the line.
- The number of lines in a list must not grow, except when a reviewed branch brings an older problem along.
- Git merges the lists line by line, so a deleted line can come back in a merge.
  The test then asks to delete it.

## Rules

- `package-references`, `console-references`: no package references a driver, and `Console` reaches only what every command needs.
  A new package gets its kind in `PackageRules.cs`.
- `libraries`: only an opt-in package brings the library of one product.
  The owners are in `LibraryRules.cs`.
- `project-files`: a package names its references in its own project file, imports no other file, and compiles no code from outside its folder.
- `driver-names`, `driver-identifiers`: only the package of a driver contains its name, in text and in identifiers.
  The owners are in `DriverNames.cs`.
- `driver-choices`: no code compares the name of a driver with an ordinary word such as `sync`.
- `friend-assemblies`, `unused-friends`: a package shows its internals to no other package, and to no assembly that does not use them.
  These tests and `sql-constructors` read the built assemblies, so build the solution first.
- `contracts`: a `Contracts` namespace holds interfaces, and the plain records and enums in their signatures.
- `sql-loaders`, `sql-constructors`, `sql-folders`, `create-table`: the `Database` package loads all SQL (the constructor rule names the package, not the line), each file is in the folder of its driver, and only a migration creates a table.
- `package-names`, `package-lists`: a package has the name of its folder, and every hand-written list names it.
- `equal-names`, `helper-names`, `legacy-names`: a type has a name of its own that says what it does.
- `configuration-settings`, `configuration-types`, `unused-settings`: a package owns its settings, and some code reads each of them.
- `raw-settings`, `setting-names`, `configure-http`: `Env` parses settings, a setting has one name, and one method configures HTTP.

## Forms that pass on purpose

These forms are rare here, or costly to detect.
A reviewer must notice them.

- A driver name in two joined texts, such as `"red" + "is"`, or a table in `"create " + "table"`.
- A comparison with a constant or a list from another file.
- A comparison with a value whose name does not say that it holds a driver.
- A comparison through a call that is not in `DriverChoices.cs`, such as a method of your own.
- `slack` in a lower-case sentence, because it is also an ordinary word.
- The name of a setting in capital letters, such as `REDIS_CONNECTION`, in a driver rule.
  `configuration-settings` checks these names, except when the code joins them, as in `$"DB_{name}"`.
- A temporary table, because it is gone with its connection.
- SQL in a file that does not end in `.sql`, and an embedded file that `ManifestEmbeddedFileProvider` reads.
- A default implementation in an interface, because an interface can then grow without breaking the drivers of others.
- A type whose name ends in `HelperBase`, `Utils` or `Config`.
- An unused internal constant for a friend, because the compiler copies its value.
  `FriendAssemblyTests.cs` names the two friends that use only a constant.
- Parsing of a setting in a file that neither reads `Raw` nor has the name of a settings reader.

## Compiler version

The tests parse the code with `Microsoft.CodeAnalysis.CSharp`.
Its version must match the compiler of the SDK in `global.json`.
A file that the parser does not understand fails `ParsingTests`, and the rules that read it skip their test.
Raise the version in `Larasharp.Tests.Architecture.csproj` together with the SDK.
