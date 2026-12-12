# Configuration reference

## `AddSettings()` builder methods

| Method | Package | Description |
|---|---|---|
| `.UseEntityFrameworkCore<TContext>()` | EntityFrameworkCore | Backing store |
| `.UseDapper(factory, migrateSchema)` | Dapper | Backing store |
| `.UseMongoDb(connStr, dbName, createIndexes)` | MongoDb | Backing store, provider-owned client |
| `.UseMongoDb(databaseFactory, createIndexes)` | MongoDb | Backing store, reusing your own `IMongoClient` |
| `.UseCustomCache<TCache>()` | Core | Replace the default cache |
| `.WithCacheDuration(TimeSpan)` | Core | Override the 10-minute default |
| `.SynchronizeThroughDistributedCache(prefix, interval)` | Core | Propagate writes between instances over `IDistributedCache` |
| `.UseChangeSignal<TSignal>(interval)` | Core | Propagate writes over your own transport |
| `.UseAesEncryption(key, retiredKeys...)` | Core | Enable built-in AES-256-GCM encryption; retired keys decrypt only |
| `.IgnoreDecryptionFailures()` | Core | Fall back to defaults instead of throwing when a value will not decrypt |
| `.UseCustomEncryption<TEncryptor>()` | Core | Plug in a custom encryptor |
| `.UseWriteParticipant<TParticipant>()` | Core | Enlist work that commits with every write, or aborts it; Entity Framework Core only |
| `.UseWriteObserver<TObserver>()` | Core | Observe every completed write; several may be registered |
| `.UseLoggingWriteObserver()` | Core | Log one line per write — property names, never values |
| `.UseActorAccessor<TAccessor>()` | Core | Supply who is making the change |
| `.UseHttpContextActor()` | API | Take the actor from the signed-in user of the request |
| `.OnChanged<TSettings, THandler>()` | Core | Register a runtime change handler |
| `.UseProjector<TSettings, TProjector>()` | Core (applied by API) | Reshape a group for `GET` only; never touches the `ETag`. One per group, and declares `GET`'s response type when the projector is typed |
| `.ReplaceProjector<TSettings, TProjector>()` | Core | Override a projector a shared registration already set |
| `.AddGroup<T>(route, configure)` | Core (applied by API) | Declare a group this container serves; once any is declared, only declared groups are mapped. Optional `Policy` / `WritePolicy` |
| `.UseFluentValidation(assembly)` | FluentValidation | Register validators, and publish their rules in the schema |
| `.UseFluentValidation(assembly, validates)` | FluentValidation | As above, registering only validators whose validated type the filter accepts |
| `.UseSchemaContributor<TContributor>()` | Core | Publish extra schema constraints; composes with any already registered |
| `.Build()` | Core | Validate configuration, return `IServiceCollection` |

## `MapSettingsEndpoints()` parameters

| Parameter | Default | Description |
|---|---|---|
| `requireIfMatch` | `false` | Reject a POST without `If-Match` with `428 Precondition Required` |
| `includeDiscovery` | `true` | Also map `GET /api/settings` and `GET /api/settings/{route}/schema` |

## `MapSettingsEndpoints(o => …)` options

Returns the route group every endpoint is mapped in. See [REST API endpoints](rest-api.md#options).

| Option | Default | Description |
|---|---|---|
| `Prefix` | `api/settings` | The base path |
| `RequireIfMatch` | `false` | As the parameter above |
| `IncludeDiscovery` | `true` | As the parameter above |
| `Container` | the application's | The container a copy of the library is registered in; needs `RequestServices` |
| `RequestServices` | `HttpContext.RequestServices` | Where a request's manager, validators, contributors and projectors come from |

