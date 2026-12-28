import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import pkg from '../../package.json' with { type: 'json' };
import { version } from '../../src/index.ts';

test('the version in the code is the package version', () => {
  assert.equal(version, pkg.version);
});

test('the docs show the package version', () => {
  const docs = readFileSync(new URL('../../site/docs/index.html', import.meta.url), 'utf8');
  assert.match(docs, new RegExp(`<p class="ver">v${pkg.version.replaceAll('.', '\\.')}</p>`));
});

test('the docs import the package version from jsDelivr', () => {
  for (const file of ['README.md', 'site/index.html', 'site/docs/index.html']) {
    const text = readFileSync(new URL(`../../${file}`, import.meta.url), 'utf8');
    const versions = [...text.matchAll(/npm\/@shift-software\/login-js@([^/<]+)\//g)].map((match) => match[1]);
    assert.deepEqual([...new Set(versions)], [pkg.version], file);
  }
});
