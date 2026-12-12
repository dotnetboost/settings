# Limitations

What the library does not do, or does with a catch. Each entry links to the page that explains
it; this page exists so the holes are in one place rather than discovered one at a time.

## Endpoints

- **The generated endpoints are anonymous by default**, and `GET` returns `[Sensitive]` values
  decrypted. Put `[Authorize]` on the class, a policy on a declared group, or a policy on the
  route group `MapSettingsEndpoints(o => …)` returns. See
  [Securing the endpoints](rest-api.md#securing-the-endpoints).
- **With no group declared, the endpoints map every `[SettingGroup]` class in the assemblies
  loaded when `MapSettingsEndpoints` runs.** An assembly that loads later is not scanned, and a
  class meant for another copy of the library is mapped over the wrong store if it carries the
  attribute. Declare the groups with
  [`AddGroup`](defining-settings.md#declaring-the-groups-a-container-serves) to map exactly
  those.
- **The group list is anonymous** unless the route group carries a policy. It reveals routes and
  persistence keys, never values. See [Discovery](discovery-endpoints.md#get-apisettings).
- **`SettingWrite.Route` is the `[SettingGroup]` route.** For a group declared with `AddGroup`
  under another route, or with no attribute at all, it is the attribute's route or the
  persistence key, not the route the endpoint is served under.

## Values

- **A property cannot be cleared by assigning `null`.** A null property is skipped, not stored.
  `ClearAsync` removes a whole group's rows. See [Reading and writing](reading-and-writing.md).
- **`[SettingDefault]` is applied when a group is read, not by `new T()`.** Saving a freshly
  constructed instance stores the initialiser's value over the attribute's default, and that is
  reported as a change. Give the property the same initialiser as its attribute.
- **A value that cannot be decrypted throws** unless `IgnoreDecryptionFailures()` is set. See
  [Encryption](encryption.md).

## Write notifications

- **Write participants need the Entity Framework Core provider.** Dapper and MongoDB cannot
  commit enlisted work with the write, so `Build()` refuses a participant for them. See
  [Write notifications](write-notifications.md#which-providers-accept-participants).
- **A clear lists the rows it read just before deleting.** A row written between that read and
  the delete is deleted without being listed.
- **Change handlers and write observers run in the process that made the write.** Other
  instances notice the new value through the change signal; their handlers do not run. See
  [Caching](caching.md#running-on-more-than-one-instance).

## Caching and several instances

- **Without a change signal, another instance serves an old value for up to `CacheDuration`**
  (ten minutes by default). With `SynchronizeThroughDistributedCache()` the bound is
  `ChangeCheckInterval`, five seconds by default — not zero. See
  [Caching](caching.md#running-on-more-than-one-instance).
- **Two copies of the library sharing one `IDistributedCache` need different key prefixes.**
  With the same prefix, a save in one copy signals the other copy's group of the same name, which
  reloads for nothing. See
  [Caching](caching.md#two-copies-of-the-library-sharing-one-cache).
