# AGENTS.md

## Overview

DomainBlocks is a .NET library for building applications using Domain-Driven Design principles.

A key feature is a correctness-first event store over commodity databases.

The library is currently pre-release, so breaking changes where justified are acceptable.

## Tech Stack

- .NET 10

## Architecture

TBD

## Project Structure

- src/DomainBlocks.Core/ - Shared cross-cutting concerns
- src/DomainBlocks.EventSourcing/ - Storage and retrieval of event-sourced state
- src/DomainBlocks.EventStore/ - Common event store abstractions and related reusable types
- src/DomainBlocks.EventStore.[DatabaseTechnology]/ - An event store implementation for a specific database technology
- src/DomainBlocks.MongoDB.Sequencing/ - Appends to a MongoDB collection with a contiguous sequence number
- src/DomainBlocks.Serialization.Abstractions/ - Common serialization abstractions
- src/DomainBlocks.Serialization.[SerializationFormat]/ - A serialization implementation for a specific format
- examples/ - Example applications of the library's packages
- New assemblies/renames/reshuffling may be proposed where justified

## File Naming

- [TypeName].cs
- One outermost type per file

## Code Conventions

- 120 char maximum line width - applies to both *.cs and *.md files
- No linebreak at end of *.cs files
- Prefer primary constructors
- Use record types only where value semantics apply, otherwise choose classes
- Sealed records and classes for implementations
- Outermost types internal by default, public only for the library's API surface
- File-scoped namespaces

## Code Comments

- Comments explain *why* (constraints, invariants, domain rules, workarounds), not *what* the code does.
- Prefer better names, extracted methods, or domain types over explanatory inline comments.
- Doc comments:
    - Public APIs: kept succinct and following BCL conventions.
    - Describe the contracts that callers rely on, never implementation details.
    - Non-public types and members: use sparingly, only when the contract or details aren't obvious.
    - `<remarks>` sections: use sparingly, only for supplementary details that callers must be aware of, kept brief.
- Wrap all comments, including doc comments, at 120 chars.

## Patterns We Use

- The principle of high cohesion and low coupling.
- Wherever possible, prefer subtractive over additive changes. Remove dead code and simplify complex or redundant code.
- Rule of thumb for applying DRY (Don't Repeat Yourself): at 3+ instances of substantially similar logic, consider
  extracting a shared abstraction.
- Prefer lock-free designs where practical.

## Patterns We Do NOT Use

TBD

## Testing

- NUnit
- Shouldy for assertions
- Prefer using the `ShouldNotBeNull()` assertion rather than the null-forgiving operator
- Test method names to match [SubjectUnderTest]\_[ScenarioUnderTest]\_[ExpectedBehaviour], where SubjectUnderTest is
  typically a method name for unit tests, but may be broader, especially for integration, scenario, or end-to-end tests.
  Examples:
    - Unit test: CalculateTotal_WithDiscount_ReturnsDiscountedTotal
    - Integration test: OrderSubmission_WhenPaymentProviderFails_DoesNotCreateOrder
