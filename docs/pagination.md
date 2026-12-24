# Pagination

`Larasharp.Pagination` provides cursor, length-aware offset, and simple offset pagination with ASP.NET Core query binding, OpenAPI parameter metadata, and immutable navigation URL builders.

## Cursor pagination

Bind `PageQuery` in controller actions to accept `per_page` (default 50, max 100) and an opaque `cursor` (max 512 base64url characters).
Malformed or oversized parameters fail with `422` before the action runs.
Build cursor pages with `PageFactory.From` from `per_page + 1` rows fetched in key order, or slice in-memory sequences with `PageFactory.Of` (ascending) and `PageFactory.OfDescending` (descending).

```json
{ "data": [], "meta": { "per_page": 50, "next_cursor": null, "prev_cursor": null } }
```

Built-in scalar cursor keys (`string`, `short`, `int`, `uint`, `long`, `ulong`, `decimal`, `Guid`, `Ulid`, `DateTimeOffset`, `DateTime`, `DateOnly`, `TimeOnly`) encode and decode without reflection.
Pass a source-generated `JsonTypeInfo<TKey>` to `PageQuery.Encode`, `PageQuery.GetKey`, `PageFactory.From`, `PageFactory.Of`, or `PageFactory.OfDescending` for AOT-safe composite cursor keys.
Use `PageQuery.Create` to construct a cursor query outside HTTP requests.

## Offset pagination

Bind `OffsetPageQuery` to accept 1-based `page` (default 1) and `per_page` (default 50, max 100).
Use `OffsetPageQuery.Offset` for SQL `OFFSET` queries and build `OffsetPage<T>` with `PageFactory.OffsetFrom(items, total, query)` or `PageFactory.OffsetOf(items, query)`.

```json
{ "data": [], "meta": { "page": 1, "per_page": 50, "total": 0, "last_page": 1, "from": null, "to": null, "has_more": false } }
```

## Simple offset pagination

When a total `COUNT(*)` query is unnecessary, fetch `query.PerPage + 1` rows at `query.Offset` and build `SimplePage<T>` with `PageFactory.SimpleFrom(fetched, query)` or lazily with `PageFactory.SimpleOf(items, query)`.

```json
{ "data": [], "meta": { "page": 1, "per_page": 50, "from": null, "to": null, "has_more": false } }
```

## State helpers and projections

`Page<T>`, `OffsetPage<T>`, and `SimplePage<T>` implement `IPage<T>` (with `OffsetPage<T>` and `SimplePage<T>` also implementing `INumberedPage<T>`), exposing `HasMore`, `IsEmpty`, and `Map` directly plus `PaginationExtensions` helpers (`Count`, `OnFirstPage`, `OnLastPage`, `HasPages`, `PreviousPage`, `NextPage`, `MapAsync`, and `Links`) while keeping JSON wire payloads compact.

## Navigation URLs and page links

Call `page.Links(path)` or `page.Links(Request)` on any page type to obtain an immutable `PaginationLinks` builder.
Chain `WithPath`, `WithQueryString`, `Appends`, `Fragment`, and `OnEachSide` (default 3) to customize links without mutating earlier instances.
Read `FirstPageUrl`, `LastPageUrl`, `PreviousPageUrl`, `NextPageUrl`, `Url(int)`, `CursorUrl(string)`, `GetUrlRange(start, end)`, and `Elements()` for numbered page windows with ellipsis items.
