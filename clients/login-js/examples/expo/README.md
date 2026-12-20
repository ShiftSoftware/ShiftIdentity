# Login JS in an Expo app

An Expo app that draws its own sign-in, MFA, password change, authenticator setup, authenticator recovery and forgot
password screens. Login JS does everything behind them.

| File | Does |
|---|---|
| `auth.js` | Creates the client: storage, crypto and whether the app is in front. |
| `secure-storage.js` | Keeps the session in `expo-secure-store`, in parts. |
| `App.js` | The screens. |
| `metro.config.js` | Lets Metro read the Login JS beside this example. An app that installs it from npm does not need it. |

```sh
npm run build        # in clients/login-js
cd examples/expo
npm install
EXPO_PUBLIC_IDENTITY_URL=https://identity.example.com npx expo start
```

It runs in Expo Go. Without `EXPO_PUBLIC_IDENTITY_URL` it uses `http://10.0.2.2:5300`, the computer's port 5300 as the
Android emulator sees it.

Signing in through Identity's page, or with Microsoft or Google, comes back on the app's own scheme, which Expo Go does
not support: that needs a development build. See "React Native and Expo" in `site/docs/index.html`.
