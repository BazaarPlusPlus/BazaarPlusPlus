# 0003. Same-origin account requests

Status: Accepted

The browser sends account requests to the site's own origin so the account service can sign players in with an HttpOnly session cookie. The site Worker forwards the original request and response through a service binding to the server's named WebApi entrypoint. This preserves the browser Origin for POST validation and the Set-Cookie header for sign-in and sign-out. Preview and production use the same binding.

The server keeps these routes off its public host: the default route of `mod-api-v6.bazaarplusplus.com` exposes no `/api/*`. Every `POST /api/*` checks for a same-origin `Origin`. The session cookie is `__Host-bpp_session` (`HttpOnly; Secure; SameSite=Lax; Path=/`), and D1 stores only its hash.

The server owns account routes, sessions and Records. Public Hero Metrics Dataset requests do not use this path: the browser fetches them directly from the metrics origin ([Architecture](../ARCHITECTURE.md#hero-metrics-dataset)).
