# Payment Gateway

An ASP.NET Core 8 API that lets a merchant take a card payment and look it up later. A payment is validated, sent to an acquiring bank (a simulator), and comes back **Authorized** or **Declined**. Invalid requests are **Rejected** with a `400` before the bank is called.

| Endpoint | Does |
|---|---|
| `POST /api/payments` | Validates the payment, asks the bank, stores and returns the result |
| `GET /api/payments/{id}` | Returns a stored payment |
| `GET /health` | Liveness check |

## Running it

**From source (needs the .NET 8 SDK):**
```
docker compose up -d
dotnet run --project src/PaymentGateway.Api
```
`docker compose up -d` starts only the bank simulator, in the background, as in the original template. The gateway is on `https://localhost:7092` or `http://localhost:5067`, with Swagger at `/swagger`.

**Everything in Docker (no .NET SDK needed):**
```
docker compose --profile gateway up --build
```
This also builds and starts the gateway, on `http://localhost:5080` with Swagger at `http://localhost:5080/swagger`. It's a different port, so it can run alongside `dotnet run`.

**Tests:**
```
dotnet test
```
No Docker needed: the tests stub the bank with WireMock.

**Trying it out:** the simulator decides from the card number's last digit. Odd is authorized, even is declined, and `0` makes the bank unavailable (`502`).

## How it fits together

```
PaymentsController   HTTP only: validate, call the service, map the result to 201 / 400 / 502 / 504
  ├─ PostPaymentRequestValidator   FluentValidation; every rule for a Rejected request
  └─ PaymentService                asks the bank, stores the payment, logs the outcome
       ├─ IBankClient → BankClient       the only code that knows the bank's JSON format
       └─ IPaymentsRepository            in memory (ConcurrentDictionary)
```

| Folder | Holds |
|---|---|
| `src/PaymentGateway.Api/Controllers` | The HTTP endpoints |
| `src/PaymentGateway.Api/Validation` | The request validator and supported currencies |
| `src/PaymentGateway.Api/Services` | `PaymentService` and the repository |
| `src/PaymentGateway.Api/Bank` | The bank client and its contract |
| `src/PaymentGateway.Api/Models` | The request, the stored `Payment`, and the response |
| `test/PaymentGateway.Api.Tests` | Validator boundary tests, bank client tests against WireMock, and end-to-end API tests |

**Tests, from cheapest to widest:**
- **Validator:** every rule at its boundaries, with a fixed "now" from `FakeTimeProvider`.
- **Bank client:** every bank answer (authorized, declined, `503`, `400`, `500`, unreadable, timeout, unreachable) against a real HTTP stub.
- **API:** the whole app in memory through `WebApplicationFactory`, with WireMock as the bank. These check status codes, headers, the GET-after-POST round trip, and that no card number or CVV is ever returned.

## Assumptions
- **One merchant, no authentication:** see [What I'd add next](#what-id-add-next).
- **Storage is in memory,** as the brief allows. Payments are lost on restart.
- **"Rejected" is a `400`, not a stored payment:** nothing was sent to the bank, so there's nothing to retrieve.
- **A card is valid until the end of its expiry month,** so the current month is accepted.
- **Only `GBP`, `USD` and `EUR` are supported,** as the brief asks for at most three currencies.
- **The bank being unavailable is a `502`, and a bank timeout is a `504`. Neither stores anything.**
- **.NET 8, as in the template.** It went out of support in November 2026, so a real deployment would move to .NET 10, the current long-term support release.

## API design

This section is the contract between **merchants and the gateway**. The gateway-to-bank contract belongs to the bank (the simulator), and the gateway translates between the two in its bank client, so merchants never see the bank's format.

### Conventions
- **JSON naming:** camelCase. This is ASP.NET's default and is used consistently across requests, responses and errors.
- **Money:** integer amounts in the currency's minor unit, e.g. £10.50 is `1050`. Integers avoid floating-point rounding errors.
- **Enums:** serialised as strings using `JsonStringEnumConverter`, so `"Authorized"` reads on its own instead of a number that has to be cross-referenced.
- **Errors:** Problem Details (RFC 9457), the standard HTTP error shape that ASP.NET uses. Every key in a validation response's `errors` object is the name of a request field, so merchants can map errors to their form inputs without special cases.
- **Supported currencies:** `GBP`, `USD`, `EUR`. Anything else is rejected with a `400`.
- **Sensitive data:** the full card number and CVV are accepted but never returned in any response or error, and never logged.

### POST /api/payments

**Request**
```json
{
  "cardNumber": "2222405343248877",
  "expiryMonth": 5,
  "expiryYear": 2030,
  "currency": "GBP",
  "amount": 1050,
  "cvv": "345"
}
```

| Field | Rules |
|---|---|
| `cardNumber` | Required. 14-19 characters, digits `0-9` only (no spaces or dashes). |
| `expiryMonth` | Required. 1-12. |
| `expiryYear` | Required. At most `9999`, because the bank's `MM/yyyy` format can't hold more digits. Month and year together must not be in the past. The current month is valid, because a card works until the end of its expiry month. |
| `currency` | Required. Exactly `GBP`, `USD` or `EUR` (uppercase, as ISO 4217 defines them; `gbp` is rejected). |
| `amount` | Required. Integer greater than 0, in minor units. |
| `cvv` | Required. 3-4 characters, digits `0-9` only. |

All rules live in one FluentValidation validator, the single source of truth for what is Rejected. The request model is deliberately all-nullable: if it enforced "required" itself, deserialization would fail before the validator ran, returning a `$` error key and only the first problem.

Types are strict: `"amount": "1050"` is rejected, although ASP.NET's defaults would accept a number sent as a string.

**Unreadable bodies:** a value of the wrong JSON type (e.g. `"amount": "ten"`) or broken JSON fails during deserialization, before the validator runs. ASP.NET's own messages quote the offending JSON, so `"cvv": n7391` would echo the CVV back, and they name .NET types. The gateway replaces them: the key is still the field (`amount`, or `$` for the body as a whole), and the message is generic, e.g. "The value has the wrong type or format."

Known limitation: such a request reports only the first unreadable value, not every problem, because deserialization stops there and the validator never runs.

Why:
- **`cardNumber` is a string:** it's an identifier, not a quantity. We never do maths on it, and a numeric type would drop leading zeros.
- **`cvv` is a string:** it's an identifier, not a quantity that we do maths on. Also a numeric type would drop leading zeros.
- **`expiryMonth` and `expiryYear` are separate numbers:** Copying the format of the acquiring bank locks us into that format. If a second acquiring bank is added with a different format we can't easily change the format to match. Storing separate numbers allows us to keep facts about the payment which decouples our contract from the acquiring bank. Also 2 numbers are easy to type and range check rather than a free text field which would allow `04/2026` or `04-2026`, which would all need to be parsed.
- **`amount` is an `int`:** it is a quantity, so it's a number. An `int` caps a single payment at £21,474,836.47 or 2,147,483,647 JPY. That's an accepted, known limitation; a `long` would remove it if needed.

**Response: Authorized or Declined → `201 Created`**

Header: `Location: /api/payments/3fa85f64-5717-4562-b3fc-2c963f66afa6`
```json
{
  "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "status": "Authorized",
  "cardNumberLastFour": "8877",
  "expiryMonth": 5,
  "expiryYear": 2030,
  "currency": "GBP",
  "amount": 1050
}
```
Why:
- **`201` for both outcomes:** the bank made a decision either way, so a payment resource is created, stored and retrievable via GET. The `Location` header points to it.
- **Declined is not a `4xx`:** a decline is a valid business outcome, not a mistake in the request.
- **Only the last four card digits come back:** returning the full card number is a compliance risk.
- **One response model:** the template's GetPaymentResponse and PostPaymentResponse were identical, so I merged them into `PaymentResponse`. Separate classes only told a reader whether a body came from a GET or a POST, and cost every developer a decision about which one to use.

**Response: Rejected (invalid input) → `400 Bad Request`**
```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "One or more validation errors occurred.",
  "status": 400,
  "errors": {
    "expiryMonth": [ "The expiry date must be in the future." ],
    "expiryYear": [ "The expiry date must be in the future." ],
    "cvv": [ "CVV must be 3 or 4 digits." ]
  },
  "traceId": "00-0a162201b81041c8b2668d87f494543b-dc1ec40c6d97feeb-00"
}
```
Why:
- **No payment is created:** the request fails validation, so the bank is never called, nothing is stored and there is no id. A `400` meets the brief's "Rejected" requirement because it tells the merchant the request was rejected and why.
- **`Rejected` is removed from `PaymentStatus`:** no stored payment can ever have that status, so the value would never be used.
- **Every invalid field is reported at once,** so the merchant can fix everything in one go. Each field reports only its first problem: a missing card number says "required", not "required", "too short" and "digits only".
- **`traceId`** is added by ASP.NET to every error response (`400`, `404`, `502`, `504`). A merchant can quote it to support, and every log line for that request carries the same `TraceId` (see [Logging](#logging)).
- **An invalid expiry month + year combination** is reported against both `expiryMonth` and `expiryYear`. Neither field is wrong on its own, the combination is, and changing either one could fix it. Reporting both keeps to the rule that every error key is a request field.
- **From the merchant's point of view:** their checkout page can highlight both expiry inputs in red with the same generic "error key → form field" code it uses for every other error, and the shopper corrects whichever one is wrong.

**Response: bank unavailable → `502 Bad Gateway`**
```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.6.3",
  "title": "Bad Gateway",
  "status": 502,
  "detail": "The bank could not process the payment. No payment was created.",
  "traceId": "00-6c1d5c8e2f4a4b0e9d3f7a1b2c3d4e5f-8a9b0c1d2e3f4a5b-00"
}
```
Why:
- **Not `500`:** this is a known, expected failure, not a bug in our code. A `500` would hide where the problem is.
- **`502` rather than `503`:** the gateway itself is up; the server behind it (the acquiring bank) failed. `502` tells the merchant exactly that.
- **Retrying and storage:** nothing is stored, so a GET would return `404`. When the bank answers `503` or can't be reached, it made no decision, so retrying is safe.

**Response: bank timed out → `504 Gateway Timeout`**
```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.6.5",
  "title": "Gateway Timeout",
  "status": 504,
  "detail": "The bank did not respond in time, so the outcome is unknown. Retrying may charge the card twice.",
  "traceId": "00-d9da9be901dc2837691f89316f78b622-e5a6de53114369d5-00"
}
```
Why:
- **Separate from `502` because the merchant must act differently.** After a `502` the bank made no decision, so a retry is safe. After a `504` the bank may have charged the card, so an automatic retry could charge the shopper twice. The merchant should hold the order for reconciliation or ask the shopper first.
- **`504` is the standard status for this:** the server behind the gateway didn't answer in time.
- **Nothing is stored,** as with a `502`: we have no decision to record. So an idempotency key on its own wouldn't make a retry safe: there'd be no stored result to return, and the retry would go to the bank again. That needs the payment saved as Pending before the bank is called (see [What I'd add next](#what-id-add-next)).
- **Known limitation:** a bank `500`, or a `200` we can't read, also leaves the outcome uncertain, but returns `502`. Only a timeout is certain to be ambiguous, so only a timeout gets `504`.

### GET /api/payments/{id}

**Found → `200 OK`**
```json
{
  "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "status": "Authorized",
  "cardNumberLastFour": "8877",
  "expiryMonth": 4,
  "expiryYear": 2028,
  "currency": "GBP",
  "amount": 1050
}
```
Why: GUID ids can't be guessed. The status is a string, so it reads on its own. The last four is a string, so leading zeros survive. The amount is in minor units, so there's no floating-point rounding. Neither the CVV nor the bank's authorization code is returned.

**Not found → `404 Not Found`**
```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.5",
  "title": "Not Found",
  "status": 404,
  "traceId": "00-1f2e3d4c5b6a49788796a5b4c3d2e1f0-0f1e2d3c4b5a6978-00"
}
```
An id that isn't a GUID (e.g. `/api/payments/abc`) gets the same `404` Problem Details body, since no payment can have that id.

Why: the resource doesn't exist. It's a client-side problem, so the merchant shouldn't retry with the same id. Once there are merchant accounts, asking for another merchant's payment should also return `404` rather than `403`, so the response doesn't reveal that the id exists.

### Bank integration
- **One class owns the bank's contract.** `BankClient` translates to the bank's snake_case JSON and `"MM/yyyy"` expiry, and its request/response records are private, so a change at the bank only touches that class.
- **A `400` from the bank** is treated as Unavailable (a `502` to the merchant), because no decision was made. It is logged as an Error, not a Warning: our validation should make it impossible, so it means our rules and the bank's disagree.
- **A `200` without the `authorized` flag** is treated as Unavailable and logged as an Error. Reading a missing flag as `false` would tell the shopper "declined" when the bank said nothing.
- **Authorized without an authorization code** is still Authorized, with a Warning logged. The bank has reserved the money, so a `502` would make the merchant retry and risk charging twice.
- **Timeout: 10 seconds** (`Bank:Timeout` in config), instead of `HttpClient`'s 100-second default, because a shopper is waiting at checkout. After a timeout we don't know whether the bank charged the card, so the merchant gets a `504`, not a `502`. Saving the payment as Pending before the call (below) would give a retry something to find, instead of charging again.
- **A merchant disconnecting doesn't cancel the bank call.** The request's cancellation token is deliberately not passed to the bank: once asked, the bank may move money, so the gateway waits for its answer (bounded by the timeout) and stores the payment. Otherwise a dropped connection could leave a charged card with no record. The merchant can't see that response, which is what idempotency keys (below) would fix.
- **No automatic retries.** Without an idempotency key, retrying a payment could charge the shopper twice, so the gateway leaves the decision to the merchant.
- **Tests use WireMock.Net,** a stub HTTP server configured per test, as the challenge README recommends. It covers cases the simulator can't produce: timeouts, an unreachable bank, and unreadable responses. The Docker simulator is used for end-to-end checks.

### Logging
Every payment leaves one line per decision, at a level that matches who needs to act:

| Event | Level | Example |
|---|---|---|
| Request fails validation | Information | `Payment rejected: invalid cardNumber, cvv` |
| Request body can't be read | Information | `Payment rejected: unreadable amount` |
| Bank authorizes or declines | Information | `Bank authorization Declined: status 200 in 16.1 ms` |
| Bank authorizes without a code | Warning | `Bank authorization Authorized without an authorization code` |
| Payment stored | Information | `Payment 0e13d6b1-… Declined` |
| Bank returns `503` or can't be reached | Warning | `Bank authorization Unavailable: status 503 in 16.7 ms` |
| Bank doesn't answer in time | Warning | `Bank authorization TimedOut: no response after 10003.2 ms` |
| Bank returns `400`/`500` or an unreadable body | Error | our contract and the bank's disagree, so someone should look |

- **Card data is never logged.** Rejections log field names only, never values, and stored payments are logged by id. An unreadable bank reply is logged by exception type and position only, because the exception's message and path can quote the bank's raw text.
- **Tested, not just intended:** tests capture every log line and check for the card number and CVV across successful payments, unreadable requests, unreadable bank replies, timeouts and an unreachable bank. They don't cover framework logs below Warning (filtered out by config) or the log destinations of a real deployment.
- **Every line carries the request's `TraceId`** (console scopes are on), the same value the merchant sees in an error response.
- **One Warning per bank failure:** `BankClient` logs it with the status and timing; `PaymentService` only notes at Information that no payment was created, so an alert counting warnings counts each outage once.
- **`HttpClient`'s built-in request logs are raised to Warning:** they repeated what the `BankClient` line already says.
- Message templates (`{Outcome}`, `{StatusCode}`, `{ElapsedMs}`) keep the values as structured fields, so a log store could query them without parsing text.

### Packaging and hosting
- **The gateway container is opt-in** through a compose profile: `docker compose --profile gateway up --build`. Plain `docker compose up` still starts only the bank simulator, as the template intended, so the usual workflow doesn't pull an SDK image or start a second gateway.
- **The container reaches the bank by its service name** through `Bank__BaseUrl`, so the same image works in any environment, with config changes only.
- **Multi-stage `Dockerfile`:** the SDK image builds, and only the published output ships on the smaller ASP.NET runtime image. The project file is restored in its own layer, so rebuilds after a code change skip the package download.
- **Runs as a non-root user** (`app`, built into the .NET 8 images).
- **`GET /health`** returns `200 Healthy` while the process is up. It deliberately doesn't call the bank: an orchestrator restarts unhealthy containers, and restarting the gateway wouldn't fix a bank outage.
- **HTTP only inside the container:** TLS would end at a load balancer in front of it, so there's no HTTPS redirect. `dotnet run` still offers HTTPS locally.
- **CI** (`.github/workflows/ci.yml`) runs the tests and builds the image on every push. The tests need no Docker, because WireMock stands in for the bank.
- **Swagger is on in the compose stack** because it runs as `Development`. A real deployment would use `Production`, with Swagger off.

### What I'd add next
- **Idempotency keys:** if the connection drops after the bank charges the card but before the merchant gets our response, a retry would charge the shopper twice. An `Idempotency-Key` header would let the gateway return the original result instead of processing the payment again.
- **Save the payment as Pending before calling the bank,** then update it with the bank's answer. Today a timeout stores nothing, and with a real database the insert could fail after the bank has charged the card. Either way the charge has no record. A Pending record gives an idempotency key something to return on a retry, and a reconciliation job could settle anything left Pending with the bank.
- **Authentication and authorization:** confirm who the merchant is, and ensure they can only access their own payments.
- **Rate limiting:** protect the gateway and the bank from floods of requests.
- **Versioning:** let the API change without breaking existing merchants, and plan for backwards compatibility.
- **A real database:** payments currently disappear when the gateway restarts.
- **Metrics and tracing export:** counts and latency of authorized, declined and unavailable payments on a dashboard, with OpenTelemetry carrying the `TraceId` through to the bank.
