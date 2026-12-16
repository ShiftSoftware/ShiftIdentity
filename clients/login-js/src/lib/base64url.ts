const ALPHABET = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_';

export function encodeBase64url(bytes: Uint8Array): string {
  let text = '';
  for (let i = 0; i < bytes.length; i += 3) {
    const group = (bytes[i] << 16) | ((bytes[i + 1] ?? 0) << 8) | (bytes[i + 2] ?? 0);
    const length = Math.min(bytes.length - i, 3) + 1;
    for (let j = 0; j < length; j++) text += ALPHABET[(group >> (18 - 6 * j)) & 63];
  }
  return text;
}

export function decodeBase64urlText(text: string): string {
  let escaped = '';
  let bits = 0;
  let count = 0;
  for (const char of text.replace(/=+$/, '')) {
    const value = ALPHABET.indexOf(char);
    if (value < 0) throw new SyntaxError('Not base64url.');
    bits = ((bits << 6) | value) & 0xffff;
    count += 6;
    if (count >= 8) {
      count -= 8;
      escaped += '%' + ((bits >> count) & 255).toString(16).padStart(2, '0');
    }
  }
  return decodeURIComponent(escaped);
}
