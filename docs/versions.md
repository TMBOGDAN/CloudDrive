# Resolved dependency and image baseline

Resolved on 10 December 2026. Exact NuGet graphs are in each project's `packages.lock.json`; the npm graph is in `frontend/package-lock.json`. Restore with locked mode/`npm ci`. Security audit warnings remain build errors rather than being suppressed.

| Area | Resolved release |
| --- | --- |
| Target runtime | .NET 10 / `net10.0` |
| ASP.NET/Identity/EF packages | 10.0.16 |
| Npgsql EF provider | 10.0.3 |
| AWS S3 .NET SDK | 4.1.4.2 |
| OpenTelemetry | 1.21.0 |
| Serilog ASP.NET integration | 10.0.0 |
| Testcontainers | 4.17.0 |
| xUnit | 3.2.2 |
| React / React DOM | 19.3.1 |
| React Router | 7.18.7 |
| TanStack Query / Zustand | 5.108.7 / 5.1.0 |
| Vite / TypeScript | 8.4.2 / 5.9.3 |
| Tailwind | 4.3.5 |
| Vitest / Playwright | 4.1.12 / 1.65.2 |
| Local Node toolchain | 24.24.0, checksum verified against upstream SHASUMS256 |

Older patches were rejected by NuGet audit (Identity, cryptography, telemetry and a test dependency). Patched packages were resolved before the successful build. Keep reviewing advisories after this date.

Base images are pinned by **registry manifest digest**, resolved directly from Docker Hub/Microsoft Container Registry: PostgreSQL 17, Redis 8, Node 24, stable Alpine Nginx, Alpine 3.23 and .NET 10. Literals live with each `FROM`/Compose image reference. Tags are labels; digests fix content. Digests do not prove images are free of vulnerabilities: scan and deliberately update them.

MinIO source is pinned to commit `7aac2a2c5b7c882e68c1ce017d8256be2feea27f`; mc to `77f82e18b5401a65958f1619df6ebb994634bd88`. Both source builds retain licenses. The Go compiler base is digest-pinned; upstream module checksums remain enabled. This is not a supported production distribution. Production adoption remains subject to ADR-014 and provider contract tests.
