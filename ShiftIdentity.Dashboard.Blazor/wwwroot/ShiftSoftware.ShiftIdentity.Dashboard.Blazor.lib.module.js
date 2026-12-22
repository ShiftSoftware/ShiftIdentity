const pages = ['login', 'auth/authcode', 'device', 'resetpassword', 'verifyemail', 'sendresetpasswordlink', 'sendemailverificationlink'];

export async function beforeWebAssemblyStart() {
  const path = location.pathname.toLowerCase().replace(/\/+$/, '');
  if (!pages.some((page) => path === '/identity/' + page || path.startsWith('/identity/' + page + '/'))) return;
  const page = await fetch('/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth/index.html');
  document.open();
  document.write(await page.text());
  document.close();
  await new Promise(() => {});
}
