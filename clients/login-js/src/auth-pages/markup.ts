export const SHIFT_LOGO = new URL('../../images/shift.png', import.meta.url).href;

export const AUTH_PAGES_MARKUP = `
  <main class="stage">
    <div class="language" data-part="language" hidden>
      <button type="button" class="language-button" data-part="languageButton" aria-haspopup="listbox" aria-expanded="false">
        <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="9"/><path d="M3 12h18M12 3c5 5.5 5 12.5 0 18M12 3c-5 5.5-5 12.5 0 18"/></svg>
        <span data-part="languageLabel"></span>
        <svg class="chevron" viewBox="0 0 24 24" aria-hidden="true"><path d="m7 9.5 5 5 5-5"/></svg>
      </button>
      <ul class="menu" data-part="languageMenu" role="listbox"></ul>
    </div>
    <div class="card" data-part="card" aria-busy="true">
      <header class="card-head">
        <button type="button" class="icon-button back" data-part="back" data-label="Back">
          <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M15.4 7.4 14 6l-6 6 6 6 1.4-1.4L10.8 12z"/></svg>
        </button>
        <div class="brand">
          <img class="brand-logo" data-part="logo" alt="">
          <span class="brand-name" data-part="brandName">Shift Software</span>
        </div>
      </header>

      <div class="viewport" data-part="viewport">
        <section class="view" data-screen="signIn">
          <h1 tabindex="-1" data-t="Login"></h1>
          <div class="notice-slot" data-notice="info"></div>
          <form data-form="signIn" novalidate>
            <label class="field"><span data-t="Username"></span><input name="username" autocomplete="username" autocapitalize="none" spellcheck="false" required></label>
            <label class="field password"><span data-t="Password"></span><input name="password" type="password" autocomplete="current-password" required><button type="button" class="reveal" data-reveal><svg viewBox="0 0 24 24" class="eye" aria-hidden="true"><path d="M12 4.5C7 4.5 2.7 7.6 1 12c1.7 4.4 6 7.5 11 7.5s9.3-3.1 11-7.5c-1.7-4.4-6-7.5-11-7.5M12 17a5 5 0 1 1 0-10 5 5 0 0 1 0 10m0-8a3 3 0 1 0 0 6 3 3 0 0 0 0-6"/></svg><svg viewBox="0 0 24 24" class="eye-off" aria-hidden="true"><path d="M12 7a5 5 0 0 1 5 5c0 .6-.1 1.3-.4 1.8l2.9 2.9c1.5-1.3 2.7-2.9 3.4-4.7-1.7-4.4-6-7.5-11-7.5-1.4 0-2.7.3-4 .7l2.2 2.2c.6-.3 1.2-.4 1.9-.4M2 4.3l2.3 2.3.4.4A11.8 11.8 0 0 0 1 12c1.7 4.4 6 7.5 11 7.5 1.6 0 3-.3 4.4-.8l.4.4 2.9 2.9 1.3-1.3L3.3 3zm5.5 5.5 1.6 1.6-.1.6a3 3 0 0 0 3 3l.6-.1 1.6 1.6c-.7.3-1.4.5-2.2.5a5 5 0 0 1-5-5c0-.8.2-1.5.5-2.2m4.3-.8 3.2 3.2V12a3 3 0 0 0-3-3z"/></svg></button></label>
            <div class="notice-slot" data-notice="error"></div>
            <button class="primary" type="submit"><span data-t="Login" data-busy="Signing in…"></span></button>
          </form>
          <div class="collapsible" data-part="providers"><div>
            <div class="divider"><span data-t="or"></span></div>
            <div class="providers">
              <button type="button" class="provider" data-provider="microsoft" hidden>
                <svg viewBox="0 0 21 21" aria-hidden="true"><path fill="#f25022" d="M1 1h9v9H1z"/><path fill="#7fba00" d="M11 1h9v9h-9z"/><path fill="#00a4ef" d="M1 11h9v9H1z"/><path fill="#ffb900" d="M11 11h9v9h-9z"/></svg>
                <span class="full" data-t="Sign in with Microsoft"></span><span class="short" aria-hidden="true">Microsoft</span>
              </button>
              <button type="button" class="provider" data-provider="google" hidden>
                <svg viewBox="0 0 48 48" aria-hidden="true"><path fill="#EA4335" d="M24 9.5c3.5 0 6.7 1.2 9.1 3.6l6.8-6.8C35.8 2.4 30.3 0 24 0 14.6 0 6.6 5.4 2.6 13.3l7.9 6.2C12.4 13.6 17.7 9.5 24 9.5z"/><path fill="#4285F4" d="M46.5 24.5c0-1.6-.1-3.1-.4-4.5H24v9h12.7c-.6 2.9-2.2 5.4-4.7 7.1l7.6 5.9c4.4-4.1 6.9-10.1 6.9-17.5z"/><path fill="#FBBC05" d="M10.5 28.5a14.4 14.4 0 0 1 0-9l-7.9-6.2a24 24 0 0 0 0 21.4z"/><path fill="#34A853" d="M24 48c6.5 0 11.9-2.1 15.9-5.8l-7.6-5.9c-2.1 1.4-4.9 2.3-8.3 2.3-6.3 0-11.6-4.2-13.5-10l-7.9 6.2C6.6 42.6 14.6 48 24 48z"/></svg>
                <span class="full" data-t="Sign in with Google"></span><span class="short" aria-hidden="true">Google</span>
              </button>
            </div>
          </div></div>
          <div class="collapsible open help" data-part="help"><div><button type="button" class="link" data-go="access"><span data-t="Can't access your account?"></span></button></div></div>
        </section>

        <section class="view" data-screen="access">
          <h1 tabindex="-1" data-t="Can't access your account?"></h1>
          <p class="lead" data-t="Choose how you'd like to get back in."></p>
          <div class="choices">
            <button type="button" class="choice" data-go="reset">
              <span class="choice-icon"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12.6 3a9 9 0 0 0-9 9H.6l3.9 3.9.1.1L8.6 12h-3a7 7 0 1 1 2.1 5l-1.4 1.4A9 9 0 1 0 12.6 3M11.6 8v5l4.3 2.5.7-1.2-3.5-2.1V8z"/></svg></span>
              <span class="choice-text"><strong data-t="Forgot password"></strong><small data-t="Get a password reset link by email."></small></span>
            </button>
            <button type="button" class="choice" data-go="recovery">
              <span class="choice-icon"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M17 1H7a2 2 0 0 0-2 2v18c0 1.1.9 2 2 2h10a2 2 0 0 0 2-2V3a2 2 0 0 0-2-2m0 18H7V5h10zm-5-11a3 3 0 0 0-1 5.8V17h2v-1h1v-2h-1v-.2A3 3 0 0 0 12 8m0 2a1 1 0 1 1 0 2 1 1 0 0 1 0-2"/></svg></span>
              <span class="choice-text"><strong data-t="Recover your authenticator app"></strong><small data-t="Restore two-factor authentication (MFA) using your current password and an admin recovery code."></small></span>
            </button>
          </div>
        </section>

        <section class="view" data-screen="reset">
          <h1 tabindex="-1" data-part="emailTitle"></h1>
          <p class="lead" data-t="Enter your username or saved email address."></p>
          <form data-form="email" novalidate>
            <label class="field"><span data-t="Username or email"></span><input name="identifier" autocomplete="username" autocapitalize="none" spellcheck="false" required></label>
            <div class="notice-slot" data-notice="error"></div>
            <button class="primary" type="submit"><span data-part="sendEmail"></span></button>
          </form>
        </section>

        <section class="view" data-screen="sent" role="status">
          <div class="hero-icon"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M20 4H4a2 2 0 0 0-2 2v12c0 1.1.9 2 2 2h16a2 2 0 0 0 2-2V6a2 2 0 0 0-2-2m0 4-8 5-8-5V6l8 5 8-5z"/></svg></div>
          <h1 tabindex="-1" data-t="Check your inbox"></h1>
          <p class="lead" data-part="sentText"></p>
          <button type="button" class="secondary" data-go="signIn"><span data-t="Back to login"></span></button>
        </section>

        <section class="view" data-screen="recovery">
          <h1 tabindex="-1" data-t="Recover your authenticator app"></h1>
          <p class="lead" data-t="Ask your administrator for a recovery code, then enter it with your current password to set up a new authenticator app for two-factor authentication (MFA). This does not reset your password."></p>
          <form data-form="recovery" novalidate>
            <label class="field"><span data-t="Username"></span><input name="username" autocomplete="username" autocapitalize="none" spellcheck="false" required></label>
            <label class="field password"><span data-t="Current Password"></span><input name="password" type="password" autocomplete="current-password" required><button type="button" class="reveal" data-reveal><svg viewBox="0 0 24 24" class="eye" aria-hidden="true"><path d="M12 4.5C7 4.5 2.7 7.6 1 12c1.7 4.4 6 7.5 11 7.5s9.3-3.1 11-7.5c-1.7-4.4-6-7.5-11-7.5M12 17a5 5 0 1 1 0-10 5 5 0 0 1 0 10m0-8a3 3 0 1 0 0 6 3 3 0 0 0 0-6"/></svg><svg viewBox="0 0 24 24" class="eye-off" aria-hidden="true"><path d="M12 7a5 5 0 0 1 5 5c0 .6-.1 1.3-.4 1.8l2.9 2.9c1.5-1.3 2.7-2.9 3.4-4.7-1.7-4.4-6-7.5-11-7.5-1.4 0-2.7.3-4 .7l2.2 2.2c.6-.3 1.2-.4 1.9-.4M2 4.3l2.3 2.3.4.4A11.8 11.8 0 0 0 1 12c1.7 4.4 6 7.5 11 7.5 1.6 0 3-.3 4.4-.8l.4.4 2.9 2.9 1.3-1.3L3.3 3zm5.5 5.5 1.6 1.6-.1.6a3 3 0 0 0 3 3l.6-.1 1.6 1.6c-.7.3-1.4.5-2.2.5a5 5 0 0 1-5-5c0-.8.2-1.5.5-2.2m4.3-.8 3.2 3.2V12a3 3 0 0 0-3-3z"/></svg></button></label>
            <label class="field"><span data-t="Recovery code"></span><input name="code" autocomplete="off" autocapitalize="characters" spellcheck="false" required></label>
            <div class="notice-slot" data-notice="error"></div>
            <button class="primary" type="submit"><span data-t="Continue recovery"></span></button>
          </form>
        </section>

        <section class="view" data-screen="mfa">
          <div class="hero-icon"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 1 3 5v6c0 5.6 3.8 10.7 9 12 5.2-1.3 9-6.4 9-12V5zm-1 16-4-4 1.4-1.4 2.6 2.6 6.6-6.6L19 9z"/></svg></div>
          <h1 tabindex="-1" data-t="Enter your authenticator code"></h1>
          <p class="lead" data-t="Open your authenticator app and enter the 6-digit code it shows for this account."></p>
          <form data-form="mfa" novalidate>
            <label class="field otp"><span data-t="Code"></span><input name="code" data-code="digits" inputmode="numeric" autocomplete="one-time-code" pattern="[0-9]*" required><i class="cells" aria-hidden="true"></i><button type="button" class="paste" data-paste hidden><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M9 5H6.5v15h11V5H15M9 3.5h6v3H9z"/></svg><span data-t="Paste"></span></button></label>
            <div class="notice-slot" data-notice="error"></div>
            <button class="primary" type="submit"><span data-t="Verify" data-busy="Verifying…"></span></button>
          </form>
        </section>

        <section class="view" data-screen="password">
          <h1 tabindex="-1" data-t="Confirm your current password"></h1>
          <p class="lead" data-part="passwordLead"></p>
          <form data-form="password" novalidate>
            <label class="field password"><span data-t="Current Password"></span><input name="password" type="password" autocomplete="current-password" required><button type="button" class="reveal" data-reveal><svg viewBox="0 0 24 24" class="eye" aria-hidden="true"><path d="M12 4.5C7 4.5 2.7 7.6 1 12c1.7 4.4 6 7.5 11 7.5s9.3-3.1 11-7.5c-1.7-4.4-6-7.5-11-7.5M12 17a5 5 0 1 1 0-10 5 5 0 0 1 0 10m0-8a3 3 0 1 0 0 6 3 3 0 0 0 0-6"/></svg><svg viewBox="0 0 24 24" class="eye-off" aria-hidden="true"><path d="M12 7a5 5 0 0 1 5 5c0 .6-.1 1.3-.4 1.8l2.9 2.9c1.5-1.3 2.7-2.9 3.4-4.7-1.7-4.4-6-7.5-11-7.5-1.4 0-2.7.3-4 .7l2.2 2.2c.6-.3 1.2-.4 1.9-.4M2 4.3l2.3 2.3.4.4A11.8 11.8 0 0 0 1 12c1.7 4.4 6 7.5 11 7.5 1.6 0 3-.3 4.4-.8l.4.4 2.9 2.9 1.3-1.3L3.3 3zm5.5 5.5 1.6 1.6-.1.6a3 3 0 0 0 3 3l.6-.1 1.6 1.6c-.7.3-1.4.5-2.2.5a5 5 0 0 1-5-5c0-.8.2-1.5.5-2.2m4.3-.8 3.2 3.2V12a3 3 0 0 0-3-3z"/></svg></button></label>
            <div class="notice-slot" data-notice="error"></div>
            <button class="primary" type="submit"><span data-t="Continue"></span></button>
          </form>
        </section>

        <section class="view" data-screen="newPassword">
          <h1 tabindex="-1" data-part="newPasswordTitle"></h1>
          <p class="lead" data-part="linkTarget" hidden></p>
          <p class="hint" data-t="Use 15–128 characters. Spaces and Unicode are allowed. Choose a different password that is not common or based on your username."></p>
          <form data-form="newPassword" novalidate>
            <input name="username" autocomplete="username" hidden>
            <label class="field password"><span data-t="New Password"></span><input name="password" type="password" autocomplete="new-password" required><button type="button" class="reveal" data-reveal><svg viewBox="0 0 24 24" class="eye" aria-hidden="true"><path d="M12 4.5C7 4.5 2.7 7.6 1 12c1.7 4.4 6 7.5 11 7.5s9.3-3.1 11-7.5c-1.7-4.4-6-7.5-11-7.5M12 17a5 5 0 1 1 0-10 5 5 0 0 1 0 10m0-8a3 3 0 1 0 0 6 3 3 0 0 0 0-6"/></svg><svg viewBox="0 0 24 24" class="eye-off" aria-hidden="true"><path d="M12 7a5 5 0 0 1 5 5c0 .6-.1 1.3-.4 1.8l2.9 2.9c1.5-1.3 2.7-2.9 3.4-4.7-1.7-4.4-6-7.5-11-7.5-1.4 0-2.7.3-4 .7l2.2 2.2c.6-.3 1.2-.4 1.9-.4M2 4.3l2.3 2.3.4.4A11.8 11.8 0 0 0 1 12c1.7 4.4 6 7.5 11 7.5 1.6 0 3-.3 4.4-.8l.4.4 2.9 2.9 1.3-1.3L3.3 3zm5.5 5.5 1.6 1.6-.1.6a3 3 0 0 0 3 3l.6-.1 1.6 1.6c-.7.3-1.4.5-2.2.5a5 5 0 0 1-5-5c0-.8.2-1.5.5-2.2m4.3-.8 3.2 3.2V12a3 3 0 0 0-3-3z"/></svg></button></label>
            <div class="strength" data-part="strength" aria-hidden="true"><i></i><i></i><i></i><i></i></div>
            <label class="field password"><span data-t="Confirm Password"></span><input name="confirm" type="password" autocomplete="new-password" required><button type="button" class="reveal" data-reveal><svg viewBox="0 0 24 24" class="eye" aria-hidden="true"><path d="M12 4.5C7 4.5 2.7 7.6 1 12c1.7 4.4 6 7.5 11 7.5s9.3-3.1 11-7.5c-1.7-4.4-6-7.5-11-7.5M12 17a5 5 0 1 1 0-10 5 5 0 0 1 0 10m0-8a3 3 0 1 0 0 6 3 3 0 0 0 0-6"/></svg><svg viewBox="0 0 24 24" class="eye-off" aria-hidden="true"><path d="M12 7a5 5 0 0 1 5 5c0 .6-.1 1.3-.4 1.8l2.9 2.9c1.5-1.3 2.7-2.9 3.4-4.7-1.7-4.4-6-7.5-11-7.5-1.4 0-2.7.3-4 .7l2.2 2.2c.6-.3 1.2-.4 1.9-.4M2 4.3l2.3 2.3.4.4A11.8 11.8 0 0 0 1 12c1.7 4.4 6 7.5 11 7.5 1.6 0 3-.3 4.4-.8l.4.4 2.9 2.9 1.3-1.3L3.3 3zm5.5 5.5 1.6 1.6-.1.6a3 3 0 0 0 3 3l.6-.1 1.6 1.6c-.7.3-1.4.5-2.2.5a5 5 0 0 1-5-5c0-.8.2-1.5.5-2.2m4.3-.8 3.2 3.2V12a3 3 0 0 0-3-3z"/></svg></button></label>
            <div class="notice-slot" data-notice="error"></div>
            <button class="primary" type="submit"><span data-part="savePassword"></span></button>
          </form>
          <p class="hint" data-part="resetNote" data-t="Your authenticator and recovery requirements still apply after resetting your password." hidden></p>
          <button type="button" class="link" data-part="recoverLink" data-go="recovery"><span data-t="Recover your authenticator app"></span></button>
        </section>

        <section class="view" data-screen="enroll">
          <h1 tabindex="-1" data-t="Scan the QR code"></h1>
          <div class="setup">
            <p class="lead" data-t="Scan this code with your authenticator app, or enter the setup key by hand. Then enter the 6-digit code the app shows."></p>
            <div class="qr" data-part="qr" role="img" data-label="Authenticator setup QR code"></div>
          </div>
          <div class="setup-key">
            <span class="caption" data-t="Can't scan it? Enter this key manually:"></span>
            <div class="key-row"><code data-part="setupKey"></code><button type="button" class="icon-button" data-action="copyKey" data-label="Copy setup key"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M16 1H4a2 2 0 0 0-2 2v14h2V3h12zm3 4H8a2 2 0 0 0-2 2v14c0 1.1.9 2 2 2h11a2 2 0 0 0 2-2V7a2 2 0 0 0-2-2m0 16H8V7h11z"/></svg></button></div>
          </div>
          <form data-form="enroll" novalidate>
            <label class="field otp"><span data-t="Code from the new app"></span><input name="code" data-code="digits" inputmode="numeric" autocomplete="one-time-code" pattern="[0-9]*" required><i class="cells" aria-hidden="true"></i><button type="button" class="paste" data-paste hidden><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M9 5H6.5v15h11V5H15M9 3.5h6v3H9z"/></svg><span data-t="Paste"></span></button></label>
            <div class="notice-slot" data-notice="error"></div>
            <button class="primary" type="submit"><span data-t="Confirm authenticator" data-busy="Verifying…"></span></button>
          </form>
          <button type="button" class="link" data-action="cancelSetup"><span data-t="Cancel setup"></span></button>
        </section>

        <section class="view" data-screen="verifyStep">
          <div class="hero-icon"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M20 4H4a2 2 0 0 0-2 2v12c0 1.1.9 2 2 2h16a2 2 0 0 0 2-2V6a2 2 0 0 0-2-2m0 4-8 5-8-5V6l8 5 8-5z"/></svg></div>
          <h1 tabindex="-1" data-t="Verify your email"></h1>
          <p class="lead" data-t="Verify your saved email address before signing in."></p>
          <div class="notice-slot" data-notice="error"></div>
          <button type="button" class="primary" data-action="sendVerification"><span data-t="Send email verification link" data-busy="Sending request…"></span></button>
        </section>

        <section class="view" data-screen="consent">
          <div class="consent-apps">
            <span class="app-badge" data-part="consentApp"></span>
            <span class="consent-line"><i></i><i></i><i></i></span>
            <span class="app-badge user" data-part="consentUser"></span>
          </div>
          <h1 tabindex="-1" data-part="consentTitle"></h1>
          <p class="lead" data-part="consentAccount"></p>
          <div class="notice-slot" data-notice="error"></div>
          <div class="actions">
            <button type="button" class="secondary" data-action="deny"><span data-t="Deny"></span></button>
            <button type="button" class="primary" data-action="allow"><span data-t="Allow"></span></button>
          </div>
          <button type="button" class="link" data-action="switchAccount"><span data-t="Use another account"></span></button>
        </section>

        <section class="view" data-screen="working" role="status">
          <div class="spinner" aria-hidden="true"></div>
          <h1 tabindex="-1" data-part="workingTitle"></h1>
        </section>

        <section class="view" data-screen="linkVerify">
          <div class="hero-icon"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M20 4H4a2 2 0 0 0-2 2v12c0 1.1.9 2 2 2h16a2 2 0 0 0 2-2V6a2 2 0 0 0-2-2m0 4-8 5-8-5V6l8 5 8-5z"/></svg></div>
          <h1 tabindex="-1" data-t="Verify your email"></h1>
          <p class="lead" data-part="linkTarget"></p>
          <p class="hint" data-t="Opening this page does not verify your email. Confirm that this email address belongs to you."></p>
          <div class="notice-slot" data-notice="error"></div>
          <button type="button" class="primary" data-action="verifyEmail"><span data-t="Verify my email" data-busy="Verifying…"></span></button>
        </section>

        <section class="view" data-screen="result">
          <div class="hero-icon" data-part="resultIcon">
            <svg data-icon="success" viewBox="0 0 24 24" aria-hidden="true" hidden><path d="M9 16.2 4.8 12l-1.4 1.4L9 19 21 7l-1.4-1.4z"/></svg>
            <svg data-icon="danger" viewBox="0 0 24 24" aria-hidden="true" hidden><path d="M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20m1 15h-2v-2h2zm0-4h-2V7h2z"/></svg>
            <svg data-icon="device" viewBox="0 0 24 24" aria-hidden="true" hidden><path d="M21 3H3a2 2 0 0 0-2 2v12c0 1.1.9 2 2 2h5v2h8v-2h5a2 2 0 0 0 2-2V5a2 2 0 0 0-2-2m0 14H3V5h18z"/></svg>
          </div>
          <h1 tabindex="-1" data-part="resultTitle"></h1>
          <p class="lead" data-part="resultText"></p>
          <button type="button" class="primary" data-action="result"><span data-part="resultAction"></span></button>
        </section>

        <section class="view" data-screen="deviceEntry">
          <div class="hero-icon"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M21 3H3a2 2 0 0 0-2 2v12c0 1.1.9 2 2 2h5v2h8v-2h5a2 2 0 0 0 2-2V5a2 2 0 0 0-2-2m0 14H3V5h18z"/></svg></div>
          <h1 tabindex="-1" data-t="Sign in a device"></h1>
          <p class="lead" data-t="Enter the code shown on the device."></p>
          <form data-form="device" novalidate>
            <label class="field code device-code"><span data-t="Code"></span><input name="code" data-code="device" autocomplete="off" autocapitalize="characters" spellcheck="false" placeholder="XXXX-XXXX" required></label>
            <div class="notice-slot" data-notice="error"></div>
            <button class="primary" type="submit"><span data-t="Continue"></span></button>
          </form>
        </section>

        <section class="view" data-screen="deviceCheck">
          <h1 tabindex="-1" data-t="Sign in a device"></h1>
          <p class="lead" data-part="deviceQuestion"></p>
          <p class="lead" data-t="Only continue if you're in front of it and it shows this code:"></p>
          <div class="device-code-display" data-part="deviceCode"></div>
          <p class="caution" data-t="Never use a code someone sent you in a message, an email or a call."></p>
          <div class="notice-slot" data-notice="error"></div>
          <div class="actions">
            <button type="button" class="secondary" data-action="deviceDeny"><span data-t="This isn't it"></span></button>
            <button type="button" class="primary" data-action="deviceContinue"><span data-t="Continue"></span></button>
          </div>
        </section>

        <section class="view" data-screen="deviceAccount">
          <h1 tabindex="-1" data-part="deviceAccountTitle"></h1>
          <p class="caution" data-t="The device gets this account's full access: everything it can see and do, in every app, not just on this device. It stays signed in until the account's password changes or device sign-in is turned off for it."></p>
          <form data-form="deviceAccount" novalidate>
            <label class="field"><span data-t="Username"></span><input name="username" autocomplete="off" autocapitalize="none" spellcheck="false" required></label>
            <label class="field password"><span data-t="Password"></span><input name="password" type="password" autocomplete="off" required><button type="button" class="reveal" data-reveal><svg viewBox="0 0 24 24" class="eye" aria-hidden="true"><path d="M12 4.5C7 4.5 2.7 7.6 1 12c1.7 4.4 6 7.5 11 7.5s9.3-3.1 11-7.5c-1.7-4.4-6-7.5-11-7.5M12 17a5 5 0 1 1 0-10 5 5 0 0 1 0 10m0-8a3 3 0 1 0 0 6 3 3 0 0 0 0-6"/></svg><svg viewBox="0 0 24 24" class="eye-off" aria-hidden="true"><path d="M12 7a5 5 0 0 1 5 5c0 .6-.1 1.3-.4 1.8l2.9 2.9c1.5-1.3 2.7-2.9 3.4-4.7-1.7-4.4-6-7.5-11-7.5-1.4 0-2.7.3-4 .7l2.2 2.2c.6-.3 1.2-.4 1.9-.4M2 4.3l2.3 2.3.4.4A11.8 11.8 0 0 0 1 12c1.7 4.4 6 7.5 11 7.5 1.6 0 3-.3 4.4-.8l.4.4 2.9 2.9 1.3-1.3L3.3 3zm5.5 5.5 1.6 1.6-.1.6a3 3 0 0 0 3 3l.6-.1 1.6 1.6c-.7.3-1.4.5-2.2.5a5 5 0 0 1-5-5c0-.8.2-1.5.5-2.2m4.3-.8 3.2 3.2V12a3 3 0 0 0-3-3z"/></svg></button></label>
            <div class="notice-slot" data-notice="error"></div>
            <button class="primary" type="submit"><span data-t="Sign in the device"></span></button>
          </form>
        </section>
      </div>
    </div>
    <button type="button" class="link" data-part="exit" data-action="toLogin" hidden><span data-t="Go to login"></span></button>
    <p class="footnote" data-part="footnote"></p>
  </main>

  <template data-template="notice">
    <div class="collapsible notice-region" data-part="noticeRegion"><div>
      <div class="notice" role="alert" tabindex="-1">
        <svg class="notice-icon" viewBox="0 0 24 24" aria-hidden="true"><path d="M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20m1 15h-2v-2h2zm0-4h-2V7h2z"/></svg>
        <div class="notice-body">
          <strong class="notice-title" data-part="noticeTitle"></strong>
          <span class="notice-text" data-part="noticeText"></span>
          <span class="notice-reference" data-part="noticeReference"></span>
          <button type="button" class="notice-help" data-part="noticeHelp" hidden><span data-t="Can't access your account?"></span></button>
          <a class="notice-link" data-part="noticeLink" target="_blank" rel="noopener noreferrer"></a>
        </div>
        <button type="button" class="notice-close" data-part="noticeClose" data-label="Close"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="m7 7 10 10M17 7 7 17"/></svg></button>
      </div>
    </div></div>
  </template>
`;
