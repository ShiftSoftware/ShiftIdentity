import * as SecureStore from 'expo-secure-store';

// Some iOS versions refuse a value over 2048 bytes, and a session with its access token can be longer.
const PART = 2000;

const partCount = async (key) => Number(await SecureStore.getItemAsync(key)) || 0;

async function removeParts(key, from, to) {
  for (let i = from; i < to; i++) await SecureStore.deleteItemAsync(`${key}.${i}`);
}

export const secureStorage = {
  async getItem(key) {
    const parts = [];
    for (let i = 0, count = await partCount(key); i < count; i++) parts.push(await SecureStore.getItemAsync(`${key}.${i}`));
    return parts.length === 0 || parts.includes(null) ? null : decodeURIComponent(parts.join(''));
  },
  async setItem(key, value) {
    const before = await partCount(key);
    const text = encodeURIComponent(value);
    const count = Math.ceil(text.length / PART);
    for (let i = 0; i < count; i++) await SecureStore.setItemAsync(`${key}.${i}`, text.slice(i * PART, (i + 1) * PART));
    await SecureStore.setItemAsync(key, String(count));
    await removeParts(key, count, before);
  },
  async removeItem(key) {
    const count = await partCount(key);
    await SecureStore.deleteItemAsync(key);
    await removeParts(key, 0, count);
  }
};
