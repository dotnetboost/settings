# REST API endpoints

```bash
dotnet add package DotNetBoost.Settings.API --prerelease
```

```csharp
app.MapSettingsEndpoints();
```

Registers, per `[SettingGroup]` class — or per group declared with
[`AddGroup`](defining-settings.md#declaring-the-groups-a-container-serves), when the container
declares any:

| Method | Route | Description |
|---|---|---|
| `GET`  | `/api/settings/{route}` | Current values, with an `ETag` for the revision |
| `POST` | `/api/settings/{route}` | Validate + persist; honours `If-Match`, `412` on a lost race |
| `GET`  | `/api/settings` | The registered groups — see [Discovery](discovery-endpoints.md) |
| `GET`  | `/api/settings/{route}/schema` | One group's properties, types, defaults and constraints |

All of them carry the OpenAPI tag `Settings`, so they group themselves in Swagger or Scalar
without being wrapped in a `MapGroup("")` purely to hang a tag on.

The last two are the discovery pair, and neither returns a stored value. They are on by default;
`MapSettingsEndpoints(requireIfMatch: false, includeDiscovery: false)` leaves them out.

## Options

The overload that takes options returns the route group every endpoint is mapped in:

```csharp
app.MapSettingsEndpoints(o =>
{
    o.Prefix           = "api/settings";   // the default
    o.RequireIfMatch   = true;             // a POST without If-Match gets 428
    o.IncludeDiscovery = true;             // the default
})
.RequireAuthorization("SettingsAdmin");    // every group, and the list
```

| Option | Default | |
|---|---|---|
| `Prefix` | `api/settings` | The base path. |
| `RequireIfMatch` | `false` | As the `requireIfMatch` parameter. |
| `IncludeDiscovery` | `true` | As the `includeDiscovery` parameter. |
| `Container` | the application's | The container a copy of the library is registered in, read at map time for its declared groups and projection types. Needs `RequestServices`. |
| `RequestServices` | `HttpContext.RequestServices` | Where a request's `ISettingManager`, validators, schema contributors and projectors come from. |

`MapSettingsEndpoints()` and `MapSettingsEndpoints(requireIfMatch, includeDiscovery)` still map
exactly what they did.

**Endpoint names.** Under the default prefix the names are `ListSettingGroups`,
`Get{Class}`, `Update{Class}` and `Schema{Class}`, as before. Under any other prefix they are
scoped by it — `api/admin/settings` gives `ApiAdminSettingsGet{Class}` — so two mappings in one
application cannot collide.

### A second copy of the library, over HTTP

An application can run two copies of the library: its own, in the application's container, and
another bound to a second database, in a second `IServiceCollection` it builds itself. Declare the
second copy's groups beside its store, and map it with `Container` and `RequestServices`:

```csharp
var second = new ServiceCollection();
second.AddDbContext<ReportingDbContext>(/* … */);
second.AddSettings()
    .UseEntityFrameworkCore<ReportingDbContext>()
    .AddGroup<RetentionSettings>("retention")
    .AddGroup<ExportSettings>("exports", g => g.WritePolicy = "exports.manage")
    .UseFluentValidation(typeof(RetentionSettings).Assembly,
        validates: t => t == typeof(RetentionSettings) || t == typeof(ExportSettings))
    .Build();
var secondRoot = second.BuildServiceProvider();

// One scope of the second container per request, disposed with the request's own scope.
builder.Services.AddScoped(_ => new ReportingScope(secondRoot.CreateScope()));

app.MapSettingsEndpoints();                                   // the application's own copy

app.MapSettingsEndpoints(o =>
    {
        o.Prefix          = "api/reporting/settings";
        o.Container       = secondRoot;
        o.RequestServices = http => http.RequestServices.GetRequiredService<ReportingScope>().Services;
    })
    .RequireAuthorization("admin");
```

```csharp
public sealed class ReportingScope(IServiceScope scope) : IDisposable
{
    public IServiceProvider Services => scope.ServiceProvider;
    public void Dispose() => scope.Dispose();
}
```

Each mapping serves its own container's groups from its own store. `Container` without
`RequestServices` throws at map time: that container's groups served through the application's
`ISettingManager` would read the wrong store.

If both copies synchronise through one `IDistributedCache`, give them
[different key prefixes](caching.md#two-copies-of-the-library-sharing-one-cache).

> There is no `/audit` endpoint. Auditing is not built in — see
> [Write notifications](write-notifications.md) for the hook that replaced it.

## Reshaping what GET returns

`GET` serves the stored values. When the representation your UI needs is not the representation
you store — a display name in the request's language, an image id resolved to a URL, a field
masked for display — register an `ISettingProjector<T>`:

```csharp
public sealed class BrandingProjector(ITranslator translator) : ISettingProjector<BrandingSettings>
{
    public async Task<object> ProjectAsync(BrandingSettings group, CancellationToken ct = default)
        => new
        {
            StoreName = await translator.ForCurrentRequestAsync(group.StoreName, ct),
            group.PrimaryColor
        };
}
```

```csharp
builder.Services.AddSettings()
    .UseEntityFrameworkCore<AppDbContext>()
    .UseProjector<BrandingSettings, BrandingProjector>()
    .Build();
```

**One projector per group.** They do not compose: `ProjectAsync` takes the *group*, so a second
projector has nowhere to receive the first's output. Registering two is rejected by `Build()`
rather than silently letting the last one win — a group that needs both translations and media
wants one projector doing the join. To override a projector a shared registration already set,
call `.ReplaceProjector<TSettings, TProjector>()`.

Projectors are registered scoped, so they can depend on anything else in the request scope.
Four rules make this safe to have:

- **Read path only.** `POST` never consults a projector, so it cannot influence what is stored.
  The projected shape is an output shape; it is not something you can post back.
- **Never applied to the `ETag`.** The tag keeps describing the stored revision. A tag derived
  from projected output would move with the request's language, and `If-Match` would stop
  protecting anything.
- **No projector registered is the previous behaviour, byte for byte.**
- **A projector that throws fails the request** — deliberately unlike
  [`ISettingChangedHandler<T>` and `ISettingWriteObserver`](write-notifications.md#failure-policy),
  whose exceptions are logged and swallowed. A failed notification must not break a write that
  has already committed; a failed projection means the response would be wrong, and a wrong
  response must not be hidden.

Programmatic reads are unaffected: `For<T>().GetAsync()` always returns the stored group.

### Letting the document describe the projection

`ISettingProjector<T>` returns `object`, so `GET` can only declare the stored group as its 200
response — wrong for every projected group. Name the type instead, and the generated document
describes it:

```csharp
public sealed record BrandingView(string StoreName, string PrimaryColor);

public sealed class BrandingProjector(ITranslator translator)
    : ISettingProjector<BrandingSettings, BrandingView>
{
    public async Task<BrandingView> ProjectAsync(BrandingSettings group, CancellationToken ct = default)
        => new(await translator.ForCurrentRequestAsync(group.StoreName, ct), group.PrimaryColor);
}
```

Registration is unchanged — `.UseProjector<BrandingSettings, BrandingProjector>()` — and so is
the response body. This documents what you already return; it does not change it.

The type goes on the projector rather than as a third argument to `UseProjector` so the compiler
checks it. A `UseProjector<TSettings, TProjector, TProjection>()` would be a promise the author
could get wrong, and catching that would need a runtime check.

`ISettingProjector<T>` keeps working and keeps declaring the group, so nothing has to change.
`POST` still accepts the stored group either way: advertising the projection as a request body
would promise a write the API refuses.

## Securing the endpoints

**The generated endpoints are anonymous by default.** The library deliberately does not impose an
authorization policy — who may read and write your settings is your application's decision, not
this package's. It gives you the mechanism; you choose the policy.

Apply `[Authorize]` to the settings class and it covers every endpoint for that group:

```csharp
[SettingGroup("payment", Name = "PaymentSettings")]
[Authorize(Roles = "Admin")]                    // or [Authorize(Policy = "SettingsAdmin")]
public class PaymentSettings
{
    [Sensitive]
    public string ApiKey { get; set; } = string.Empty;
}
```

> **Do this before exposing a group that holds `[Sensitive]` properties.**
> `GET` returns the settings object as your application sees it, which means secrets come back
> **decrypted** — that is what makes an editable admin UI possible. `[Sensitive]` encrypts values
> *at rest*: it protects a database dump, a backup, or a DBA with table access. It does not
> protect the API, which holds the key and decrypts on read. Without `[Authorize]`, a single
> unauthenticated `GET` returns every secret in the group in plaintext.

Standard ASP.NET Core authorization applies, so anything that works elsewhere works here —
roles, policies, schemes:

```csharp
[Authorize(AuthenticationSchemes = "Bearer", Policy = "SettingsAdmin")]
```

Remember that authorization is per class. Adding a new `[SettingGroup]` starts it anonymous, so
the attribute is worth adding at the same time as the class rather than afterwards.

### Three layers, all of which must pass

1. **The returned route group.** `MapSettingsEndpoints(o => …).RequireAuthorization("admin")`
   covers every group and the group list. The simplest way to secure everything at once.
2. **`[Authorize]` on the class**, as above.
3. **A declared group's policies**, for a group declared with `AddGroup`:

   ```csharp
   .AddGroup<PaymentSettings>("payment", g =>
   {
       g.Policy      = "payments.read";     // every route of the group
       g.WritePolicy = "payments.manage";   // the POST alone, on top of Policy
   })
   ```

   `Policy` is what `[Authorize(Policy = …)]` says, for a class you would rather not decorate.
   Alongside the attribute it adds to it: ASP.NET Core requires every policy an endpoint carries,
   so a declaration can tighten the attribute, never loosen it. `WritePolicy` is what the
   attribute cannot say — a different rule for writing than for reading.

Both policies are optional. Most applications need neither: a policy on the route group covers
every group.

The group list reports `requiresAuthorization: true` for a group that any of the three layers
protects — including a policy on any route group the endpoints are mapped inside, not only the
one `MapSettingsEndpoints` returns.

> The [`samples/SampleApp`](../samples/SampleApp) settings classes carry no `[Authorize]` on
> purpose — the sample is a showcase of the library's features and runs without an identity
> provider. Do not copy that part into a real application.

