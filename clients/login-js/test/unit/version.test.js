import test from 'node:test';
import assert from 'node:assert/strict';
import pkg from '../../package.json' with { type: 'json' };
import { version } from '../../src/index.ts';

test('the version in the code is the package version', () => {
  assert.equal(version, pkg.version);
});
