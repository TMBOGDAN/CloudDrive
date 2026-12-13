# CloudDrive — architecture specification

**Status:** design baseline; implementation and remaining release gates are tracked in [IMPLEMENTATION_STATUS.md](IMPLEMENTATION_STATUS.md).  
**Review date:** 10 December 2026.  
**Audience:** a professional .NET developer implementing a realistic portfolio project.  
**Scope:** personal drives, authenticated collaboration and revocable sharing; one logical deployment with an API and background worker. Desktop synchronization is a future client, not part of this implementation.

## 1. Project overview

CloudDrive stores metadata and authorization state in PostgreSQL and immutable file content in private S3-compatible object storage. React provides a desktop-style explorer. An ASP.NET Core API owns all business decisions. A separately scalable .NET Worker performs verification, previews and cleanup against the same application modules and database.

Use a **modular monolith with Clean Architecture dependency direction**. Business modules have explicit ownership and contracts, but share one database and one release train. API and Worker are two process roles of this application, not independently owned microservices. Start with one instance of each. Add capacity after measurement.

The central invariant is: **a downloadable version must reference a verified, available immutable object, and the request must have current authorization to its file and ancestors**. A successful multipart upload alone does not publish a file.

### Product boundaries and defaults

| Area | Initial decision |
| --- | --- |
| Tenancy | One personal drive per user; a shared item remains owned and billed to its source drive. Team drives are deferred. |
| Ownership | Ownership does not transfer on move or share. Copying into another authorized drive creates new ownership and consumes its quota. |
| Collaboration | Registered users receive explicit resource grants. No groups or organization inheritance in v1. |
| Public links | Read-only bearer links, optional expiry, explicitly revocable. No anonymous uploads. |
| Private links | Require login and an allowlisted recipient; possession alone gives no access. |
| History | Immutable file versions, retained until explicit deletion or configured retention expiry. |
| Recycle Bin | 30-day default retention; retained versions and trashed files still consume quota. |
| Quota | 20 GiB default personal quota, configurable; large-file tests use an appropriately larger quota. |
| File limit | 100 GiB default, configurable up to the tested provider/policy limit. Files above 10 GB are a required test case. |
| Uploads | Direct presigned multipart upload is the main path; API streaming of individual parts is the fallback. |
| Deployment | Docker Compose for development and a single-host demonstration; managed/HA backing services for production. |

### Technology baseline

These are compatible release **lines**, not claims that an untested set of exact patches is already locked. Milestone 0 must resolve exact supported security patches, run the dependency compatibility spike, commit lockfiles and image digests, and record them in `docs/versions.md`. Do not deploy floating `latest` tags or prereleases.

| Component | Selected baseline | Compatibility and selection rationale |
| --- | --- | --- |
| Runtime and language | .NET 10 LTS; C# 14 | Mature LTS baseline; ASP.NET Core, Identity, SignalR and Worker use the same major. |
| Data access | EF Core 10.x; Npgsql EF provider 10.x | Align provider and EF majors; explicitly target PostgreSQL 17 in provider configuration. |
| Database | PostgreSQL 17, current supported patch | Supported, established release with recursive CTEs, partial indexes, JSONB and transactional constraints. |
| Object API client | AWS SDK for .NET S3 v4 | S3 multipart, presigning and range reads behind a narrow storage port. Validate every used operation against MinIO. |
| Object storage | Required MinIO, reproducible pinned development image | Community maintenance caveat below; production needs a supported distribution or an accepted replacement decision. |
| Cache | Redis 8, supported security-patched minor | Cache and SignalR backplane; never authoritative for quotas, jobs or refresh sessions. |
| Frontend | React 19.x stable, TypeScript stable 5.9+ compatible with chosen toolchain | Client-rendered SPA; no React Server Components dependency. Resolve exact React patch at milestone 0. |
| Build and styling | Vite 8 supported minor; Tailwind CSS 4 | Use the official React and Tailwind Vite plugins; CSS-first Tailwind configuration. |
| Node | Node 24 LTS, current patch | Build/CI toolchain only; verify package engine requirements together. |
| Frontend state | TanStack Query 5; React Router 7; Zustand 5 | Server cache, routing and ephemeral UI state have distinct owners. |
| API description | ASP.NET Core built-in OpenAPI; supported compatible UI package | Publish a versioned specification; generation is a CI artifact. |
| Supporting .NET libraries | StackExchange.Redis 2.x; Serilog ASP.NET integration matching .NET 10; OpenTelemetry stable 1.x | Freeze exact versions after restore/build and instrumentation validation. |
| Tests | xUnit v3; Testcontainers for .NET 4.x; compatible ASP.NET testing package 10.x | Real PostgreSQL, Redis and generic MinIO containers; version selection validated in the spike. |
| Web tests | Vitest, Testing Library and Playwright stable compatible releases | Pin via npm lockfile; test Chromium, Firefox and WebKit workflows. |
| Proxy | Maintained Nginx stable release | TLS, static app routing, streaming proxy and WebSocket support. |

.NET 10 is an LTS release; the Npgsql 10 provider is released and supports EF 10. PostgreSQL 17 remains supported through 2029. See [Microsoft support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core), [Npgsql 10 notes](https://www.npgsql.org/efcore/release-notes/10.0.html), and [PostgreSQL version policy](https://www.postgresql.org/support/versioning/). Vite 8 has a stable release and a moving supported-minor policy; verify the selected patch against [Vite releases](https://v8.vite.dev/releases) and [the Vite 8 announcement](https://vite.dev/blog/announcing-vite8). React's [official blog](https://react.dev/blog) and [Tailwind upgrade guidance](https://tailwindcss.com/docs/upgrade-guide) establish the frontend release families.

**MinIO production constraint:** the community repository is archived and describes source-only distribution. MinIO's vendor states its open-source products are no longer maintained. Retain MinIO for the requested portfolio environment using a reviewed source commit and reproducible, scanned internal image. Do not describe that image as a maintained production dependency. A supported commercial distribution with verified S3 behavior, or a separately accepted S3 provider replacement, is a production release gate. This is a material mismatch between the requested stack and a fully supported production baseline, not a reason to silently change the requested technology. See [MinIO repository](https://github.com/minio/minio), [vendor maintenance statement](https://www.min.io/legal), and ADR-014.

## 2. Functional and non-functional requirements

### Functional requirements and acceptance

| ID | Requirement | Observable acceptance |
| --- | --- | --- |
| F01 | Registration, login, refresh, logout and account recovery | Verified account signs in; expired/reused refresh tokens fail; recovery does not disclose account existence. |
| F02 | Profile and settings | User can update display name, timezone and theme preference; cannot change identity or quota through profile DTOs. |
| F03 | Upload, download and progress | A file above 10 GB uploads without full buffering, resumes after a browser restart and downloads byte-identically. |
| F04 | Hierarchy | Create, rename and navigate nested folders; duplicate sibling names, cycles and excessive depth are rejected. |
| F05 | Move and copy | Moves preserve identity/history; copies create independent entries and correct logical quota charges. |
| F06 | Public/private sharing and permissions | Expiry, revocation and recipient checks apply to content, previews, listings, history and range requests. |
| F07 | Versions | Replace content without overwriting prior objects; restore an old version with a new revision and immutable history. |
| F08 | Trash and recovery | Trash hides the whole subtree; restore respects name conflicts; purge eventually deletes unreferenced objects. |
| F09 | Quotas and integrity | Concurrent reservations cannot exceed quota; server computes SHA-256; same-owner duplicates can reuse verified content. |
| F10 | Metadata, search and previews | Search is permission-filtered and paginated; safe previews are asynchronous and do not execute uploaded content. |
| F11 | Notifications and activity | Persisted notification feed survives a missed SignalR message; authorized activity is readable by cursor. |
| F12 | Audit | Security and mutation events have actor, time, target and correlation ID; secrets never enter audit data. |
| F13 | Future desktop support | Stable IDs, revisions, range downloads, resumable sessions, idempotency and an ordered change feed exist before desktop implementation. |

### Proposed engineering targets

Targets must be measured on a documented reference environment; they are not achieved benchmarks or contractual promises.

| Concern | Initial target and measurement |
| --- | --- |
| Metadata latency | p95 below 250 ms and p99 below 750 ms for paginated list/get on 1 million metadata rows, with 100 active sessions and local backing services. Report cold and warm cache results. |
| Transfer size | Regular scheduled test at 12 GiB; release test at configured 100 GiB limit. Verify boundary, rejection above limit and zero-length files. |
| Memory | API transfer-path RSS increase below 32 MiB for one proxied upload stream, and below 256 MiB at 16 concurrent part streams above an idle baseline. Document SDK buffering and backpressure. |
| Concurrency | 100 metadata sessions and 25 direct-upload sessions at the initial load profile. Object storage/network capacity determines throughput; do not infer it from API latency. |
| Integrity | Every published version has a server-computed SHA-256 and exact verified length. No current version references missing/unknown content. |
| Isolation | No unauthorized reads/writes through IDs, search, trash, versions, jobs, shares or cached responses. |
| Availability | 99.9% monthly service objective only for an HA deployment; single-host Compose provides no HA guarantee. |
| Recovery | Proposed production RPO 15 minutes and RTO 4 hours for a defined deployment; demonstrate restore drills before committing to these targets. |
| Observability | Every API request and background job has a correlation/trace ID; alert on queue age, verification backlog and storage drift. |
| Maintainability | Compiler-enforced layer references, architecture tests for module boundaries, consistent contracts, migration review and focused ADRs. |
| Accessibility | Keyboard navigation, visible focus, labeled dialogs, readable contrast and reduced-motion support; target WCAG 2.2 AA workflows. |

All sizes are integer bytes in APIs and `bigint` in PostgreSQL. GiB means 2^30 bytes; display units do not change accounting. Use UTC `timestamptz` for instants. Clients display local time. File names are display data, never storage paths.

## 3. High-level System Design diagram

```mermaid
flowchart LR
    Browser[React SPA]
    Desktop[Future desktop client]
    Proxy[Nginx TLS edge]
    Api[ASP.NET Core API]
    Worker[.NET Worker]
    Pg[(PostgreSQL metadata and durable work)]
    S3[(Private MinIO object storage)]
    Redis[(Redis cache and SignalR backplane)]
    Telemetry[OpenTelemetry collector and log backend]
    Browser -->|HTTPS REST and SignalR| Proxy
    Desktop -.->|Same versioned API| Proxy
    Proxy --> Api
    Api --> Pg
    Api -->|Create multipart and presign| S3
    Browser -->|Signed HTTPS UploadPart| S3
    Api -->|Authorized streaming downloads| S3
    Worker --> Pg
    Worker -->|Verify preview and garbage collect| S3
    Api --> Redis
    Api --> Telemetry
    Worker --> Telemetry
```

Control and authorization go through the API. Only a narrowly scoped, short-lived multipart upload capability goes directly to object storage. Downloads initially stream through the API for immediate permission checks, range handling and trustworthy audit context. A later optional presigned download path trades API bandwidth for a documented revocation window.

## 4. Backend architecture diagram

```mermaid
flowchart TB
    subgraph Hosts[Composition roots]
        Api[API presentation controllers middleware hubs]
        Worker[Worker job handlers]
        Migrator[One-shot migration host]
    end
    subgraph Core[Framework-independent business logic]
        App[Application modules commands queries policies and ports]
        Domain[Domain modules entities invariants and value objects]
        App --> Domain
    end
    Infra[Infrastructure EF Identity S3 Redis telemetry]
    Api --> App
    Worker --> App
    Api -->|DI registration only| Infra
    Worker -->|DI registration only| Infra
    Migrator --> Infra
    Infra --> App
    Infra --> Domain
    Infra --> Pg[(PostgreSQL)]
    Infra --> S3[(MinIO)]
    Infra --> Redis[(Redis)]
```

**Physical structure:** four principal layer projects, with the same ten module namespaces inside each appropriate layer. Two hosts and a migration tool compose them. This avoids forty tiny projects while enforcing `Domain <- Application <- Infrastructure/Presentation` using project references. Architecture tests enforce module visibility and approved cross-module dependencies. If separate assembly isolation later proves useful, extract selected modules without changing the domain model.

**Business structure:** modules own entities, workflows and tables. Shared physical deployment does not authorize arbitrary cross-module writes. Cross-module application ports expose identifiers, facts or explicit operations, not `IQueryable`, EF entities or mutable navigation properties. All writes still use one database transaction where an invariant spans modules.

Use use-case handlers such as `InitiateUploadHandler`, `MoveEntryHandler` and `ListFolderHandler`, invoked directly through DI. This is lightweight CQRS: separate command and query code with one relational database. A mediator framework and separate read database are unnecessary initially. Use EF Core as unit of work; do not wrap it in a generic repository. Narrow ports exist at concrete seams, such as object storage, time, identity, authorization and transactional use-case persistence.

The API host supplies ASP.NET resource authorization handlers. They call the Permissions module with a resource descriptor obtained through the file-tree read port. Domain methods do not depend on Identity, HTTP claims, EF or Redis. Authorization is enforced again in mutation queries/transactions to close check/use races.

## 5. Frontend architecture diagram

```mermaid
flowchart TB
    Router[React Router routes and layouts]
    Pages[Pages compose features]
    Features[Auth explorer uploads shares versions trash settings notifications]
    UI[Shared accessible components]
    Queries[TanStack Query server state]
    Store[Zustand ephemeral UI state]
    Services[Typed API client upload engine and realtime adapter]
    Http[REST OpenAPI contracts]
    Hub[SignalR invalidation events]
    Router --> Pages
    Pages --> Features
    Features --> UI
    Features --> Queries
    Features --> Store
    Queries --> Services
    Features -->|Transfer progress| Services
    Services --> Http
    Hub -->|Invalidate relevant queries| Queries
```

TanStack Query owns entries, versions, notifications, quota usage and profile data. Zustand owns selection, open dialogs, sidebar state, view mode and transfer UI descriptors. Avoid copying API collections into Zustand. URL search parameters own folder location, search, filters and sort so links are shareable and browser navigation works.

Keep the access token in memory; the refresh token is an HttpOnly cookie. A single-flight refresh mechanism handles concurrent 401 responses, retries once, and clears cached user data on session loss or account switch. Never persist bearer tokens in localStorage. Persist only non-sensitive theme/view preferences there.

The upload engine slices `File` objects lazily and uses XHR per part for reliable upload progress. Four parallel parts per file and two active files are initial browser defaults, with a global request budget. A Web Worker may calculate an optional incremental client checksum; the server remains the integrity authority. IndexedDB stores upload/session descriptors and acknowledged part numbers, not file bodies or tokens. After a reload, the user may need to reselect the same file; persistent file handles are optional and permission-dependent. Verify size and client fingerprint before resuming; mixed/wrong content must fail server integrity validation when an expected hash is provided.

Explorer layout: left navigation for My Drive, Shared, Recent and Trash; top search/action bar; breadcrumbs; virtualized list or grid; storage meter; transfer drawer; notification center. Include drag/drop with folder-target feedback, context menus with keyboard equivalents, previews, sharing and version dialogs, settings and a storage dashboard. Use CSS theme tokens with light/dark/system options. Each feature has loading, empty, retry and permission-denied states. No optimistic upload publication: show a processing item until verification succeeds. A backend capability response controls available actions, while the backend independently authorizes every action.

## 6. Complete Backend folder structure

This is the planned folder inventory, not generated application code. Feature handler files follow the examples shown; each folder contains only relevant code, and modules without rich domain behavior do not gain artificial aggregates.

```text
backend/
  CloudDrive.sln
  global.json
  Directory.Build.props
  Directory.Packages.props
  NuGet.config
  src/
    CloudDrive.Domain/
      CloudDrive.Domain.csproj
      Common/
        Entity.cs
        DomainException.cs
        ResourceId.cs
      Modules/
        Identity/              # Framework-independent session policy only
        Users/                 # UserProfile, UserPreferences
        Files/                 # Entry, EntryKind, FileName, FileMetadata
        Folders/               # Tree policy: root, depth and cycle rules
        Storage/               # Drive, StoredObject, UploadSession, UploadPart
        Sharing/               # ShareLink, ShareRecipient
        Permissions/           # ResourceGrant, PermissionLevel
        Versioning/            # FileVersion, retention rules
        Notifications/         # Notification
        Audit/                 # AuditEvent, redaction rules
    CloudDrive.Application/
      CloudDrive.Application.csproj
      Common/
        Abstractions/          # IClock, ICurrentActor, IUnitOfWork
        Pagination/            # Cursor codecs and paged results
        Validation/            # Shared scalar validation
        Errors/                # Typed errors, no HTTP dependencies
        Transactions/          # Retry classification and invariant boundaries
      Modules/
        Identity/
          Commands/            # Register, Login, Refresh, RevokeSession, ResetPassword
          Queries/             # ListSessions
          Contracts/           # IIdentityService, auth results
        Users/
          Commands/            # UpdateProfile, UpdatePreferences
          Queries/             # GetCurrentUser
          Contracts/
        Files/
          Commands/            # RenameEntry, MoveEntry, CopyFile, TrashEntry, RestoreEntry
          Queries/             # GetEntry, SearchEntries, ListActivity, GetChanges
          Contracts/           # IEntryReadPort, entry DTOs and capability facts
        Folders/
          Commands/            # CreateFolder, PurgeSubtree
          Queries/             # ListChildren, GetAncestors
          Contracts/
        Storage/
          Commands/            # InitiateUpload, CompleteUpload, AbortUpload
          Queries/             # GetUpload, GetUsage, OpenDownload
          Contracts/           # IObjectStorage, IQuotaLedger, upload DTOs
          Policies/            # Part layout, MIME policy and upload limits
        Sharing/
          Commands/            # CreateShare, RevokeShare, ReplaceRecipients
          Queries/             # ResolveShare, ListShares
          Contracts/
        Permissions/
          Commands/            # SetGrant, RevokeGrant
          Queries/             # EvaluateAccess, ListGrants, ListSharedEntries
          Contracts/           # IResourceAccessEvaluator, AccessDecision
        Versioning/
          Commands/            # RestoreVersion, DeleteHistoricalVersion
          Queries/             # ListVersions
          Contracts/
        Notifications/
          Commands/            # MarkRead
          Queries/             # ListNotifications
          Contracts/           # Notification event envelopes
        Audit/
          Commands/            # AppendAuditEvent via transaction context
          Queries/             # ReadOwnActivity, ReadAdministrativeAudit
          Contracts/
      Background/
        VerifyUploadHandler.cs
        GeneratePreviewHandler.cs
        PurgeEntryHandler.cs
        ReconcileObjectsHandler.cs
        DispatchNotificationHandler.cs
        JobContracts.cs
    CloudDrive.Infrastructure/
      CloudDrive.Infrastructure.csproj
      DependencyInjection.cs
      Persistence/
        AppDbContext.cs
        AppDbContextFactory.cs
        Migrations/
        Transactions/
        Modules/
          Identity/            # IdentityUser<Guid>, refresh families, Identity mappings
          Users/               # Profile configurations and queries
          Files/               # Entry mapping, tree queries, metadata repositories
          Folders/             # Hierarchy locks and recursive SQL
          Storage/             # Quota, objects, sessions and parts mappings
          Sharing/             # Share and recipient mappings
          Permissions/         # Grants and authorized read predicates
          Versioning/          # Version and pointer constraints
          Notifications/       # Feed queries and mappings
          Audit/               # Append-only mappings and partition maintenance
      Identity/                # Identity services, JWT issuance, cookie/session helpers
      ObjectStorage/           # S3 adapter, presigner, range streams
      Caching/                 # Redis adapters, key namespace and invalidation
      Background/              # PostgreSQL queue, outbox leases, reconciliation
      FileProcessing/          # Streaming hashing, scanner port adapter, thumbnails
      Observability/           # Serilog, OpenTelemetry, metrics and redaction
      Messaging/               # Email adapter and notification transport contracts
      Security/                # Signing key provider, token hashing, secret adapters
      Health/                  # Dependency probes
    CloudDrive.Api/
      CloudDrive.Api.csproj
      Program.cs
      appsettings.json
      appsettings.Development.json
      Modules/
        Identity/              # Auth endpoints and transport DTO validation
        Users/
        Files/
        Folders/
        Storage/               # Sessions, parts, download and preview endpoints
        Sharing/
        Permissions/
        Versioning/
        Notifications/
        Audit/
      Authorization/           # Resource policies and API authorization handlers
      Middleware/              # Problem Details, correlation, security headers
      Realtime/                # NotificationHub and RealtimeOutboxDispatcher
      OpenApi/                 # v1 schema, examples and security configuration
      Configuration/           # Validated options and rate limit policies
    CloudDrive.Worker/
      CloudDrive.Worker.csproj
      Program.cs
      Services/                # Job runner and periodic sweep schedulers
      Configuration/           # Queue limits, leases and shutdown options
      appsettings.json
    CloudDrive.Migrator/
      CloudDrive.Migrator.csproj
      Program.cs
  tests/
    CloudDrive.Domain.Tests/    # Pure domain invariants
    CloudDrive.Application.Tests/
    CloudDrive.Architecture.Tests/
    CloudDrive.Integration.Tests/
      Fixtures/                # PostgreSQL, Redis and generic MinIO containers
      Persistence/
      ObjectStorage/
      Background/
    CloudDrive.Api.Tests/
      Authentication/
      Authorization/
      Uploads/
      Concurrency/
      Contracts/
    CloudDrive.Performance.Tests/
      Streaming/
      LargeFiles/
      Metadata/
  tools/
    backup/                    # Runbooks/scripts introduced during implementation
    recovery/
```

API and Worker reference Application and Infrastructure; Infrastructure references Application and Domain; Application references Domain. Migrator references Infrastructure. Domain references no other application project. API endpoints do not directly manipulate `AppDbContext`. Infrastructure owns a single EF model and migration history; no module independently runs migrations.

## 7. Complete Frontend folder structure

```text
frontend/
  package.json
  package-lock.json
  index.html
  vite.config.ts
  tsconfig.json
  tsconfig.app.json
  tsconfig.node.json
  eslint.config.js
  vitest.config.ts
  playwright.config.ts
  public/
    icons/
  src/
    main.tsx
    app/
      App.tsx
      providers/               # QueryClient, theme and authentication bootstrap
      routing/
        router.tsx
        ProtectedRoute.tsx
        RouteErrorBoundary.tsx
      config/                  # Public environment options; no secrets
      layouts/
        AuthLayout.tsx
        ExplorerLayout.tsx
    pages/
      LoginPage.tsx
      RegisterPage.tsx
      RecoveryPage.tsx
      ExplorerPage.tsx
      SharedPage.tsx
      PublicSharePage.tsx
      RecentPage.tsx
      TrashPage.tsx
      StoragePage.tsx
      SettingsPage.tsx
      NotFoundPage.tsx
    features/
      auth/
        api/
        components/
        hooks/
        types/
      explorer/
        api/
        components/            # Breadcrumbs, file grid/list, toolbar, context menu
        hooks/
        types/
      uploads/
        api/
        components/            # Dropzone, progress rows, transfer drawer
        engine/                # Part scheduler, retries, cancellation and resume
        hooks/
        workers/               # Optional incremental client hashing
        persistence/           # IndexedDB descriptors
        types/
      previews/
        api/
        components/
        hooks/
        types/
      sharing/
        api/
        components/            # Share dialog, recipient and permission controls
        hooks/
        types/
      versions/
        api/
        components/
        hooks/
        types/
      trash/
        api/
        components/
        hooks/
        types/
      storage/
        api/
        components/
        hooks/
        types/
      settings/
        api/
        components/
        hooks/
        types/
      notifications/
        api/
        components/
        hooks/
        types/
    components/
      ui/                      # Buttons, dialogs, menu, table and skeleton primitives
      feedback/                # EmptyState, ErrorPanel and accessible toast region
      files/                   # File icon and formatted size; no server fetching
    hooks/                     # Shared media-query and keyboard hooks
    services/
      http/                    # Typed fetch client, single-flight refresh, Problem parser
      realtime/                # SignalR connection, reconnect and invalidation mapping
      generated/               # Generated OpenAPI types; no handwritten duplication
    stores/
      explorerUiStore.ts
      transferUiStore.ts
      preferencesStore.ts
    types/                     # Shared UI types only
    utils/                     # Size/date formatting and safe name presentation
    styles/
      app.css
      tokens.css
    test/
      setup.ts
      handlers.ts              # Mock Service Worker HTTP fixtures
  e2e/
    auth.spec.ts
    explorer.spec.ts
    sharing.spec.ts
    resumable-upload.spec.ts
    trash-and-restore.spec.ts
    accessibility.spec.ts
```

Feature APIs expose query keys and mutation functions; shared services implement HTTP mechanics. Features import another feature only through a small public export, not its internal components/stores. Cache keys include authenticated user ID, resource ID and relevant query parameters. Clear all private caches on logout. SignalR messages invalidate rather than becoming an alternative database in client memory. Previews and downloads use authenticated fetch/streaming or dedicated capability paths, not bearer tokens in regular page URLs.

## 8. Module responsibilities and dependencies

| Module | Owns | Approved collaborators and constraints |
| --- | --- | --- |
| Identity | Credentials via ASP.NET Identity, JWT issuance, refresh token families and recovery | Users bootstrap and Storage drive provisioning in the registration transaction. Never exposes password hashes. |
| Users | Profile, preferences and account status | Identity for verified identity facts; other modules consume user ID and status only. |
| File Management | Entry identity, names, current version pointer, metadata, move/copy/trash commands and change feed | Folder policy, Permissions evaluation, Versioning operations and Storage transactions. Owns the canonical unified `entries` table. |
| Folder Management | Root/depth/cycle policies, child/ancestor queries, hierarchy command orchestration | Calls File Management's tree port; does not create a second folder table or duplicate entry ownership. |
| Storage | Drive quota, objects, upload sessions, multipart state, download streams and physical garbage collection | Versioning publishes references; Permissions authorizes the target. Implements object-store consistency protocol. |
| Sharing | Bearer/private links, recipient lists, expiry and revocation | Permissions provides allowed capabilities; File Management supplies resource/ancestor facts. |
| Permissions | Registered-user grants, effective capabilities, resource authorization predicates | Consumes read-only resource facts. No circular calls back into protected handlers. |
| File Versioning | Immutable versions, retention, restoring history | Coordinates Storage quota/object references and File Management's current pointer in one transaction. |
| Notifications | Durable per-user notifications and realtime event envelopes | Consumes committed business events; private user channels only. |
| Audit Logging | Immutable security/mutation audit events, authorized activity views | Commands append within their transaction. Read/search security events use separate reliable append operations. |

Common persistence and background delivery are technical infrastructure, not an eleventh business module. Dependencies on a module mean dependencies on its Application contracts; direct mutation of its entity sets is restricted to that module's infrastructure handler implementation. A deliberately coordinated transaction can call several module operations using one scoped `AppDbContext` and transaction.

The unified entry model prevents files and folders from independently claiming the same sibling name and gives permissions, sharing and change tracking one resource ID type. Folder behavior remains a distinct module policy. This is a purposeful shared resource model, not independent bounded contexts pretending to own the same table.

Registration provisions Identity user, profile, drive and root folder atomically. File publication atomically updates versions, entry pointer, quota ledger, audit, change feed and durable jobs. Notifications and thumbnails may lag publication; permission decisions and quota reservations may not.

## 9. Database Entity Relationship Diagram

```mermaid
erDiagram
    IDENTITY_USERS ||--|| USER_PROFILES : has
    IDENTITY_USERS ||--o{ SESSION_FAMILIES : authenticates
    SESSION_FAMILIES ||--o{ REFRESH_SESSIONS : rotates
    IDENTITY_USERS ||--|| DRIVES : owns
    DRIVES ||--o{ ENTRIES : contains
    ENTRIES o|--o{ ENTRIES : parents
    ENTRIES ||--o{ FILE_VERSIONS : retains
    STORED_OBJECTS ||--o{ FILE_VERSIONS : supplies
    DRIVES ||--o{ STORED_OBJECTS : isolates
    DRIVES ||--o{ QUOTA_RESERVATIONS : reserves
    DRIVES ||--o{ QUOTA_LEDGER : accounts
    DRIVES ||--o{ UPLOAD_SESSIONS : accepts
    UPLOAD_SESSIONS ||--o{ UPLOAD_PARTS : tracks
    QUOTA_RESERVATIONS ||--o| UPLOAD_SESSIONS : funds
    STORED_OBJECTS ||--o{ UPLOAD_SESSIONS : stages
    ENTRIES ||--o{ RESOURCE_GRANTS : grants
    IDENTITY_USERS ||--o{ RESOURCE_GRANTS : receives
    ENTRIES ||--o{ SHARE_LINKS : exposes
    SHARE_LINKS ||--o{ SHARE_RECIPIENTS : restricts
    IDENTITY_USERS ||--o{ SHARE_RECIPIENTS : receives
    ENTRIES ||--o{ ENTRY_METADATA : describes
    ENTRIES ||--o{ ENTRY_TAGS : classifies
    TAGS ||--o{ ENTRY_TAGS : labels
    FILE_VERSIONS ||--o{ PREVIEW_ARTIFACTS : renders
    STORED_OBJECTS ||--o{ PREVIEW_ARTIFACTS : stores
    STORED_OBJECTS ||--o{ OBJECT_PINS : protects
    IDENTITY_USERS ||--o{ NOTIFICATIONS : receives
    DRIVES ||--o{ DRIVE_CHANGES : orders
    IDENTITY_USERS ||--o{ AUDIT_EVENTS : acts
    BACKGROUND_JOBS ||--o{ JOB_ATTEMPTS : records
```

The diagram omits secondary actor foreign keys and standard Identity join tables for readability; the catalog below specifies them. Use schemas `identity`, `users`, `content`, `storage`, `sharing`, `permissions`, `notifications`, `audit` and `system`. Folder policy uses `content.entries`; Versioning owns `content.file_versions`.

### Column conventions

`id` is a server-generated UUIDv7 primary key unless another PK is stated. It improves insertion locality but is not a security boundary. `user_id` always references `identity.users.id`; actor columns such as `created_by` use the same FK. Business mutations record `created_at`/`updated_at` where listed. Status/kind values are constrained text or small integers with explicit CHECK sets, not unconstrained strings. All FKs are indexed unless already covered by an appropriate leading index. Nullable columns are marked `?`. Byte counts and revisions use `bigint`; secrets/hashes use `bytea`.

### Identity and account tables

| Table | Columns and keys | Constraints and relationships |
| --- | --- | --- |
| `identity.users` | `id uuid PK`, `user_name varchar(256)`, `normalized_user_name varchar(256)`, `email varchar(256)`, `normalized_email varchar(256)`, `email_confirmed bool`, `password_hash text?`, `security_stamp text`, `concurrency_stamp text`, `phone_number text?`, `phone_number_confirmed bool`, `two_factor_enabled bool`, `lockout_end timestamptz?`, `lockout_enabled bool`, `access_failed_count int` | Standard Identity model renamed through EF mapping. Unique normalized user name and normalized email; password login requires a hash; login verifies account status and verified email. |
| `identity.roles` | `id uuid PK`, `name varchar(256)`, `normalized_name varchar(256)`, `concurrency_stamp text` | Unique normalized name. Initial roles: User, Administrator and Auditor. |
| `identity.user_roles` | `user_id uuid FK`, `role_id uuid FK`; composite PK | Many-to-many membership. |
| `identity.user_claims` | `id int identity PK`, `user_id uuid FK`, `claim_type text?`, `claim_value text?` | Standard Identity claims, narrowly provisioned by server. |
| `identity.role_claims` | `id int identity PK`, `role_id uuid FK`, `claim_type text?`, `claim_value text?` | Standard Identity role claims. |
| `identity.user_logins` | `login_provider varchar(128)`, `provider_key varchar(128)`, `provider_display_name text?`, `user_id uuid FK`; composite PK on provider/key | Retain standard mapping; external login is not enabled in the initial scope. |
| `identity.user_tokens` | `user_id uuid FK`, `login_provider varchar(128)`, `name varchar(128)`, `value text?`; composite PK on user/provider/name | Standard Identity provider-token storage; application refresh tokens use the separate session table. |
| `identity.session_families` | `id`, `user_id uuid FK`, `client_kind text`, `device_label varchar(128)?`, `created_at`, `absolute_expires_at`, `revoked_at?`, `revocation_reason text?`, `revision bigint` | Family is the session lineage/revocation lock authority, not a credential. Index `(user_id,revoked_at)`. |
| `identity.refresh_sessions` | `id`, `user_id FK`, `family_id uuid FK`, `token_hash bytea`, `parent_id uuid? self FK`, `replaced_by_id uuid? self FK`, `created_at`, `expires_at`, `consumed_at?`, `revoked_at?`, `revocation_reason text?`, `security_stamp_snapshot text`, `revision bigint` | Unique token hash; 32-byte digest; expiry after creation and no later than family's absolute limit. Parent/child belong to the same user/family, checked in refresh transaction. Index `(family_id,created_at)`. |
| `users.profiles` | `user_id uuid PK/FK`, `display_name varchar(100)`, `timezone varchar(64)`, `theme text`, `status text`, `auth_revision bigint`, `created_at`, `updated_at`, `revision bigint` | One-to-one user; theme Light/Dark/System; status Active/Disabled/Deleting. Verified timezone ID and bounded strings. Auth revision revokes previously issued JWT sessions. |

Identity roles are platform privileges. Being Administrator does not automatically grant the ability to read file content. Audit read access and account administration are separate policies from content access.

### Content, storage and version tables

| Table | Columns and keys | Constraints and relationships |
| --- | --- | --- |
| `storage.drives` | `id`, `owner_user_id uuid FK`, `quota_bytes bigint`, `used_bytes bigint`, `reserved_bytes bigint`, `acl_revision bigint`, `next_change_sequence bigint`, `revision bigint`, `created_at` | Unique owner for v1. Nonnegative amounts and `used_bytes + reserved_bytes <= quota_bytes`. Counters are deliberate denormalized aggregates; ledger and retained versions reconcile them. |
| `content.entries` | `id`, `drive_id uuid FK`, `parent_id uuid?`, `kind text`, `name varchar(255)`, `normalized_name varchar(255)`, `current_version_id uuid?`, `purge_job_id uuid? FK`, `revision bigint`, `created_by uuid FK`, `updated_by uuid FK`, `created_at`, `updated_at`, `deleted_at?`, `deleted_by uuid? FK` | Unique `(drive_id,id)`; composite parent FK `(drive_id,parent_id)` to entries; composite current-version FK `(id,current_version_id)` to `(file_id,id)` on versions, DEFERRABLE. Folder has no current version; published File must have one. Root is a folder with null parent; only root may have null parent. Purge intent applies to descendants through ancestry checks. |
| `content.file_versions` | `id`, `file_id uuid`, `drive_id uuid`, `version_number bigint`, `object_id uuid`, `size_bytes bigint`, `media_type varchar(128)`, `created_by uuid FK`, `created_at`, `source_version_id uuid? self FK`, `comment varchar(500)?` | Composite FK `(drive_id,file_id)` to entries; `(drive_id,object_id)` to objects; unique `(file_id,version_number)`, `(file_id,id)` and `(drive_id,id)`. Size nonnegative; file-kind and object-availability checks at publication. Size is immutable accounting data and must equal the object's verified length. Source provenance uses SET NULL if the historical source version is deleted. |
| `storage.stored_objects` | `id`, `drive_id uuid FK`, `purpose text`, `bucket varchar(63)`, `object_key varchar(512)`, `provider_version_id text?`, `state text`, `size_bytes bigint?`, `sha256 bytea?`, `detected_media_type varchar(128)?`, `scan_engine text?`, `scan_policy_version text?`, `verified_at?`, `created_at`, `delete_after?`, `revision bigint` | Unique bucket/key; unique `(drive_id,id)`. Available objects require verified size/hash. A filtered unique index on `(drive_id,sha256,size_bytes)` for Available Original objects performs same-drive deduplication. No cross-user deduplication. |
| `storage.upload_sessions` | `id`, `drive_id uuid FK`, `initiated_by uuid FK`, `target_parent_id uuid`, `target_file_id uuid?`, `requested_name varchar(255)`, `expected_size bigint`, `expected_sha256 bytea?`, `declared_media_type varchar(128)?`, `base_entry_revision bigint?`, `object_id uuid FK`, `reservation_id uuid FK`, `provider_upload_id text?`, `part_size_bytes bigint`, `expected_parts int`, `state text`, `created_at`, `expires_at`, `last_activity_at`, `completion_job_id uuid? FK`, `failure_code text?`, `revision bigint` | Composite drive/parent, drive/file and drive/object FKs prevent crossing drive boundaries. Unique reservation ID. Expected size >= 0; part count within provider limit. Replace uploads require target file/base revision; creation uses parent/name. Actor must retain permission at publication. |
| `storage.upload_parts` | `upload_session_id uuid FK`, `part_number int`, `size_bytes bigint`, `provider_etag text`, `checksum_sha256 bytea?`, `confirmed_at`; composite PK on session/part | Part number 1..10000; nonnegative length. Records provider-confirmed facts, not an untrusted client assertion. Composite multipart ETag is not a SHA-256 hash. |
| `storage.quota_reservations` | `id`, `drive_id uuid FK`, `operation_key varchar(200)`, `bytes bigint`, `state text`, `created_at`, `expires_at`, `settled_at?` | Unique `(drive_id,operation_key)`; state Reserved/Committed/Released; bytes >= 0. Upload, copy and version-restore operations all reserve before charging. |
| `storage.quota_ledger` | `id`, `drive_id uuid FK`, `operation_key varchar(200)`, `delta_used bigint`, `delta_reserved bigint`, `reason text`, `created_at` | Unique `(drive_id,operation_key)` prevents double settlement. Append-only; resulting counters must remain nonnegative and within quota. |
| `content.entry_metadata` | `entry_id uuid FK`, `key varchar(64)`, `value varchar(1024)`; composite PK on entry/key | Bounded user metadata, maximum 32 keys per entry enforced by application transaction. Typed file properties stay in typed columns. |
| `content.tags` | `id`, `drive_id uuid FK`, `name varchar(64)`, `normalized_name varchar(64)` | Unique `(drive_id,normalized_name)` and `(drive_id,id)`. |
| `content.entry_tags` | `drive_id uuid`, `entry_id uuid`, `tag_id uuid`; composite PK on entry/tag | Composite FKs to same-drive entries and tags. |
| `storage.preview_artifacts` | `id`, `file_version_id uuid FK`, `drive_id uuid FK`, `object_id uuid`, `kind text`, `generator_version text`, `width int?`, `height int?`, `created_at` | Unique `(file_version_id,kind,generator_version)`; same-drive object/version FKs. Preview objects have purpose Preview; originals and previews are never confused. |
| `storage.object_pins` | `object_id uuid FK`, `operation_id uuid`, `operation_kind text`, `job_id uuid? FK`, `created_at`, `expires_at`; composite PK on object/operation | Protects objects allocated by copy/preview/recovery jobs before a permanent reference exists. Taking/releasing a pin locks the object; an active job's pin is not expired until the job is fenced/reconciled. Index `(expires_at,object_id)`. |

Upload sessions retain enough information to recover after any process crash. Long provider upload IDs and ETags are opaque strings. Object keys contain random IDs such as `objects/{driveId}/{objectId}`; they do not contain user names or filesystem paths.

### Access, delivery and operational tables

| Table | Columns and keys | Constraints and relationships |
| --- | --- | --- |
| `permissions.resource_grants` | `id`, `entry_id uuid FK`, `subject_user_id uuid FK`, `permission text`, `inherit_to_descendants bool`, `expires_at?`, `granted_by uuid FK`, `created_at`, `revision bigint` | Unique `(entry_id,subject_user_id)`; Viewer/Editor. Only owner manages grants; Editor cannot grant onward or purge. Root grants are disallowed in v1. |
| `sharing.share_links` | `id`, `entry_id uuid FK`, `created_by uuid FK`, `token_hash bytea`, `visibility text`, `permission text`, `expires_at?`, `revoked_at?`, `created_at`, `revision bigint` | Unique token hash; public/private types; read-only link permission in v1. Raw 256-bit random token returned once, hash stored. |
| `sharing.share_recipients` | `share_link_id uuid FK`, `user_id uuid FK`; composite PK | Only valid for Private links; Private links need at least one recipient at transaction commit. |
| `notifications.notifications` | `id`, `user_id uuid FK`, `event_type text`, `subject_entry_id uuid? FK`, `payload jsonb`, `created_at`, `read_at?`, `deduplication_key varchar(200)` | Unique `(user_id,deduplication_key)`; payload is bounded display data, no secrets. Nullable subject uses SET NULL on permanent entry deletion. |
| `audit.events` | `id`, `occurred_at`, `actor_user_id uuid? FK`, `actor_kind text`, `action text`, `drive_id uuid?`, `target_id uuid?`, `outcome text`, `correlation_id text`, `trace_id text?`, `ip_hash bytea?`, `details jsonb` | Append-only. Target IDs intentionally are historical values, not deleting FKs. User FK is nullable/SET NULL for a defined account-erasure policy. Redacted bounded JSON only. |
| `content.drive_changes` | `drive_id uuid FK`, `sequence bigint`, `entry_id uuid`, `operation text`, `entry_revision bigint`, `occurred_at`; composite PK on drive/sequence | Entry ID intentionally has no FK so deletion tombstones survive. Changes are ordered by drive-row lock, not timestamps or independent sequence allocation. |
| `system.background_jobs` | `id`, `kind text`, `deduplication_key varchar(200)`, `payload jsonb`, `status text`, `attempts int`, `available_at`, `lease_owner text?`, `lease_until?`, `lease_token bigint`, `created_at`, `completed_at?`, `failure_code text?`, `owner_user_id uuid? FK`, `progress_bytes bigint?`, `revision bigint` | Unique `(kind,deduplication_key)`; queued/running/succeeded/failed/cancelled. Owner scopes job polling. Payloads contain IDs, not file bodies. |
| `system.job_attempts` | `id`, `job_id uuid FK`, `attempt_number int`, `started_at`, `finished_at?`, `outcome text?`, `error_code text?` | Unique `(job_id,attempt_number)`; redacted diagnostic history. |
| `system.outbox_messages` | `id`, `event_type text`, `aggregate_id uuid`, `aggregate_revision bigint`, `payload jsonb`, `occurred_at`, `available_at`, `attempts int`, `lease_owner text?`, `lease_until?`, `lease_token bigint`, `delivered_at?` | Unique event identity or aggregate/revision/type as appropriate. Delivery is at least once; lease-fenced acknowledgments. |
| `system.inbox_receipts` | `consumer varchar(100)`, `message_id uuid`, `processed_at`; composite PK | Consumer receipt committed with its database effects; external effects need their own idempotency key. |
| `system.idempotency_records` | `actor_scope varchar(200)`, `route_scope varchar(200)`, `key varchar(128)`, `request_hash bytea`, `state text`, `response_status int?`, `response_body jsonb?`, `resource_id uuid?`, `created_at`, `expires_at`; composite PK on actor/route/key | Bind replay to actor, route and payload. Sensitive one-time credentials are never stored in replay bodies; auth/token endpoints do not use this mechanism. |

Operational payload JSON is justified for event/job schemas that evolve independently; relational identities, memberships, grants and file-version relationships remain normalized. Versioned event DTOs and payload size limits prevent arbitrary unbounded JSON.

The immutable `system.drive_snapshots` and `system.snapshot_entries` tables supporting synchronization contracts are specified in section 18. They have separate retention and are derived copies, not a second operational metadata authority. All listed business/operational schemas are managed by the same migration history.

### Hierarchy and namespace invariants

Use an adjacency list with recursive CTEs. It is the simplest correct starting point for listing, ancestors and subtree operations. An indexed parent lookup serves the main explorer path. Maximum depth is 128. `parent_id != id`, one root folder per drive, same-drive parents, and parent-kind checks prevent malformed trees. A deferred constraint trigger validates root/parent/file-kind relationships and current-version ownership at commit; ordinary CHECK constraints cannot inspect another row.

Normalize names using a documented Unicode normalization/case-folding routine in the application and store `normalized_name`. Reject slash, backslash, NUL, control characters, empty names, `.` and `..`; bound UTF-8 byte length as well as character length. Use one canonical algorithm across clients; the server decides uniqueness. A partial unique index on `(drive_id,parent_id,normalized_name)` where `deleted_at IS NULL AND parent_id IS NOT NULL` protects live sibling names across file/folder kinds. A separate partial unique index on `drive_id WHERE parent_id IS NULL` protects the root. Do not rely on NULL behavior in a composite unique index.

Hierarchy mutations acquire the **drive row lock first**, then resource rows in deterministic ID order. Re-read permissions and ancestor state inside the transaction. To move, verify the destination is a live Folder in the same drive, walk its ancestors and reject if the source is encountered. Locking the drive prevents two concurrent individually valid moves from creating a cycle. Rename/restore name collisions return 409; no silent overwrite. Root cannot be renamed, moved, trashed, shared or purged in v1.

This coarse lock is intentional for personal drives and a portfolio implementation. It also supplies ordered changes and consistent ACL revision increments. It limits throughput for one very busy drive; later finer hierarchy locking requires proof against cyclic concurrent moves, not just replacing a lock with a recursive query.

### Versions, deduplication and quotas

Versions are immutable application rows pointing to immutable objects; MinIO bucket versioning is an operational recovery feature, not the user-facing version model. Under the drive and entry locks, allocate `version_number = previous maximum + 1`; a unique constraint is the last defense. Restoring version 2 produces a new version referencing the old verified object, sets a new current pointer and increments entry revision. It never rewrites version 2 or moves the pointer backward invisibly.

Only same-drive **server-verified** `(SHA-256,length)` matches can deduplicate. Do not offer a public hash-existence endpoint or skip uploading based on a client-supplied digest. Two concurrent identical uploads may both transfer; publication locks/reuses the winning Available object and schedules the losing object for deletion. The partial unique index arbitrates a race; retry the publication transaction after a uniqueness conflict. No blob becomes a version until its own verification or a trusted matching verified candidate has been established.

Bill **logical retained version bytes**, including copies, restored versions and trash. This remains predictable despite physical deduplication and prevents hash-based storage-accounting leaks. Previews and temporary physical overhead have separate operational budgets, not hidden user charges. A metadata-only rename/move has zero byte charge. Sharing is billed to the source drive. Permanent version deletion releases its logical charge; physical object deletion waits until every reference is gone.

Upload initiation locks the drive, checks `used + reserved + expectedSize <= quota`, creates a reservation and ledger entry, and increments reserved bytes in the same transaction. Publication transfers exactly that reservation from reserved to used. Copy and historical restore reserve and settle the new logical size similarly. Unique operation keys make repeated settlement harmless. Quota reductions below current used+reserved are rejected. A periodic reconciliation compares counters with reservations, ledger and retained versions and raises drift alerts; it does not silently overwrite unexplained discrepancies.

### Soft deletion and permanent deletion

Trash marks only the selected entry as a tombstone (`deleted_at`, `deleted_by`) and increments its revision and the drive ACL revision. Descendants stay attached and are **effectively deleted if any ancestor is deleted**. Every metadata/content/version/search/share authorization query must include this ancestry rule. An EF global filter on the target row alone is insufficient. Trash listing returns explicit tombstone roots; nested tombstones remain independently restorable after their ancestors are restored.

Restore requires a live parent and a free sibling name, or an explicitly authorized destination/new name. It does not recursively clear a child's earlier independent tombstone. While a target or ancestor is trashed, its grants and links are dormant. Restoring re-enables unexpired, unrevoked links/grants: expose this behavior clearly in the restore dialog and let the owner revoke sharing separately. Trash is not a substitute for revoking a link.

Purge returns 202 and creates a durable job. It keeps the subtree inaccessible, removes references and descendants in postorder batches, adjusts logical quota atomically per batch, records tombstones and schedules object GC. The root's `purge_job_id` is the durable purge intent; restore and new subtree mutations fail while purge is underway. First fence/cancel active upload/copy jobs targeting the subtree and reconcile their external work; prune terminal sessions or detach their historical targets before deleting referenced parents. No long transaction spans the whole subtree or object deletion. FKs use RESTRICT for entries/versions/objects; explicit purge ordering prevents accidental cascade deletion of active objects. Ancillary tag/metadata/link-recipient rows can use explicit CASCADE where safe.

### Indexing strategy

| Query/invariant | Index |
| --- | --- |
| Identity lookup | Unique normalized email and user name; refresh token hash unique; `(user_id,family_id)` and active-session expiry index. |
| Explorer list | `(drive_id,parent_id,normalized_name,id)` filtered on explicit live rows, plus `(drive_id,parent_id,updated_at DESC,id)` for that supported sort. Ancestor checks remain mandatory. |
| Parent validation | Unique `(drive_id,id)` and parent FK index; no unbounded per-row lazy loading. |
| Trash | `(drive_id,deleted_at DESC,id)` where deleted_at is not null. |
| Search | PostgreSQL `pg_trgm` GIN on normalized name for substring search; drive/grant predicates constrain candidates; exact prefix and metadata filters have B-tree indexes based on measured plans. |
| Versions | Unique `(file_id,version_number)`, index on `object_id`; latest pointer is explicit. |
| Dedup/GC | Filtered unique Available Original hash index; `(state,delete_after,id)` and session `object_id` reference index. |
| Access | Grants `(subject_user_id,entry_id)`, link token hash unique, recipients `(user_id,share_link_id)`. |
| Upload/reservation expiry | `(state,expires_at,id)` for unfinished sessions/reservations; session part composite PK. |
| Notifications | `(user_id,created_at DESC,id)` and partial unread index. |
| Jobs/outbox | `(available_at,id)` filtered on queued/undelivered state; lease expiry index for reclaiming work. |
| Audit/change feed | Audit `(drive_id,occurred_at DESC,id)` and `(actor_user_id,occurred_at DESC,id)`; changes PK `(drive_id,sequence)`. Partition audit by month only once retention/volume warrants it. |

Do not index every metadata field or add Elasticsearch initially. Use `EXPLAIN (ANALYZE, BUFFERS)` on realistic distributions, including deep trees and many grants. Search pagination must not fetch unfiltered rows and remove unauthorized results in the frontend.

### Transactions and optimistic concurrency

Default isolation is READ COMMITTED with explicit row locks for multi-row invariants. Serialize drive mutation, quota reservation and publication on the drive row; refresh rotation uses its own family/session locks. Do not perform object I/O, scanning, email or HTTP calls while holding database locks. Retry deadlocks/serialization failures with bounded jitter **only when the entire database operation is idempotent**. A retry of an external completion/deletion must first reconcile its state.

| Boundary | Atomic database effects |
| --- | --- |
| Register | Identity user, profile, drive/root, verification-email outbox and audit. |
| Initiate upload | Idempotency result, session/object allocation, quota reservation/ledger and audit. Provider multipart creation follows commit. |
| Request completion | Session state change, verification job, outbox/progress event and idempotent response. |
| Publish version | Verify permission/base revision, attach/reuse Available object, create version/entry, update pointer and quota, append changes/audit/jobs/outbox, terminal session state. |
| Move/rename/grant | Current authorization and revisions, hierarchy/grant mutation, ACL revision where relevant, change feed and audit/outbox. |
| Trash/restore | Tombstone state, name/ancestor checks, revisions, changes and audit/outbox. |
| Purge batch | Remove version/artifact references, release logical quota, durable object-delete intentions, audit and deletion changes. |
| Refresh | Consume old token, insert successor or revoke family, and append audit. |

Expose `ETag: "entry-{id}-r{revision}"` for mutable resources and require `If-Match` on rename, move, metadata changes, grants and restore. Missing precondition returns 428; stale precondition returns 412. Replace-upload initiation stores the base entry revision; **publication** rechecks it, because transfers can take hours. A conflict keeps a bounded-lived verified upload/reservation for an explicit new-target retry or cancellation, and reports a stable conflict code; it never silently overwrites the newer version. Database update predicates include the expected revision and increment it. Never reuse `Identity.ConcurrencyStamp` as the revision of an unrelated business resource.

### Migration strategy

One EF Core migration history belongs to Infrastructure. Generate migrations locally, inspect SQL and custom constraints/triggers, and test fresh install plus upgrades from the previous release on real PostgreSQL. Build a migration bundle/one-shot Migrator image in CI. A single deployment job applies it before the new application version is exposed; API/Worker do not call `Database.Migrate()` on startup.

Use expand/backfill/contract changes: add compatible nullable columns/indexes, deploy dual-compatible code if necessary, backfill in batches, enforce constraints, and drop obsolete structures in a later release. PostgreSQL `CREATE INDEX CONCURRENTLY` requires an explicitly nontransactional migration step and invalid-index cleanup handling. Keep old/new hosts compatible during rolling deploys. Backups and tested forward-fix scripts precede risky migrations; an automated down-migration is not a reliable data recovery plan.

## 10. REST API endpoint specification

### Conventions

Base path is `/api/v1`. Breaking changes receive `/api/v2`; additive fields and endpoints remain in v1. Publish `/openapi/v1.json`, security schemes, DTO schemas, examples, errors, pagination and upload state transitions. Keep a contract compatibility test and generate TypeScript types from the versioned schema. Authenticated developer documentation is enabled in deployed environments; anonymous production schema/UI exposure is a deliberate deployment option.

Use JSON camelCase, UTC ISO-8601 instants, UUID strings, integer byte counts and opaque cursors. In v1, configurable limits must remain within JavaScript's safe integer range; future larger counters use a versioned decimal-string representation. DTOs never serialize EF navigation properties, bucket names, storage keys, raw token hashes, internal exception messages or other users' private metadata.

Status conventions: 200 read/update, 201 synchronous creation with Location, 202 durable asynchronous work with job/session URL, 204 deletion/revocation with no body, 400 malformed input, 401 missing/expired authentication, 403 forbidden known administrative action, 404 missing **or inaccessible resource**, 409 state/name/quota/idempotency conflict, 410 expired upload/change cursor when safe to disclose, 412 stale ETag, 413 body/file limit, 415 unsupported media policy, 422 integrity/content validation failure, 428 missing If-Match, 429 throttled with Retry-After, and 503 temporary dependency unavailability. Downloads also use 206, 304, 416 and appropriate conditional headers. A 202 is a promise of durable accepted work, not successful file publication.

Pagination uses `?limit=50&cursor=...`, bounded 1..200. Supported sorts are `name`, `-updatedAt`, `size`, with stable ID tie-breakers. Each sort has its own cursor payload and query/index plan; never apply a name cursor to a size sort. Bind cursors to actor, filters, sort and resource/ACL scope and sign them against tampering. Keyset paging is not a frozen snapshot: concurrent changes may alter subsequent pages; clients reconcile/refetch. Filtering supports `kind`, allowlisted `mediaType`, size range, updated range and tag IDs. Search `q` is bounded to 200 characters, rate-limited and parameterized. No arbitrary SQL field/operator or dynamic property sorting.

Mutating entry/grant/share/profile endpoints use resource-specific ETags where listed. POST operations that can duplicate work accept `Idempotency-Key` (128-character maximum); keep results at least 48 hours and longer than active upload/job lifetime. Bind actor, route, target and normalized payload hash. Same key/different payload returns 409. Concurrent duplicate requests converge through a unique record and return the same resource/job ID. Replays reauthorize; they do not return data after access revocation. Never replay a presigned URL or authentication secret from stored response data: store stable IDs and obtain a fresh short-lived capability through its endpoint.

Entry, metadata, history and grant mutations use the owning entry ETag; grant-list responses include that ETag, and grant changes increment the entry revision plus drive ACL revision. Share-link mutations use the link ETag, profile/preferences use the profile ETag, and quota administration uses the drive ETag. This avoids an ambiguous choice between a child DTO revision and its aggregate's precondition.

### Permission vocabulary

Owner has full resource management within their drive. Viewer can list/read current file content and safe previews. Editor additionally creates children and renames/replaces/moves/trashes authorized entries. ManageSharing, history access, history restore/delete and permanent purge remain owner-only in v1. Uploading to a shared folder bills its owner's drive and requires that owner's quota; invitations do not give account administration privileges. Every endpoint evaluates live ancestors and account status.

| Identity/profile endpoint | Request → response | Purpose and permission |
| --- | --- | --- |
| `POST /auth/register` | RegisterRequest → 202 generic RegistrationAccepted | Anonymous; create account and enqueue email verification without leaking existing email. |
| `GET /auth/csrf` | No body → 200 AntiforgeryDto + antiforgery cookie | Anonymous/bootstrap; no-store, exact allowed Origin policy. |
| `POST /auth/email-confirmations` | ConfirmEmailRequest → 204 | Anonymous with purpose-bound Identity verification token. |
| `POST /auth/login` | LoginRequest → 200 AuthResponse + refresh cookie | Anonymous, verified active account; uniform credential failure. |
| `POST /auth/refresh` | Cookie + CSRF header → 200 AuthResponse + rotated cookie | Valid unconsumed refresh session; no access token required. |
| `POST /auth/logout` | Cookie + CSRF header → 204 | Revoke current family; idempotent and clear cookie. |
| `POST /auth/logout-all` | No body → 204 | Authenticated; revoke all sessions and increment security epoch/stamp. |
| `POST /auth/password/forgot` | EmailRequest → 202 generic response | Anonymous; no account disclosure. |
| `POST /auth/password/reset` | ResetPasswordRequest → 204 | Purpose-bound reset token; revoke existing sessions. |
| `PUT /auth/password` | ChangePasswordRequest → 204 | Authenticated, current password/recent login; revoke other families. |
| `GET /auth/sessions` | Cursor → 200 SessionPage | Current user only; redact token/IP secrets. |
| `DELETE /auth/sessions/{id}` | No body → 204 | Current user owns session; revoke its family. |
| `GET /users/me` | No body → 200 ProfileDto + ETag | Current user. |
| `PATCH /users/me` | UpdateProfileRequest + If-Match → 200 ProfileDto | Current user; allowlisted display fields only. |
| `PUT /users/me/preferences` | PreferencesRequest + If-Match → 200 ProfileDto | Current user. |
| `GET /users/me/storage` | No body → 200 StorageUsageDto | Current user's used/reserved/limit, versions/trash breakdown and operationally separate preview budget. |

| Explorer endpoint | Request → response | Purpose and permission |
| --- | --- | --- |
| `GET /drives/me` | No body → 200 DriveDto | Owner; returns root ID, limit and supported transfer policy. |
| `GET /folders/{id}/children` | Page/filter/sort → 200 EntryPage | Viewer on live folder; inherited grant predicate applies to children. |
| `GET /entries/{id}` | No body → 200 EntryDto + ETag | Viewer; capability flags reflect current decision. |
| `GET /entries/{id}/ancestors` | No body → 200 BreadcrumbDto[] | Viewer; shared views return a path relative to the granted root, without disclosing inaccessible ancestor names. |
| `GET /entries` | `q`, filters, sort, cursor → 200 EntryPage | Search only accessible live entries; default scope is own drive. |
| `GET /entries/recent` | Cursor → 200 EntryPage | Accessible recently modified files; no global activity leak. |
| `GET /entries/shared-with-me` | Cursor → 200 EntryPage | Registered-user grants for the current subject, not public-link discovery. |
| `POST /folders` | CreateFolderRequest + Idempotency-Key → 201 EntryDto | Editor of parent; root creation is internal provisioning only. |
| `PATCH /entries/{id}` | RenameEntryRequest + If-Match → 200 EntryDto | Editor on source; bounded name only, not owner/drive/current version. |
| `POST /entries/{id}/move` | MoveEntryRequest + If-Match + key → 200 EntryDto | Editor on source and relevant source/destination parents; same drive, no cycles. |
| `POST /files/{id}/copies` | CopyFileRequest + key → 201 EntryDto | Read source and Editor on destination. Copy current version only; own history/permissions are not copied. |
| `GET /entries/{id}/metadata` | No body → 200 MetadataDto | Viewer. |
| `PUT /entries/{id}/metadata` | MetadataRequest + If-Match → 200 MetadataDto | Editor; key/value and tag limits. |
| `DELETE /entries/{id}` | If-Match → 204 | Trash; Editor on resource and source parent; never permanent deletion. |
| `GET /trash` | Cursor → 200 TrashPage | Owner; explicit tombstone roots only. |
| `POST /trash/{id}/restore` | RestoreEntryRequest + If-Match + key → 200 EntryDto | Owner; live parent/name conflict checks. |
| `DELETE /trash/{id}` | If-Match + key → 202 JobDto | Owner; durable permanent purge intent. |
| `DELETE /trash` | Confirmation DTO + key → 202 JobDto | Owner; explicitly requested empty-trash operation. |
| `GET /drives/{id}/changes` | `after`, `limit` → 200 ChangePage | Drive owner only in v1; ordered delta feed for future sync. |
| `POST /drives/{id}/snapshots` | Key → 202 JobDto | Owner; future-sync snapshot baseline described in section 18. |
| `GET /snapshots/{id}/entries` | Cursor → 200 SnapshotPage | Snapshot owner only; materialized metadata, bounded retention. |

Static routes such as `/entries/recent` are explicitly mapped before ID constraints; IDs use UUID route constraints. Move does not implicitly copy across drives. A copy to another user's shared drive verifies both source read and destination write rights in one transaction, locks drive rows in sorted order, and creates a new entry/version charged to the destination. Cross-drive copies use a new destination object key: a background copy/verification job returns **202**, whereas same-drive verified-object reuse can return **201** synchronously. In both paths, copied links/grants/history are excluded. Objects above the provider's single-copy limit use multipart copy, not a single `CopyObject` call.

| Transfer/version endpoint | Request → response | Purpose and permission |
| --- | --- | --- |
| `POST /uploads` | InitiateUploadRequest + key → 201 UploadSessionDto | Editor on target parent/file; authorize and reserve quota before issuing capabilities. |
| `GET /uploads/{id}` | No body → 200 UploadSessionDto + ETag | Initiating user with continued target access, or drive owner; reconcile provider parts on demand within rate limits. |
| `POST /uploads/{id}/part-urls` | PartNumbersRequest → 200 SignedPartDto[] | Initiator/owner, active authorized session; bounded batch of at most 20, short TTL. |
| `PUT /uploads/{id}/parts/{number}` | Raw bounded stream → 200 PartReceiptDto | Same session checks; API fallback uploads this one part without form-file buffering. |
| `POST /uploads/{id}/parts/{number}/confirm` | ETag/checksum hint → 200 PartReceiptDto | Server validates ListParts facts; never trusts the hint as proof. |
| `POST /uploads/{id}/complete` | CompleteUploadRequest + key → 202 UploadSessionDto | Active session initiator/owner; seals layout and persists verification work. |
| `DELETE /uploads/{id}` | No body → 202 JobDto | Initiator/owner; abort and cleanup, idempotent even after repeated requests. |
| `GET /files/{id}/content` | Range/conditional headers → 200/206 stream | Current Viewer and live ancestors; do not expose object key. |
| `HEAD /files/{id}/content` | No body → 200 metadata headers | Same authorization as GET, no content enumeration bypass. |
| `GET /files/{id}/preview` | `kind` → 200 safe preview, or 202 processing DTO | Viewer; unsupported preview gives a typed unsupported result, never unsafe inline original. |
| `GET /files/{id}/versions` | Cursor → 200 VersionPage | Owner-only history in v1. |
| `GET /files/{id}/versions/{versionId}/content` | Range → 200/206 stream | Owner; version must belong to this file and live tree. |
| `POST /files/{id}/versions/{versionId}/restore` | If-Match + key → 201 VersionDto | Owner; reserve logical bytes, append new current version. |
| `DELETE /files/{id}/versions/{versionId}` | If-Match → 204 | Owner; historical non-current version only; retention/legal hold policy if later enabled. |
| `GET /jobs/{id}` | No body → 200 JobDto | Job owner/source-drive owner as explicitly recorded; redacted failure and progress only. |

| Sharing/permission endpoint | Request → response | Purpose and permission |
| --- | --- | --- |
| `GET /entries/{id}/grants` | No body → 200 GrantDto[] | Owner/ManageSharing. |
| `POST /entries/{id}/recipient-resolution` | ExactEmailRequest → 200 RecipientDto or generic unavailable result | Owner/ManageSharing; exact-match registered-recipient lookup, tightly rate-limited, minimal ID/display data, no browseable user directory. |
| `PUT /entries/{id}/grants/{userId}` | GrantRequest + If-Match → 200 GrantDto | Owner; recipient must exist and be active; no implicit public user directory. |
| `DELETE /entries/{id}/grants/{userId}` | If-Match → 204 | Owner; bump ACL revision and invalidate relevant views. |
| `POST /entries/{id}/share-links` | CreateShareRequest + key → 201 ShareCreatedDto | Owner; return raw token once. Replays return link ID plus `tokenUnavailable`, requiring explicit rotate/recreate. |
| `GET /entries/{id}/share-links` | Cursor → 200 ShareLinkPage | Owner; token hashes/raw values excluded. |
| `PUT /share-links/{id}/recipients` | RecipientIdsRequest + If-Match → 200 ShareLinkDto | Owner; only for Private link, at least one recipient. |
| `DELETE /share-links/{id}` | If-Match → 204 | Owner; revocation blocks subsequent resolution and content requests. |
| `POST /share-links/resolve` | Raw token in JSON → 200 ShareAccessDto | Anonymous for Public; logged-in allowlisted recipient for Private; per-IP/token rate limits. |
| `GET /shared/{shareId}/entries/{entryId}` | `X-Share-Access` → 200 EntryDto | Live scoped share capability; private link also requires matching user JWT. |
| `GET /shared/{shareId}/folders/{folderId}/children` | Share header + cursor → 200 EntryPage | Same; descendants only, names/paths relative to shared root. |
| `GET /shared/{shareId}/files/{fileId}/content` | Share header + Range → 200/206 stream | Same; current version only. |
| `GET /shared/{shareId}/files/{fileId}/preview` | Share header → 200/202 | Same; sanitized preview only. |

| Notifications/activity/operations endpoint | Request → response | Purpose and permission |
| --- | --- | --- |
| `GET /notifications` | Cursor/unread filter → 200 NotificationPage | Current user only. |
| `PATCH /notifications/{id}` | `{ "read": true }` → 204 | Notification owner. |
| `GET /entries/{id}/activity` | Cursor → 200 ActivityPage | Owner; bounded user-readable audit projection. |
| `GET /activity/me` | Cursor → 200 ActivityPage | Current user's authorized personal activity. |
| `GET /admin/audit-events` | Allowlisted filters/cursor → 200 AuditPage | Auditor policy; audited access, no implicit file-read access. |
| `PUT /admin/drives/{id}/quota` | QuotaRequest + If-Match → 200 StorageUsageDto | Administrator; cannot lower below used+reserved. |
| `GET /health/live` | No body → 200 | Minimal liveness; no dependency details. |
| `GET /health/ready` | No body → 200/503 | Internal deployment network; DB/storage/queue readiness, Redis degradation reported separately. |
| `GET /metrics` | Prometheus text | Internal collector only, never public. |
| `/hubs/notifications` | SignalR transport | Authenticated user, origin-restricted; this path is outside `/api/v1`. |

### Core request and response DTOs

The following are wire-contract shapes, not implementation classes. UUID fields are strings; `?` denotes optional values.

| DTO | Fields and validation |
| --- | --- |
| RegisterRequest | `email`, `password`, `displayName`; normalized email <=256, strong Identity password policy, bounded display name; roles/quota ignored or rejected as unknown privileged fields. |
| AuthResponse | `accessToken`, `expiresAt`, `user: {id,displayName}`; browser refresh secret only in cookie. Native-client token response is a distinct restricted contract in section 18. |
| ProfileDto | `id`, `email`, `displayName`, `timezone`, `theme`, `revision`; no credential/security stamps. |
| EntryDto | `id`, `parentId`, `kind`, `name`, `sizeBytes?`, `mediaType?`, `currentVersionId?`, `createdAt`, `updatedAt`, `revision`, `capabilities`; folder size is not a fake recursively computed field. |
| EntryPage | `items: EntryDto[]`, `nextCursor?`; no expensive exact total by default. |
| CreateFolderRequest | `parentId`, `name`; parent must be an authorized live folder. |
| RenameEntryRequest | `name`; no mass-assignment of parent/owner/drive fields. |
| MoveEntryRequest | `destinationParentId`; same-drive and cycle checks. |
| CopyFileRequest | `destinationParentId`, `name`; current version only, destination quota, optional async result as above. |
| RestoreEntryRequest | `destinationParentId?`, `name?`; explicit conflict resolution. |
| MetadataRequest | `properties: {key,value}[]`, `tagIds: UUID[]`; bounded sets, no executable markup. |
| InitiateUploadRequest | `parentId`, `name`, `sizeBytes`, `declaredMediaType?`, `sha256?`, `targetFileId?`, `baseRevision?`; size >=0 and <=configured maximum; supplied digest is 64 hex characters; target replacement requires base revision. |
| UploadSessionDto | `id`, `state`, `expectedSize`, `partSize`, `partCount`, `confirmedParts`, `uploadedBytes`, `verifiedBytes`, `expiresAt`, `jobId?`, `entryId?`, `failureCode?`, `revision`; no provider credentials/upload ID. |
| PartNumbersRequest | `partNumbers: int[]`; distinct numbers in session layout, maximum 20. |
| SignedPartDto | `partNumber`, `url`, `requiredHeaders`, `expiresAt`, `expectedLength`; capability only in response, never logs or durable replay body. |
| CompleteUploadRequest | `parts: {partNumber,etag}[]`; hints compared against provider ListParts, exact contiguous layout and lengths. |
| PartReceiptDto | `partNumber`, `sizeBytes`, `etag`, `confirmedAt`; provider-confirmed facts. |
| StorageUsageDto | `quotaBytes`, `usedBytes`, `reservedBytes`, `trashBytes`, `historicalVersionBytes`, `revision`; trash includes all versions of effectively trashed files; historicalVersionBytes counts non-current versions of live files only. The remainder of usedBytes is live current content, so the breakdown does not overlap. |
| GrantRequest | `permission: Viewer|Editor`, `inheritToDescendants`, `expiresAt?`; owner cannot delegate management rights. |
| CreateShareRequest | `visibility: Public|Private`, `expiresAt?`, `recipientUserIds?`; Private requires recipients; explicit maximum lifetime policy can be configured. |
| ShareCreatedDto | `id`, `shareUrl?`, `expiresAt?`, `revision`, `tokenUnavailable?`; secret present only on first creation. |
| ShareAccessDto | `shareId`, `rootEntry`, `shareAccessToken`, `expiresAt`; short-lived memory-only capability, no object URL. |
| VersionDto | `id`, `number`, `sizeBytes`, `mediaType`, `sha256`, `createdAt`, `createdByDisplayName`, `isCurrent`; owner only. |
| JobDto | `id`, `kind`, `state`, `processedBytes?`, `totalBytes?`, `resultResourceId?`, `failureCode?`; clients recover final state through polling. |
| ChangePage | `changes: {sequence,entryId,operation,revision}[]`, `nextSequence`, `hasMore`; only committed, ordered per-drive changes. |

Boundary validation handles required fields, scalar lengths, enum values and allowed content types. Domain/application validation handles resource state, ancestry, permissions, quotas, revision conflicts and sharing policy. Database constraints remain the final integrity barrier. Avoid making a preflight availability check a substitute for a unique constraint.

### Error contract and middleware

Use ASP.NET Core `IExceptionHandler` and Problem Details. Map typed domain/application errors consistently, redact internal storage/SQL details and include correlation ID. Handle cancellation separately from server errors. If streaming headers are already sent, terminate the response and log a correlated failure; it is too late to append a JSON Problem Details body.

```json
{
  "type": "urn:clouddrive:problem:quota-exceeded",
  "title": "Storage quota exceeded",
  "status": 409,
  "detail": "There is not enough unreserved storage for this upload.",
  "instance": "/api/v1/uploads",
  "code": "quota_exceeded",
  "traceId": "example-trace-id",
  "errors": { "sizeBytes": ["Reduce the upload size or free storage."] }
}
```

Initial rate budgets: login 5 failed attempts/minute per account and IP plus Identity lockout; registration/recovery 3/minute/IP; metadata 120/minute/user; upload initiation 10/minute/user; signing 60 batches/minute/user; public resolution 20/minute/IP with per-link abuse limits. These are configurable starting values, tested against real clients. Per-IP Nginx limits and per-user distributed Redis counters provide cluster-wide bounds; ASP.NET rate limiting also bounds local concurrency. Partition keys must never be unbounded attacker strings. If Redis fails, fail closed for auth/public-link abuse-sensitive operations and use conservative local limits for already authenticated metadata operations. PostgreSQL quota/session limits remain enforced regardless of cache availability.

## 11. File upload and download sequence diagrams

### Upload state machine

```mermaid
stateDiagram-v2
    [*] --> Initiating
    Initiating --> Uploading: provider upload ID persisted
    Initiating --> AbortPending: expiry or provider failure
    Uploading --> Completing: durable completion request
    Uploading --> AbortPending: cancellation or expiry
    Completing --> Verifying: object completion reconciled
    Completing --> AbortPending: invalid layout or cancellation
    Verifying --> Ready: verified and published transaction
    Verifying --> Conflict: target revision or destination changed
    Verifying --> Rejected: integrity or security failure
    Verifying --> AbortPending: expiry or cancellation
    Conflict --> AbortPending: cancellation or grace expiry
    AbortPending --> Aborted: multipart/object cleanup confirmed
    Rejected --> Aborted: quarantined content cleaned
    Ready --> [*]
    Aborted --> [*]
```

`Ready` means a persisted file version exists. UI distinguishes network upload (0–100%) from verification/processing progress; it never reports successful publication merely because all bytes were sent. Conflict objects remain non-downloadable through normal endpoints and are cleaned after a bounded grace period. A retry as a new target creates a fresh authorized operation referencing the verified object under a transaction and an appropriately transferred/new quota reservation; it is never an implicit overwrite.

### Main direct multipart flow

```mermaid
sequenceDiagram
    autonumber
    participant C as React client
    participant A as API
    participant D as PostgreSQL
    participant S as MinIO
    participant W as Worker
    C->>A: POST uploads with size and idempotency key
    A->>D: Lock drive; authorize; reserve; allocate session and object
    D-->>A: Commit Initiating session
    A->>S: CreateMultipartUpload for random private object key
    S-->>A: Provider upload ID
    A->>D: Persist upload ID; state Uploading
    A-->>C: 201 session and part layout
    C->>A: Request URLs for next bounded batch of parts
    A->>D: Check actor, session, expiry and target access
    A-->>C: Short-lived UploadPart capabilities
    loop Parts with bounded concurrency
        C->>S: PUT part directly
        S-->>C: ETag and provider checksum where supported
        C->>A: Confirm part hint
        A->>S: ListParts to confirm provider facts
        A->>D: Upsert receipt and progress
    end
    C->>A: POST complete with idempotency key
    A->>D: Mark Completing; persist verification job
    A-->>C: 202 session and job URL
    W->>D: Claim job with fenced lease
    W->>S: ListParts and complete exact validated part list
    W->>S: HEAD and stream GET completed object
    W->>W: Count bytes, compute SHA-256, validate signature and scan
    W->>D: Lock drive/session; reauthorize; check base revision
    W->>D: Publish version, settle quota, audit, change and preview job
    D-->>W: Commit Ready and notification outbox
    A-->>C: SignalR invalidation when outbox is dispatched
    C->>A: Refetch session and explorer
    A-->>C: Ready entry and current version
```

### Part sizing and streaming

Choose a fixed part size per session: at least 64 MiB by default, increased to the next suitable power of two if needed to fit the provider's maximum part count. Validate `ceil(size/partSize) <= 10000`, provider minimum non-final part size and maximum part size. For the S3-compatible baseline, non-final parts are at least 5 MiB and no part exceeds 5 GiB; pin actual MinIO behavior in integration tests. A 12 GiB test file has 192 parts at 64 MiB. The last part may be shorter. Zero-byte files use a controlled zero-length PutObject path and go through the same integrity/publication accounting without creating an invalid zero-part multipart upload. Multipart operation constraints and checksum behavior must be confirmed against both [S3 multipart guidance](https://docs.aws.amazon.com/AmazonS3/latest/userguide/mpuoverview.html) and the selected MinIO distribution; S3 feature support is not assumed to be identical.

For the API fallback, each raw request is one known-length part, not an `IFormFile` representing a multi-gigabyte file. Forward `Request.Body` through a counting/bounded stream to UploadPart using a 256 KiB–1 MiB pooled buffer. Reject unexpected bytes and incorrect length; abort the part request on disconnect. Never call `ReadAllBytes`, `MemoryStream.ToArray`, unbounded `ReadToEnd`, or buffer the entire multipart form. Verify SDK settings and observed behavior for nonseekable streams; if its retry path requires buffering, disable automatic stream replay and let the client retry the individual replayable part. Nginx request buffering is disabled on this route. Bounded scratch-disk spooling is an explicit fallback only if a chosen adapter requires it, with quotas and cleanup, not hidden RAM buffering.

Propagate CancellationToken from request aborts through DB/S3 I/O. Browser cancellation aborts active XHRs and explicitly requests session cancellation; a lost connection alone keeps the session resumable. Committed jobs have independent lifetime/lease tokens, not the original disconnected HTTP request token. Worker shutdown stops claiming jobs and cancels/renews current work safely. Its streaming verifier uses a fixed-size buffer and incremental SHA-256, with bounded parallel verification jobs. Large transfers do not imply large managed allocations.

Presign only the specific bucket/key/upload ID/part number, allowed checksum and expected length where the provider/browser combination supports signing those headers. Never issue completion/delete/list capabilities or general bucket credentials. Even with signed length, enforce authoritative ListParts/HEAD length checks; direct uploads can temporarily consume more physical space than logical reservation if provider constraints are weak. Per-session concurrency, active-upload limits, physical staging budgets and provider-side policy protect that cost boundary. Short URL TTLs and aborting the multipart ID bound leaked capability damage.

### Complete lifecycle and crash recovery

1. **Allocate:** authenticate, validate target/name/size and bind idempotency. In one transaction reserve logical bytes and persist the intended random object key/session. Persist intent before creating anything externally.
2. **Initiate multipart:** create provider multipart upload outside the DB transaction. Persist its ID. If that save fails, abort when possible. A crash between provider creation and ID persistence is discovered by listing incomplete multipart uploads for the intended key/prefix; cleanup aborts untracked upload IDs after the safety interval.
3. **Transfer:** sign bounded batches; confirm provider facts; retain durable session state for a 24-hour default lifetime. Resume using ListParts, not the browser's last progress counter. URLs expire after 5 minutes by default and can be reissued only for still-authorized active sessions. Duplicate PUT of a part is an overwrite of that part, not an additional logical charge.
4. **Seal:** transition Uploading to Completing under the session lock and persist work before responding 202. Reject new signing requests. Validate an exact contiguous layout, final lengths and total size. Never concatenate part hashes and call it the file's SHA-256.
5. **Complete:** worker completes the provider upload. A timeout is ambiguous: HEAD the exact intended object and reconcile its recorded identity/size; if the object is absent but multipart ID remains, retry completion with the same validated part list. Handle a successful HTTP status with a provider completion error through SDK error parsing. Do not start a fresh upload on every retry.
6. **Verify:** after completion, the object is private and unpublishable. Stream it once for exact length, server SHA-256, file signature detection and a streaming malware-policy check. Compare an expected client digest if provided; ETag is opaque. If the scanner needs scratch disk, it is bounded/isolated and separately capacity-planned. A scanner timeout, unsupported size or encrypted/unscannable archive is a policy outcome requiring quarantine/rejection; never mark it clean by default. Production large-file support requires a scanner/policy path tested at the advertised maximum, and does not claim that a default scanner configuration supports 100 GiB.
7. **Publish:** verify the fenced lease/session is still active, and recheck drive state, destination permissions, parent ancestry, collision and base revision. Resolve verified same-drive duplicates. In one short transaction attach the object/version, change current pointer, settle quota, append changes/audit and durable post-processing events. A stale base revision produces Conflict, with no overwrite. A removed permission produces rejection/cleanup, with no publication.
8. **Process:** thumbnail/metadata jobs operate on a specific immutable version. A replaced current version does not make an older preview job write into the new version's preview slot. Notify the user through the persisted feed/outbox.
9. **Recover:** publication failure leaves a verified private object plus durable session/job intent; retry publication without re-uploading. A DB commit with a lost response is recovered via session/idempotency lookup. A completed published session is never aborted by stale cleanup.
10. **Clean:** expiry/cancellation first marks AbortPending and fences completion. Abort provider multipart uploads or delete completed unreferenced objects, then settle the reservation once. Presigned URLs may remain usable until expiry; finish cleanup only after multipart abort is confirmed or the capability safety interval has passed and provider state is reconciled. A lifecycle rule aborts abandoned multipart uploads as a secondary safeguard; it is not the database ledger.

For GC, lock the stored-object row and atomically mark Deleting only if there are no version/preview references, no nonterminal session pin and no active `object_pins` row. Copy and preview jobs create a pin in their allocation transaction before external work, and exchange it for a permanent reference or deletion intent at settlement. Publication/deduplication acquires the same object lock and refuses Deleting objects. Delete the immutable key outside the transaction, then record Deleted; delete-missing is success. A lease does not alone protect against a stale worker: every publication/acknowledgment verifies the current fencing token. Cancellation and expiry acquire the same session lock and are mutually exclusive with publication.

Inventory reconciliation compares provider object/multipart listings with durable intentions. It uses a grace interval longer than upload URL TTL, session lifetime and expected job delay for wholly unknown objects, and two inventory observations before deletion. Known active/Ready references are never deleted based only on age. Separately detect missing referenced objects and raise a restore incident; deleting metadata is not recovery. Never configure a blanket age-based lifecycle deletion rule for published originals.

### Direct versus API uploads

| Concern | Direct presigned multipart | API-streamed part fallback |
| --- | --- | --- |
| API bandwidth/scale | Bytes bypass API, lower API transfer cost | Bytes traverse API and proxy; more network capacity required |
| Security boundary | Short-lived bearer capability; revocation bounded by URL TTL or aborting upload ID | Authorization checked on each part request; API can enforce exact byte budget inline |
| Resume/progress | Provider part receipts plus client XHR progress | Same session model; server can count streamed bytes directly |
| Validation | Final signature/hash/scan after object completion | Inline byte counting possible; final whole-object verification still required |
| Network requirements | Browser must reach public TLS storage upload endpoint; strict CORS required | Only API origin needs client reachability |
| Failure behavior | Client retries a replayable part; API reconciles provider facts | Client retries part after API disconnect; nonseekable body is not automatically replayable |
| Trade-off | More capability/CORS/expiry logic and temporary physical-budget exposure | Simpler perimeter but consumes API resources and complicates proxy timeouts |

Select direct upload for the main production path because large files should not determine API memory or bandwidth scaling. Keep the streamed fallback for restrictive networks and native clients. Both use the same verified-publication state machine, quota ledger and authorization rules.

### Download sequence and HTTP ranges

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant A as API
    participant D as PostgreSQL
    participant S as MinIO
    C->>A: GET file content with JWT and optional Range
    A->>D: Evaluate current access, ancestors and immutable current version
    D-->>A: Authorized version and verified object facts
    A->>S: HEAD or ranged GET for exact object key/version
    S-->>A: Metadata and streaming body
    A-->>C: 200 or 206; ETag, Content-Length, Accept-Ranges
    loop Bounded asynchronous copy
        S-->>A: Next bytes
        A-->>C: Next bytes with backpressure
    end
    A->>D: Append redacted download outcome/audit asynchronously
```

Support HEAD, single-byte ranges, `If-None-Match` and `If-Range`. Return 206 with correct Content-Range and Content-Length; 416 with `Content-Range: bytes */length` for unsatisfiable ranges. Initially reject multiple ranges explicitly rather than buffering multipart/byteranges. Use a content ETag tied to immutable version/hash, distinct from metadata revision ETags. Map an unconditioned current-file request to one immutable version before opening the stream so a replacement cannot mix bytes. Clients resuming a mutable current URL must send If-Range or use a version-specific authorized URL.

Persist an authorized-download-start audit event before opening the storage stream; if this required audit write fails, do not begin content delivery. Completion/abort outcome records are correlated follow-ups. A process crash can leave a start without a terminal outcome, which means unknown completion rather than proof of delivery. The asynchronous outcome in the sequence diagram is additional to that durable start.

Set safe Content-Disposition with RFC-compatible encoded filename, `X-Content-Type-Options: nosniff`, private/no-store caching for protected responses, and a media type determined by the verified policy. Use attachment for original files. Authorized previews are generated images or isolated/sanitized renderings; no inline uploaded HTML/SVG/JavaScript. Abort the S3 read on client disconnect. Download audit distinguishes authorized start, completed transfer and aborted/failed transfer; a start is not proof every byte was delivered. New requests recheck permission/revocation; an already-open authorized stream may finish, a documented revocation boundary. Optional short-lived presigned downloads would add a separate URL-expiry revocation window and must never be represented as immediately revocable.

## 12. Authentication and Authorization flow

```mermaid
sequenceDiagram
    autonumber
    participant B as Browser
    participant A as API and Identity
    participant D as PostgreSQL
    B->>A: Fetch CSRF token then submit credentials over HTTPS
    A->>D: Verify Identity hash, lockout, email and account status
    A->>D: Create session family and hashed refresh token row; audit
    A-->>B: Short-lived JWT in JSON; refresh secret in secure cookie
    B->>A: Request with Authorization Bearer JWT
    A->>A: Validate signature, issuer, audience and time
    A->>D: Validate live family/account and evaluate resource access
    A-->>B: Authorized DTO or generic inaccessible result
    B->>A: Refresh cookie plus CSRF header after access expiry
    A->>D: Lock family; consume refresh; insert one successor
    A-->>B: New JWT and rotated secure refresh cookie
    Note over A,D: Reusing a consumed refresh revokes the family
```

### Authentication rules

Use ASP.NET Core Identity's password hashing, normalization, lockout, security stamps and purpose-bound email/reset tokens. Do not invent a password KDF. Enforce verified email, strong configurable password rules, uniform credential errors and breached-password screening where available. Rate-limit costly hashing and recovery endpoints. Identity's built-in bearer token format is not assumed to be a JWT: issue the specified JWTs explicitly through a tested token service.

Access JWTs last 5 minutes initially. Validate signature, an allowlist of algorithms, issuer, audience, nbf/exp with a small configured clock skew, subject, session-family ID and account authentication revision. Use asymmetric signing with `kid` rotation; private keys live in a secret manager, and previous verification keys remain until issued tokens expire. JWTs contain identity/role claims and minimal session facts, never current resource grants or storage paths. Resource rights can change long before token expiry.

Refresh secrets have 256 bits of CSPRNG entropy; store SHA-256 digests, not recoverable raw values. High entropy makes a password KDF unnecessary for these tokens. A token has a 7-day sliding lifetime and a 30-day family absolute limit. Rotate on every successful refresh. In one family-locked transaction consume the old row and insert the successor. Reuse of a consumed token revokes the family and is audited. Never retry a refresh POST blindly after an ambiguous failure: if the new cookie was not received, require sign-in rather than relaxing replay detection.

The browser uses a single-flight refresh per tab and coordinates tabs with Web Locks/BroadcastChannel where available. Strict replay detection can still force reauthentication after a genuine multi-tab race or a lost refresh response; that trade-off is explicit. Do not make a second successful refresh response reveal an already-issued raw successor token.

The refresh cookie is `__Host-cd-refresh`, Secure, HttpOnly, SameSite=Lax, Path=/, without Domain. Cookie-driven refresh/logout endpoints validate an ASP.NET antiforgery cookie/header pair and an exact allowed Origin; login receives the same origin/CSRF protection against login CSRF. A dedicated `GET /auth/csrf` provides a fresh non-secret request token and uses no-store. Reissue it during authentication bootstrap as required by the chosen antiforgery configuration. CORS allows only explicit UI origins with credentials. SameSite and CORS are supplementary protections, not substitutes for CSRF validation. Regular resource endpoints require the explicit Authorization header and never authenticate from the refresh cookie.

An `identity.session_families` row is the lock/revocation authority: `id uuid PK`, `user_id uuid FK`, `client_kind text`, `device_label varchar(128)?`, `created_at`, `absolute_expires_at`, `revoked_at?`, `revocation_reason text?`, `revision bigint`. `refresh_sessions.family_id` is an FK to this table, and device/client metadata belongs on the family rather than duplicated on every token. `users.profiles.auth_revision bigint` is incremented on logout-all, password reset and security-sensitive account changes. These complete the session model in section 9. Index families by `(user_id,revoked_at)` and sessions by `(family_id,created_at)`.

For immediate subsequent-request revocation, authentication/resource handling checks the live account revision and session-family revocation against PostgreSQL. Do not cache an allow decision past revocation requirements; Redis can cache non-authorizing display data and deny/expired facts. This adds a small indexed DB read per authenticated request, often combined with authorization facts. A later bounded auth cache is a separate ADR with an explicit revocation SLA. Logout revokes the family; logout-all revokes all families and increments auth revision. Password reset and account disable follow the same policy.

### Authorization model and permission inheritance

1. Validate identity/session/account state; anonymous requests are accepted only on explicit auth/public-share endpoints.
2. Resolve a resource by ID using an authorized query. File ownership comes from `entry.drive.owner_user_id`, never a user ID supplied by the request body.
3. Reject effective trash, purge intent, missing parents, unavailable objects and incompatible resource kinds.
4. Owners receive owner capabilities. Otherwise compute active direct grants and inherited ancestor grants with `inherit_to_descendants=true`. Combine Viewer/Editor using the higher level. There are no explicit deny ACLs or inheritance breaks in v1; revoking one grant does not remove another inherited grant.
5. Link requests enter separate shared routes, validate a live share capability and live link state, restrict to that root/subtree, then apply link's read-only rights. Private links additionally require the allowlisted user. They do not automatically become persistent grants.
6. For mutations, acquire required locks, re-read permissions, expected revisions and ancestry in the same transaction, then perform the authorized action. A preflight UI check alone is never authorization.

For moves, require rights on both source resource/source parent and destination parent to prevent an Editor of one file from modifying an unauthorized parent namespace. Effective permissions are recalculated after move; inherited sharing can change. Preview/history/download/HEAD/search and job result routes use the same resource predicate, not a weaker controller-specific check. Shared-folder navigation returns relative paths and redacts inaccessible ancestors/owner-private fields. Folder list/search queries filter at the database layer before pagination.

### Sharing token handling

Public/private URLs carry a 256-bit random token in the URL fragment, for example `https://drive.example/s/#token`. The SPA exchanges it in a POST body and removes the fragment from browser history. Request-body logging is disabled. Fragments are not sent as HTTP paths/referrers. Set `Referrer-Policy: no-referrer` on share pages, avoid third-party analytics there and still treat screenshots/browser history as exposure risks.

The exchange returns a five-minute `shareAccessToken` held in memory and sent as `X-Share-Access` to the dedicated shared routes. Its claims bind share ID/root and, for Private links, recipient ID. Every content/list/preview request checks the live link row, expiry/revocation, resource ancestry and private-recipient status; JWT expiry alone does not determine revocation. A shared item cannot traverse `..`, access unrelated IDs, reveal historical versions or call editing endpoints. Share secrets and signed storage URLs are redacted from telemetry. Failed resolution gives a uniform unavailable result.

### Security controls and their concrete threat boundaries

| Threat | Control |
| --- | --- |
| Insecure direct object references | Owner/grant/ancestor predicates on every read and write, including versions, previews, jobs, upload sessions, search and HEAD; inaccessible IDs return 404. |
| Path traversal/object-key injection | IDs map to server-generated keys; user names never become disk paths or bucket keys. Scratch files use random names in a sandbox directory; normalize and verify resolved paths before touching disk. |
| Malicious uploads | Private staging; exact length, signature/MIME classification, SHA-256 verification, malware policy and quarantine before publication; no execution. Block executable/active content according to configured policy and keep originals as attachments. |
| MIME spoofing | Declared type is a hint; inspect magic bytes/structure with bounded parsers. Unknown types may be safe downloadable attachments only if scan policy permits; active content never becomes an inline preview. |
| Archive/decompression/image bombs | Bounded CPU/time/memory/disk, pixel/frame limits, archive nesting/expansion limits; reject unsupported/encrypted content per policy. Thumbnailing is isolated and does not unpack arbitrary archives. |
| Scanner coverage gaps | Record scanner/policy version; fail closed on indeterminate results. Test engine limits against advertised file sizes; rescan on material policy updates if required. |
| SQL injection | EF parameterization; parameterized reviewed recursive SQL; allowlisted sort/filter operators and no concatenated user SQL. |
| XSS | React escaped strings, no raw HTML rendering of names/metadata, strict CSP, no unsafe uploaded-content origin; isolate PDF/document rendering if later added. |
| CSRF | Explicit bearer auth for resource API; antiforgery and Origin checks on cookie-driven operations. |
| Credential theft | Memory-only access token, HttpOnly refresh cookie, short expiry, replay detection, rotation, no token logging and no localStorage tokens. XSS prevention remains necessary because XSS can act as the current user. |
| SSRF | No fetch-from-user-URL feature; storage endpoints are configured by administrators, not passed by the client. |
| Resource exhaustion | Request/part limits, active-session limits, logical reservations, physical staging budget, bounded streams/queues, distributed rate limits and connection limits. |
| Secret exposure | Dev secrets outside source control; production secret files/vault, separate least-privilege storage/database credentials per process, rotation and redacted configuration errors. |
| Transport/intermediary exposure | HTTPS externally, HSTS, trusted forwarded headers only from Nginx, TLS for production DB/Redis/S3 links, secure cookies and explicit CORS. |
| Privileged misuse | Separate administration/audit/content policies, append-only audit, audited audit access and time-bound operational access. |

API storage credentials may create/sign upload parts and read authorized originals through the server; Worker can verify/copy/delete using its own scoped identity. Neither uses the MinIO root account. Buckets are private with no anonymous listing/GET. Production preview processing uses an unprivileged container/process with no network, read-only root filesystem and bounded scratch space. An in-process timeout alone cannot safely stop a hostile native decoder.

## 13. Background processing architecture

```mermaid
flowchart LR
    Tx[Application database transaction]
    Jobs[(Durable background jobs)]
    Outbox[(Transactional outbox)]
    Worker[Worker claim and lease loop]
    Verify[Verify hash MIME and scan]
    Preview[Sandboxed preview execution]
    Cleanup[Expiry purge and reconciliation]
    Feed[(Persisted notification feed)]
    ApiRelay[API realtime outbox dispatcher]
    Hub[SignalR hub and Redis backplane]
    Tx --> Jobs
    Tx --> Outbox
    Jobs --> Worker
    Worker --> Verify
    Worker --> Preview
    Worker --> Cleanup
    Worker --> Feed
    Worker --> Outbox
    Outbox --> ApiRelay
    ApiRelay --> Hub
```

PostgreSQL jobs and outbox are sufficient at this scale. Redis is not a durable queue. Queue claims use a short transaction with `FOR UPDATE SKIP LOCKED`; update lease owner, lease expiry and monotonic fencing token, then commit before doing I/O. Heartbeat long verification jobs. A crashed worker's lease expires and another worker reconciles state. A stale worker cannot publish or acknowledge after losing its token. Per-job uniqueness and operation ledgers enforce idempotency independently of leases.

Commands create imperative jobs transactionally: CompleteUpload, GeneratePreview, PurgeSubtree, DeleteObject, AbortExpiredUpload and ReconcileInventory. Business events go to the outbox for notifications, cache invalidation and email. Consumer receipts commit atomically with consumer DB effects. External email and SignalR delivery can duplicate, so use provider idempotency when available and stable notification/message IDs. Do not promise exactly-once delivery.

The API host runs only a small realtime outbox dispatcher: one replica claims a realtime notification event, loads its safe DTO and calls `IHubContext`. Redis backplane fans it out to API replicas. Worker never assumes an in-memory hub in its separate process can reach connected clients. Do not subscribe every API replica to a Redis event and also broadcast each through the backplane, which would multiply messages. SignalR groups are assigned server-side as `user:{authenticatedUserId}`; clients cannot choose another user's group. JWTs are restricted to the hub path when transport requires `access_token` query values; proxy/app logs redact them. Close/reconnect connections at access-token expiry and revalidate family/account on reconnect and hub actions. Event payloads contain notification IDs and invalidation hints, not secret file paths/content; the refetch is authorized again.

The persisted feed is authoritative. A disconnect or Redis failure may lose a push; the client polls on reconnect, tab focus and a bounded interval. Redis outage must not lose file publication or notification rows. General outbox processing routes events by type; API-only realtime dispatch and Worker consumers do not steal each other's work.

Initial worker limits: 2 verification jobs, 2 preview jobs and 4 lightweight cleanup jobs per worker, all configurable after measurement. Separate queues/claim predicates prevent large verifications from starving expiry cleanup. Use 30-second heartbeats and a 2-minute lease as starting values, with provider timeouts shorter than lease extension budgets. Retrying transient operations uses exponential backoff with full jitter, e.g. 1s, 5s, 30s, 2m, 10m, then capped retries/dead-letter/manual replay. Authentication failures, integrity rejection and stale revisions are not transient retries. Respect Retry-After. Persist stable error codes and redacted diagnostics.

Recurring sweep scheduling uses PostgreSQL advisory/row locks and deterministic interval keys so multiple workers do not schedule the same window twice. Sweeps expire sessions, reclaim abandoned leases, purge aged trash, reconcile quotas, retry object deletes and inspect orphan inventory. A cleanup job failing for days alerts on age and physical bytes, rather than silently dropping the record after its retry budget. Administrative replay reuses the business operation identity and rechecks authorization/state.

Preview jobs accept only verified version IDs and supported raster formats initially. Produce size-bounded JPEG/WebP thumbnails with metadata stripped. PDF/text/office previews are deferred until an isolated renderer and sanitization policy exist; unsupported files still download as attachments. Parse extracted metadata under limits and avoid disclosing EXIF location unless explicitly intended. Preview storage is capped operationally and can be evicted/rebuilt without touching originals. A preview failure does not invalidate a successfully stored clean original.

## 14. Infrastructure and Docker architecture

```mermaid
flowchart TB
    Internet[Browser and future desktop]
    Edge[Nginx TLS reverse proxy]
    Front[Frontend static Nginx container]
    Api[API container]
    Worker[Worker container]
    Sandbox[Ephemeral preview sandbox]
    Migrator[One-shot Migrator container]
    Pg[(PostgreSQL persistent volume)]
    Minio[(MinIO persistent object volume)]
    Redis[(Redis cache)]
    Init[One-shot bucket and policy initialization]
    OTel[OTel collector]
    Monitor[Prometheus Grafana trace and log backend]
    Backup[Encrypted off-host backup destination]
    Internet -->|app host HTTPS| Edge
    Internet -->|upload host HTTPS signed requests| Edge
    Edge --> Front
    Edge --> Api
    Edge -->|S3 upload endpoint only| Minio
    Api --> Pg
    Api --> Redis
    Api --> Minio
    Worker --> Pg
    Worker --> Minio
    Worker --> Sandbox
    Migrator --> Pg
    Init --> Minio
    Api --> OTel
    Worker --> OTel
    OTel --> Monitor
    Pg --> Backup
    Minio --> Backup
```

### Compose service design

Provide `compose.yaml`, a development override and a hardened production example during implementation. Examples are not a claim that single-host Compose is a production HA platform. A minimum normal application environment has the required API, frontend, PostgreSQL, MinIO, Redis, Worker and Nginx; migrator/init are one-shot services. Optional profiles add observability, email capture and backup drills.

| Service | Image/build and ports | State and health |
| --- | --- | --- |
| `proxy` | Maintained Nginx digest; expose 443, development 8080, optional 80 redirect | TLS secrets mounted read-only; internal upstream readiness; websocket and streaming routes tested. |
| `frontend` | Multi-stage Node 24 build, static files served by minimal Nginx image; internal 8080 | Stateless; health GET `/`; SPA fallback applies only to frontend routes, never `/api` or missing assets. |
| `api` | Multi-stage .NET 10 SDK build and ASP.NET runtime; internal 8080 | Nonroot, read-only root filesystem, bounded temp volume; `/health/live` and `/health/ready`. |
| `worker` | .NET 10 runtime and Worker executable; no public port | Nonroot, heartbeat/readiness command, bounded scratch volume; stopped claims on SIGTERM. |
| `migrator` | Same release migration bundle/tool; no exposed port | Runs once with DDL credentials, exits successfully before compatible API/Worker rollout. |
| `postgres` | PostgreSQL 17 exact patch/digest; internal 5432 | `pgdata` persistent volume; `pg_isready` plus application migration/version readiness check. |
| `minio` | Reviewed reproducible local image or licensed supported distribution; internal S3 9000 | `objectdata` persistent volume; live/ready endpoints supported by selected distribution. Console is localhost/admin-only when available. |
| `storage-init` | Pinned compatible administration client/tool | Idempotently creates private buckets, CORS, lifecycle and least-privilege policies; root secret only here. |
| `redis` | Redis 8 exact patched minor/digest; internal 6379 | Authenticated/TLS as appropriate; PING health; optional volume, but correctness must survive complete cache loss. |
| `preview-executor` | Sandboxed decoder image, launched through a restricted runner | Optional for no-preview dev mode, required to enable production thumbnails; no raw Docker socket in API/Worker. |
| `otel-collector` and monitoring | Pinned stable images under `observability` profile | Internal metrics/traces/log ingestion; bounded retention and separately protected dashboards. |
| `mailpit` or equivalent | Development-only capture service | No production credentials; tests verify email tokens without external delivery. |

Use an `edge` network for proxy/frontend/API and a private `data` network for API/Worker/backing services; proxy joins the storage ingress network only for S3 upload routing. Development DB/MinIO consoles can bind localhost through an override; production exposes no raw data ports. Containers use DNS service names, never localhost to reach another container. Worker scratch is not shared with uploaded source paths. Do not expose a privileged Docker socket to launch preview jobs; use a constrained execution service or a separately managed sandbox runner with allowlisted images/actions.

Development can use a reviewed single-node MinIO image built from an exact source commit. Its availability, source provenance and CVE scan are checked before adopting the image. Production cannot be signed off on an unmaintained community binary: ADR-014 requires a supported storage distribution or approved S3-compatible alternative, tested with the same adapter contract suite. No fabricated MinIO image tag or digest is presented as already resolved.

### Configuration and Nginx behavior

Commit `.env.example` with names/placeholders only; real `.env`, certificates, keys and credentials are ignored. Validate required configuration at startup. Production uses mounted secret files or a vault, not checked-in strings or public frontend variables.

| Configuration group | Required values |
| --- | --- |
| Database | Application connection string with DML-only role; separate migration DDL role; TLS validation. |
| Identity | Issuer, audience, signing-key reference, allowed algorithms, access/refresh TTL, verification/reset policy, public application origin. |
| Storage | Internal endpoint `http://minio:9000` in dev, external signed endpoint such as `https://uploads.example`, bucket, region/signing settings, path-style mode, per-process credential references. |
| Transfers | Maximum size, part size policy, signed URL TTL, session lifetime, active sessions, stream concurrency and staging budget. |
| Redis | Connection secret, TLS, namespace and conservative outage behavior. |
| Browser | Exact allowed origins, antiforgery configuration, CSP, trusted proxy addresses. Vite variables contain public API base URL only. |
| Worker | Queue concurrency, retry budget, lease/heartbeat, scanner policy, preview executor endpoint and scratch limit. |
| Telemetry | OTLP endpoint, environment/release name, sampling and redaction rules; no payload logging. |

The server-side S3 client uses internal DNS for operations; the presigner uses the **external endpoint at signing time**. Never rewrite a signed URL's host/path after signing. The proxy preserves signed Host, path and query and does not add a prefix that changes the signature. Test full browser-to-proxy-to-MinIO signed PUTs, not just direct internal SDK calls. Storage CORS permits only exact frontend origins, needed PUT headers and exposes ETag/checksum headers. The browser never receives storage secret keys.

Proxy `/api/v1/uploads/{id}/parts/{number}` with request buffering off, bounded `client_max_body_size` appropriate to the maximum part size, and realistic streaming read/send timeouts. Disable response buffering on content/preview streaming routes as appropriate; preserve Range/If-Range and conditional headers. Do not set a 100-GiB request limit globally when only bounded part bodies are accepted. Ordinary JSON endpoints have small limits. Support SignalR Upgrade/Connection headers and long-lived transport timeouts. Trust forwarded headers only from the known proxy. Serve static hashed assets with immutable caching, HTML with revalidation, and private APIs without intermediary caching.

Compose health dependencies improve startup order but do not replace application retries, graceful degradation or migration readiness. Containers have CPU/memory/PID limits, restart policy, log rotation and no unnecessary Linux capabilities. Docker health status alone does not restart unhealthy services; the deployment/runtime must define remediation. During a rolling deployment, drain HTTP requests/hub connections, stop worker claims, preserve leases and maintain compatible schema/API contracts.

### Logging and observability

Serilog emits structured JSON to stdout, with timestamp, level, service, environment, release, request/job ID, trace/span IDs, actor ID when appropriate and stable event codes. Do not log bodies, passwords, bearer tokens, refresh cookies, signed URLs, raw sharing tokens or sensitive filenames by default. Storage/HTTP client instrumentation must redact signed query strings and hub access tokens.

OpenTelemetry traces cover incoming HTTP, EF/Npgsql, outbound S3 and background spans. Propagate trace context in durable event/job metadata but start a linked trace when delays make one long span misleading. Sample routine traces and retain errors within storage budgets. Metrics include request latency/errors, active streams, bytes/sec, upload/session state counts, queue depth and oldest age, lease retries, verification throughput, GC backlog bytes, quota drift, DB connection usage, object errors, Redis errors and hub reconnects. Avoid user IDs, filenames and object IDs as metric labels. Alerts map to an operator action: queue age means inspect capacity/errors; missing referenced objects means stop destructive GC and restore investigation.

### CI/CD

GitHub Actions runs on PR and protected main with minimal token permissions and actions pinned to commit SHAs. PR workflow restores locked .NET/npm dependencies, checks formatting/lint/types, runs unit/architecture tests, then PostgreSQL/MinIO/Redis Testcontainers integration/API tests on a Docker-capable Linux runner. It builds the frontend, checks generated OpenAPI/TypeScript drift, validates migrations from empty/previous schemas, scans dependencies/secrets/images and uploads test/coverage reports. Playwright runs the deployed Compose stack for critical workflows. Test untrusted PRs without deployment secrets.

Main builds API/Worker/Migrator/frontend images once, records SBOM/provenance, signs images and publishes immutable digests. A deployment job uses GitHub environment protection and OIDC short-lived cloud credentials rather than permanent cloud keys. Back up, apply reviewed compatible migrations once, deploy staging, run smoke/authorization/resume probes, then promote the same digests. Production approval is a pipeline policy to be configured during implementation, not a request for approval of this design. Roll back application images only while schema compatibility allows; use a forward fix or verified restore for data changes. Nightly/weekly jobs handle expensive large-file, chaos, restore and load suites.

### Backup and recovery

PostgreSQL uses encrypted off-host base backups and continuous WAL archiving, with a retention window sized to the RPO target. Nightly logical dumps provide portability but do not replace WAL/PITR. Test restoring roles, extensions, schema, constraints and data into a clean environment. Back up migration artifacts, config and secret-manager recovery procedures separately; encrypt backups with recoverable, access-controlled keys.

Object storage requires encrypted independent backups or replication with retained versions/immutability in another failure domain. Replication alone can propagate a deletion or corruption and is not sufficient. Preserve exact immutable object keys and operational provider-version information. For self-hosted MinIO, use documented supported backup/replication mechanisms for the chosen distribution; copying a live data directory is not a sound backup strategy. Verify inventory/counts and sample/full object checksums during restore drills.

To meet the proposed 15-minute cross-store RPO, independently retained object backup coverage and the matching database recovery watermark must lag by at most 15 minutes. A nightly-only object backup cannot meet that target even if PostgreSQL WAL is archived continuously. Monitor the common recoverable watermark and report the achieved RPO when either store falls behind.

Database and object backups do not form one atomic distributed snapshot. Establish a recovery watermark: object backup inventory must include every object referenced by the chosen database recovery point, and retain later/older object versions long enough to support database PITR. Restore objects to an isolated bucket, restore DB to a compatible point, disable sweeps/purge/publication, reconcile references and pending sessions/jobs, rotate unsafe credentials/capabilities, validate hashes/authorization and only then reopen traffic. Missing referenced content blocks the affected download with a recoverable incident; it is not silently discarded. Provider multipart sessions are not assumed recoverable from backup: invalidate/restart them, release reservations through reconciled cleanup, and tell clients to resume via a new session. Redis is rebuilt from empty. Re-run a complete restore at least quarterly and after material storage/migration changes; measure actual RPO/RTO.

## 15. Testing strategy

Test invariants and failure boundaries rather than mocking every EF call or mirroring handler code. Production-oriented claims require evidence on real PostgreSQL and the exact selected object provider. SQLite and EF InMemory do not reproduce the required locks, constraints, recursive SQL or multipart protocol.

| Suite | Concrete coverage | Execution |
| --- | --- | --- |
| Domain unit | Name normalization, permission lattice, part layout, depth/cycle policy inputs, quota arithmetic/overflow, legal state transitions and version retention | xUnit, no network/containers; every PR. |
| Application unit | Use-case outcomes with fake clock/identity/object port; cancellation propagation; deterministic operation keys; authorization required before an external capability | xUnit; mock only genuine external boundaries. |
| Architecture | No EF/HTTP/Identity dependency in Domain; no Infrastructure reference from Application; no endpoint DbContext writes; module contracts respected | Every PR; namespace/module rules supplemented by code review. |
| PostgreSQL integration | Actual migrations, filtered uniqueness, same-drive FKs, deferrable pointer constraints, recursive effective-trash queries, transaction rollback, queue claims and cursor ordering | Testcontainers PostgreSQL; every PR. |
| MinIO integration | Initiate/UploadPart/ListParts/complete/abort, repeated part PUT, malformed layout, zero bytes, exact size/hash, range GET, delete-missing, multipart copy where needed and browser-visible ETag | Real pinned MinIO container using selected image; generic ContainerBuilder is sufficient. |
| Redis integration | Cache expiry/invalidation, distributed rate budget, backplane connectivity and complete cache-loss behavior | Testcontainers Redis and selected multi-API integration tests. |
| API/contracts | WebApplicationFactory with real dependencies; correct DTO/status/Problem Details/ETags/cursors; OpenAPI compatibility; cookie/CORS/CSRF behavior | xUnit API suite on PR. |
| Authorization | Pairwise owner, Viewer, Editor, unrelated user, private recipient, anonymous, disabled account and revoked family across all resource routes | Parameterized matrix, including HEAD, preview, version IDs, uploads, jobs and search. |
| Concurrency | Two reservations competing for last bytes; two replacements from same base revision; duplicate completions; dedup race; crossed folder moves; revoke-versus-publish; purge-versus-restore | Multiple independent DB connections and controlled barriers, not timing-only sleeps. |
| Recovery/chaos | Kill after provider completion/before DB publication, DB commit/lost response, provider-init/save gap, stale worker lease, abort-versus-publish, object delete/ack gap, Redis loss and retry exhaustion | Fault-injection adapter/network proxy and container stop/start; scheduled suite and critical PR subset. |
| Frontend component | Explorer states, breadcrumbs, menus/keyboard, selection, permission capabilities, share validation, theme, progress vs processing and error retry | Vitest + Testing Library + MSW. |
| Browser end-to-end | Register/verify/login, real drag/drop, nested folders, resume after reload/reselect, versions, sharing expiry/revocation, trash/restore, dark theme and accessible dialogs | Playwright against Compose, including proxy and external signed storage hostname. |
| Large-file/performance | 12 GiB PR-independent smoke, 100 GiB release limit, concurrency, RSS/GC, network throughput, DB plans and verification backlog | Scheduled controlled runner; do not generate huge test blobs in ordinary unit suites. |
| Backup/recovery | Restore PostgreSQL PITR and objects into clean environment, reconcile, verify hashes and replay safe jobs | Regular drill; produces measured RPO/RTO report. |

### Testcontainers fixture design

Use the official PostgreSQL module and Redis module where suitable; use a generic container for the reviewed MinIO image if no maintained .NET module fits. Do not copy Java module examples into a .NET test suite. [Testcontainers for .NET modules](https://dotnet.testcontainers.org/modules/) and [the PostgreSQL module guide](https://testcontainers.com/modules/postgresql/) describe the available building blocks.

An xUnit async fixture starts an isolated Docker network, a random-port PostgreSQL instance, MinIO with readiness wait, and Redis. Provision private buckets and application credentials through a setup client, apply real migrations, and configure WebApplicationFactory through test configuration overrides. Resolve host/container addresses using Testcontainers' reported endpoints, not hardcoded localhost ports or fixed container IPs. Container reuse is opt-in locally and disabled for CI isolation. Dispose all resources through async lifetime hooks even after failure.

Share expensive containers per suite while giving tests separate databases/schemas/buckets/key prefixes; serialization is acceptable for concurrency-sensitive shared fixtures, but concurrent tests must use independent sessions. Seed deterministic users/drives/grants. Do not run mutation tests inside a single rollback transaction shared with the API, since its separate connections would not see the intended state. Test cleanup deletes only its known isolated resources. Keep root storage credentials only in fixture setup, and exercise production code with least-privilege app credentials.

For object-storage integration, upload a deterministic generated stream, force interruption after selected parts, recreate the client, reconcile ListParts, complete and download. Compare SHA-256 and exact length. Assert that an unverified upload cannot be downloaded by any route, and that replay/cancellation never changes used bytes twice. Inject an S3 adapter failure **after** real completion to test ambiguous success; a fake in-memory blob store cannot prove provider recovery behavior. Add a real reverse-proxy browser test for signing/CORS/Host correctness. Run the same storage contract suite against any future provider before migration.

### Required adversarial/concurrency cases

- An unrelated user substitutes file, folder, version, upload, share and job IDs; results reveal no protected metadata or content.
- A recipient of a shared folder requests an outside descendant/sibling/ancestor ID or historical version; authorization fails before opening storage.
- A file below a trashed ancestor is denied even though its own `deleted_at` is null; direct download/HEAD/search cannot bypass the tombstone.
- Two `A -> B` / `B -> A` moves cannot commit a cycle; two same-name creates cannot both succeed.
- Concurrent uploads each need 8 GiB with only 10 GiB available; exactly one reservation succeeds and no counter becomes negative.
- Completion runs twice, a worker loses its lease, or a stale cleanup job runs after Ready; only one version/charge exists and live content survives.
- A grant is revoked while bytes upload; presigning stops and publication fails even if the remaining signed parts arrive.
- A refresh token is used twice concurrently; only one rotation wins and replay revokes the family according to strict policy. Missing CSRF and hostile Origin requests fail.
- A duplicate object loses the unique-index race; both authorized file operations can resolve correctly while only the losing physical object is GC-eligible.
- The scanner times out or cannot inspect the large file/archive; no false clean result or unsafe preview is published.
- Two private/public share contexts cannot reuse a scoped token to reach a different link root; expired/revoked links fail new range requests.
- A download is aborted, resumed with If-Range, and raced against content replacement; no response mixes two immutable versions.

### Large-file test method and release gates

Generate deterministic bytes lazily from a seekable synthetic stream/file with a known incremental checksum; do not allocate a 12-GiB byte array. The sender and verifier use bounded buffers. Browser E2E uses a real generated disk file on a runner with sufficient disk/network; an SDK-only test is not a browser resume test. Measure API/Worker RSS, heap/LOH allocations, GC pauses, object-store throughput, socket counts, disk staging and DB connections at idle and under 1/4/16 proxied streams. Test with proxy buffering both correctly disabled and deliberately misconfigured to detect unintended disk spooling. Scale direct uploads separately from API uploads. Document reference CPU/RAM/disks/network and report throughput, time to Ready and scan bottlenecks independently.

Required gates before calling the design implemented: green authorization matrix, no over-quota race, successful crash-recovery matrix, bounded-memory transfer proof above 10 GB, signed-upload browser test, reviewed migration upgrade, secure scanner/preview configuration and a successful restore drill. Coverage percentages alone do not satisfy these gates.

## 16. Architecture Decision Records (ADRs)

All decisions are **proposed** until their milestone validation passes. Each record identifies the problem, choice, alternatives and cost. Update the record when implementation evidence changes a choice.

| ADR | Problem and selected decision | Alternatives considered | Trade-offs and revisit condition |
| --- | --- | --- | --- |
| ADR-001 Modular monolith | Deliver ten coherent capabilities without distributed business transactions. Use four layer projects, ten module namespaces, one DB and one release train; API/Worker are process roles. | Microservices; a single unstructured CRUD project; four projects per module. | Shared DB/release and convention-based module isolation. Architecture tests/review are required; extract assemblies/services only for proven ownership or scaling pressure. |
| ADR-002 Lightweight CQRS | Keep workflows understandable and queries efficient. Use explicit command/query handlers, EF Core UoW and narrow external ports. | Generic repository/service layers, mandatory mediator pipeline, event sourcing, separate read database. | Some explicit repeated transaction plumbing; fewer indirection layers. Add mediation only when concrete cross-cutting needs justify it. |
| ADR-003 Metadata/object separation | Relational authorization/querying and huge binary retention need different stores. PostgreSQL owns metadata; private immutable S3 objects own bytes. | PostgreSQL large bytea/large objects; local filesystem paths. | Cross-store consistency requires state machines and reconciliation. Gains streaming, independent object scaling and portable S3 operations. |
| ADR-004 Unified entries/adjacency list | Enforce one file/folder namespace and inherited resource rights. Unified Entries plus recursive parent queries, maximum depth and drive-serialized hierarchy mutations. | Separate file/folder tables; closure table; materialized paths/ltree. | Recursive authorization cost and a hot-drive lock. Add closure/materialized projections only after measured depth/authorization bottlenecks. |
| ADR-005 Direct multipart upload | Files above 10 GB must not dictate API memory/bandwidth. Use short-lived presigned UploadPart URLs, API-streamed part fallback and server-verified publication. | Proxy every whole file; direct single PUT; client-only hashing. | Capability expiry/CORS and temporary staging-budget exposure; delayed final success due to verification. Validate all provider/browser constraints. |
| ADR-006 Recoverable storage consistency | SQL and S3 have no common transaction. Persist intent, make objects immutable, use durable jobs/outbox and idempotent reconciliation; no distributed 2PC. | Best-effort DB-then-upload; storage events as sole truth; distributed transaction coordinator. | Temporary private/orphan objects and operational cleanup. Correctness is eventual physically, transactional logically. |
| ADR-007 Logical quota and scoped dedup | Prevent concurrent overuse and cross-user hash leakage. Reserve under drive lock; charge every retained version, dedup only verified same-drive bytes. | Physical-byte billing; cross-user global dedup; Redis-only quota counters. | Copies/history consume quota even when bytes are reused, and duplicate concurrent transfers still happen. Predictable billing and simpler isolation win. |
| ADR-008 Version and trash semantics | Preserve history and cheap subtree trash without massive updates. Immutable version rows, new version on restore, explicit tombstone roots plus ancestor checks. | Overwrite one object; rely on bucket versions; recursively mark every descendant. | Ancestor-aware reads are mandatory; restore can reactivate unrevoked links. Purge needs durable batch progress and cannot be an immediate hard delete. |
| ADR-009 Identity/JWT/refresh | Support browser and future API clients with revocation and secure sessions. Identity for credentials, short JWTs, hashed rotating refresh tokens, family replay detection, live session checks. | Long JWTs in localStorage; cookie-only app; treating Identity bearer token as JWT; full OAuth server immediately. | More session DB reads; strict replay can force re-login after races. Standards-based desktop authorization remains future work; do not invent OAuth casually. |
| ADR-010 Resource authorization | RBAC cannot express file ownership/inheritance. Owner + Viewer/Editor grants and separate scoped read-only links; no deny ACLs or group inheritance in v1. | Roles alone; arbitrary per-action ACL graphs; global admin file access. | Simpler effective-rights computation but less enterprise policy flexibility. Every query must enforce authorized scope. |
| ADR-011 Durable jobs and realtime | Verification/cleanup must survive crashes; notifications must survive disconnects. PostgreSQL jobs/outbox, lease fencing, persisted notification feed, SignalR hints and Redis backplane. | Redis as durable queue; in-memory Channel as job source; RabbitMQ/Kafka immediately. | DB polling and queue-table maintenance; at-least-once delivery. Add a broker only when independent fanout/throughput requires it; retain transactional outbox. |
| ADR-012 Server/client state separation | Keep explorer caches coherent. TanStack Query for server state, Zustand for UI, Router for URL state and typed OpenAPI services. | One global Redux/Zustand store for everything; ad hoc fetching in components. | Query key/invalidation discipline and generated-contract pipeline; less duplicated state and easier reconnect recovery. |
| ADR-013 Safe downloads and previews | Revocation and active uploaded content need a strong boundary. API streams authorized ranges; originals download as attachments; previews use sandboxed safe images. | Long-lived signed downloads; public buckets; inline arbitrary originals; unbounded in-process decoders. | API download bandwidth and preview sandbox operations. Optional signed downloads need a documented expiry/revocation trade-off. |
| ADR-014 Supported storage distribution | The required MinIO community baseline is archived/unmaintained. Keep a reproducible reviewed MinIO dev image; require supported commercial distribution or explicit approved S3-provider substitution before production. | Deploy an unmaintained binary; silently replace MinIO; abandon the S3 interface. | Possible licensing/operational cost or later provider migration. Exact production storage cannot be called resolved until support and contract tests pass. |
| ADR-015 Evolution and deployment | Keep the portfolio runnable and migrations safe. Compose locally, immutable images, one-shot reviewed migrations, expand/contract, structured logs/OTel and paired DB/object restore drills. | Manual host setup; auto-migrate every API replica; Kubernetes from day one; snapshots without recovery tests. | Single-host demo lacks HA; production backups/operations require real infrastructure. Adopt orchestration/managed services as availability demands it. |
| ADR-016 Sync-ready API | Desktop sync needs no-gap baselines, stable identity and conditional writes. Ordered per-drive changes, materialized snapshot watermark, retained deletion tombstones and If-Match, while postponing the desktop program. | Timestamp polling; exposing raw DB CDC; coding FileSystemWatcher client now. | Change/snapshot retention cost and explicit cursor-expiry recovery. Shared-drive sync needs a separate scoped feed design. |

## 17. Implementation roadmap divided into milestones

Scope is intentionally staged so a working vertical slice comes before advanced collaboration. Each milestone delivers reviewable behavior and evidence; none assumes that all requested features can be responsibly implemented in one generation pass.

| Milestone | Deliverable | Exit criteria |
| --- | --- | --- |
| M0 — foundations and risk spikes | Confirm exact package/image versions, MinIO provenance/support choice, compatibility lock, scanner large-file capability, signed URL through Nginx, nonseekable stream behavior and schema constraints. Initialize solution and CI. | Clean restore/build, provider contract smoke, source/digest manifest, approved layer rules, reproducible Compose and a written supported-storage production path. |
| M1 — account and secure shell | Identity registration/verification/login/refresh/recovery/logout, family revocation, profile, drive/root provisioning, explorer layout, theme and error conventions. | Auth/CSRF/replay tests, no secret persistence, role/content separation and transactional provisioning pass. |
| M2 — first complete storage slice | Folder creation/listing, bounded raw upload parts, immutable verified publication, streaming download/ranges, quota reservation and minimal progress UI. | End-to-end upload/download with SHA match; unauthorized file denial; quota race and crash-before-publication recovery pass. |
| M3 — scalable upload lifecycle | Direct multipart, browser progress, resume/reselect, retries/cancellation, expiry cleanup, duplicate detection and verification queue. | Real browser signed upload through proxy; interrupted 12-GiB test resumes; bounded-memory and recovery matrix reports. |
| M4 — explorer and content lifecycle | Rename/move/copy, metadata/tags, search/filter/sort, grid/list/context menus, versions, historical restore, trash/recovery and batch purge. | Cyclic move/name conflicts, stale replacement, charge reconciliation, copied ownership and ancestor-trash isolation pass. |
| M5 — collaboration | Viewer/Editor grants, public/private link flow, expiry/revocation, sharing UI and owner activity history. | Full adversarial ID/ancestry/link matrix, private-recipient checks, no history leak and revoke-during-upload tests pass. |
| M6 — asynchronous product experience | Persisted notification center, SignalR invalidation/reconnect, safe raster previews, audit access and storage dashboard. | Lost push recovery, multi-API backplane test, sandbox limits, version-bound previews and redacted telemetry pass. |
| M7 — operational and API hardening | Rate-limit distribution, readiness/metrics, schema upgrade tests, change feed/snapshots, deployment pipeline, backup/restore and published OpenAPI/client contracts. | Previous-version migration, no-gap snapshot/delta test, restart/Redis-loss behavior, image/security scans and restore drill pass. |
| M8 — portfolio release | Seeded safe demo data, concise README setup, architecture/ADR updates, screenshots, API examples, test/load evidence and known limitations. | A reviewer can start the environment, execute all core workflows, inspect real test results and distinguish demo deployment from supported production deployment. |

Desktop implementation, mobile apps, organization/team drives, full-text document extraction/OCR, office editing, arbitrary file-format previewing, external identity federation and multi-region active-active writes are outside these milestones. A future desktop client consumes the API described here; no Avalonia/WPF/FileSystemWatcher implementation is generated now.

## 18. Scalability considerations and technical trade-offs

### Capacity progression

| Pressure | First response | Later option and cost |
| --- | --- | --- |
| API metadata throughput | Index/query tuning, bounded pools, permission-filtered keyset paging and projection DTOs | More stateless API replicas; authenticated requests still consume DB authorization capacity. |
| Transfer bandwidth | Direct multipart uploads; pooled streaming downloads and backpressure | Authorized short-TTL download capabilities/CDN, with explicit cache and revocation semantics. |
| Verification backlog | Bounded independent Worker replicas and per-queue concurrency; measure scanner/I/O throughput | Dedicated worker pools by job type. Re-reading huge files for verification is deliberate integrity cost. |
| Hot personal drive | Keep drive-lock transactions short and external I/O outside them | Finer lock partitioning and an independently sequenced change log, after concurrency proof. A global distributed lock is not a free improvement. |
| Hierarchy authorization cost | Indexed adjacency reads, recursive CTE batching, scoped query projections and ACL revision invalidation | Closure/materialized ancestry or authorized-scope projections; extra transactional maintenance and move cost. |
| Search volume | pg_trgm, constrained candidate queries, plan analysis and limited filters | Search service as a derived index only; enforce authorization at query/result time and accept index lag. |
| Database size | Retain only needed job history, archive audits, partition measured hot tables, tune vacuum and connection pools | Managed HA/PostgreSQL read replicas for suitable stale reads. Permissions/publication cannot use arbitrarily stale replicas. |
| Object durability | Private immutable keys, capacity alarms, retained backup versions and provider-appropriate replication/erasure coding | Supported distributed storage service; replication is not independent backup. |
| Realtime fanout | Redis backplane and persisted feed; user-scoped invalidation messages | Managed SignalR/backplane service; feed remains durable recovery mechanism. |
| Queue volume | Indexed SKIP LOCKED polling, batching and partitioned queue kinds | Broker fed by transactional outbox; higher operational burden and unchanged consumer idempotency needs. |

Do not introduce a cache for permission allows until revocation behavior is explicitly specified. Cache harmless projections by user/resource/revision with short TTL, invalidate on committed changes and bypass stale cache when authorization cannot be established. Never make cache absence mean permission or quota success. Redis loss affects speed/realtime, not correctness.

Data and object-store consistency is intentionally asymmetric: SQL publication is transactional, while physical cleanup is eventually consistent. Private temporary objects are an accepted bounded cost; published references to unknown/unverified bytes are not. A deletion can remove logical access immediately while physical bytes remain until retries/retention finish. Document this retention boundary rather than promising instant physical erasure.

SHA-256 plus length provides practical duplicate detection and integrity evidence but does not detect all malicious content or establish content trust. Deduplication within one drive reduces storage while retaining logical charges. Global deduplication could save more bytes but creates cross-tenant information/cost side channels and difficult ownership/deletion semantics. The deliberate extra transfer and storage are acceptable for this product.

Avoid storing folder aggregate sizes synchronously on every ancestor: deep moves and version edits would amplify writes. The dashboard can aggregate indexed retained versions or use a labeled eventually updated usage projection. Quota enforcement uses exact locked drive counters, not the dashboard's derived breakdown. Use application-generated UUIDv7 identities and explicit revisions so eventual read projections can be rebuilt.

### Future desktop compatibility without a desktop implementation

A future Avalonia/WPF client should use a local metadata database, a journal of pending operations and bounded transfer queues. `FileSystemWatcher` events are hints that may overflow or coalesce; periodically rescan and reconcile against stable server IDs. Never treat a path or watcher event as a durable identity. Offline changes retain the server's base revision; If-Match/upload base revisions detect conflicts on reconnect. A losing edit becomes an explicit conflict copy or user-selected merge, never last-writer-wins data loss. Native credentials belong in the OS credential vault, not a local config file.

File upload/resume sessions and authorized version/range downloads already support queue pauses, retries and resumable transfer. Idempotency keys protect replay after offline periods only for the documented retention window; after expiry the client reconciles by resource IDs/revisions rather than blindly submitting again. API capability/limits responses let the client adapt chunk sizes, allowed MIME policy and concurrency. Share access does not confer full-drive sync rights.

The ordered change feed supports personal-drive synchronization in v1. Every relevant committed mutation acquires the drive lock and assigns the next sequence in the same transaction, including deletion tombstones, renames, moves, version publication and ACL-impacting changes. No transaction can reserve a sequence and commit it after a later sequence from the same drive, which would otherwise let a polling client skip it. The feed carries IDs/revisions; the client fetches currently authorized DTOs. Treat deletion and loss of access as removal from the local visible set. Initial shared-item sync is deferred until a scoped, non-leaking subscription feed and revocation protocol are designed.

**No-gap bootstrap:** `POST /drives/{id}/snapshots` materializes an owner-only metadata snapshot under PostgreSQL REPEATABLE READ. Within the same MVCC snapshot, read the drive's latest committed sequence and copy the live tree into immutable snapshot rows using set-based SQL, without loading it into API RAM. The drive-row sequence and content mutations commit atomically, so the baseline matches that snapshot. Concurrent writes after its snapshot are available as changes after `baseSequence`. The client pages that frozen result, then consumes deltas strictly after the baseline. Do not page a moving live tree and attach a random final timestamp as a supposedly consistent snapshot. Bound snapshot transaction duration, row count, disk use and retention; very large drives may need a dedicated snapshot/export strategy.

Snapshot catalog additions: `system.drive_snapshots(id uuid PK, drive_id uuid FK, owner_user_id uuid FK, base_sequence bigint, state text, created_at timestamptz, expires_at timestamptz, job_id uuid FK)` and `system.snapshot_entries(snapshot_id uuid FK, entry_id uuid, parent_id uuid?, kind text, name varchar(255), current_version_id uuid?, size_bytes bigint?, media_type varchar(128)?, entry_revision bigint, updated_at timestamptz)`, with composite PK `(snapshot_id,entry_id)` and page index `(snapshot_id,entry_id)`. Historical entry/version IDs are values, not deleting FKs. These are deliberate immutable snapshot copies, not a second operational metadata authority. Materialization makes the snapshot Ready and commits its baseline/rows atomically. If the job retries after ambiguous success, the unique snapshot/job identity prevents duplicate materializations.

Keep change tombstones for 90 days initially and snapshots for 24 hours, with cursor responses advertising retention bounds. If the client's sequence is older than retained changes, return 410 `sync_cursor_expired` and require a new snapshot. Never silently pretend missing deltas mean no changes. Retention cleanup respects active snapshot baselines within a bounded maximum lifetime so abandoned clients cannot pin storage forever. Drive metadata changes, snapshot polling and feed results always verify current ownership/account state. A future native authentication flow should use a maintained standards-compliant OIDC/OAuth authorization server with Authorization Code + PKCE and system-browser login, not an embedded webview or hand-built OAuth server. The current local JWT issuer is not advertised as that server; adding native authorization is a separate identity milestone while preserving resource API contracts.

### Remaining risks and evidence required

| Risk | Required resolution/evidence |
| --- | --- |
| MinIO community maintenance and image provenance | Resolve supported production distribution/provider; pin and scan a reproducible dev image; run adapter/browser contract suite. |
| Large-file scanner/preview limits | Demonstrate a bounded-memory policy path at the maximum advertised size; quarantine unsupported cases; isolate decoders. |
| SDK hidden buffering or signature mismatch | Measure nonseekable part streams and full external-host browser upload through proxy before committing implementation. |
| Hot-drive serialization and ancestry query cost | Load-test real distributions; keep locks short; evolve only the measured bottleneck. |
| Backup compatibility across stores | Restore a DB point whose references are all present in independently retained object backup; report actual RPO/RTO. |
| Exact dependency compatibility | Milestone 0 produces lockfiles, runtime/build proof and image digests. The release-line table is architectural intent, not an executed build. |
| Human-facing sharing semantics | UI must explain expiry, strict replay re-login, trash/restore link reactivation and the limits of revoking an already-open download. |

This specification deliberately leaves workload-dependent capacity numbers as testable targets and provider-specific details as explicit implementation gates. It defines the architecture and acceptance work; it does not claim that a complete application, deployment, benchmark or security certification has been produced.
