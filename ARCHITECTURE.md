# FlashSale — Architecture

FlashSale is a flash-sale ordering system: many users try to buy limited stock at the same
moment, and the system must never oversell. It has two parts:

| Part | Path | Stack |
|------|------|-------|
| **API** | `FlashSale.Api/` | ASP.NET Core (.NET 10) minimal APIs, LMAX Disruptor (`Disruptor` 6.0.1), `System.Threading.Channels`, Sustainsys SAML2, Sylvan CSV |
| **Web UI** | `app/` | React 19 + TypeScript, Vite 8, Tailwind CSS 4 |

---

## 1. System overview

```
                         ┌───────────────────────────────┐
                         │      SAML Identity Provider    │
                         │   (Auth0, see appsettings.json)│
                         └──────────────▲────────────────┘
                                        │ SAML redirect / POST to /Saml2/Acs
┌──────────────┐  https://localhost:8443 │
│   Browser    │─────────────────────────┤
│ (React SPA)  │                         │
└──────┬───────┘                         │
       │ /api, /auth, /Saml2             │
       ▼                                 │
┌──────────────┐  proxy (X-Forwarded-*)  │
│  Vite server │─────────────────────────┘
│  :8443 https │
└──────┬───────┘
       ▼  http://localhost:5072
┌────────────────────────────────────────────────────────────────────────┐
│                        FlashSale.Api (one process)                      │
│                                                                         │
│  Auth (cookie + SAML) → CSRF check → Endpoints                          │
│                                        │                                │
│     POST /api/orders ──► DisruptorEngine (ring buffer, 4096 slots)      │
│                                        │ single consumer                │
│                                        ▼                                │
│                         InventoryReservationHandler                     │
│                                        │ CAS on InventorySchema         │
│                                        ▼ (reserved orders only)         │
│     POST /api/orders/{id}/cancel ──► ServiceChannel (unbounded Channel) │
│                                        │ single reader, handlers in order│
│                              ┌─────────┴─────────┐                      │
│                              ▼                   ▼                      │
│                         OrderWriter      NotificationHandler            │
│                     (Data/Orders.csv)   (Brevo transactional email)     │
│                                                                         │
│  InventorySchema (in-memory, loaded from Data/inventory.csv at start)   │
└────────────────────────────────────────────────────────────────────────┘
```

The UI and API are served from **one origin** (the Vite server proxies `/api`, `/auth` and
`/Saml2` to the API) so the session cookie is first-party and the SAML POST-back works.

---

## 2. Backend (`FlashSale.Api`)

### 2.1 Folder layout

| Folder / file | Responsibility |
|---|---|
| `Program.cs` | Composition root: DI registrations, auth, authorization policies, CSRF middleware, endpoint mapping, starts the Disruptor |
| `Endpoints/AuthEndpoints.cs` | `/auth/login`, `/auth/me`, `/auth/logout` |
| `Endpoints/OrderEndpoints.cs` | Shopper API: products, place / cancel / list own orders |
| `Endpoints/AdminEndpoints.cs` | Admin API: all orders, live stock and price changes; `IsAdmin` rule |
| `OrderEngine/DisruptorEngine.cs` | Wraps the LMAX Disruptor; `PublishOrder` claims a ring-buffer slot and publishes |
| `OrderMassege/OrderEvent.cs` | `OrderEvent` (the ring-buffer slot / message) and `OrderState` enum |
| `Services/InventoryReservationHandler.cs` | The Disruptor's event handler: reserves stock, forwards successful orders to the channel |
| `Inventory/InventorySchema.cs` | In-memory store of products and orders, lock-free reserve / release / update |
| `OrderChannel/ServiceChannel.cs` | Unbounded `Channel<OrderEvent>` + background loop that runs every `ServiceHandler` |
| `Model/ServicesHandler.cs` | `ServiceHandler` interface for post-reservation side effects |
| `Services/OrderWriter.cs` | `ServiceHandler` — appends each event to `Data/Orders.csv` |
| `Services/NotificationHandler.cs` | `ServiceHandler` — sends order status email via the Brevo API |
| `Services/OrderCancellation.cs` | Releases a reservation and publishes a `CANCELLED` event to the channel |
| `Model/Product.cs` | Product entity (mapped from `inventory.csv` columns) |
| `Data/inventory.csv` | Seed catalogue; read once at startup |
| `Data/Orders.csv` | Append-only order event log (output) |
| `load-test-orders.sh` | Concurrent `curl` load generator for `POST /api/orders` |

### 2.2 Order pipeline

Ordering is split into a **hot path** that decides "did you get the stock?" and a
**cold path** that does slow I/O afterwards.

#### Hot path — LMAX Disruptor

1. `POST /api/orders` validates the body (`ProductId > 0`, `Quantity > 0`, `Price >= 0`).
2. `DisruptorEngine.PublishOrder` assigns an order ID with `Interlocked.Increment`, claims the
   next ring-buffer sequence, fills the pre-allocated `OrderEvent` in place
   (`state = INITIALIZED`, user ID = authenticated `Name` claim) and publishes it.
3. The endpoint returns **`202 Accepted`** with `{ orderId, status: "INITIALIZED" }` immediately
   — the client does not wait for the reservation result.

Disruptor configuration (`DisruptorEngine` constructor, `Program.cs`):

| Setting | Value | Why |
|---|---|---|
| Ring size | 4096 | Power of two, pre-allocated `OrderEvent` slots — no per-order allocation on the hot path |
| Producer type | `ProducerType.Multi` | Many request threads publish concurrently |
| Wait strategy | `BusySpinWaitStrategy` | Lowest latency; the consumer thread spins on a CPU core |
| Consumers | one `InventoryReservationHandler` | Single consumer = orders are applied in sequence order |

`OrderEvent` carries seven padding `long`s to reduce false sharing between adjacent slots.

#### Reservation — `InventoryReservationHandler` → `InventorySchema.TryReserv`

For each event:

1. Read the current `Product` from the `ConcurrentDictionary`.
2. If the product is missing or `stock < qty` → event state set to `FAILED`, nothing else happens.
3. Otherwise clone the product, subtract the quantity and swap it in with
   `TryUpdate(id, updated, current)` (**compare-and-swap**). On a lost race, retry.
4. On success, store a snapshot of the order under `_orders[userId][orderId]` with state
   `RESERVED` and a reservation token `"{productId}-{UtcTicks}"`.
5. The handler copies the event into a new `OrderEvent` (the ring slot will be reused) and
   writes it to `ServiceChannel`.

The CAS is what guarantees **no overselling**: although there is only one Disruptor consumer,
admin restocks and cancellations modify the same product concurrently from request threads,
and every writer uses the same clone-and-swap pattern.

#### Cold path — `ServiceChannel`

`ServiceChannel` is an unbounded `Channel<OrderEvent>` (`SingleReader = true`). Its
constructor starts a background loop which, for every event, awaits each registered
`ServiceHandler` **sequentially**. A handler exception is logged and does not stop the other
handlers or later events.

Registered handlers (order of registration in `Program.cs`):

1. **`OrderWriter`** — appends `OrderId,UserId,ProductId,Quantity,Price,Timestamp,Status` to
   `Data/Orders.csv` and flushes after every line. Writes the header if the file is new.
2. **`NotificationHandler`** — POSTs to Brevo `smtp/email` with an HTML status email. Silently
   skipped unless `Brevo:ApiKey` and `Brevo:SenderEmail` are set. Recipient is the user ID if
   it contains `@`, otherwise `{userId}@{Brevo:RecipientDomain}`.

To add a new side effect (e.g. a database writer or webhook), implement `ServiceHandler` and
register it as `builder.Services.AddSingleton<ServiceHandler, YourHandler>()`.

### 2.3 Cancellation

`POST /api/orders/{orderId}/cancel` → `OrderCancellation.PublishCancellation`:

1. `InventorySchema.TryRelease` looks the order up **under the caller's user ID** (users can only
   cancel their own orders), removes it from `_orders`, and adds the quantity back to stock
   with the same CAS loop.
2. The released order is marked `CANCELLED` and written to `ServiceChannel`, so it is logged to
   CSV and emailed like any other event.
3. Returns `202` with `{ orderId, status: "CANCELLED" }`, or `404` if the order isn't found.

Cancellation bypasses the Disruptor; it runs directly on the request thread.

### 2.4 Order state machine

```
INITIALIZED ──(stock reserved)──► RESERVED ──(user cancels)──► CANCELLED
     │
     └──(no product / not enough stock)──► FAILED
```

`PUBLISHED` exists in `OrderState` but is not currently set anywhere.

### 2.5 Data storage

All live state is **in memory** inside the `InventorySchema` singleton:

| Store | Type | Contents |
|---|---|---|
| `_inventory` | `ConcurrentDictionary<int, Product>` | Current stock and price per product |
| `_orders` | `ConcurrentDictionary<string, ConcurrentDictionary<long, OrderEvent>>` | Reserved orders, keyed by user ID then order ID |

Files:

- `Data/inventory.csv` is read once at startup (Sylvan CSV maps columns `_Id,_Name,_Category,_Type,_Qty,_Price,_Description,_Specs` to `Product`).
  `_Specs` is a `key=value;key=value` string, parsed into a dictionary for API responses.
- `Data/Orders.csv` is write-only — an audit log. It is not read back on startup.

Paths are relative (`./Data/...`), so the API must be started from the `FlashSale.Api` directory.

### 2.6 Authentication and authorization

**Sign-in (SAML 2.0, Sustainsys.Saml2)**

1. SPA navigates to `/auth/login?returnUrl=/...` → `Challenge` with the SAML scheme → redirect to the IdP.
2. IdP POSTs the assertion to `/Saml2/Acs` (proxied through Vite).
3. `AcsCommandResultCreated` rewrites claims: the IdP's `name` attribute becomes `display_name`,
   and the **NameID** (e.g. Auth0 `user_id`) becomes `ClaimTypes.Name`. That NameID is the
   user ID orders are stored under.
4. A cookie session is issued: `flashsale.session`, `HttpOnly`, `Secure`, `SameSite=Lax`,
   8 h sliding expiration.

Unauthenticated / forbidden API calls return `401` / `403` instead of redirects, so the SPA
can handle them. `/auth/logout` ends only the local session (no SAML single logout).

SAML settings live under `Saml` in `appsettings.json`: `SpEntityId`, `PublicOrigin`
(`https://localhost:8443/` — the UI origin), `IdpEntityId`, `IdpMetadataUrl`.

**Authorization**

- Fallback policy: every endpoint requires an authenticated user unless marked `AllowAnonymous`.
- `Admin` policy (`AdminEndpoints.IsAdmin`): the user has role `admin` from the IdP, **or** their
  NameID or email is listed in `Admin:Users` (config), or matches a hard-coded email in `IsAdmin`.

**CSRF**

Because auth is cookie-based, a middleware rejects any non-GET/HEAD/OPTIONS request to `/api/*`
or `/auth/*` that lacks the header `X-CSRF: 1` (`400 Missing X-CSRF header.`). Cross-site
form posts cannot set custom headers; the SPA's `apiRequest` always adds it.

**Forwarded headers**

`UseForwardedHeaders` trusts `X-Forwarded-For/Proto/Host` (from loopback by default) so the API
sees the browser's `https://localhost:8443` origin behind the Vite proxy.

### 2.7 HTTP API reference

| Method | Route | Auth | Body | Response |
|---|---|---|---|---|
| GET | `/auth/login?returnUrl=` | anonymous | — | 302 to IdP |
| GET | `/auth/me` | anonymous | — | `200 { username, email, displayName, isAdmin }` or `401` |
| POST | `/auth/logout` | anonymous | — | `204` |
| GET | `/api/products` | user | — | `200 [ { id, name, category, type, stock, price, description, specs } ]` |
| POST | `/api/orders` | user | `{ productId, quantity, price }` | `202 { orderId, status: "INITIALIZED" }` / `400` |
| GET | `/api/orders` | user | — | `200 [ { orderId, productId, quantity, price, timestamp, status } ]` (caller's reserved orders) |
| POST | `/api/orders/{orderId}/cancel` | user | — | `202 { orderId, status: "CANCELLED" }` / `404` |
| GET | `/api/claims` | user | — | `200 [ { type, value } ]` (debug) |
| GET | `/api/admin/orders` | admin | — | `200 [ { orderId, userId, productId, quantity, price, timestamp, status } ]`, newest first |
| PATCH | `/api/admin/products/{productId}` | admin | `{ stockDelta?, price? }` | `200 product` / `400` / `404` |

Admin stock changes are a **delta** (not an absolute value) applied with CAS, so a restock never
overwrites reservations made in between. A delta that would make stock negative is rejected.

### 2.8 Dependency injection

| Service | Lifetime | Notes |
|---|---|---|
| `InventorySchema` | Singleton | Loads CSV in constructor |
| `ServiceChannel` | Singleton | Receives `IEnumerable<ServiceHandler>`; starts the reader loop |
| `ServiceHandler` → `OrderWriter` | Singleton | Holds an open `StreamWriter` |
| `ServiceHandler` → `NotificationHandler` | Singleton (factory) | Typed `HttpClient` with Brevo base URL |
| `OrderCancellation` | Singleton | |
| `DisruptorEngine` | Singleton | Ring size 4096; `Start()` called in `Program.cs` before `app.Run()` |

---

## 3. Frontend (`app`)

| File | Responsibility |
|---|---|
| `src/main.tsx` | React entry point |
| `src/auth.ts` | Session helpers (`getSession`, `login`, `logout`) and `apiRequest` — same-origin fetch with cookies, `X-CSRF: 1`, maps `401` to `UnauthorizedError` |
| `src/App.tsx` | Shopper UI: sign-in, product grid with category filter (hides out-of-stock), order modal, "My orders" with cancel, theme switcher |
| `src/AdminConsole.tsx` | Admin UI (shown when `/auth/me` returns `isAdmin`): all orders and products, refreshes every 5 s, edits price / stock delta via `PATCH` |
| `vite.config.ts` | Dev server on `https://0.0.0.0:8443`, proxies `/api`, `/auth`, `/Saml2` to `API_PROXY_TARGET` (default `http://localhost:5072`) with `xfwd` |

The UI never handles tokens — the session lives entirely in the HttpOnly cookie.

Placing an order calls `POST /api/orders` and then re-fetches `GET /api/orders`; because
reservation is asynchronous, the new order appears once the Disruptor has processed it.

---

## 4. Running locally

```sh
# 1. API (from FlashSale.Api so ./Data paths resolve)
cd FlashSale.Api
dotnet run --launch-profile http          # http://localhost:5072

# 2. HTTPS certificate for the UI (once)
cd ../app
dotnet dev-certs https --trust
dotnet dev-certs https --export-path .cert/localhost.pem --format Pem --no-password

# 3. UI
pnpm install
pnpm dev                                    # https://localhost:8443
```

Configuration (via `appsettings*.json`, environment variables or user secrets):

| Key | Purpose |
|---|---|
| `Saml:*` | IdP / SP settings (see §2.6) |
| `Admin:Users` | Array of NameIDs or emails granted admin |
| `Brevo:ApiKey` | Brevo API key — keep in user secrets / env, not in source |
| `Brevo:SenderEmail`, `Brevo:SenderName`, `Brevo:RecipientDomain` | Email settings |
| `API_PROXY_TARGET` (UI env) | Where Vite proxies API calls |

---

## 5. Design trade-offs and known limitations

- **Single process, in-memory state.** Inventory and orders are lost on restart; the order ID
  counter restarts at 1 (visible as duplicate IDs in `Orders.csv`). Scaling out to several
  instances would oversell, since each has its own inventory.
- **Asynchronous result.** `POST /api/orders` always returns `202`, even if the reservation later
  fails. `FAILED` orders are not stored, logged to CSV or emailed, so the client can only infer
  failure by the order not appearing in `GET /api/orders`.
- **Client-supplied price.** The order price comes from the request body and is not checked
  against the product's current price.
- **Cancelled orders disappear** from `GET /api/orders` because `TryRelease` removes them; the
  CSV log is the only record.
- **Busy-spin consumer** keeps one CPU core at 100% even when idle.
- **Unbounded channel / sequential handlers.** A slow email API slows the CSV writer and lets
  the channel grow without limit under load.
- **Hard-coded admin email** in `AdminEndpoints.IsAdmin`; prefer `Admin:Users` or an IdP role.
- **Stale tooling.** `load-test-orders.sh` and `Users.http` predate cookie auth and the `X-CSRF`
  header (and `Users.http` still references the removed `/api/users` endpoints); requests from
  them will be rejected until updated.
