import test from 'node:test';
import assert from 'node:assert/strict';
import { isLightColor } from '../../src/auth-pages/settings.ts';

test('only a light primary color gets dark text', () => {
  for (const color of ['#f8cb4e', ' #FFF', '#ffff', '#f8cb4eff']) assert.equal(isLightColor(color), true, color);
  for (const color of ['#c62828', '#000', '#0f766e', '#2f54d0', '', 'gold']) assert.equal(isLightColor(color), false, color);
});
