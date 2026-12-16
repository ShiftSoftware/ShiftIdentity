import type { EmailDTO, PhoneDTO, TokenUserDataDTO } from './generated/identity.ts';
import { camelKeys } from './lib/casing.ts';
import { tokenPayload } from './lib/jwt.ts';
import type { Session, User } from './types.ts';

const ACCESS_TREE_CLAIM = 'ShiftSoftware/TypeAuth/Claims/AccessTree';

export function userFromSession(session: Session | null): User | null {
  if (!session?.accessToken) return null;
  const data = camelKeys(session.userData) as Partial<TokenUserDataDTO> | null;
  const id: unknown = data?.id;
  const companyType: unknown = data?.companyType;
  return {
    id: typeof id === 'string' || typeof id === 'number' ? String(id) : '',
    username: text(data?.username),
    fullName: text(data?.fullName),
    emails: list<Partial<EmailDTO>>(data?.emails).map((item) => ({ email: text(item?.email), isVerified: item?.isVerified === true })),
    phones: list<Partial<PhoneDTO>>(data?.phones).map((item) => ({ phone: text(item?.phone), isVerified: item?.isVerified === true })),
    companyType: typeof companyType === 'number' ? companyType : null,
    accessTrees: list(tokenPayload(session.accessToken)?.[ACCESS_TREE_CLAIM] ?? []).filter((tree) => typeof tree === 'string')
  };
}

const text = (value: unknown): string => (typeof value === 'string' ? value : '');
const list = <T = unknown>(value: unknown): T[] => (Array.isArray(value) ? value : value === undefined || value === null ? [] : [value as T]);

export function createUserState(initialSession: Session | null) {
  let user = userFromSession(initialSession);
  let snapshot = JSON.stringify(user);
  const listeners = new Set<(user: User | null) => void>();
  return {
    get: (): User | null => user,
    update(session: Session | null): void {
      const next = userFromSession(session);
      const nextSnapshot = JSON.stringify(next);
      if (nextSnapshot === snapshot) return;
      user = next;
      snapshot = nextSnapshot;
      for (const listener of [...listeners]) listener(user);
    },
    subscribe(listener: (user: User | null) => void): () => void {
      if (typeof listener !== 'function') throw new TypeError('LoginJS: onUserChange needs a function.');
      listeners.add(listener);
      return () => { listeners.delete(listener); };
    }
  };
}
