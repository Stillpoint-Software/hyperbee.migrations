# Hyperbee Migrations docs site

Renders the Markdown in `docs/site` with [Starlight](https://starlight.astro.build/).
Edit pages there. This folder holds only the theme and build setup.

## Run it locally

Requires Node 22.23.4 or later.

```bash
cd docs/starlight
npm ci
npm run dev
```

Open http://localhost:4321/hyperbee.migrations/. Pages reload as you edit.
Restart the server after changing `title`, `section`, `parent`, `nav_label`, or `nav_order`, because the sidebar is built at startup.

Search works only in a production build:

```bash
npm run build
npm run preview
```

## Add a page

Add a Markdown file under `docs/site` with this front matter:

```yaml
---
title: My Page
description: One sentence that says what the page answers.
section: Reference   # one of the headings in sidebar.mjs
nav_order: 5
nav_label: Short   # optional: a shorter name for the sidebar
---
```

To put a page under another page, replace `section` with `parent` and the title of that page. Titles must be unique.
A page without either one is listed after the sections.

The build fails if `title` or `description` is missing.

## Add a provider

Every provider has the same pages, with the same headings in the same order. Copy the pages of the provider that is
most like yours: SQLite for a SQL database, MongoDB for one with its own statements.

| Page | What it covers |
|------|----------------|
| `<provider>.md` | Install, register, a resource migration, a code migration, and how to run them |
| `<provider>/resource-migrations.md` | Folders, scripts, seed documents, undo scripts, and failures |
| `<provider>/statements.md` | Every statement, if the provider has its own |
| `<provider>/squash.md` | The squash package, command, fleet manifest, and migration class |
| `<provider>/reference.md` | Options, configuration keys, the standalone runner, the lock, and the ledger |

Then add the provider to the tiles in `docs/site/index.md`, the tables in `docs/site/providers.md`,
`docs/site/docs.projitems`, and `docs/site/llms-intro.txt`. Build and run every example before you publish it.

## AI and search discovery

`llms.txt` is generated on every build from `docs/site/llms-intro.txt` and each page's title and description.
Edit `llms-intro.txt` when the install steps, main API, or guidance on when to use the library changes.

Pushing to `main` publishes the site through `.github/workflows/deploy-gh-pages.yml`.
