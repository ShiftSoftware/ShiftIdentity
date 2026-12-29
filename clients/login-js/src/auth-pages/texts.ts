import { state } from './state.ts';
import type { ResultScreen } from './state.ts';
import { $$, bold, part, setText, t } from './ui.ts';

const initial = (name: string) => (name.trim()[0] ?? '?').toUpperCase();

/** The texts that depend on what the pages know. Called again when that, or the language, changes. */
export function refreshText() {
  const verification = state.emailMode === 'verify';
  setText('emailTitle', t(verification ? 'Verify your email' : 'Reset your password'));
  setText('sentText', t(verification
    ? 'Look for a verification email in your inbox. It may take a few minutes to arrive. Check your spam folder too.'
    : 'Look for a password reset email in your inbox. It may take a few minutes to arrive. Check your spam folder too.'));
  setText('passwordLead', t(state.passwordMode === 'enroll'
    ? 'Enter your password to start setting up an authenticator app.'
    : 'Enter the password you use now. Then you can choose a new one.'));
  setText('newPasswordTitle', t(state.link ? 'Choose a new password' : 'You must change your password'));
  part('recoverLink')?.toggleAttribute('hidden', !!state.link);
  part('resetNote')?.toggleAttribute('hidden', !state.link);
  setLabel('sendEmail', verification ? 'Send verification link' : 'Send reset link', 'Sending request…');
  setLabel('savePassword', state.link ? 'Reset Password' : 'Change Password', state.link ? 'Resetting password…' : 'Change Password');
  for (const element of $$('[data-part="linkTarget"]')) {
    element.textContent = state.link?.maskedTarget ?? '';
    element.hidden = !state.link?.maskedTarget;
  }
  if (state.device) {
    bold('deviceQuestion', '{0} is asking to sign in.', state.device.clientName);
    setText('deviceAccountTitle', t('Which account should {0} use?', state.device.clientName));
    setText('deviceCode', state.device.userCode);
  }
  if (state.appCode) {
    const user = state.client?.getUser();
    const name = user?.fullName || user?.username || '';
    setText('consentTitle', t('The app is trying to access your account', state.appCode.appName));
    setText('consentApp', initial(state.appCode.appName));
    setText('consentUser', initial(name || '?'));
    bold('consentAccount', 'Signed in as {0}', name);
  }
  if (state.result) fillResult(state.result);
}

export function fillResult(result: ResultScreen) {
  const icon = part('resultIcon');
  if (icon) {
    icon.className = icon.className.replace(/\b(success|danger)\b/g, '').trim() + ' ' + result.tone;
    const shown = result.icon ?? result.tone;
    for (const svg of $$('[data-icon]', icon)) svg.toggleAttribute('hidden', svg.dataset.icon !== shown);
  }
  setText('resultTitle', t(result.title));
  if (result.bold) bold('resultText', result.text, ...result.bold);
  else setText('resultText', result.raw ? result.text : t(result.text));
  setText('resultAction', t(result.action));
  part('resultText')?.setAttribute('role', result.tone === 'danger' ? 'alert' : 'status');
}

function setLabel(name: string, text: string, busy: string) {
  const label = part(name);
  if (!label) return;
  label.dataset.t = text;
  label.dataset.busy = busy;
  label.textContent = t(text);
}
