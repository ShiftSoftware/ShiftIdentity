const pages = ['login', 'auth/authcode', 'device', 'resetpassword', 'verifyemail', 'sendresetpasswordlink', 'sendemailverificationlink'];

export async function beforeWebAssemblyStart() {
  const path = location.pathname.toLowerCase().replace(/\/+$/, '');
  if (!pages.some((page) => path === '/identity/' + page || path.startsWith('/identity/' + page + '/'))) return;
  const page = await fetch('/Identity/login/index.html').catch(() => null);
  const html = page?.ok ? await page.text() : '';
  if (!html.includes('/auth/auth.js')) return;
  document.open();
  document.write(html);
  document.close();
  await new Promise(() => {});
}
