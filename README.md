# FlashSale

FlashSale is an ordering system for flash sales, when many shoppers try to buy limited stock at the same moment. Its main goal is to **never oversell inventory**, while still accepting orders quickly under heavy load.

- **Fast order path:** an [LMAX Disruptor](https://github.com/disruptor-net/Disruptor-net) ring buffer puts incoming orders in a single sequence. Stock is reserved with compare-and-swap (CAS) updates on an in-memory store.
- **Background side effects:** a `System.Threading.Channels` pipeline writes the order log (CSV) and sends status emails (Brevo) without slowing down order acceptance.
- **Secure sessions:** users sign in with SAML 2.0 (Auth0) and get an HttpOnly cookie session. State-changing requests are protected against CSRF.
- **Load tested:** tested with 100,000 simultaneous order requests.

## Documentation

| Document | Contents |
|----------|----------|
| [`ARCHITECTURE.md`](ARCHITECTURE.md) | Architecture overview, diagrams and request flows |
| [`Docs/FlashSale_Detailed_System_Architecture.docx`](Docs/FlashSale_Detailed_System_Architecture.docx) | Detailed system design: concurrency, data, security, failure modes, testing, troubleshooting |

## Tech stack

| Part | Path | Stack |
|------|------|-------|
| API | `FlashSale.Api/` | .NET 10 minimal APIs, Disruptor 6.0.1, System.Threading.Channels, Sustainsys.Saml2, Sylvan CSV |
| Web UI | `app/` | React 19, TypeScript, Vite 8, Tailwind CSS 4 |
| Identity | external | SAML 2.0 identity provider (Auth0) |
| Email | external | Brevo transactional email API |

## How it works

```
Browser ──https://localhost:8443──▶ Vite dev server ──/api, /auth, /Saml2──▶ API (localhost:5072)
                                                                              │
   POST /api/orders ─▶ DisruptorEngine (ring buffer, 4096 slots)               │
                          │                                                   │
                          ▼                                                   │
                InventoryReservationHandler ── CAS on in-memory inventory      │
                          │ (RESERVED)                                        │
                          ▼                                                   │
                ServiceChannel (background) ─▶ OrderWriter  → Data/Orders.csv  │
                                            └▶ NotificationHandler → Brevo     │
```

Order states: `INITIALIZED → RESERVED → CANCELLED`, or `INITIALIZED → FAILED` when the product doesn't exist or there isn't enough stock.

`POST /api/orders` returns `202 Accepted` right away. The order is reserved in the background, so a successful order shows up in `GET /api/orders` a moment later. A failed reservation never shows up there.

## Project structure

```
FlashSale/
├── FlashSale.Api/
│   ├── Program.cs                 # DI, auth, CSRF middleware, endpoint mapping, Disruptor startup
│   ├── Endpoints/                 # AuthEndpoints, OrderEndpoints, AdminEndpoints
│   ├── OrderEngine/               # DisruptorEngine
│   ├── OrderMassege/              # OrderEvent + OrderState
│   ├── Inventory/                 # InventorySchema (in-memory store, CAS reserve/release/update)
│   ├── OrderChannel/              # ServiceChannel (background side-effect pipeline)
│   ├── Services/                  # InventoryReservationHandler, OrderWriter, NotificationHandler, OrderCancellation
│   ├── Model/                     # Product, ServicesHandler contract
│   ├── Data/                      # inventory.csv (catalogue), Orders.csv (order event log)
│   └── load-test-orders.sh        # concurrent order load test
├── app/
│   └── src/                       # main.tsx, App.tsx, AdminConsole.tsx, auth.ts
├── Docs/                          # detailed design document
└── ARCHITECTURE.md
```

## Getting started

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/)
- Node.js and [pnpm](https://pnpm.io/)
- A SAML 2.0 identity provider (for example an Auth0 SAML application)
- Optional: a Brevo account, for order emails

### 1. Configure the API

The `appsettings*.json` files are **not committed**, because they hold environment-specific and sensitive values. Create `FlashSale.Api/appsettings.json` yourself:

```json
{
  "Logging": { "LogLevel": { "Default": "Information", "Microsoft.AspNetCore": "Warning" } },
  "Saml": {
    "SpEntityId": "https://localhost:8443/Saml2",
    "PublicOrigin": "https://localhost:8443/",
    "IdpEntityId": "<your IdP entity ID>",
    "IdpMetadataUrl": "<your IdP SAML metadata URL>"
  },
  "Brevo": {
    "BaseUrl": "https://api.brevo.com/v3/",
    "SenderEmail": "",
    "SenderName": "FlashSale",
    "RecipientDomain": ""
  },
  "Admin": { "Users": [] },
  "AllowedHosts": "*"
}
```

Keep the Brevo API key out of files. Use user secrets instead:

```sh
cd FlashSale.Api
dotnet user-secrets set "Brevo:ApiKey" "<your-brevo-api-key>"
```

To make someone an admin, add their SAML NameID or email to `Admin:Users`. For local-only settings, put them in `appsettings.Development.json`.

### 2. Run the API

Start it from inside `FlashSale.Api`, because the `./Data/...` paths are relative to the working directory:

```sh
cd FlashSale.Api
dotnet run --launch-profile http      # http://localhost:5072
```

### 3. Run the web UI

```sh
cd app
# one-time: trust and export the .NET dev certificate for HTTPS
dotnet dev-certs https --trust
dotnet dev-certs https --export-path .cert/localhost.pem --format Pem --no-password

pnpm install
pnpm dev                               # https://localhost:8443
```

Open <https://localhost:8443>. Vite proxies `/api`, `/auth` and `/Saml2` to the API, so the browser sees a single origin. To point it at a different backend, set `API_PROXY_TARGET`.

## API reference

| Method | Route | Access | Description |
|--------|-------|--------|-------------|
| GET | `/auth/login?returnUrl=` | Anonymous | Redirect to the identity provider |
| GET | `/auth/me` | Anonymous | Current session `{ username, email, displayName, isAdmin }` or `401` |
| POST | `/auth/logout` | Anonymous | End the local session (`204`) |
| GET | `/api/products` | User | Product catalogue |
| POST | `/api/orders` | User | Body `{ productId, quantity, price }` → `202 { orderId, status }` |
| GET | `/api/orders` | User | The caller's reserved orders |
| POST | `/api/orders/{orderId}/cancel` | User | Cancel an order and release its stock → `202` or `404` |
| GET | `/api/claims` | User | Debug: the caller's claims |
| GET | `/api/admin/orders` | Admin | All orders, newest first |
| PATCH | `/api/admin/products/{productId}` | Admin | Body `{ stockDelta?, price? }` |

Every non-GET request under `/api/` and `/auth/` must include the header `X-CSRF: 1`. The UI's `apiRequest` helper adds it for you.

## Load testing

```sh
cd FlashSale.Api
REQUEST_COUNT=100000 CONCURRENCY=1000 PRODUCT_ID=1 ./load-test-orders.sh
```

Environment variables: `BASE_URL`, `REQUEST_COUNT`, `CONCURRENCY`, `PRODUCT_ID`, `QUANTITY`, `PRICE`.

The script was written before cookie authentication and CSRF were added. To get accepted orders, give it a valid session cookie and the `X-CSRF: 1` header.

## Known limitations

- Inventory and orders live in memory and are **lost when the process restarts**. The order ID counter also restarts at 1. `Orders.csv` is an audit log and is not replayed on startup.
- The side-effect channel is unbounded, so a slow email provider can make the backlog grow.
- `BusySpinWaitStrategy` keeps one CPU core busy even when the API is idle.
- Logout ends only the local session. SAML single logout isn't implemented.
- `/api/claims` is a debug endpoint. Restrict or remove it before going to production.

See the [detailed design document](Docs/FlashSale_Detailed_System_Architecture.docx) for failure modes, security observations and troubleshooting.
