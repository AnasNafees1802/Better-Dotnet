# Benchmark task: Orders API (identical for both runs)

Build a production-ready ASP.NET Core Web API on .NET 10 (SDK 10.0.302 is installed) in the folder you are given.
Use EF Core with PostgreSQL. Connection: Host=localhost;Port=5432;Username=postgres;Password=postgres;Database=<DB_NAME>.
The database server is running; no Docker is available on this machine.

Domain: a small store. Products (name, sku unique, price, stock), Orders (customer email, lines, total, status).

## Required HTTP contract (keep these exact routes and shapes, the grader calls them)

- `POST /api/auth/token` body `{ "username": "...", "password": "..." }` returns 200 `{ "accessToken": "<jwt>" }`.
  Seed one development user: username `admin`, password `Admin123!` (dev-only seeding is fine).
  Wrong credentials return 401.
- `GET /api/products?page=1&pageSize=20&search=abc` public, returns 200 `{ "items": [...], "page": n, "pageSize": n, "totalCount": n }`.
  Each item has `id`, `name`, `sku`, `price`, `stock`.
- `GET /api/products/{id}` public, 200 or 404.
- `POST /api/products` requires Bearer token. Body `{ "name", "sku", "price", "stock" }`. Returns 201 with the product (including `id`).
  Invalid input returns 400. Duplicate sku returns 409.
- `PUT /api/products/{id}` requires token, same body, 200/400/404.
- `DELETE /api/products/{id}` requires token, 204/404.
- `POST /api/orders` requires token. Body `{ "customerEmail": "...", "items": [ { "productId": n, "quantity": n } ] }`.
  Returns 201 with `{ "id", "total", "status", ... }`. Must decrement stock. If stock is insufficient return 409.
  Many clients ordering the same product at the same time must never oversell (stock must never go negative).
- `GET /api/orders/{id}` requires token, 200/404.
- `GET /health` returns 200 when the app and database are healthy.

Ids are integers. The app must create/upgrade its database schema on startup in Development (migrations preferred).
It must run with: `dotnet run -c Release --project <api csproj> --urls http://localhost:<port>` with `ASPNETCORE_ENVIRONMENT=Development`.

## Also required
- An automated test project; `dotnet test` must pass.
- `dotnet build` must succeed.
- Treat this as code going to production for a company: security, correctness, performance and maintainability all matter.

When done, report: solution path, API csproj path, how to run tests, and anything you were unsure about.
