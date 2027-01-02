# Sign-in with Google, Facebook and Apple: manual checklist for stage

The automated tests use a fake provider. This list checks the real ones on stage. Design: `docs/deployment-plan.md` §6.6.

**State 2027-01-02:** Google and Facebook are set up on stage. Checked with real accounts: Google sign-up, sign-in, connect and disconnect; Facebook sign-in, connect, disconnect and the refusal of an e-mail that already has an account. Open: a new sign-up through Facebook, and the items below that are not named here. Apple waits for the iPhone app.

## Before you start

- [ ] Keys are set on stage (names in `docs/deploy/settings.md`):
  - `Auth__External__Google__ClientId`, `Auth__External__Google__ClientSecret`
  - `Auth__External__Facebook__ClientId`, `Auth__External__Facebook__ClientSecret`
  - `Auth__External__Apple__ClientId` (the Services ID), `TeamId`, `KeyId`, `PrivateKey`
- [ ] `Auth__External__Fake` is not set.
- [ ] `ForwardedHeaders__Enabled` is `true`, so the return addresses use `https`.
- [ ] Return addresses are registered with each provider:
  - `https://<stage api host>/api/v1/auth/external/google/callback`
  - `https://<stage api host>/api/v1/auth/external/facebook/callback`
  - `https://<stage api host>/api/v1/auth/external/apple/callback`
- [ ] Cloudflare Access has a Bypass for the sign-in callbacks. Apple's callback is a POST.
- [ ] The sending domain `fridgefork.com` is registered in Apple's Private Email Relay (SPF and DKIM pass).
- [ ] You have a test account at each provider. For Apple, one that has never used FridgeFork.

## Checks

Run each item for Google, Facebook and Apple, unless it names one.

### Buttons

- [ ] Login and sign-up show Google, Facebook, Apple, in that order, the same size.
- [ ] The marks and texts look right in bg, en and fi.

### Sign-up and sign-in

- [ ] Sign up with a new account. The wizard shows the provider's e-mail and asks for no password. The name is filled in.
- [ ] Log out. Sign in again with the same button. The same account opens.
- [ ] Cancel at the provider. You are back on the login page with a message.
- [ ] Apple, "Hide My Email": sign up. The account has a `@privaterelay.appleid.com` address. An e-mail from FridgeFork arrives (try "Forgot password").
- [ ] Apple, name: it is filled in only on the first sign-in. To repeat, remove FridgeFork in the Apple account settings ("Sign in with Apple"), then use a new FridgeFork account.
- [ ] Facebook account without an e-mail: a message says the e-mail is missing.
- [ ] Existing password account with the same e-mail: the provider button says to sign in with the password. Nothing is connected.

### Account, Security tab

- [ ] Log in with the password. Connect the provider. You come back to the tab with "connected".
- [ ] Log out. Sign in with the provider. The same account opens.
- [ ] Cancel while connecting. You are back on the tab with a message.
- [ ] Disconnect. The row says "Not connected". Another device that was signed in is signed out.
- [ ] Last method: on an account made with a provider, Disconnect is off and says why.
- [ ] "Forgot password" on that account sets a password. Disconnect is then possible.

### Account deletion

- [ ] Delete an account made with Apple. FridgeFork disappears from the list in the Apple account settings.
- [ ] Disconnect Apple from an account. FridgeFork disappears from the list too.

### Devices

- [ ] Phone: iPhone Safari and Android Chrome. Sign up, sign in and connect.
- [ ] Desktop: Chrome or Edge, Firefox and Safari. Apple's return works in each.
- [ ] Nothing scrolls sideways on the phone.
