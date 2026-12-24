# XenoAtom.JsonRpc

A JSON-RPC 2.0 library for .NET that turns a C# interface into a client, a service and an OpenRPC description, and a record into a JSON Schema, with a source generator and without reflection.

Paths/commands below are relative to this directory.

## Orientation

- Library: `src/XenoAtom.JsonRpc/`. What only generated code calls is in its namespace `XenoAtom.JsonRpc.Generated`.
- Source generator: `src/XenoAtom.JsonRpc.Generators/`, and MSBuild task that writes the descriptions: `src/XenoAtom.JsonRpc.Build/`. Both are in the package of the library.
- Tests: `src/XenoAtom.JsonRpc.Tests/` and `src/XenoAtom.JsonRpc.Generators.Tests/` (MSTest)
- Benchmarks: `src/XenoAtom.JsonRpc.Benchmarks/` (BenchmarkDotNet)
- Sample: `samples/HelloRpc/`, also published with NativeAOT in the CI
- Docs to keep in sync with behavior: `readme.md` and the docs under `doc/` (e.g., `doc/**/*.md`)

## Build & Test

```sh
# from the project root (this folder)
cd src
dotnet build -c Release
dotnet test -c Release
dotnet test -c Release -p:JsonRpcRuntimeAsync=false
```

All tests must pass and docs must be updated before submitting.

## Contribution Rules (Do/Don't)

- Keep diffs focused; avoid drive-by refactors/formatting and unnecessary dependencies. The library has no dependency.
- Follow existing patterns and naming; prefer clarity over cleverness.
- New/changed behavior requires tests; bug fix = regression test first, then fix.
- All public APIs require XML docs (avoid CS1591) and should document thrown exceptions.

## C# Conventions (Project Defaults)

- Naming: `PascalCase` public/types/namespaces, `camelCase` locals/params, `_camelCase` private fields, `s_camelCase` private static fields, `I*` interfaces.
- Style: file-scoped namespaces; `using` outside namespace (`System` first); `var` when the type is obvious.
- Nullability: enabled — respect annotations; use `ArgumentNullException.ThrowIfNull()`; prefer `is null`/`is not null`; don't suppress warnings without a justification comment.
- Exceptions: validate inputs early; throw specific exceptions (e.g., `ArgumentException`/`ArgumentNullException`) with meaningful messages.
- Async: `Async` suffix; no `async void` (except event handlers); use `ConfigureAwait(false)` in library code; consider `ValueTask<T>` on hot paths.

### No spans in a method with an `await`

`net11.0` compiles with runtime async (`src/Directory.Build.targets`). The compiler of SDK 11.0.101 does not report a `Span<T>` that is used after an `await` ([roslyn#86469](https://github.com/dotnet/roslyn/issues/86469)): the program compiles, and the content of the span is lost. So a method that contains an `await` takes a `ReadOnlyMemory<T>` or a `Memory<T>` where a span would be natural, and an array only when it needs the whole array, for example to give it back to a pool. Methods without an `await` use spans as always. The build with `-p:JsonRpcRuntimeAsync=false`, and the one for `net10.0`, report a forgotten span as `CS4007`.

## Generator

- It is an incremental generator: its models hold strings and arrays that compare by value, never symbols, syntax or a compilation. A test checks that an edit in an unrelated file runs no step again.
- It writes C# only, never files: it also runs in the IDE, for code that is half typed.
- `Microsoft.CodeAnalysis.CSharp` stays at 5.0.0, so that it loads in the SDK of .NET 10.

## Performance / AOT / Trimming

- Minimize allocations (`Span<T>`, `stackalloc`, `ArrayPool<T>`, `StringBuilder` in loops), first of all on the path of a call.
- No reflection and no warnings about trimming or NativeAOT; use the source generator instead.
- Use `sealed` for non-inheritable classes; prefer `ReadOnlySpan<byte>` for parsing messages.

## API Design

- Follow .NET guidelines; keep APIs small and hard to misuse.
- Prefer overloads over optional parameters (binary compatibility); consider `Try*` methods alongside throwing versions.
- Mark APIs `[Obsolete("message", error: false)]` before removal once stable (can be skipped before 1.0.0).
- The namespace `XenoAtom.JsonRpc.Generated` is also a public API: an assembly compiled with an older generator runs with a newer library.

## Git / Pre-Submit

- Commits: commit after each self-contained logical step; imperative subject, < 72 chars; one logical change per commit; reference issues when relevant; don't delete unrelated local files.
- Commit subjects must start with a dotnet-releaser autolabel prefix: `Breaking Change`, `Add`, `Fix`/`Bugfix`, `Enhance`/`Refactor`, `Improve Perf`, `Add`/`Improve`/`Fix`/`Update` followed by `ci`/`doc`/`test`/`example`/`translation`/`accessibility`, or `Update Depend...`/`Bump <dependency>` for dependencies. Put any GitHub issue reference at the end in parentheses, e.g. `Fix parser error (#18)`.
- A push to `main` builds and tests, except when it changes only `readme.md`, `doc/`, `img/` or `.alta/`.
- A version tag on the newest commit of `main` publishes the package: `git tag 1.2.3 && git push origin 1.2.3`. Push nothing to `main` until its run has ended: dotnet-releaser refuses a commit that is no longer the newest one of the branch.
- Checklist: each self-contained step is committed; build+tests pass; docs updated if behavior changed; public APIs have XML docs; changes covered by unit tests.
