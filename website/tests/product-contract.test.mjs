import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const websiteRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const readText = (relativePath) => fs.readFileSync(path.join(websiteRoot, relativePath), 'utf8');

test('download and release links use version-independent GitHub latest release URLs', () => {
  const content = readText('src/lib/content.ts');
  assert.match(content, /RELEASE_URL\s*=.*\/releases\/latest/);
  assert.match(content, /DOWNLOAD_URL\s*=.*\/download\/KotobaSenpai-win-x64-Setup\.exe/);
});

test('app.html preserves Google Search Console verification and omits analytics scripts', () => {
  const html = readText('src/app.html');
  assert.match(html, /<meta\s+name="google-site-verification"\s+content="[^"]+"/i);
  assert.doesNotMatch(html, /gtag|googletagmanager|plausible|umami|posthog|analytics/i);
});

test('app.css respects prefers-reduced-motion', () => {
  const css = readText('src/app.css');
  assert.match(css, /@media\s*\(\s*prefers-reduced-motion\s*:\s*reduce\s*\)/);
});

test('English and Simplified Chinese routes exist and are prerendered', () => {
  assert.ok(fs.existsSync(path.join(websiteRoot, 'src/routes/+page.svelte')));
  assert.ok(fs.existsSync(path.join(websiteRoot, 'src/routes/zh/+page.svelte')));
  const layout = readText('src/routes/+layout.ts');
  assert.match(layout, /export\s+const\s+prerender\s*=\s*true\b/);
});

test('setup tags include Gemini protocols and onboarding copy reflects bundled dictionaries', () => {
  const content = readText('src/lib/content.ts');
  const tagLines = content.match(/setupTags:\s*\[[^\]]+\]/g) ?? [];
  assert.equal(tagLines.length, 2);
  for (const line of tagLines) {
    assert.match(line, /'Gemini Interactions'/);
    assert.match(line, /'Gemini'/);
  }
  assert.doesNotMatch(content, /download and prepare the Japanese dictionary/i);
  assert.doesNotMatch(content, /下载并准备阅读需要的日语词典/);
});
