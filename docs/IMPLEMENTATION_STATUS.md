# Implementation status

Updated 10 December 2026. This is a substantial development implementation of the architecture, **not completion of every production milestone**. The design remains the target; this document distinguishes running/tested code from deferred requirements.

## Implemented

| Area | Actual behavior |
| --- | --- |
| Backend layers | Domain, Application, Infrastructure, API, Worker and Migrator projects targeting .NET 10. Modules use separate namespaces. EF-specific persistence and transaction orchestration remain in Infrastructure. |
| Identity | ASP.NET Identity, verified email registration, password recovery, lockout, RSA JWTs, secure/HttpOnly refresh-cookie configuration, hashed rotating refresh tokens, family replay detection and live account/session checks. |
| Roles | Seeded User/Administrator/Auditor roles and role JWT claims; quota administration and audit read have distinct role policies. Admin roles do not grant file content access. No account is automatically made administrator. |
| Hierarchy | Unified entries, nested folders, protected root, canonical names, sibling uniqueness, drive-serialized moves, depth/cycle checks and revision preconditions. |
| Explorer | Login/register/recovery, folders and breadcrumbs, search, list/grid views, drag/drop, transfer drawer, rename/move/copy, sharing, versions, Trash, notifications, storage dashboard, profile/theme settings and error/loading states. |
| Uploads | Quota reservation before transfer, durable idempotency key and client initiation intent, direct signed multipart URLs, API part-stream fallback, part reconciliation, restart/reselect resume, pause, abort API, bounded part concurrency and durable completion jobs. |
| Publication | Exact server-side length/SHA-256 verification, optional expected digest comparison, basic MIME signatures, ClamAV protocol adapter, fail-closed production scanning policy, atomic version/quota/change/notification publication and same-drive verified deduplication. |
| Downloads | Bounded API streaming, HEAD, single-byte ranges, If-None-Match/If-Range and attachment headers. Browser streams to a save handle where supported; other browsers cap Blob fallback at 256 MiB. |
| Versions | Immutable content versions, owner-only history, version downloads, restore as a new charged version and non-current version deletion. |
| Trash/cleanup | Ancestor-aware effective trash, explicit restore/name conflicts, asynchronous postorder purge batches, abort/expiry reservation release and unreferenced verified-object GC. |
| Sharing | Revocable expiring public/private read-only links, recipient checks, encrypted short-lived scoped capabilities with live link validation; Viewer/Editor grants and inheritance. UI uses exact-email recipient lookup rather than showing IDs. |
| Metadata | Normalized bounded entry properties API with revision checks. No full tags UI yet. |
| Realtime/audit | Persisted notification feed, SignalR hints through Redis, polling recovery, mutation audits and owner activity API. General realtime delivery is best effort; the feed is durable. |
| Sync foundations | Ordered per-drive change sequence and materialized REPEATABLE READ snapshots with baseline and expiry. No desktop program. |
| Infrastructure | EF migrations, one-shot migration host, private bucket initialization/application credentials, digest-pinned base images, pinned MinIO/mc source builds, Compose, Nginx, structured logs, OTel tracing and GitHub Actions validation. |

## Verification actually performed

- Backend solution Release build: zero compiler warnings/errors, with warnings treated as errors.
- Locked NuGet restores pass; NuGet audit reports no known vulnerable packages in the resolved graphs.
- 36 backend unit/API/PostgreSQL tests passed against an isolated portable PostgreSQL 17.7 instance. These include real migration application, account verification/login, refresh replay revocation, unauthenticated/HEAD/CSRF denial, concurrent quota reservations, ancestor-trash isolation, move cycles, sorted scoped cursors, metadata revisions, verified/deduplicated publication, bad-hash cleanup and snapshot/delta consistency.
- 5 Vitest tests passed for formatting, accessible dialog controls, provider-confirmed resume and aborted-upload behavior.
- 2 headless Chromium Playwright workflows passed with HTTP fixtures: authentication/recovery navigation and explorer folder creation/navigation/view switching. A generated explorer screenshot was visually inspected.
- Frontend production TypeScript/Vite build passes; npm audit reports zero vulnerabilities in the locked graph.
- Docker Compose configuration parsed successfully using the standalone Compose CLI. **No container engine is installed here**, so images/Compose runtime were not executed locally.
- Three real MinIO Testcontainers tests are written and compile (multipart resume/range, unauthenticated presigned PUT and empty-object/delete behavior). They were **not executed locally**; CI builds the required image before running them.

These are correctness checks, not a penetration test, large-file benchmark, availability proof or restore certification. PostgreSQL integration tests can use Testcontainers by default or an explicitly disposable external database.

## Remaining work before the architecture can be called complete

1. **Run the actual container stack and storage tests.** Verify both source images build, CLI bucket/IAM initialization succeeds, browser CORS/ETag exposure works, MinIO checksums match the selected AWS SDK, Nginx preserves streaming behavior and multiple API replicas behave correctly.
2. **Prove large-file behavior.** Execute interrupted/resumed 12-GiB transfers and the configured maximum; measure API/Worker memory, SDK buffering, scanning, throughput and proxy behavior. The configured 100-GiB maximum is not a measured capability claim.
3. **Complete storage recovery.** Add periodic provider inventory with two-observation orphan/missing-reference checks, incomplete-upload initiation-gap reconciliation, explicit physical staging budgets and quota ledger reconciliation. Current cleanup covers durable known sessions and verified unreferenced objects, with a secondary incomplete-multipart lifecycle rule.
4. **Finish product features.** Cross-drive background/multipart copy, server-generated sandboxed thumbnails, richer MIME/active-content policy, metadata/tags editing UI, activity UI, filter/sort UI controls, empty-trash orchestration and fuller session/password management screens remain. Current copying is same-drive/current-version only. Current previews are bounded PNG/JPEG originals, not generated thumbnails.
5. **Close API parity gaps.** Not every endpoint/DTO from the design exists verbatim. Ordinary explorer listing has encrypted scope-bound keyset cursors and server sort/kind filters; shared lists, notification/activity/history feeds currently have bounded first pages. Idempotency is strongest for upload initiation/completion; extend receipts to other replayable mutations. Some endpoints still orchestrate simple DB actions directly; split them into narrower module handlers as they grow. Endpoints are explicit v1 but no generated TypeScript/OpenAPI drift pipeline exists yet.
6. **Production security/operations.** Supported storage distribution, secret-manager integration/key rotation, separate credential roles, trusted HTTPS proxy deployment, distributed rate limits and conservative Redis-outage policy, sandbox executor/scanner validation, strict private-share authorization matrix, audit of all download outcomes/admin audit reads, retention/account-erasure policies and operational alerts require completion. Current ASP.NET/Nginx rate limits are local, not a global distributed budget.
7. **Expand verification.** Add full revoke-versus-publish, crossed-move, lost-lease/crash recovery, refresh multi-tab and direct-upload browser tests; test migration upgrades on representative old data; perform image scans and cross-store restore drills. The pipeline is validation infrastructure, not an already run production deployment/CD system.

Deferred decisions are not implemented as fake success responses. Unsupported copy scopes return a typed error; unscannable production content cannot publish; unavailable previews offer download. The configured Compose development scan bypass is explicit and must not reach production.
