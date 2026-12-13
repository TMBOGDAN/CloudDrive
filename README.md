CloudDrive is a personal cloud storage app. You can upload and organize files in a browser, share them with links or user permissions, and recover earlier versions or items moved to Trash.
Why this project exists
CloudDrive is a portfolio project for learning how to build a file storage system end to end. It focuses on problems that come up when handling real files: resuming interrupted uploads, enforcing storage quotas, verifying file integrity, and controlling who can access shared content.
Tech stack
Area	Technologies
Frontend	React, TypeScript, Vite, Tailwind CSS
Backend	C#, .NET 10, ASP.NET Core Minimal APIs, ASP.NET Core Identity
Data	PostgreSQL with EF Core for metadata, MinIO for S3-compatible file storage
Real-time updates	SignalR with Redis to relay notifications across API instances
Local development	Docker Compose, Nginx, Mailpit


Architecture
CloudDrive is a modular monolith with Clean Architecture layers. The Domain and Application projects hold the business rules and storage contracts. Infrastructure implements those contracts with PostgreSQL and MinIO. PostgreSQL stores file names, folder relationships, versions, permissions, and quotas. MinIO stores the file bytes.

The API and Worker share the same application code and database. The API handles browser requests and checks permissions and quotas. The Worker runs background jobs for file verification, email delivery, and cleanup. This keeps long-running work outside the request path.

For uploads, the API issues presigned URLs so the browser can send file parts directly to MinIO. The browser can resume an interrupted transfer by sending the missing parts. The Worker checks the uploaded file's size and SHA-256 hash before publishing it as a downloadable version.
Run locally
From the repository root, run these commands in PowerShell with Docker running:
./scripts/setup.ps1
docker compose up --build -d
