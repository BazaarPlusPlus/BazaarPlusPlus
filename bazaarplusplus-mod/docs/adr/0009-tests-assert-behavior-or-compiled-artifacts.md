# ADR-0009: Tests assert behavior or compiled artifacts, never source text

Status: Accepted

## Context

Architecture and capsule tests read `.cs`, scripts, and headers as strings and asserted with `Contains`. Those checks broke on formatting, missed target-typed `new(...)`, and could not tell a real call from a comment. The replacement has to stay buildable under locked restore and `TreatWarningsAsErrors`.

## Decision

1. Prefer a behavior test. When the fact is structural, read the assemblies produced by the same build (metadata / IL / PDB). MSBuild and JSON are parsed as documents. Scripts and targets are executed. Native sources are checked with clang on a toolchain lane. IL scans read both Debug and Release builds, so `#else` bodies in a Release build stay visible. Roslyn is not a test dependency.
2. Literal rules apply only to runtime data (SQL, header tokens, path segments) and match whole words. A rule's scope and its forbidden target must both resolve.
3. RS0030 (`tests/BannedSymbols.txt`) forbids test code from reading a file as text. The only exemptions are `{src,build}/**` Compile-Includes and `tests/Shared/TestFiles/**`. Amended 2026-10-25: `tests/CombatImpact.Corpus/**` is no longer exempt; its runner reads the committed corpus and golden through `TestInputs` and gzip streams (ADR-0019 item 5). The debt list in `tests/.editorconfig` is empty, and `SourceTextBanTests.FrozenDebtFiles` pins it empty. `File.OpenRead` plus `StreamReader(Stream)` stays open for loopback and zip; review those.

Accepted gaps: IL does not show which parameter slot received a value; a field's declaring partial file is not a runtime fact (methods that touch it still map through the PDB); Windows native compiler flags and hosts without a native toolchain stay platform-gated.

## Guardrails

- Do not add `Microsoft.CodeAnalysis.CSharp` to satisfy an architecture rule.
- Do not add to the RS0030 debt list. A new file-to-text read fails the build.
- Where architecture sweeps start: [MEMORY](../MEMORY.md).

## Evidence

- Ban and `TestInputs`: `tests/BannedSymbols.txt`, `tests/Shared/TestFiles/TestInputs.cs`, `tests/Architecture.Tests/Boundaries/SourceTextBanTests.cs`
- Debt list: `tests/.editorconfig` (empty)
