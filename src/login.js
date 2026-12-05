(function (root, factory) {
  if (typeof define === 'function' && define.amd) {
    define([], factory);
  } else if (typeof module === 'object' && module.exports) {
    module.exports = factory();
  } else {
    root.LoginJS = factory();
  }
}(typeof self !== 'undefined' ? self : this, function () {
  'use strict';

  // Mock only: every call returns fixed sample data and talks to no server.
  var mockUser = {
    id: 'mock-user-id',
    username: 'jane.doe',
    fullName: 'Jane Doe',
    emails: [{ email: 'jane.doe@example.com', isPrimary: true }],
    phones: [],
    accessTree: '{}'
  };

  function resolve(value) {
    return Promise.resolve(value);
  }

  function create(options) {
    return {
      getUser: function () {
        return mockUser;
      },
      onUserChange: function (listener) {
        return function unsubscribe() {};
      },
      signIn: function (credentials) {
        return resolve({ kind: 'signedIn', user: mockUser });
      },
      completeMfa: function (code) {
        return resolve({ kind: 'signedIn', user: mockUser });
      },
      signInWithPage: function (pageOptions) {
        return resolve();
      },
      handleRedirect: function () {
        return resolve({ kind: 'signedIn', user: mockUser, returnUrl: '/' });
      },
      signOut: function (signOutOptions) {
        return resolve();
      },
      getToken: function () {
        return resolve({ kind: 'tokenAvailable', token: 'mock-access-token', expiresAt: 0 });
      }
    };
  }

  return { version: '0.0.0', create: create };
}));
