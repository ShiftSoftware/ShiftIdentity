import { useEffect, useState } from 'react';
import { ActivityIndicator, KeyboardAvoidingView, Linking, Platform, Pressable, ScrollView, StatusBar, StyleSheet, Text, TextInput, View } from 'react-native';
import { auth } from './auth';

const REASONS = {
  invalidProof: 'That is not right. Check it and try again.',
  invalidNewPassword: 'Choose a different password.',
  invalidGrant: 'This sign-in is no longer valid. Start again.',
  expired: 'That took too long. Start again.',
  attemptsExhausted: 'Too many tries. Wait a few minutes.',
  accountUnavailable: 'This account cannot sign in.',
  noPendingSignIn: 'Start again.'
};

const SCREENS = { password: 'password', passwordChange: 'newPassword', mfaEnrollment: 'authenticator' };

export default function App() {
  const [ready, setReady] = useState(false);
  const [user, setUser] = useState(auth.getUser());
  const [screen, setScreen] = useState({ name: 'signIn' });

  useEffect(() => {
    const stop = auth.onUserChange(setUser);
    auth.ready.then(() => setReady(true));
    return stop;
  }, []);

  // Every step of a sign-in answers the same way, so one function moves between the screens.
  function next(result) {
    if (result.kind === 'mfaRequired') return setScreen({ name: 'mfa' });
    if (result.kind === 'stepRequired') {
      const name = result.canContinue ? SCREENS[result.step] : undefined;
      return setScreen(name ? { name, authenticator: result.authenticator } : { name: 'signIn', notice: 'Finish this step in your browser, then sign in here.' });
    }
    if (result.kind === 'signedIn' || result.kind === 'returnToLogin') {
      return setScreen({ name: 'signIn', notice: result.kind === 'signedIn' ? undefined : 'Done. Sign in again.' });
    }
    if (result.kind === 'temporarilyUnavailable') return 'No answer from the server. Try again.';
    return REASONS[result.reason] ?? `Refused: ${result.reason}`;
  }

  const open = (name, notice) => () => setScreen({ name, notice });
  const startOver = () => {
    auth.cancelStep();
    setScreen({ name: 'signIn' });
  };

  let content;
  if (!ready) content = <ActivityIndicator />;
  else if (user) content = <Home user={user} />;
  else {
    const screens = {
      signIn: (
        <Form key="signIn" title="Sign in" button="Sign in" notice={screen.notice}
          fields={[{ name: 'username', label: 'Username or email' }, { name: 'password', label: 'Password', secret: true }]}
          submit={async (values) => next(await auth.signIn(values))}>
          <Link text="Forgot password?" onPress={open('forgot')} />
          <Link text="Lost your authenticator app?" onPress={open('recovery')} />
        </Form>
      ),
      mfa: (
        <Form key="mfa" title="Enter your code" button="Continue" hint="Open your authenticator app and type its 6 digits."
          fields={[{ name: 'code', label: 'Code', numeric: true }]}
          submit={async ({ code }) => next(await auth.completeMfa(code))}>
          <Link text="Start again" onPress={startOver} />
        </Form>
      ),
      password: (
        <Form key="password" title="Confirm your password" button="Continue"
          fields={[{ name: 'password', label: 'Password', secret: true }]}
          submit={async ({ password }) => next(await auth.confirmPassword(password))}>
          <Link text="Start again" onPress={startOver} />
        </Form>
      ),
      newPassword: (
        <Form key="newPassword" title="Choose a new password" button="Save password"
          fields={[{ name: 'password', label: 'New password', secret: true }, { name: 'again', label: 'New password again', secret: true }]}
          submit={async ({ password, again }) => (password === again ? next(await auth.changePassword(password)) : 'The passwords are not the same.')}>
          <Link text="Start again" onPress={startOver} />
        </Form>
      ),
      authenticator: (
        <Form key="authenticator" title="Set up your authenticator app" button="Continue"
          hint={`Add this key to your authenticator app, then type the code it shows.\n\n${screen.authenticator?.secret ?? ''}`}
          fields={[{ name: 'code', label: 'Code', numeric: true }]}
          submit={async ({ code }) => next(await auth.confirmAuthenticator(code))}>
          <Link text="Open my authenticator app" onPress={() => Linking.openURL(screen.authenticator.uri).catch(() => {})} />
          <Link text="Start again" onPress={startOver} />
        </Form>
      ),
      forgot: (
        <Form key="forgot" title="Forgot password" button="Send the email" hint="We email you a link to choose a new password."
          fields={[{ name: 'identifier', label: 'Username or email' }]}
          submit={async ({ identifier }) => {
            const result = await auth.requestPasswordReset(identifier);
            return result.kind === 'emailRequested' ? open('signIn', 'If the account exists, the email is on its way.')() : next(result);
          }}>
          <Link text="Back to sign in" onPress={open('signIn')} />
        </Form>
      ),
      recovery: (
        <Form key="recovery" title="Replace your authenticator app" button="Continue" hint="Ask an administrator for a recovery code."
          fields={[{ name: 'username', label: 'Username or email' }, { name: 'password', label: 'Password', secret: true }, { name: 'recoveryCode', label: 'Recovery code' }]}
          submit={async (values) => next(await auth.recoverAuthenticator(values))}>
          <Link text="Back to sign in" onPress={open('signIn')} />
        </Form>
      )
    };
    content = screens[screen.name];
  }

  return (
    <KeyboardAvoidingView style={styles.page} behavior={Platform.OS === 'ios' ? 'padding' : 'height'}>
      <StatusBar barStyle="dark-content" />
      <ScrollView contentContainerStyle={styles.content} keyboardShouldPersistTaps="handled">{content}</ScrollView>
    </KeyboardAvoidingView>
  );
}

function Form({ title, hint, notice, fields, button, submit, children }) {
  const [values, setValues] = useState({});
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState();
  const complete = fields.every(({ name }) => values[name]);

  async function send() {
    setBusy(true);
    setError(undefined);
    try {
      setError(await submit(values));
    } catch (failure) {
      setError(failure.message);
    } finally {
      setBusy(false);
    }
  }

  return (
    <View>
      <Text style={styles.title}>{title}</Text>
      {hint ? <Text style={styles.hint} selectable>{hint}</Text> : null}
      {notice ? <Text style={styles.notice}>{notice}</Text> : null}
      {fields.map(({ name, label, secret, numeric }) => (
        <View key={name}>
          <Text style={styles.label}>{label}</Text>
          <TextInput style={styles.input} testID={name} accessibilityLabel={label} value={values[name] ?? ''} secureTextEntry={secret}
            keyboardType={numeric ? 'number-pad' : 'default'} autoCapitalize="none" autoCorrect={false}
            onChangeText={(text) => setValues((current) => ({ ...current, [name]: text }))} />
        </View>
      ))}
      {error ? <Text style={styles.error} accessibilityRole="alert">{error}</Text> : null}
      <Button text={button} busy={busy} disabled={busy || !complete} onPress={send} />
      {children}
    </View>
  );
}

function Home({ user }) {
  const [token, setToken] = useState();
  return (
    <View>
      <Text style={styles.title}>Hello, {user.fullName || user.username}</Text>
      <Text style={styles.hint}>{token ?? 'You are signed in. Close the app and open it again: you stay signed in.'}</Text>
      <Button text="Get a token" onPress={async () => {
        const result = await auth.getToken();
        setToken(result.kind === 'tokenAvailable' ? `The token ends at ${new Date(result.expiresAt).toLocaleTimeString()}.` : result.kind);
      }} />
      <Button text="Renew it now" onPress={async () => {
        const result = await auth.getToken({ renew: true });
        setToken(result.kind === 'tokenAvailable' ? `Renewed. The token ends at ${new Date(result.expiresAt).toLocaleTimeString()}.` : result.kind);
      }} />
      <Link text="Sign out" onPress={() => auth.signOut()} />
    </View>
  );
}

function Button({ text, busy, disabled, onPress }) {
  return (
    <Pressable style={[styles.button, disabled && styles.disabled]} disabled={disabled} onPress={onPress} accessibilityRole="button">
      {busy ? <ActivityIndicator color="#fff" /> : <Text style={styles.buttonText}>{text}</Text>}
    </Pressable>
  );
}

function Link({ text, onPress }) {
  return <Pressable style={styles.link} onPress={onPress} accessibilityRole="link"><Text style={styles.linkText}>{text}</Text></Pressable>;
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: '#fafaf8' },
  content: { flexGrow: 1, justifyContent: 'center', padding: 24 },
  title: { fontSize: 26, fontWeight: '600', color: '#17191e', marginBottom: 8 },
  hint: { fontSize: 15, lineHeight: 22, color: '#5d6370', marginBottom: 8 },
  notice: { fontSize: 15, lineHeight: 22, color: '#1c6b45', marginBottom: 8 },
  label: { fontSize: 13, color: '#5d6370', marginTop: 14, marginBottom: 4 },
  input: { fontSize: 16, color: '#17191e', backgroundColor: '#fff', borderWidth: 1, borderColor: '#c9c9c1', borderRadius: 10, paddingHorizontal: 12, height: 48 },
  error: { fontSize: 14, color: '#b3261e', marginTop: 12 },
  button: { height: 48, borderRadius: 10, backgroundColor: '#2f54d0', alignItems: 'center', justifyContent: 'center', marginTop: 20 },
  disabled: { opacity: 0.5 },
  buttonText: { color: '#fff', fontSize: 16, fontWeight: '600' },
  link: { minHeight: 44, alignItems: 'center', justifyContent: 'center', marginTop: 6 },
  linkText: { color: '#2f54d0', fontSize: 15 }
});
