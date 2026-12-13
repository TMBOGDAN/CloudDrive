# Running and recovering CloudDrive

## Local development

Install Docker Engine/Desktop with Linux containers, Docker Compose v2+, .NET 10 SDK and Node 24. The `.slnx` is supported by .NET 10. The implementation was also compiled with SDK 11 targeting the installed .NET 10 runtime.

From the repository root:

```powershell
./scripts/setup.ps1
docker compose up --build -d
docker compose logs -f migrator storage-init api worker
```

Open **http://localhost:8080**. Register, then open the verification email at **http://localhost:8025** (Mailpit). Verify the address and sign in. The first MinIO/mc source builds can take several minutes. The MinIO console, when provided by the selected archived source, is at localhost:9001. There are no seeded accounts or shared default passwords; setup generates `.env` secrets and preserves an existing file.

The migrator applies real EF migrations once. Storage initialization creates a private bucket and a non-root application user. API and Worker share a persistent Data Protection key volume so queued email tokens and sharing capabilities survive restarts. The API generates a development-only RSA JWT key in that volume. Deleting the `keys` volume invalidates previously encrypted tokens and signed access tokens.

Compose is explicitly **development configuration**: loopback HTTP, Mailpit, a shared database role and an explicit unscanned-file development option. It is not a hardened production overlay. Keep `ASPNETCORE_ENVIRONMENT` and `DOTNET_ENVIRONMENT` consistent. Outside Development, uploads cannot publish without a configured scanner and the API refuses to generate a production signing key automatically.

For host development, start backing services with Compose, configure `ConnectionStrings__Database`, `ConnectionStrings__Redis`, `Storage__Endpoint`, `Storage__PublicEndpoint`, storage credentials, `App__PublicOrigin=http://localhost:5173`, `App__AllowHttpDevelopment=true`, `App__KeyDirectory`, and `Email__Host/Port`. PostgreSQL/Redis ports are deliberately not published by base Compose: use a local override. Then run:

```powershell
dotnet run --project backend/src/CloudDrive.Migrator
dotnet run --project backend/src/CloudDrive.Api --urls http://localhost:5000
dotnet run --project backend/src/CloudDrive.Worker
cd frontend
npm ci
npm run dev
```

API and Worker must use the **same absolute key directory** outside containers. Frontend configuration contains no credentials. Upload URLs are signed against the externally reachable storage hostname at signing time; changing their host/path afterward breaks the signature.

## Verification

```powershell
dotnet restore backend/CloudDrive.slnx --locked-mode
dotnet build backend/CloudDrive.slnx -c Release --no-restore
dotnet test backend/tests/CloudDrive.Tests -c Release --filter "Category!=Integration&Category!=ObjectStorage"
docker build -t clouddrive-minio:test -f infrastructure/minio/Dockerfile .
dotnet test backend/tests/CloudDrive.Tests -c Release
cd frontend
npm ci
npm run build
npm test
npx playwright install chromium
npm run test:e2e
```

The full backend suite uses Testcontainers for PostgreSQL and a locally built MinIO image. Set `CLOUDDRIVE_MINIO_IMAGE` to override that image with the same tested S3 behavior. Root object-store credentials are used only in fixture setup.

Without Docker, set `CLOUDDRIVE_TEST_DATABASE` to a dedicated test administration database and run with `--filter "Category!=ObjectStorage"`. Its name must start with `clouddrive_test`; never point tests at a user database. The test role needs CREATEDB. Each fixture creates a unique `clouddrive_test_<GUID>` database, applies migrations and drops only that generated database at disposal. This isolates parallel fixture migrations and worker queues. The administration database is preserved.

Playwright tests currently use HTTP fixtures to verify browser workflows. They are **not** a substitute for browser-to-Nginx-to-MinIO uploads. The adapter tests execute real multipart/presigning/range operations when Docker is available. See [implementation status](IMPLEMENTATION_STATUS.md) for what has actually been run.

## Production configuration gates

- Resolve ADR-014: use a supported storage distribution or explicitly accept a reviewed provider replacement. The archived source build is for the portfolio environment.
- Provision RSA signing keys and shared, encrypted Data Protection keys; establish key rotation, backups and recovery ownership.
- Terminate HTTPS at the edge, enable secure refresh cookies (`App:AllowHttpDevelopment=false`), restrict hosts/origins, update CSP `connect-src` for real HTTPS/WSS upload/application origins, and validate signed Host/path forwarding.
- Configure `Storage:ScannerHost/ScannerPort`. Scanner absence/error fails publication closed outside explicit Development. Validate maximum engine stream/file limits; do not assume a default scanner configuration supports 100 GiB.
- Provision separate least-privilege application, worker and migration database/storage credentials, authenticated TLS Redis and monitored storage capacity. Development uses a simpler credential split.
- Complete distributed abuse controls, container/sandbox hardening, inventory reconciliation, operational alerts, maximum-size performance evidence and restore drills listed in the status document.

## Shutdown and cleanup

`docker compose down` stops containers while preserving named volumes. `docker compose down -v` destroys accounts, metadata, keys and file contents; use it only to intentionally reset development data. Worker restarts preserve durable jobs. Failed object cleanup remains eligible for subsequent sweeps. Never manually remove an object referenced by a retained version.

## Backups and recovery

`scripts/backup.ps1` produces a binary-safe PostgreSQL custom archive. This is a local helper, **not** a complete production backup system. Encrypt it before off-host storage, restrict access and configure production WAL/base backups with retention. The bucket needs independently retained backups with exact keys and version history. Copying a live MinIO volume is not consistent backup. Retain source licenses/provenance when redistributing images.

Choose a database recovery point whose referenced objects are all covered by the object backup watermark. Continuous PostgreSQL WAL plus nightly-only object backup does not provide a 15-minute cross-store RPO. Monitor the common recoverable point and test it.

For recovery, stop API/Worker and destructive sweeps; restore the DB into an isolated PostgreSQL instance; restore object keys/versions into an isolated private bucket; restore or intentionally rotate encryption/signing material; validate references, hashes and ownership; invalidate unrecoverable multipart sessions; reconcile reservations and pending jobs; then reopen traffic. Resume cleanup only after missing-reference incidents are understood. Test `pg_restore` against an empty database with the application's PostgreSQL roles, never over a live deployment. Redis is disposable and rebuilt empty.

The architecture's RPO/RTO numbers remain **targets** until a full paired restore is measured. A database dump alone does not establish them.
