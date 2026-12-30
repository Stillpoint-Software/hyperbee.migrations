import { globSync, readFileSync } from 'node:fs';
import { join } from 'node:path';

// Reads the front matter of every page except the home page.
export function readPages(dir) {
  return globSync('**/*.md', { cwd: dir })
    .map((file) => file.replaceAll('\\', '/'))
    .filter((file) => file !== 'index.md' && !/(^|\/)_/.test(file))
    .map((file) => ({
      file,
      slug: file.replace(/\.md$/, '').toLowerCase(),
      ...readFrontMatter(join(dir, file)),
    }));
}

// The headings of the sidebar, in order. A page names one of them in its front matter.
const sections = [
  'Start here',
  'Writing migrations',
  'Running migrations',
  'Providers',
  'Maintaining migrations',
  'Reference',
];

// Builds the sidebar from the front matter of the pages: title, nav_order,
// section (one of the headings above) or parent (the title of the parent page),
// and nav_label (a shorter name for the sidebar).
export function sidebarFromFrontMatter(dir) {
  const pages = readPages(dir);

  const titles = new Set(pages.map((page) => page.title));
  for (const page of pages) {
    if (page.parent && !titles.has(page.parent)) {
      throw new Error(`${page.slug}.md: no page is titled "${page.parent}" (its parent)`);
    }
    if (page.section && !sections.includes(page.section)) {
      throw new Error(`${page.slug}.md: sidebar.mjs has no section "${page.section}"`);
    }
  }

  const childrenOf = (parent) => entries((page) => page.parent === parent);

  const entries = (belongs) =>
    pages
      .filter(belongs)
      .sort((a, b) => order(a) - order(b) || a.title.localeCompare(b.title))
      .map((page) => {
        const label = page.nav_label ?? page.title;
        const items = childrenOf(page.title);
        return items.length
          ? { label, collapsed: true, items: [{ label: 'Introduction', slug: page.slug }, ...items] }
          : { label, slug: page.slug };
      });

  return [
    ...sections.map((label) => ({ label, items: entries((page) => page.section === label) })),
    // A page without a section or a parent still gets a link, after the sections.
    ...entries((page) => !page.section && !page.parent),
  ];
}

const order = (page) => Number(page.nav_order ?? Number.MAX_SAFE_INTEGER);

function readFrontMatter(path) {
  const block = readFileSync(path, 'utf8').match(/^\uFEFF?---\r?\n([\s\S]*?)\r?\n---/)?.[1] ?? '';
  const pairs = [...block.matchAll(/^(title|description|section|parent|nav_label|nav_order):[ \t]*(.+?)[ \t]*$/gm)];
  const data = Object.fromEntries(pairs.map(([, key, value]) => [key, value.replace(/^(["'])(.*)\1$/, '$2')]));
  for (const key of ['title', 'description']) {
    if (!data[key]) throw new Error(`${path}: front matter needs a ${key}`);
  }
  return data;
}
