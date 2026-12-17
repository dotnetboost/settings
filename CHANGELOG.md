# Changelog

All notable changes to this project are documented here.
This project follows [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [1.0.0-preview.4] — 2026-12-17

The fourth prerelease. It serves a second copy of the library over HTTP: an application that
registers the library twice — once in its own container, once in a second container bound to
another database — can now declare which groups each copy has and map each over its own container,
under its own prefix.

**One breaking change from `1.0.0-preview.3`**, for write observers and participants: a property's
first save now reports its default as `OldValue`, and a first save of nothing but defaults raises no
notification. The entry below carries the step to take. Every call that compiled against
preview.3 still compiles. Still not frozen: pin an exact version rather than a floating range.

### Added
- `SettingBuilder.AddGroup<T>(route, configure)` and `AddGroup(Type, route, configure)`: declare the groups a container serves. Once a container declares any, `MapSettingsEndpoints` maps exactly those and no longer scans the loaded assemblies, so a declared class needs no `[SettingGroup]`; a container that declares none maps every attributed class, as before. The route defaults to the attribute's. Each registers a `SettingGroupRegistration`. `Build()` refuses a group with no route, two groups on one route or with one name, a type declared twice and a class without a public parameterless constructor. See [Defining settings](docs/defining-settings.md#declaring-the-groups-a-container-serves).
- `SettingGroupOptions.Policy` and `.WritePolicy`: optional authorization policies for a declared group — every route, or the `POST` alone. A policy adds to a `[Authorize]` on the class, never replaces it.
- `MapSettingsEndpoints(Action<SettingEndpointOptions>)`, returning the `RouteGroupBuilder` every endpoint is mapped in. `SettingEndpointOptions` has `Prefix` (default `api/settings`), `RequireIfMatch`, `IncludeDiscovery`, and `Container` / `RequestServices` to serve a second container's groups from that container's services. `Container` without `RequestServices` throws at map time. Under a non-default prefix, endpoint names are scoped by it (`ApiAdminSettingsGet{Class}`) so two mappings cannot collide. See [REST API endpoints](docs/rest-api.md#options).
- `UseFluentValidation(assembly, validates)` and `AddFluentValidationSettings(assembly, validates)`: register only the validators whose validated type the filter accepts, with their `ISettingValidator` bridges. For an assembly that also holds validators a second container cannot resolve.
- [Limitations](docs/limitations.md), a page gathering what the library does not do. [Caching](docs/caching.md#two-copies-of-the-library-sharing-one-cache) now documents both parameters of `SynchronizeThroughDistributedCache`, and that two copies sharing one cache need different key prefixes.

### Changed
- **A property's first save reports its default as `OldValue`, as BREAKING in prerelease for observers and participants.** A property with no stored row used to be reported as changing from `null`, although every reader saw its default until then — so an audit trail showed `RetentionDays: (none) → 30` for a value that was already 30. Its `OldValue` is now that default (the initialiser, or `[SettingDefault]`), in stored form. A first-save property whose value equals its default is still written but no longer reported, and a first save of nothing but defaults raises no notification. `[Sensitive]` properties stay redacted. Clears are unchanged. An observer that took `OldValue == null` to mean "first save" cannot any more; check `ExistsAsync()` before writing instead.
- The group list's `requiresAuthorization` is now true for a group protected by any of the three layers: `[Authorize]`, a declared `Policy` or `WritePolicy`, or a policy on the endpoints' route group — the one `MapSettingsEndpoints(o => …)` returns **or any group it is mapped inside**. This reaches existing callers too: an application that calls `MapSettingsEndpoints()` inside a group requiring authorization now sees `true` for every group, where it saw `true` only for classes with `[Authorize]`. The routes and who may reach them are unchanged; the flag now says what was already so.
- The handlers behind the generated endpoints resolve `ISettingManager` and the other services from the request's services through `RequestServices` instead of binding them as parameters. Routes, bodies, status codes and the OpenAPI output are unchanged.

### Fixed
- **`Microsoft.SourceLink.GitHub` is no longer a dependency of the packages.** It was referenced without `PrivateAssets="All"`, so every package from `1.0.0-preview.1` to `preview.3` listed it, and its targets ran in consuming applications' builds with the warning *Source control information is not available - the generated source link is empty*. Source Link still embeds source-control metadata into the PDBs.

### Security
- **Aspire moved from 13.6.4 to 13.6.5**, for
  [GHSA-f7vh-h5g3-7jrh](https://github.com/advisories/GHSA-f7vh-h5g3-7jrh) (CVE-2026-120006), an
  elevation-of-privilege vulnerability in `Aspire.Hosting` and `Aspire.Hosting.AppHost` below
  13.6.5. Only the local AppHost and the sample app use Aspire; no shipped package depends on it, so nothing
  that consumes the library is affected. NuGet's audit fails the restore on 13.6.4, which is what
  this unblocks.
- Aspire 13.6.5 needs `Microsoft.Extensions.*` 10.0.14, so the tests, the sample and the AppHost now take it. The shipped
  packages keep their 10.0.12 floor: nothing that consumes them has to move.

## [1.0.0-preview.3] — 2026-11-02

The third prerelease. It adds what auditing needs from the library: `ISettingWriteParticipant`,
which commits its work in the same transaction as a settings write, and `SettingWrite.GroupType`.

**Two breaking changes from `1.0.0-preview.2`.** The two APIs deprecated in preview.2 are
removed, as that release announced. And a clear now reports what it deleted, so an observer that
read an empty `Changes` as "this was a clear" must check `Kind` instead. Both entries below carry
the step to take. Still not frozen: pin an exact version rather than a floating range.

### Removed
- **`ISettingDbContext` and `ApplySettingsConfiguration`, as BREAKING in prerelease.** Both were deprecated in `1.0.0-preview.2` for removal in this release. Delete `: ISettingDbContext` and its `DbSet` properties from your context, and rename `ApplySettingsConfiguration` to `ApplySettings`. Neither changes the model, so there is no migration to run.

### Added
- `SettingWrite.GroupType`: the settings class a write was made to. An observer that needs the group's attributes no longer has to scan assemblies for a class whose resolved name matches `GroupName`. It is an init property, so code that constructs a `SettingWrite` keeps compiling.
- The library's first metrics, on a `DotNetBoost.Settings` meter: `dotnetboost.settings.write_observer.failures` and `dotnetboost.settings.change_handler.failures`, each tagged with the implementation's class name, the group and `error.type`. Observer and handler exceptions are still logged and swallowed; until now the log line was the only trace of them. The meter is created through the container's `IMeterFactory` when there is one.
- `ISettingWriteParticipant` and `.UseWriteParticipant<T>()`: a hook that runs inside every write, before the store saves, for work that must commit with the write or not at all — an audit entry. A participant enlists entities through `EfCoreSettingWriteScope.Add`, and the Entity Framework Core store's own save commits them with the rows. An exception aborts the write: the store is not called, the cache keeps its entry, and what was enlisted is discarded. Participants and observers receive the same `SettingWrite` instance, so they share a correlation id. See [Write notifications](docs/write-notifications.md#isettingwriteparticipant).
- `IEnlistingSettingStore`, the store capability participants require, and a `SettingBuilderGuard.EnsureProviderNotConfigured` overload through which a provider declares it. Only Entity Framework Core does. `Build()` refuses a participant for Dapper or MongoDB, and a write refuses one at run time for a store that cannot enlist, rather than run it with no atomicity.

### Changed
- **A clear now reports what it deleted, as BREAKING in prerelease.** A `Cleared` `SettingWrite` used to carry an empty `Changes`; it now lists one `SettingChange` per deleted row, with the stored value as `OldValue` and a null `NewValue`, redacted for `[Sensitive]` properties and for any encrypted row. The manager reads the group before deleting to do it, but only when a participant or observer is registered. An observer that relied on `Changes` being empty for a clear should check `Kind` instead.
- `EfCoreSettingStore.DeleteGroupAsync`, when a participant has enlisted something, runs the delete and a `SaveChangesAsync` in one transaction: the caller's if there is one, otherwise its own inside the context's execution strategy, so it works under `EnableRetryOnFailure`. With nothing enlisted it is the single `ExecuteDeleteAsync` it was.
- Aspire moved from 13.5.2 to 13.6.4, and Microsoft.Extensions.* and EF Core packages from 10.0.11 to 10.0.12 — the floor Aspire 13.6 requires.
- Microsoft.Data.SqlClient (integration tests and sample only) moved from 6.1.6 to 6.1.8, which takes System.Security.Cryptography.Pkcs 9.0.21 and clears CVE-2026-70162 and CVE-2026-84008.

### Fixed
- A failed Entity Framework Core write no longer leaves its `Setting` entities tracked. After a `SettingConcurrencyException` the rows the store had modified or added stayed in the change tracker of the scoped, usually shared, context, so the application's next unrelated `SaveChangesAsync` wrote the losing value over the winner's. They are now detached when the save fails.

## [1.0.0-preview.2] — 2026-10-10

The second prerelease. **One breaking change from `1.0.0-preview.1`:** the built-in audit trail
is gone, replaced by the `ISettingWriteObserver` hook. Its entry below carries the migration
step.

Two deprecations rather than breaks: `ISettingDbContext` is obsolete and does nothing, and
`ApplySettingsConfiguration` is renamed `ApplySettings`. Both still compile, with a warning, and
go in the next release. Still not frozen: pin an exact version rather than a floating range.

### Removed
- **The built-in audit trail, as BREAKING in prerelease.** Gone: `ISettingAuditStore`,
  `SettingAuditEntry`, `EfCoreAuditStore`, `.UseAuditStore<T>()`,
  `GET /api/settings/{route}/audit`, and the `SettingAudits` table in both the EF Core model and
  the Dapper schema bootstrap.
  It could not be frozen into 1.0. `ChangedBy` was the literal string `"system"` on every entry
  and never anything else, though the column was required in all four schemas — it carried no
  information. `ClearAsync` deleted every row in a group and recorded nothing, so the most
  destructive operation in the library was the only one with no trail. Entries were written one
  round trip at a time *after* the write had already committed, each with its own
  `SaveChangesAsync`, outside the write's transaction — and the loop had no `try`/`catch`, so an
  audit store failure threw on a write that had succeeded, thirty lines away from change handlers
  whose exceptions are deliberately swallowed. `GetHistoryAsync` was unbounded and the endpoint
  offered no paging, over a table that only grows. And it existed only for EF Core: the Dapper
  bootstrap created a `SettingAudits` table that nothing ever wrote to, so a Dapper user got a
  table, concluded auditing worked, and got silence.
  Auditing returns as a general `DotNetBoost.Auditing` package over the new write hook — port in
  Core, implementation in a satellite package, the way `ISettingValidator` and
  `DotNetBoost.Settings.FluentValidation` already work.
  **Migration:** implement `ISettingWriteObserver`, or call `.UseLoggingWriteObserver()` in the
  meantime. Nothing drops an existing `SettingAudits` table for you; your rows stay where they
  are.

### Added
- **`ISettingWriteObserver`** — called once after every completed write to any settings group,
  with `SettingWrite`: the group name and route, the kind of write, one `SettingChange` per
  property that actually changed, the actor, a correlation id and a timestamp. Register with
  `.UseWriteObserver<TObserver>()`; several may be registered and all run. This is the hook an
  auditing package, a webhook publisher or a search indexer implements.
  One notification per write rather than one per property, so the several changes of a single
  save share a correlation id and are identifiable as one edit. **`ClearAsync` now reports too**,
  as `SettingWriteKind.Cleared`. An observer's exception is logged and swallowed, the same policy
  as `ISettingChangedHandler<T>` — a write that has already committed must not fail because a
  downstream observer did — and each observer is wrapped on its own so one failure does not skip
  the rest.
  A `[Sensitive]` property arrives with `IsRedacted` set and both values `null`. The library
  decides what is sensitive and an observer only learns that it changed; redaction follows the
  attribute rather than whether the value happened to be encrypted at rest, so it holds with no
  encryptor configured.
- **`GET /api/settings` and `GET /api/settings/{route}/schema`** — nothing enumerated the
  `[SettingGroup]` classes and nothing described a group's properties, so a "form generated from
  the class" was really generated by guessing at the shape of a JSON response, with the bounds
  hardcoded in the client and enforced nowhere on the server.
  The list gives each group's route, persistence key and whether it carries `[Authorize]`. The
  schema gives each property's name (spelled as the `GET` body spells it), type, default and
  whether it is `[Sensitive]`. **Neither returns a stored value**, and the `default` is withheld
  for a `[Sensitive]` property — a compile-time default on a secret is a value like any other,
  and these endpoints are meant to be safe to expose more widely than values are. The schema
  sits inside its group, so it is covered by the group's `[Authorize]` exactly as `GET` and
  `POST` are. Both are on by default; pass `includeDiscovery: false` to `MapSettingsEndpoints`
  to leave them out.
- **`ISettingProjector<T, TProjection>`** — a projector that names the type it returns, so the
  generated `GET` advertises the projection instead of the stored group. The untyped interface
  returns `object`, and the library could not do better on its own: a projector is resolved from
  the request scope, long after the route was mapped, so `.Produces(200, …)` had no choice but
  to name the group. The docs admitted it in prose and told you to patch the document yourself.
  The type sits on the projector rather than as a third argument to `UseProjector`, so the
  compiler checks it — a third generic argument would be a promise the author could get wrong,
  and catching that would need a runtime check.
  Opt-in and not a break: an existing `ISettingProjector<T>` keeps compiling, keeps returning
  the same body, and keeps declaring the group. The typed interface adapts to the
  object-returning member through a default interface member, so implementing it is all there
  is to do. **This documents the response; it does not change it** — the body is byte for byte
  what the untyped interface produced, and `POST` still accepts the stored group, because
  advertising the projection as a request body would promise a write the API refuses.
  Prerelease-cheap, and no change to the net8.0/net10.0 support matrix.
- **`.UseSchemaContributor<TContributor>()`**, with a factory overload — `ISettingSchemaContributor`
  was the only port on `SettingBuilder` without a builder method, which nobody noticed because
  `DotNetBoost.Settings.FluentValidation` registers its own internally. A consumer publishing a
  constraint of its own had to drop out of the `AddSettings()` chain and call
  `AddSingleton<ISettingSchemaContributor, T>()` by hand.
  It **composes rather than replaces**: registering one adds to whatever `UseFluentValidation`
  already publishes, which is only true as of the merge change in this same release. One type
  registers once however often it is called — a contributor only describes, so a duplicate would
  describe a group twice and read as a collision with itself — unlike `UseWriteObserver<T>()`,
  where two registrations are two observers. Registration order decides which value survives a
  collision, and the XML doc says so.
- **`ISettingSchemaContributor`**, implemented over FluentValidation's own descriptor and
  registered by the existing `UseFluentValidation(assembly)` call, so the schema publishes the
  bounds your validators already enforce. `ISettingValidator` could not supply these: it answers
  only whether a value is valid, never what would be. A rule the contributor cannot read — a
  `Must(...)`, a comparison against another property — is skipped rather than guessed at, since
  a wrong published bound is worse than a missing one. With no contributor registered the schema
  simply reports no constraints.
- `ISettingProjector<T>` now states its failure semantics: a projector that throws **fails the
  request**, deliberately unlike `ISettingChangedHandler<T>` and `ISettingWriteObserver`, whose
  exceptions are logged and swallowed. A failed notification must not break a write that has
  already committed; a failed projection would otherwise hide a wrong response. Behaviour
  unchanged — it was simply never written down, and is now covered by a test.
- **`SettingSchema.Describe(Type)`** in Core, which is also now the single place the rule for
  *which* properties the engine stores is written, shared with `SettingManager`.
- **`ISettingChangeSignal`, and `.SynchronizeThroughDistributedCache()`** — settings now
  propagate between application instances. A write evicted the local `IMemoryCache` entry and
  nothing else, so every other instance went on serving the old values for up to
  `CacheDuration` (10 minutes by default): "change it, reload, done, no redeploy" silently
  stopped being true at two replicas, in a repo that ships an Aspire AppHost.
  Each write publishes a fresh token for that group, and a cache hit re-checks the token at
  most once per `ChangeCheckInterval` — **5 seconds by default, and that interval is the
  staleness bound, not zero**. What this buys is a bound of seconds rather than minutes, not
  instant propagation. Publishing is wired up as an `ISettingWriteObserver`, so `ClearAsync`
  propagates without a second call site. An unreachable signalling store is logged and treated
  as unchanged — a signal is an optimisation over the cache duration, so a Redis outage costs a
  slower reload, not an error. Register your own transport with `UseChangeSignal<T>()`.
  The default signals nothing, so a single-instance application needs no configuration and
  behaves exactly as before. Note that this is cache coherence only: `ISettingChangedHandler<T>`
  and `ISettingWriteObserver` stay in-process by design.
- **`ISettingActorAccessor`**, and `.UseHttpContextActor()` in the API package, which reads
  `ClaimTypes.NameIdentifier` then `Identity.Name` off the current request. `Actor` is nullable
  and `null` means *not captured* — never a placeholder, which is what made the old `ChangedBy`
  worthless.
- **`LoggingSettingWriteObserver`**, opt in with `.UseLoggingWriteObserver()`: one log line per
  write naming the group, actor, correlation id and the **names** of the changed properties.
  Never a value, redacted or not — a settings value is exactly the kind of thing that should not
  reach a log aggregator because a default turned it on.
- **`ISettingProjector<T>`** — a read-path hook for serving a group as something other than its
  stored values: a display name in the request's language, an image id resolved to a URL, a
  field masked for display. Register with `.UseProjector<TSettings, TProjector>()`; the
  generated `GET /api/settings/{route}` applies it. Three constraints are what make it safe to
  have, and all three are covered by tests: it is **read path only**, so `POST` never consults
  it and a projector cannot influence what is stored; it is **never applied to the `ETag`**,
  which keeps describing the stored revision, so conditional writes go on protecting the stored
  values; and with no projector registered the response is byte for byte what it was. Without
  this hook, composing settings with anything else meant standing up a parallel endpoint and
  leaving the generated one returning a value the UI never shows.
- `MapSettingsEndpoints` now tags its routes `Settings`, matching the sibling DotNetBoost
  packages. The `app.MapGroup("").WithTags("Settings").MapSettingsEndpoints()` dance — an empty
  prefix whose only purpose was to carry a tag — becomes `app.MapSettingsEndpoints()`.
- `ApplySettings(DbContext)`: an overload that reads the engine off the context, so
  `OnModelCreating` is `modelBuilder.ApplySettings(this)` and switching provider needs no
  matching edit. The explicit `ApplySettings(DatabaseProvider)` overload stays for overriding
  it — a model built against one engine and migrated onto another. An unrecognised EF Core
  provider throws naming the overload to use rather than guessing a column type, which would
  surface much later as truncated settings.

### Changed
- **`ApplySettingsConfiguration` is renamed `ApplySettings`.** Media exposes
  `modelBuilder.ApplyMedia()` and MultiLingual exposes `modelBuilder.ApplyMultiLingual(this)`;
  Settings was the only one of the three naming the mechanism rather than the library. In a
  consuming `AppDbContext` the three calls sit on adjacent lines, so the odd shape read as if it
  meant something, and it did not. Done now because `1.0.0-preview.2` is the last cheap moment.
  `ApplySettingsConfiguration(DatabaseProvider)` shipped in `1.0.0-preview.1`, so **it remains as
  an `[Obsolete]` forwarder**: a context written against it keeps compiling with a deprecation
  warning rather than breaking, and the alias goes in the next release. The context-inferring
  overload is listed under Added above, under its new name — it has never been released under
  the old one.
- **Two projectors for one settings group is now a startup error.** `UseProjector` used
  `AddScoped`, so a second registration for the same group was accepted and the last one
  silently won — the other was never even constructed, and the response was quietly missing
  half its shape. That is never what anyone means: projectors do not compose, because
  `ProjectAsync` takes the *group*, so a second has nowhere to receive the first's output. A
  group needing both translations and media wants one projector doing the join.
  `Build()` now rejects it, beside the checks for duplicate group names and routes, naming the
  group and both implementations. The same implementation type registered twice is collapsed
  rather than reported — an idempotent mistake, not an ambiguity. **Migration:** an app that
  relied on the implicit last-wins to override a projector set by a shared
  `AddMyCompanySettings()` should call the new **`.ReplaceProjector<TSettings, TProjector>()`**,
  which the error message names. Registrations added *after* `Build()` are not seen and still
  win by last-wins, which is what keeps the test-override seam open. Prerelease-cheap: nothing
  that was working correctly changes.
- **The schema endpoint merges every applicable `ISettingSchemaContributor` instead of using the
  first.** Constraints are additive facts about a property rather than a decision, so two
  contributors describing different aspects of one group is the normal case — and first-match
  meant registering a second one silently deleted the first's constraints, with the survivor
  decided by registration order, which nothing documented or controlled. (The
  `ISettingValidator` precedent the old behaviour cited does not transfer: first-match is right
  for a validator, because running two over one property risks rejecting or reporting a value
  twice.)
  This is what lets a consumer publish a constraint this library cannot know about — a rule
  carried by an attribute belonging to another package — *alongside* the validation rules,
  rather than instead of them. Merging is two levels deep, property then constraint name. On a
  collision the first registered wins and the clash is logged at `Warning`, naming both
  contributors, the group, the property and the constraint; silently taking either would make
  the schema depend on registration order. A contributor that throws still costs only its own
  constraints, now also meaning it cannot cost the others theirs.
  **Not breaking for anyone registering a single contributor**, which is every current caller —
  including `UseFluentValidation`, which registers exactly one.
- **Nothing is registered against `DbContext` any more.** `UseEntityFrameworkCore<TContext>` had
  been registering `TContext` as the scoped `DbContext` so `EfCoreAuditStore` could resolve; with
  the audit store gone nothing needs it, and the settings store is constructed from `TContext`
  explicitly. A library should not claim a framework type it does not own — in an application
  with two contexts it silently handed a bare `DbContext` dependency whichever one Settings was
  pointed at.
- **The EF Core store takes a plain `DbContext`.** `EfCoreSettingStore` reaches its entities
  through `Set<Setting>()`, and `UseEntityFrameworkCore<TContext>` no longer constrains
  `TContext` beyond `DbContext`. A consuming context's whole settings registration is now one
  `ApplySettings` call in `OnModelCreating` — no interface, no `DbSet` properties
  the library never read. `ISettingDbContext` is **obsolete** and does nothing; delete
  `: ISettingDbContext` and the two `DbSet` properties from your context and nothing else
  changes. It will be removed in the next release.

### Fixed
- **A write silently replaced an undecryptable secret with its default.** `SetAsync` mapped the
  stored rows inside a bare `catch { previous = new T(); }`, which swallowed the
  `SettingDecryptionException` that `MapToModel` raises on purpose and compared against
  compile-time defaults instead. Every `[Sensitive]` property then read as changed, so a write to
  one unrelated property rewrote them all under the current key, told `ISettingWriteObserver`
  they had changed, and discarded the stranded values — the exact "application running on default
  credentials" outcome the throw was added to prevent, reachable through the write path and
  bypassing the `IgnoreDecryptionFailures()` opt-out. Nothing was logged, so the only symptom was
  a secret quietly becoming its default.
  A decryption failure now propagates from a write as it already did from a read, and no row is
  written. Other mapping faults still fall back to defaults so a write cannot be blocked by one,
  but are logged rather than swallowed. `IgnoreDecryptionFailures()` is unaffected: opting out
  still falls back and still writes.
- **`SetAsync(selector, value)` could revert another writer's change to a different property.**
  It rebuilt the whole model *from the cache* and put it through the group write, which compares
  every property against fresh store rows and writes whatever differs. A property another
  instance had changed while this one's cache was warm therefore read back stale, counted as a
  difference, and was written back — so a call that only meant to touch property A undid
  someone's edit to property B, over a window as wide as `CacheDuration` (default 10 minutes)
  rather than a round trip. It now builds and writes a single row for the named property;
  nothing else is part of the write. Validators still see the whole group, built from a fresh
  read, since a validator takes a model rather than a property. The XML doc understated this
  twice — it said "reads the current group" when the read was cached, and framed the damage as
  landing on the property being written — and has been corrected.
- **`GetAsync` no longer hands every caller the same mutable object.** The cache held the mapped
  settings instance, so assigning to a property of what you read wrote into the entry every
  later reader of that group was served from — including `GET /api/settings/{group}`, which then
  returned the mutated value as though it were stored. The cache now holds the stored rows and
  each read materialises its own model; the round trip to the store is what the cache was ever
  worth, and the mapping is reflection over a handful of properties. `SetAsync(selector, value)`
  was mutating the cached instance for the same reason, and is fixed by the same change.
  Two consequences: a `[Sensitive]` value is decrypted per read rather than once per cache
  entry, and a distributed `ISettingCache` is now handed `Setting[]` — so what lands in Redis is
  the stored ciphertext rather than a decrypted model. A custom cache that serialises needs no
  change beyond the new type.

## [1.0.0-preview.1] — 2026-08-29

First public release, published to nuget.org as a prerelease.

**The API is not frozen.** This preview exists to find out what real use turns up before 1.0.0
commits to stability — several interfaces changed shape shortly before it, including
`ISettingAccessor<T>`, `ISettingStore` and `UseMongoDb`. Expect breaking changes between
previews; they will be listed here. Pin an exact version rather than a floating range.

### Added
- Multi-targets **`net8.0`** (LTS) and **`net10.0`**. On `net8.0` the EF Core provider resolves the EF Core 8.x family; on `net10.0`, 10.x.
- **Change notifications**: `ISettingChangedHandler<T>`, registered via `.OnChanged<T, THandler>()`. Fired after every successful `SetAsync`.
- **Encryption at rest**: `[Sensitive]` attribute + `ISettingEncryptor`. Ships with `AesSettingEncryptor` (AES-256-GCM). Register via `.UseAesEncryption(key)` or `.UseCustomEncryption<T>()`.
- **Audit trail**: `ISettingAuditStore` records every change (old value, new value, timestamp). EF Core implementation (`EfCoreAuditStore`) included. Exposed via `GET /api/settings/{route}/audit`.
- **Validation enforced everywhere**: `SetAsync` now runs registered `ISettingValidator`s (previously only the REST API validated). Throws `SettingValidationException` on failure.
- **`[SettingDefault]` attribute**: specify a fallback value used when no row exists in the store, instead of the CLR default.
- **Dashboard**: Nuxt 4 single-page client in `clients/dashboard`, built on the Nuxt UI dashboard template — sidebar navigation plus a Settings page whose top menu reads and writes one settings group per entry, through the generated REST endpoints. Nitro proxies the API, so no CORS setup is needed.
- **.NET Aspire orchestration**: `aspire/DotNetBoost.Settings.AppHost` starts the API, the Nuxt dashboard, PostgreSQL, Redis, pgweb and RedisInsight from one `dotnet run` (or `aspire run` with the optional CLI), injecting every connection string and dashboard URL. Configuration for each storage provider (PostgreSQL, SQL Server, SQLite, MongoDB, Dapper) is written out in full, with one active and the rest commented.
- **`aspire/DotNetBoost.Settings.ServiceDefaults`**: OpenTelemetry traces/metrics/logs over OTLP, `/health` and `/alive` endpoints, service discovery, and resilient `HttpClient` defaults, shared by every orchestrated service.
- **`RedisSettingCache`** in the sample: a distributed `ISettingCache` over Redis, registered with `.UseCustomCache<T>()`, so a settings write is visible to every API instance immediately rather than after the local `IMemoryCache` entry expires.
- Repository reorganised into `src/`, `tests/`, `samples/`, `docs/` — standard OSS layout.
- `Directory.Build.props` / `Directory.Packages.props` for centralized build and package version management. The shipped version is declared once as `<Version>` in the root props rather than repeated in all six project files, so the packages cannot drift apart and publish a provider that depends on a `Core` version that was never released.
- CI runs unit, provider, API and integration tests on .NET 8 and .NET 10.
- Publishing to nuget.org uses Trusted Publishing (OIDC) instead of a stored API key — the workflow exchanges a GitHub identity token for a credential valid one hour, so there is no long-lived secret in the repository. Scoped to the `nuget-release` environment, which makes required reviewers on that environment an actual publish gate.
- Package icon — the DotNetBoost mark, so the NuGet listing shows the project rather than a grey placeholder. The full logo is kept in `assets/` for re-exporting other sizes.
- README documents that the generated endpoints are anonymous unless the settings class carries `[Authorize]`, and that `[Sensitive]` is encryption at rest rather than access control — an unsecured group returns its secrets decrypted. Authorization stays the consuming application's decision; the library supplies the mechanism.
- **Relational engines supported: SQL Server, PostgreSQL and SQLite.** MySQL is not supported in this release — the hand-written Dapper upsert was never valid MySQL (`SELECT ... WHERE NOT EXISTS` with no `FROM` clause) and no test ever executed it. Rather than ship an untested dialect, `DatabaseProvider.MySql` and the MySQL DDL have been removed.
- Integration tests now cover **SQL Server** (Testcontainers) for both the Dapper and EF Core stores, alongside the existing PostgreSQL and MongoDB suites — the SQL Server DDL and T-SQL upsert previously had no execution coverage at all.

### Changed
- Microsoft.Extensions.* and EF Core packages moved from 10.0.6 to 10.0.11 — the floor required by the Aspire 13.5 client integrations.
- The sample API now reads its AES key from `Settings:EncryptionKey` (supplied by the AppHost) instead of generating a throwaway one at startup, so values encrypted in one run stay readable in the next.
- `SettingManager` constructor now requires `IServiceProvider` and `ILogger<SettingManager>` (for validation, change notifications, and structured logging).
- `Setting` model gained `IsEncrypted` and `UpdatedBy` columns (migration required for existing databases).

### Fixed
- **Writes are now per-property and optimistically concurrent.** `SetAsync` persists only the properties that actually changed, and each write is conditional on a `RowVersion` token enforced by every provider (SQL Server, PostgreSQL, SQLite, MongoDB); a lost race throws `SettingConcurrencyException`. Previously every save rewrote the whole group unconditionally, and `RowVersion` was modelled but never used. Across an application-level read-edit-write cycle the revision travels as an HTTP entity tag: GET returns an `ETag`, POST honours `If-Match` and answers `412 Precondition Failed` on a lost race, and `MapSettingsEndpoints(requireIfMatch: true)` makes the header mandatory. Programmatic callers use `GetVersionAsync()` with the new `SetAsync(model, expectedVersion)` overload. The bundled dashboard round-trips the tag and, on a refused save, offers to re-apply your edits on top of the latest values rather than discarding either side's work.
- **AES key rotation no longer loses data silently.** Encrypted values now carry a key-id envelope (`v1:{keyId}:{base64}`), and `UseAesEncryption(primary, retired...)` accepts retired decrypt-only keys, so a rotation can be staged. Values written under the old format are still readable. Separately, a value that cannot be decrypted now throws `SettingDecryptionException` instead of silently leaving the property on its compile-time default — which previously meant a botched rotation left the application running on default credentials. Opt out with `IgnoreDecryptionFailures()`.
- **MongoDB no longer hijacks the application's Mongo client.** `UseMongoDb()` registered `IMongoClient` and `IMongoDatabase` as singletons; because the last registration wins, that silently replaced a client the host had configured itself — Aspire's, for instance, along with its telemetry and resilience settings. Neither type is registered any more: the provider holds its database privately, so the two cannot override one another in either order. A new `UseMongoDb(databaseFactory, createIndexes)` overload lets the store share a client the application already has. **Breaking:** applications that relied on `UseMongoDb()` to register `IMongoClient`/`IMongoDatabase` for their own use must now register them themselves.
- **MongoDB: the unique index is no longer created on every request.** `MongoSettingStore` is registered scoped, so its constructor issued a blocking `createIndex` per resolution. Index creation moved to `MongoSettingStore.EnsureIndexesAsync`, run once at startup by a hosted service (opt out with `UseMongoDb(..., createIndexes: false)`). The constructor now performs no I/O.
- Removed stray broken `using` referencing a nonexistent JS interop type in the Dapper store.
- **Removed `ISettingStore.GroupExistsAsync`.** No code path through `ISettingManager` ever called it — `ExistsAsync` needs a row *count* to compare against the property count, which a boolean cannot answer — so every provider author had to implement a method the engine never invoked. Its name also invited a dangerous misreading: it returns true when *any* row exists, so used as a "is this group configured" guard it passes on a half-saved group and hands back nulls. Use `ExistsAsync(allProperties: true)` for that; it is unaffected. **Breaking** for custom `ISettingStore` implementations, which simply drop the method.
- **Removed the synchronous `Get()` overloads from `ISettingAccessor<T>`.** They were sync-over-async — `GetAsync(...).GetAwaiter().GetResult()` — which parks a thread-pool thread on database I/O; under load that starves the pool for the whole application, not just for settings. An earlier entry claimed this had been fixed; it had not. Rather than paper over it, the methods are gone: `GetAsync` covers every call site, and a value needed inside a synchronous lambda should be read once with `await` beforehand and captured, which is also cheaper than resolving it per element. **Breaking**, and deliberately taken before 1.0 rather than after. A genuinely non-blocking synchronous read — cache-backed, in the shape of `IOptionsMonitor<T>.CurrentValue` — remains open as a feature.
- Fixed O(n²) lookup in `EfCoreSettingStore.UpsertManyAsync`.
- Fixed `EfCoreSettingStore.DeleteGroupAsync` loading all rows into memory before deleting.
- Fixed `Extensions.ConvertFrom` returning `""` instead of a culture-correct value for non-string primitives.
- Fixed case-sensitive setting key lookups causing silent data loss when casing didn't match exactly.
- Fixed duplicate FluentValidation validator registration when `UseFluentValidation` was called with an assembly containing multiple validators for the same type.

## [0.1.0] — Prior release

Initial release with EF Core, Dapper, and MongoDB providers, in-memory caching, and a minimal-API REST layer.
