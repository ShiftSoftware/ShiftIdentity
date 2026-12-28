const cdn = 'https://cdn.jsdelivr.net/npm/@shift-software/login-js@latest/dist/auth-pages/index.js';
const packaged = '/_content/ShiftSoftware.ShiftIdentity.Blazor/login-js/dist/auth-pages/index.js';

const { mountAuthPages } = await import(cdn).catch(() => import(packaged));
mountAuthPages();
