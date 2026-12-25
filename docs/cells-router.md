# Cells: the router

`Larasharp.Tenancy.Cells.Router` is a process in front of the [cells](cells.md).
It sends each request to the cell that serves the tenant of the hostname.
It runs in its own project, and an application must not reference it.

The package is reserved and contains no code yet.
