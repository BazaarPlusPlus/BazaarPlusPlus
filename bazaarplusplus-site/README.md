# BazaarPlusPlus Site

The public website for BazaarPlusPlus: product information, installer and Android downloads, Hero Analysis, Game Codex (`/codex`), personal Records with encounter-choice reviews and achievements, and project support. The site deploys independently of the mod and installer Product Release.

Develop from a full monorepo checkout: the site consumes shared release modules and support artwork outside this project directory. The ownership boundaries and data contracts are recorded in [Architecture](docs/ARCHITECTURE.md).

Start with the [workspace development guide](../docs/development.md) for setup and verification. Use [Architecture](docs/ARCHITECTURE.md) for Hero Analysis terminology and [the root glossary](../GLOSSARY.md) for shared domain terms. Architectural rationale lives in [the decision records](docs/adr/).

## Deploy

`.github/workflows/deploy-site.yml` owns the deploy commands and triggers. A push to `master` on one of its paths deploys the preview Worker. Production deploys only from a manual run of that workflow, and the `site-production` GitHub Environment holds the run until a reviewer approves it. Both environments accept deploys from `master` only. The Cloudflare credentials are the repository secret `CLOUDFLARE_API_TOKEN` and the repository variable `CLOUDFLARE_ACCOUNT_ID`; nobody runs `wrangler deploy` with personal credentials for a shared deploy.
