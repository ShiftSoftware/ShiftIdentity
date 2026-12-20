import { create } from '@shift-software/login-js';
import * as Crypto from 'expo-crypto';
import { AppState } from 'react-native';
import { secureStorage } from './secure-storage';

export const auth = create({
  identityUrl: process.env.EXPO_PUBLIC_IDENTITY_URL ?? 'http://10.0.2.2:5300',
  storage: secureStorage,
  crypto: Crypto,
  visibility: {
    isVisible: () => AppState.currentState === 'active',
    onChange(listener) {
      const subscription = AppState.addEventListener('change', listener);
      return () => subscription.remove();
    }
  }
});
