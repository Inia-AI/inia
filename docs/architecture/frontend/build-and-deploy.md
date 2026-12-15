---
type: explanation
status: current
description: "Documents the Vite build and its chunks, the npm scripts, the build-time environment variables, the stale-chunk reload, and the nginx Docker image with its proxy target and routes. Read when you change the frontend build, an environment variable, the web image or its nginx config, or debug a deployed SPA that cannot reach the API."
---

# Build & Deployment

**On this page:** Vite build · npm scripts · Environment variables · Production deployment (nginx Docker image)

The IniaAi.Web frontend is a Vite-built Vue 3 single-page application. The repository produces a static `dist/` bundle, and its own `Dockerfile` builds the production artifact: an nginx image. One image serves any backend without a rebuild, because the bundle calls the API at its own origin and nginx proxies that path to the backend that the container names at start.

## Vite build

The build requires **Node >= 24.11.0** (`engines.node` in `package.json`; the Docker build stage uses `node:24-alpine`). `npm run build` runs two steps in parallel via `npm-run-all2` (`run-p`): a full TypeScript type-check (`vue-tsc --build --force`) and the actual `vite build` (`build-only`). Output lands in `dist/`; the files in `public/` (the browser-tab icons, see [Brand marks](components-and-design-system.md#brand-marks)) are copied to the root of `dist/` unchanged, and nginx serves them through `try_files $uri`. Local development runs `vite` directly on **port 8080** with [`vite-plugin-mkcert`](https://github.com/liuweiGL/vite-plugin-mkcert), which provisions a locally trusted HTTPS dev certificate (it is skipped under Vitest, where the trust-install step needs `sudo`).

Build configuration lives in `vite.config.ts`. The project builds on the Rolldown-based Vite toolchain, so code-splitting is configured through `build.rolldownOptions.output.codeSplitting.groups` rather than the classic `manualChunks`. Heavy `node_modules` dependencies are split into named vendor chunks:

| Chunk | Packages |
|---|---|
| `vendor-vue` | `vue`, `vue-router`, `pinia`, `@vueuse/core` |
| `vendor-ui` | `reka-ui`, `@lucide/vue` |
| `vendor-charts` | `echarts`, `zrender` |
| `vendor-forms` | `vee-validate`, `@vee-validate/zod`, `zod` |
| `vendor-icons` | `@fortawesome/*` |
| `vendor-data` | `@tanstack/vue-query`, `@tanstack/vue-table`, `axios` |
| `vendor-utils` | `date-fns`, `class-variance-authority`, `tailwind-merge` |

### The separate chart-builder build

A second, independent build target (`vite.config.chart-builder.ts`) compiles `src/api/dynamicChart/chartExport.global.ts`, with the ECharts code it uses, into a minified IIFE library, `chart-builder/charts.global.js` (global name `IniaCharts`), and writes the licence and notice files of ECharts and zrender beside it. This is a standalone artifact consumed outside the SPA — the folder is copied into the backend's services resources and the bundle is inlined into the Word-export render path. Because it is committed to the repo, `npm run verify:chart-builder` rebuilds it and fails the pipeline if the checked-in folder is stale. See [Charts](charts.md) for the chart rendering architecture.


## npm scripts

| Script | Command | Purpose |
|---|---|---|
| `dev` | `vite` | Dev server on port 8080 (HTTPS via mkcert) |
| `build` | `run-p type-check "build-only {@}" --` | Type-check + production build to `dist/` |
| `build-only` | `vite build` | Production bundle without type-check |
| `build:chart-builder` | `vite build --config vite.config.chart-builder.ts` | Build the standalone chart-builder IIFE |
| `verify:chart-builder` | build + `git status --porcelain -- chart-builder/` | Fail if the committed chart-builder folder is out of date, naming the files that differ |
| `type-check` | `vue-tsc --build --force` | Standalone TypeScript / template type-check |
| `lint` | `eslint . --fix` | Lint and auto-fix |
| `format` | `prettier --write src/` | Format `src/` |
| `test` | `vitest run` | Run the Vitest unit suite once |

See [Testing](testing.md) for the test setup.


## Environment variables

Vite compiles each `VITE_*` variable into the bundle at build time. `.env.example` documents the local development values.

| Variable | Read by | When unset |
|---|---|---|
| `VITE_API_URL` | `src/config/api.ts` | `/`: the app's own origin, where nginx proxies the API |
| `VITE_OAUTH_GRANT_TYPE` | `src/config/auth.ts` | `password` |
| `VITE_OAUTH_SCOPE` | `src/config/auth.ts` | `offline_access api` |
| `VITE_VERSION` | `src/components/layouts/DefaultLayout/DefaultLayout.vue` | the version line at the foot of the layout is absent |

No other `VITE_*` variable is read in the shared code: a search of `src/` outside `src/modules/` for `import.meta.env.VITE_` finds these four. The image build sets `VITE_VERSION`, `VITE_TERMS_URL` and `VITE_PRIVACY_URL` from the build arguments `VERSION`, `TERMS_URL` and `PRIVACY_URL`, each empty unless the build passes it; only the paid build's self-serve module reads the last two. The other variables keep their defaults, so one bundle serves every environment.



## Production deployment (nginx Docker image)

The production artifact is an nginx image. The frontend repository holds its recipe: `Dockerfile`, with the entrypoint script and the nginx config under `docker/`. It builds with the repository folder as its only context and needs no credential:

```bash
docker build --build-arg VERSION=1.2.3 -t inia-web .
```

The platform repository's `compose.yaml` builds the same image for the one-command stack; see [Docker builds](../../getting-started/docker-builds.md).

### Multi-stage Dockerfile

`Dockerfile` is a two-stage build:

```dockerfile
FROM --platform=$BUILDPLATFORM node:24-alpine AS build
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY . .
ARG VERSION=""
ARG TERMS_URL=""
ARG PRIVACY_URL=""
RUN VITE_VERSION="$VERSION" VITE_TERMS_URL="$TERMS_URL" VITE_PRIVACY_URL="$PRIVACY_URL" npm run build

FROM nginx:alpine@sha256:<digest>
COPY --from=build /app/dist /usr/share/nginx/html
RUN rm -f /docker-entrypoint.d/10-listen-on-ipv6-by-default.sh
RUN apk upgrade --no-cache && nginx -v
COPY --chmod=755 docker/40-proxy-backend.sh /docker-entrypoint.d/40-proxy-backend.sh
COPY docker/nginx.conf /etc/nginx/conf.d/default.conf
HEALTHCHECK ... CMD wget --quiet --tries=1 --spider http://127.0.0.1:80/health || exit 1
```

The first stage runs `npm ci` and `npm run build` on the build machine's own CPU, because the bundle is the same for amd64 and arm64. It passes the build arguments `VERSION`, `TERMS_URL` and `PRIVACY_URL` as `VITE_VERSION`, `VITE_TERMS_URL` and `VITE_PRIVACY_URL`. The second stage copies the resulting `dist/` into `nginx:alpine`, pinned by digest, at `/usr/share/nginx/html`. The pinned digest is a multi-architecture index, so the image builds for amd64 and arm64. The second stage deletes the stock `10-listen-on-ipv6-by-default.sh` entrypoint script, because that script checksums the packaged `default.conf` with `apk manifest nginx` before it edits it, which hangs on a host with no route out; the image replaces that file anyway. It upgrades the Alpine packages, so the image carries the fixes Alpine published after the pinned digest was built; the digest also pins the nginx version, which only a new digest moves (Dependabot proposes one each week). It prints `nginx -v` into the build log. A Docker `HEALTHCHECK` polls `/health` every 30s.

A new image holds only the chunks of its own build, so a deploy removes the chunks of the build before it. A tab opened before the deploy then fails to load its next lazy screen. `src/lib/staleChunkReload.ts` listens for Vite's `vite:preloadError` event and reloads the page once, so the tab picks up the new build. The reload keeps the current address, and the next click opens the screen. A second failure within ten seconds goes through without a reload, so a chunk that the new build also lacks cannot make the page reload in a loop.

### The proxy target at container start

`docker/40-proxy-backend.sh` is installed as `/docker-entrypoint.d/40-proxy-backend.sh`, so the stock nginx entrypoint runs it before nginx starts. It edits only the nginx config: it writes `PROXY_BACKEND_URL` (default `http://api:80`, trailing slash stripped) as the proxy target, and the container's own DNS server, the first `nameserver` in `/etc/resolv.conf`, as its `resolver`. It leaves the bundle alone, and it reads no OAuth client id or secret: the app names no OAuth client (see [Application configuration](../../operations/application-configuration.md)).


### nginx configuration

`docker/nginx.conf` serves the SPA and reverse-proxies the backend:

| Location | Behavior |
|---|---|
| `/api/` | `proxy_pass` to the backend; 300s read/send timeouts; standard `X-Forwarded-*` headers |
| `/` | SPA fallback: `try_files $uri $uri/ /index.html` |
| `= /health` | Returns `200 'ok'` as plain text (target of the Docker `HEALTHCHECK`). The exact match outranks the SPA fallback, so the app serves no page at `/health`; its Health screen is at `/system-health`, and a router test (`src/plugins/router/index.test.ts`) fails if a page takes an address this file answers itself |

The `/api/` proxy target reads the variable `$api_backend`, which `40-proxy-backend.sh` sets to `PROXY_BACKEND_URL` at start. nginx resolves a variable target per request through `resolver` and caches the answer for 5 seconds, so a recreated api container is found at its new address. A literal target would be resolved only once, when nginx starts. The server also sets security headers on every response, errors included (`X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy` and a `Content-Security-Policy`, below), sends no `X-XSS-Protection` (the OWASP HTTP Headers Cheat Sheet advises against it), names no version in `Server` (`server_tokens off`), allows `client_max_body_size 100m` for document uploads, and enables gzip. The `/api/` proxy relationship is described from the API side in [API Architecture](../multi-tenant/api-architecture.md); how the app follows a run without server push is in [Realtime & Polling](realtime-and-polling.md).

> [!TIP]
> **Azure Static Web Apps fallback is legacy**
>
> The repo also ships `staticwebapp.config.json`, which only configures Azure Static Web Apps' `navigationFallback` to rewrite unmatched routes to `index.html` (excluding static asset extensions). This is a secondary/legacy serving path — the nginx Docker image above is the primary production mechanism, and it implements the same SPA fallback via `try_files`.

### Content-Security-Policy

The policy lets scripts run only from the app's own origin and from Google's sign-in library (`https://accounts.google.com/gsi/client`), so text from a model that slips past the app's sanitising cannot run. Google sign-in also gets its frames and stylesheet. `connect-src` allows `'self'` and any HTTPS origin, because each deployment names its OIDC issuer in the API's settings at runtime. A deployment can narrow it: `docker/41-content-security-policy.sh`, which the entrypoint runs after `40-proxy-backend.sh`, writes `CSP_CONNECT_SRC` into `connect-src` in place of `'self' https:`. With `CSP_MODE=report-only` the server keeps enforcing the default policy and also sends the narrowed one as `Content-Security-Policy-Report-Only`, so violations show in the browser console before the narrowed policy is enforced; there is no reporting endpoint. A value with characters that could leave the header or the nginx directive, or a source that would widen `connect-src` (`*`, `http:`, `ws:`, `wss:`, `data:`, `blob:`, an `http://` origin, `'unsafe-…'`), stops the container at start with a message that names the setting. A deployment that signs in through an OIDC issuer must list the issuer's origin in `CSP_CONNECT_SRC`. Previews and downloads open `blob:` URLs, which `img-src`, `frame-src` and `worker-src` allow. `object-src 'none'` and `frame-ancestors 'none'` close plug-ins and framing, and `base-uri 'none'` refuses a `<base>` element, which the app never uses.

**AWS WAF's script.** A deployment whose AWS WAF scores sign-ups with its account creation fraud rules sets `AWS_WAF_INTEGRATION_URL` to the web ACL's integration URL, from its application integration page. `docker/42-aws-waf-integration.sh`, which the entrypoint runs after the policy script, then names that URL in a `<meta name="aws-waf-integration-url">` tag in the page's head, and fills the `AWS_WAF_SOURCE_PLACEHOLDER` of `nginx.conf` with `https://*.awswaf.com` in `script-src` and `connect-src` of every policy header, as AWS documents ([Using the JavaScript API with content security policies](https://docs.aws.amazon.com/waf/latest/developerguide/waf-javascript-api-csp.html)). Unset, it empties the placeholder, so the page and the policy stay as they were. The sign-in screen loads AWS WAF's `challenge.js` from the named URL (`src/lib/firewallToken.ts`), so no other screen loads it. The script keeps a token in the `aws-waf-token` cookie, which the app's requests to its own origin carry. The two grants that can create an account, `email_code` and `google`, wait for the token before they post; a script that fails or takes over 2 seconds leaves the sign-in to go on without it. A value that is not an `https://` address on `awswaf.com` stops the container at start with a message that names the setting.

**Google Analytics.** A deployment that counts its visitors with Google Analytics sets `GOOGLE_ANALYTICS_ID` to the measurement ID of its web data stream, such as `G-ABC123DEF4`. `docker/43-google-analytics.sh`, which the entrypoint runs after the AWS WAF script, then names the ID in a `<meta name="google-analytics-id">` tag in the page's head, and fills two placeholders of `nginx.conf` in every policy header: `https://www.googletagmanager.com` in `script-src`, and that with `https://*.google-analytics.com` and `https://*.google.com` in `connect-src`, as Google documents for Google Analytics without its advertising features ([Use a content security policy](https://developers.google.com/tag-platform/security/guides/csp)). `img-src` stays `'self' data: blob:`: the Analytics hosts accept a request for any measurement ID, so an image address pointed at them could carry report figures to another account. The tag sends its hits with `fetch`, which `connect-src` allows; only its rare image fallback hits are refused. The app's sanitiser also drops every image address in a report or a reply that would load from another origin (see [Source chain and citations](source-chain-and-citations.md)). Unset, it empties the placeholders, so the page and the policy stay as they were, and the app shows no cookie message and loads nothing from Google. A value that is not a measurement ID stops the container at start with a message that names the setting.

With the ID named, the app shows a cookie message at the top of every page until the visitor accepts or rejects analytics cookies (`src/components/organisms/CookieBanner`), as the GOV.UK cookie banner does: it pushes the page down rather than covering it, and the two buttons look alike. It loads Google's tag only after **Accept analytics cookies**, from code in the bundle, because the policy allows no inline script; the tag runs with advertising consent denied, and with Google signals and ad personalisation off. The app sends each page view itself (`src/lib/analytics/page.ts`, on every route change): the address is the route's pattern, such as `/workflow-reports/:id/:action`, with no ids and no query, and the title is the route's title, without the name of the report or document the browser tab shows. So a reset link's address and token, and the names of reports and documents, never reach Google. The tag's own page view is off, and the app hands the tag that setting and the page with `set` before the `js` command, because the tag configures itself at `js` and ignores the settings of a later `config` command: without them it sends a page view of its own with the browser's address, query included. The tag's own events, such as scrolls, then carry the route's pattern too. The data stream's enhanced measurement must still not send page views on browser history changes or read site-search query parameters, because those read the browser's address. The choice stays in the `analytics_consent` cookie for one year. The Cookies page at `/cookies`, open without signing in, lists what the essential cookies do and the two Google Analytics cookies, and changes the choice; the account menu links to it as **Cookie settings**. A No there stops the tag sending, withdraws consent and deletes the `_ga` cookies. The sign-in screen (`src/views/LoginView.vue`) sends a `sign_up` event when a token answer carries `signed_up`, with the sign-in method's name, such as `google`, `oidc` or a module's `email-code` ([Authentication](../../reference/api/authentication.md#token-endpoint)); a visitor who did not accept sends nothing.

